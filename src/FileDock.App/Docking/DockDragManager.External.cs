using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Docking;

/// <summary>
/// パネル項目のドラッグで渡すもの（DESIGN 4.1）。Existing は既に開いているタブ（タグのタブ。あればそれを移す）。
/// Drop は離した行き先を受け取って開く（開けたら true）。ファイルとしてのドラッグではない（OLE を使わない）。
/// </summary>
internal sealed record DockExternalPayload(
    string Title,
    ImageSource? Icon,
    DockItemKind Kind,
    DockItem? Existing,
    Func<DockDropTarget, DockLayout?, Point, bool> Drop);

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
    private bool _extEnding;
    private DockExternalPayload? _ext;
    private DockItem? _extDragged;
    private Window? _extWindow;

    public bool IsExternalDragging => _extDragging;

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
            var toDevice = PresentationSource.FromVisual(container)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            if (Math.Abs(screen.X - _extStart.X) < SystemParameters.MinimumHorizontalDragDistance * 2 * toDevice.M11
                && Math.Abs(screen.Y - _extStart.Y) < SystemParameters.MinimumVerticalDragDistance * 2 * toDevice.M22)
                return;
            if (!BeginExternal(container)) return;
        }
        UpdateExternal(screen);
        e.Handled = true;
    }

    /// <summary>押したまま一覧の外へ出た（速く動かして最小距離の判定より先に出た）: ドラッグを始める。</summary>
    private void OnExtLeave(UIElement container, MouseEventArgs e)
    {
        if (_extDragging || !ReferenceEquals(container, _extContainer) || _extPressed is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndExternal();
            return;
        }
        if (BeginExternal(container)) UpdateExternal(container.PointToScreen(e.GetPosition(container)));
    }

    private void OnExtUp(UIElement container, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(container, _extContainer)) return;
        if (!_extDragging)
        {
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
        if (payload is null || target is null) return;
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
        if (_extEnding || !_extDragging || !ReferenceEquals(container, _extContainer)) return;
        EndExternal();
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
        container.CaptureMouse();
        _extWindow = Window.GetWindow(container);
        if (_extWindow is not null) _extWindow.PreviewKeyDown += OnExtKeyDown;
        return true;
    }

    private void OnExtKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_extDragging) return;
        EndExternal();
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
        var resolved = host.Resolve(p, dragged, isNew: _ext!.Existing is null);
        _target = resolved?.Target;
        _targetLayout = resolved is null ? null : host.Layout;
        host.ShowPreview(resolved?.Preview ?? new DockPreview(Rect.Empty, Rect.Empty, p, dragged.Title, dragged.Icon));
    }
}
