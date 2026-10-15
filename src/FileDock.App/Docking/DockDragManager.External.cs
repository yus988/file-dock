using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Docking;

/// <summary>
/// パネル項目のドラッグで渡すもの（DESIGN 4.1）。Existing は既に開いているタブ（あれば行き先を無視して、そのタブをアクティブにするだけ）。
/// Drop は離した行き先を受け取って開く（開けたら true）。Existing があるときの行き先は null。ファイルとしてのドラッグではない（OLE を使わない）。
/// </summary>
internal sealed record DockExternalPayload(
    string Title,
    ImageSource? Icon,
    DockItemKind Kind,
    DockItem? Existing,
    Func<DockDropTarget?, DockLayout?, Point, bool> Drop);

/// <summary>
/// パネル項目（クイックアクセス・お気に入り・ドライブ・タグ）のドラッグ（DESIGN 4.1「パネル項目のドラッグで開く」）。
/// 行き先の判定・プレビューはタブのドラッグと同じ。クリック（最小距離未満）は一覧の行のハンドラーにそのまま任せる。
/// </summary>
internal sealed partial class DockDragManager
{
    private UIElement? _extContainer;
    private Func<DependencyObject, DockExternalPayload?>? _extProvider;
    private DependencyObject? _extPressed;
    private Point _extStart;
    private bool _extDragging;
    /// <summary>押したまま一覧の外へ出たが、まだ最小距離に達していない（距離の判定のためだけにキャプチャしている）。</summary>
    private bool _extTracking;
    private bool _extEnding;
    /// <summary>取り消した（Esc・キャプチャを失った）後、ボタンを離すまでの左ボタンの「離す」を握りつぶす（行のクリックにしない）。</summary>
    private bool _extSwallowUp;
    private DockExternalPayload? _ext;
    private DockItem? _extDragged;
    private Window? _extWindow;

    public bool IsExternalDragging => _extDragging;

    internal const string ExistingTabHint = "既存のタブを表示";

    /// <summary>既に開いているタブのドラッグ中の表示（行き先の強調なし。見出しに「既存のタブを表示」）。</summary>
    internal static DockPreview ExistingTabPreview(Point cursor, DockItem existing) =>
        new(Rect.Empty, Rect.Empty, cursor, $"{ExistingTabHint}: {existing.Title}", existing.Icon);

    /// <summary>ゴースト・判定に使う木の外のアイテム（既に開いているタブがあればそれ）。</summary>
    internal static DockItem DraggedItemOf(DockExternalPayload payload) =>
        payload.Existing ?? new DockItem("FileDock.PanelDragGhost", payload.Kind) { Title = payload.Title, Icon = payload.Icon };

    /// <summary>
    /// container（パネルの一覧）の項目をドラッグできるようにする。provider は押した要素から渡すものを求める（項目でなければ null）。
    /// 1 つの container に 1 回だけ呼ぶ。
    /// </summary>
    public void AttachExternalSource(UIElement container, Func<DependencyObject, DockExternalPayload?> provider)
    {
        container.PreviewMouseLeftButtonDown += (_, e) => OnExtDown(container, provider, e);
        container.PreviewMouseMove += (_, e) => OnExtMove(container, e);
        container.MouseLeave += (_, e) => OnExtLeave(container, e);
        container.PreviewMouseLeftButtonUp += (_, e) => OnExtUp(container, e);
        container.LostMouseCapture += (_, _) => OnExtLostCapture(container);
    }

    private void OnExtDown(UIElement container, Func<DependencyObject, DockExternalPayload?> provider, MouseButtonEventArgs e)
    {
        if (_dragging || _extDragging || e.OriginalSource is not DependencyObject source) return;
        StopSwallowingUp();
        // ここでは Handled にしない（クリックは行のハンドラーが処理する）
        _extContainer = container;
        _extProvider = provider;
        _extPressed = source;
        _extStart = container.PointToScreen(e.GetPosition(container));
    }

    private void OnExtMove(UIElement container, MouseEventArgs e)
    {
        if (!ReferenceEquals(container, _extContainer)) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndExternal();
            return;
        }
        var screen = container.PointToScreen(e.GetPosition(container));
        if (!_extDragging)
        {
            if (!PastDragThreshold(container, screen)) return;
            if (!BeginExternal(container)) return;
        }
        UpdateExternal(screen);
        e.Handled = true;
    }

    /// <summary>押した位置から最小距離（タブのドラッグの 2 倍）以上動いたか。screen は物理ピクセル。</summary>
    private bool PastDragThreshold(UIElement container, Point screen)
    {
        var toDevice = PresentationSource.FromVisual(container)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        return Math.Abs(screen.X - _extStart.X) >= SystemParameters.MinimumHorizontalDragDistance * 2 * toDevice.M11
               || Math.Abs(screen.Y - _extStart.Y) >= SystemParameters.MinimumVerticalDragDistance * 2 * toDevice.M22;
    }

    /// <summary>
    /// 押したまま一覧の外へ出た。速く動かして最小距離を超えていればドラッグを始める。
    /// 端の近くで押して 1、2 px 外へずれただけなら、キャプチャして距離の判定を続ける（クリックをドロップにしない）。
    /// </summary>
    private void OnExtLeave(UIElement container, MouseEventArgs e)
    {
        if (_extDragging || _extTracking || !ReferenceEquals(container, _extContainer) || _extPressed is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndExternal();
            return;
        }
        var screen = container.PointToScreen(e.GetPosition(container));
        if (PastDragThreshold(container, screen))
        {
            if (BeginExternal(container)) UpdateExternal(screen);
            return;
        }
        _extTracking = container.CaptureMouse();
    }

    private void OnExtUp(UIElement container, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(container, _extContainer)) return;
        if (!_extDragging)
        {
            if (_extTracking)
            {
                // 押した行の外で離した（距離は足りない）: クリックにもドロップにもしない
                e.Handled = true;
                EndExternal();
                return;
            }
            // クリック: 状態だけ捨て、行のハンドラーへ通す
            _extPressed = null;
            _extContainer = null;
            return;
        }
        // 行のクリックのハンドラー（アクティブなタブで開く）を動かさない
        e.Handled = true;
        var payload = _ext;
        var target = _target;
        var layout = _targetLayout;
        var screen = _screen;
        EndExternal();
        if (payload is null || (target is null && payload.Existing is null)) return;
        try
        {
            payload.Drop(target, layout, screen);
        }
        catch (Exception ex)
        {
            Services.AppLog.Error("パネル項目のドロップに失敗", ex);
        }
    }

    private void OnExtLostCapture(UIElement container)
    {
        if (_extEnding || !ReferenceEquals(container, _extContainer)) return;
        if (_extDragging)
        {
            CancelExternal();
            return;
        }
        if (_extTracking) EndExternal();
    }

    /// <summary>ドラッグの取り消し（Esc・キャプチャを失った）。ボタンがまだ押されていれば、次の「離す」をどこにも届けない。</summary>
    private void CancelExternal()
    {
        EndExternal();
        if (Mouse.LeftButton == MouseButtonState.Pressed) StartSwallowingUp();
    }

    private void StartSwallowingUp()
    {
        if (_extSwallowUp) return;
        _extSwallowUp = true;
        InputManager.Current.PreProcessInput += OnSwallowPreProcessInput;
    }

    private void StopSwallowingUp()
    {
        if (!_extSwallowUp) return;
        _extSwallowUp = false;
        InputManager.Current.PreProcessInput -= OnSwallowPreProcessInput;
    }

    /// <summary>
    /// 取り消し後の左ボタンの「離す」を、どのウィンドウ・どの行にも届けない（行のクリック・見出しの折りたたみにしない）。
    /// アプリの外で離して届かなかったときは、次に押した時点でやめる。
    /// </summary>
    private void OnSwallowPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not MouseButtonEventArgs { ChangedButton: MouseButton.Left } args) return;
        if (args.RoutedEvent == Mouse.PreviewMouseDownEvent)
        {
            StopSwallowingUp();
        }
        else if (args.RoutedEvent == Mouse.PreviewMouseUpEvent)
        {
            e.Cancel();
            StopSwallowingUp();
        }
    }

    private bool BeginExternal(UIElement container)
    {
        var payload = _extPressed is { } pressed ? _extProvider?.Invoke(pressed) : null;
        if (payload is null)
        {
            _extPressed = null;
            _extContainer = null;
            return false;
        }
        _ext = payload;
        _extDragged = DraggedItemOf(payload);
        _extDragging = true;
        _extTracking = false;
        if (!container.IsMouseCaptured) container.CaptureMouse();
        _extWindow = Window.GetWindow(container);
        if (_extWindow is not null) _extWindow.PreviewKeyDown += OnExtKeyDown;
        return true;
    }

    private void OnExtKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_extDragging) return;
        CancelExternal();
        e.Handled = true;
    }

    private void EndExternal()
    {
        _extEnding = true;
        try
        {
            if (_extDragging)
            {
                _previewHost?.ShowPreview(null);
                _previewHost = null;
                _target = null;
                _targetLayout = null;
            }
            if (_extWindow is not null) _extWindow.PreviewKeyDown -= OnExtKeyDown;
            _extWindow = null;
            var container = _extContainer;
            _extContainer = null;
            _extPressed = null;
            _extDragging = false;
            _extTracking = false;
            _ext = null;
            _extDragged = null;
            if (container?.IsMouseCaptured == true) container.ReleaseMouseCapture();
        }
        finally
        {
            _extEnding = false;
        }
    }

    private void UpdateExternal(Point screen)
    {
        _screen = screen;
        var dragged = _extDragged!;
        var host = HostAt(screen, out var overOwnWindow);
        if (!ReferenceEquals(host, _previewHost))
        {
            _previewHost?.ShowPreview(null);
            _previewHost = host;
        }
        if (host is null)
        {
            // 枠・余白の上は行き先なし。どのウィンドウの上でもなければ新しいフローティングウィンドウ
            _target = overOwnWindow ? null : new DockDropTarget(DockZone.Float);
            _targetLayout = null;
            return;
        }
        var p = host.Surface.PointFromScreen(screen);
        if (_ext!.Existing is not null)
        {
            // 既に開いているタブ: どこで離してもそのタブをアクティブにするだけなので、行き先は出さずに見出しで知らせる（DESIGN 4.1）
            _target = null;
            _targetLayout = null;
            host.ShowPreview(ExistingTabPreview(p, dragged));
            return;
        }
        var resolved = host.Resolve(p, dragged, isNew: true);
        _target = resolved?.Target;
        _targetLayout = resolved is null ? null : host.Layout;
        host.ShowPreview(resolved?.Preview ?? new DockPreview(Rect.Empty, Rect.Empty, p, dragged.Title, dragged.Icon));
    }
}
