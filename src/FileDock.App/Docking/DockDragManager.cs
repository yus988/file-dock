using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace FileDock.App.Docking;

/// <summary>
/// タブのドラッグ（DESIGN 4.1、dockview の既定と同じ挙動）。最小距離を超えたら開始し、ウィンドウはその場に残す。
/// カーソル下の行き先はスクリーン座標で判定する（メイン + フローティング、手前のウィンドウ優先）。
/// 離したらモデルを更新。Esc・マウスキャプチャの喪失で取り消し。
/// </summary>
internal sealed class DockDragManager
{
    private readonly DockManager _manager;
    private DockTabHeader? _header;
    private Point _start;
    private bool _dragging;
    private bool _ending;
    private DockHost? _previewHost;
    private DockDropTarget? _target;
    private DockLayout? _targetLayout;
    private Point _screen;
    private Window? _sourceWindow;

    public DockDragManager(DockManager manager)
    {
        _manager = manager;
    }

    public bool IsDragging => _dragging;

    public void Attach(DockTabHeader header)
    {
        header.MouseLeftButtonDown += OnMouseLeftButtonDown;
        header.MouseMove += OnMouseMove;
        header.MouseLeftButtonUp += OnMouseLeftButtonUp;
        header.LostMouseCapture += OnLostMouseCapture;
        header.MouseDown += OnMouseDown;
        header.MouseRightButtonUp += OnMouseRightButtonUp;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not DockTabHeader header) return;
        _manager.RequestClose(header.Item);
        e.Handled = true;
    }

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DockTabHeader header) return;
        _manager.Activate(header.Item, focus: false);
        if (_manager.ContextMenuProvider?.Invoke(header.Item) is { } menu)
        {
            menu.PlacementTarget = header;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
        e.Handled = true;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DockTabHeader header) return;
        _manager.Activate(header.Item, focus: true);
        _header = header;
        _start = e.GetPosition(header);
        _dragging = false;
        header.CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_header is null || !ReferenceEquals(sender, _header)) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            Reset();
            return;
        }
        var p = e.GetPosition(_header);
        if (!_dragging)
        {
            if (Math.Abs(p.X - _start.X) < SystemParameters.MinimumHorizontalDragDistance * 2
                && Math.Abs(p.Y - _start.Y) < SystemParameters.MinimumVerticalDragDistance * 2)
                return;
            BeginDrag();
        }
        Update(_header.PointToScreen(p));
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_header is null || !ReferenceEquals(sender, _header)) return;
        if (_dragging)
        {
            var item = _header.Item;
            var target = _target;
            var layout = _targetLayout;
            var screen = _screen;
            End();
            if (target is not null) _manager.Drop(item, target, layout, screen);
        }
        else
        {
            Reset();
        }
        e.Handled = true;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_ending || _header is null) return;
        Cancel();
    }

    private void BeginDrag()
    {
        _dragging = true;
        _sourceWindow = Window.GetWindow(_header!);
        if (_sourceWindow is not null) _sourceWindow.PreviewKeyDown += OnSourceKeyDown;
    }

    private void OnSourceKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_dragging) return;
        Cancel();
        e.Handled = true;
    }

    public void Cancel()
    {
        End();
    }

    private void End()
    {
        _ending = true;
        try
        {
            _previewHost?.ShowPreview(null);
            _previewHost = null;
            if (_sourceWindow is not null) _sourceWindow.PreviewKeyDown -= OnSourceKeyDown;
            _sourceWindow = null;
            var header = _header;
            _header = null;
            _dragging = false;
            _target = null;
            _targetLayout = null;
            if (header?.IsMouseCaptured == true) header.ReleaseMouseCapture();
        }
        finally
        {
            _ending = false;
        }
    }

    private void Reset() => End();

    private void Update(Point screen)
    {
        _screen = screen;
        var host = HostAt(screen);
        if (!ReferenceEquals(host, _previewHost))
        {
            _previewHost?.ShowPreview(null);
            _previewHost = host;
        }
        if (host is null)
        {
            // どのウィンドウの上でもない: フローティングウィンドウにする
            _target = new DockDropTarget(DockZone.Float);
            _targetLayout = null;
            return;
        }
        var resolved = host.Resolve(host.Surface.PointFromScreen(screen), _header!.Item);
        _target = resolved?.Target;
        _targetLayout = resolved is null ? null : host.Layout;
        host.ShowPreview(resolved?.Preview ?? GhostOnly(host, screen));
    }

    /// <summary>行き先が無い所（スプリッター上など）でもゴーストは出す。</summary>
    private DockPreview GhostOnly(DockHost host, Point screen) =>
        new(Rect.Empty, Rect.Empty, host.Surface.PointFromScreen(screen), _header!.Item.Title, _header.Item.Icon);

    /// <summary>スクリーン座標の点の下にある、このアプリのドッキング領域（他のアプリの窓が手前なら null）。</summary>
    private DockHost? HostAt(Point screen)
    {
        var hwnd = WindowFromPoint(new POINT { X = (int)screen.X, Y = (int)screen.Y });
        if (hwnd == IntPtr.Zero) return null;
        var root = GetAncestor(hwnd, 2); // GA_ROOT
        foreach (var (window, host) in _manager.Hosts)
        {
            if (new WindowInteropHelper(window).Handle != root) continue;
            var p = host.Surface.PointFromScreen(screen);
            // タイトルバーの上はドッキング領域の外（ルートの上端として扱う）
            if (p.Y < 0 && p.Y > -WindowTitleBar.BarHeight && p.X >= 0 && p.X <= host.Surface.ActualWidth) return host;
            return p.X >= 0 && p.Y >= 0 && p.X <= host.Surface.ActualWidth && p.Y <= host.Surface.ActualHeight ? host : null;
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
