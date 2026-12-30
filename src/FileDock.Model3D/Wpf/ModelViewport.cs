using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.Model3D.Geometry;
using FileDock.Model3D.IO;
using FileDock.Model3D.Rendering;

namespace FileDock.Model3D.Wpf;

/// <summary>読み込みの結果。Canceled は取り消し（選択が移った）。</summary>
public sealed record ModelLoadResult(bool Success, bool Canceled, string? Message, LoadedModel? Model)
{
    public static ModelLoadResult CanceledResult { get; } = new(false, true, null, null);
}

/// <summary>
/// 3D モデルを回して見る表示部品。CPU のソフトウェアのラスタライザで uint の BGRA に描き、WriteableBitmap に写す
/// （Viewport3D・D3DImage・HwndHost を使わない。ソフトウェア描画・重ね表示・RenderTargetBitmap のキャプチャと両立させるため）。
/// 描画は UI スレッドの外で行い、頼みはまとめて最新だけ描く。止まっている時は 2 倍で描いて縮め、ドラッグ中は 1 倍
/// （前の描画が 33 ms を超えたら半分の解像度）。
/// 操作: 左ドラッグで回転（ターンテーブル）、右・中ドラッグで平行移動、ホイールでカーソルの位置へ拡大縮小、ダブルクリックで全体。
/// キー: F 全体・1 前・3 右・7 上・0 等角・E 輪郭の線・P 透視⇔平行。矢印キーと Space は扱わない（親の前後の項目・開閉に使うため）。
/// 色はホストのリソース（ContentBackgroundBrush の明るさ）で明暗を決める。
/// </summary>
public sealed class ModelViewport : UserControl
{
    private const double TargetFrameMs = 33;
    internal const int DefaultMaxSupersamplePixels = 5_000_000;

    private readonly Image _image;
    private readonly Border _toolbarBorder;
    private readonly StackPanel _toolbar;
    private readonly ContentControl _extraHost;
    private readonly Border _extraSeparator;
    private readonly ToggleButton _edgesButton;
    private readonly Button _projectionButton;
    private readonly Button _upButton;
    private readonly Border _infoBorder;
    private readonly TextBlock _infoText;
    private readonly TextBlock _statusText;
    private readonly DispatcherTimer _settleTimer;
    private readonly SoftwareRasterizer _rasterizer = new();
    private readonly object _renderLock = new();

    private LoadedModel? _model;
    private CameraState _camera = CameraState.Default(UpAxis.Z);
    private bool _showEdges = true;
    private bool _perspective = true;
    private RenderStyle _style = RenderStyle.Light;
    private WriteableBitmap? _bitmap;
    private uint[] _buffer = [];
    private RenderRequest? _pending;
    private bool _rendering;
    private double _interactiveScale = 1;
    private int _loadGeneration;
    private bool _fitPending;

    // ドラッグ
    private MouseButton? _dragButton;
    private Point _dragLast;

    private sealed record RenderRequest(RenderMesh? Mesh, CameraState Camera, int Width, int Height, int Supersample, double Scale,
        RenderStyle Style, bool Interactive);

    public ModelViewport()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        _image = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);

        _statusText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(16),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        _toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        AddButton("収める", "全体を収める（F・ダブルクリック）", 42, FitAll);
        AddSeparator();
        AddButton("前", "前から（1）", 24, () => ApplyPreset(ViewPreset.Front));
        AddButton("上", "上から（7）", 24, () => ApplyPreset(ViewPreset.Top));
        AddButton("右", "右から（3）", 24, () => ApplyPreset(ViewPreset.Right));
        AddButton("等角", "等角（0）", 32, () => ApplyPreset(ViewPreset.Isometric));
        AddSeparator();
        _edgesButton = new ToggleButton
        {
            Content = "輪郭",
            ToolTip = "輪郭の線（E）",
            Width = 32,
            IsChecked = true,
            Style = ToolbarToggleStyle,
        };
        _edgesButton.Click += (_, _) => ShowEdges = _edgesButton.IsChecked == true;
        _toolbar.Children.Add(_edgesButton);
        // 状態で文言が変わるボタンは、長い方が入る固定の幅
        _projectionButton = AddButton("透視", "透視投影 ⇔ 平行投影（P）", 32, () => Perspective = !Perspective);
        _upButton = AddButton("Z 上", "上の軸（Z ⇔ Y）", 34, ToggleUpAxis);
        _extraSeparator = AddSeparator();
        _extraSeparator.Visibility = Visibility.Collapsed;
        _extraHost = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        _toolbar.Children.Add(_extraHost);

        _toolbarBorder = new Border
        {
            Child = _toolbar,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(4),
        };

        _infoText = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _infoBorder = new Border
        {
            Child = _infoText,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6),
            Padding = new Thickness(6, 2, 6, 3),
            CornerRadius = new CornerRadius(3),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true,
        };

        var root = new Grid();
        root.Children.Add(_image);
        root.Children.Add(_statusText);
        root.Children.Add(_toolbarBorder);
        root.Children.Add(_infoBorder);
        Content = root;

        _settleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(220) };
        _settleTimer.Tick += (_, _) =>
        {
            _settleTimer.Stop();
            if (_dragButton is null) RequestRender(interactive: false);
        };

        Loaded += (_, _) =>
        {
            RefreshTheme();
            RequestRender(interactive: false);
        };
        SizeChanged += (_, _) =>
        {
            if (_fitPending && _model is not null && ActualWidth > 0 && ActualHeight > 0)
            {
                _fitPending = false;
                _camera = _camera.Fit(_model.Mesh, Aspect);
            }
            RequestRender(interactive: true);
            _settleTimer.Stop();
            _settleTimer.Start();
        };
        UpdateToolbarState();
        RefreshTheme();
    }

    // ---- 公開の状態 ----

    /// <summary>表示中のモデル（無ければ null）。</summary>
    /// <summary>止まっているときに 2 倍で描く、画素の数の上限（キャプチャで上げる）。</summary>
    public static int MaxSupersamplePixels { get; set; } = DefaultMaxSupersamplePixels;

    public LoadedModel? Model => _model;

    public CameraState Camera => _camera;

    /// <summary>読み込み中のファイル（ファイルを手放す頼みの判断用）。</summary>
    public string? LoadingPath { get; private set; }

    /// <summary>STEP・IGES の変換（null なら既定: exe と同じフォルダの step2mesh\fd-step2mesh.exe とキャッシュ）。</summary>
    public StepConverter? Converter { get; set; }

    /// <summary>ツールバーの右端に足す部品（ホストの「ビューアーで開く」など）。</summary>
    public object? ToolbarExtra
    {
        get => _extraHost.Content;
        set
        {
            _extraHost.Content = value;
            _extraSeparator.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public bool ShowEdges
    {
        get => _showEdges;
        set
        {
            if (_showEdges == value) return;
            _showEdges = value;
            UpdateToolbarState();
            RequestRender(interactive: false);
        }
    }

    public bool Perspective
    {
        get => _perspective;
        set
        {
            if (_perspective == value) return;
            _perspective = value;
            _camera = _camera with { Perspective = value };
            UpdateToolbarState();
            RequestRender(interactive: false);
        }
    }

    public UpAxis UpAxis => _camera.Up;

    /// <summary>直近の描画にかかった時間（ms）と、その解像度の倍率・縦横の画素数（確認用）。</summary>
    public double LastRenderMs { get; private set; }

    public string LastRenderDescription { get; private set; } = "-";

    /// <summary>描画の頼みが残っておらず、最後に出したのが止まっている時の描画（2 倍）か（キャプチャ用）。</summary>
    public bool IsRenderIdle
    {
        get
        {
            lock (_renderLock) return !_rendering && _pending is null && _lastPresentedStatic;
        }
    }

    private bool _lastPresentedStatic;

    // ---- 読み込み ----

    /// <summary>
    /// ファイルを読み込んで表示する（UI スレッドから呼ぶ）。読み込みの間は「読み込み中…」「STEP を変換中…」を中央に出す。
    /// 失敗しても表示はしない（呼び出し側が注記を出す。ShowStatus で出してもよい）。
    /// </summary>
    public async Task<ModelLoadResult> LoadAsync(string path, CancellationToken cancellationToken)
    {
        Clear();
        var generation = ++_loadGeneration;
        LoadingPath = path;
        ShowStatus(ModelLoader.NeedsConverter(path) ? "STEP を変換中…" : "読み込み中…");
        // 読み込みの間も背景のグラデーションは出しておく
        RequestRender(interactive: false);
        var progress = new Progress<ModelLoadProgress>(p =>
        {
            if (generation == _loadGeneration && LoadingPath is not null) ShowStatus(p.Stage);
        });
        LoadedModel model;
        try
        {
            model = await ModelLoader.LoadAsync(path, Converter, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (generation == _loadGeneration)
            {
                LoadingPath = null;
                ShowStatus(null);
            }
            return ModelLoadResult.CanceledResult;
        }
        catch (ModelLoadException ex)
        {
            if (generation != _loadGeneration) return ModelLoadResult.CanceledResult;
            LoadingPath = null;
            ShowStatus(null);
            return new ModelLoadResult(false, false, ex.Message, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException or FormatException)
        {
            if (generation != _loadGeneration) return ModelLoadResult.CanceledResult;
            LoadingPath = null;
            ShowStatus(null);
            Debug.WriteLine(ex);
            return new ModelLoadResult(false, false, $"3D モデルを読めません（{ex.Message}）", null);
        }
        if (generation != _loadGeneration || cancellationToken.IsCancellationRequested) return ModelLoadResult.CanceledResult;
        LoadingPath = null;
        ShowStatus(null);
        SetModel(model);
        return new ModelLoadResult(true, false, null, model);
    }

    /// <summary>読み込んだモデルを出す（向きは等角、全体を収める）。</summary>
    public void SetModel(LoadedModel? model)
    {
        _model = model;
        _camera = CameraState.Default(model?.DefaultUp ?? UpAxis.Z) with { Perspective = _perspective };
        if (model is not null) _camera = _camera.Fit(model.Mesh, Aspect);
        // まだ大きさが決まっていなければ、決まったときに収め直す
        _fitPending = model is not null && (ActualWidth <= 0 || ActualHeight <= 0);
        UpdateInfo();
        UpdateToolbarState();
        RequestRender(interactive: false);
    }

    /// <summary>表示を空にしてメッシュを手放す（読み込み中なら結果を捨てる）。</summary>
    public void Clear()
    {
        _loadGeneration++;
        LoadingPath = null;
        _model = null;
        EndDrag();
        ShowStatus(null);
        UpdateInfo();
        lock (_renderLock) _pending = null;
        _bitmap = null;
        _image.Source = null;
        _lastPresentedStatic = false;
    }

    /// <summary>中央に一行の知らせを出す（null で消す）。</summary>
    public void ShowStatus(string? text)
    {
        _statusText.Text = text ?? string.Empty;
        _statusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- 視点 ----

    public void FitAll()
    {
        if (_model is null) return;
        _camera = _camera.Fit(_model.Mesh, Aspect);
        RequestRender(interactive: false);
    }

    public void ApplyPreset(ViewPreset preset)
    {
        _camera = _camera.WithPreset(preset);
        if (_model is not null) _camera = _camera.Fit(_model.Mesh, Aspect);
        RequestRender(interactive: false);
    }

    /// <summary>方位角・仰角（度）を指定する（全体を収め直す）。キャプチャ用。</summary>
    public void SetView(float azimuth, float elevation)
    {
        _camera = _camera with { Azimuth = azimuth, Elevation = Math.Clamp(elevation, -90f, 90f) };
        if (_model is not null) _camera = _camera.Fit(_model.Mesh, Aspect);
        RequestRender(interactive: false);
    }

    /// <summary>左ドラッグで動かしたのと同じだけ回す（きれいに描く）。キャプチャ用。</summary>
    public void OrbitForCapture(double dx, double dy)
    {
        _camera = _camera.Orbit(dx, dy);
        RequestRender(interactive: false);
    }

    /// <summary>(x, y) を中心に、距離を factor 倍にする（ホイールと同じ）。キャプチャ用。</summary>
    public void ZoomForCapture(double factor, double x, double y)
    {
        if (_model is null) return;
        _camera = _camera.ZoomAt(factor, x, y, ActualWidth, ActualHeight, _model.Mesh.Bounds.Radius * 0.005f);
        RequestRender(interactive: false);
    }

    public void SetUpAxis(UpAxis up)
    {
        if (_camera.Up == up) return;
        _camera = (_camera with { Up = up }).WithPreset(ViewPreset.Isometric);
        if (_model is not null) _camera = _camera.Fit(_model.Mesh, Aspect);
        UpdateInfo();
        UpdateToolbarState();
        RequestRender(interactive: false);
    }

    private void ToggleUpAxis() => SetUpAxis(_camera.Up == UpAxis.Z ? UpAxis.Y : UpAxis.Z);

    private double Aspect => ActualHeight > 0 && ActualWidth > 0 ? ActualWidth / ActualHeight : 1.5;

    // ---- 見た目 ----

    /// <summary>ホストのテーマ（ContentBackgroundBrush の明るさ）を読み直す。テーマが切り替わったらホストが呼ぶ。</summary>
    public void RefreshTheme()
    {
        var dark = TryFindResource("ContentBackgroundBrush") is SolidColorBrush brush
                   && (0.299 * brush.Color.R + 0.587 * brush.Color.G + 0.114 * brush.Color.B) / 255 < 0.5;
        _style = (dark ? RenderStyle.Dark : RenderStyle.Light) with { ShowEdges = _showEdges };
        var fg = dark ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x24, 0x27, 0x2C);
        var panel = dark ? Color.FromArgb(0xD8, 0x2A, 0x2D, 0x32) : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF);
        var border = dark ? Color.FromArgb(0x60, 0x00, 0x00, 0x00) : Color.FromArgb(0x30, 0x00, 0x00, 0x00);
        _toolbarBorder.Background = new SolidColorBrush(panel);
        _toolbarBorder.BorderBrush = new SolidColorBrush(border);
        _toolbarBorder.BorderThickness = new Thickness(1);
        _infoBorder.Background = new SolidColorBrush(panel);
        _toolbar.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(fg));
        _infoText.Foreground = new SolidColorBrush(fg);
        _statusText.Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xB0, 0xB0, 0xB0) : Color.FromRgb(0x60, 0x66, 0x70));
        foreach (var child in _toolbar.Children.OfType<Border>()) child.Background = new SolidColorBrush(border);
        RequestRender(interactive: false);
    }

    private void UpdateToolbarState()
    {
        _edgesButton.IsChecked = _showEdges;
        _projectionButton.Content = _perspective ? "透視" : "平行";
        _upButton.Content = _camera.Up == UpAxis.Z ? "Z 上" : "Y 上";
    }

    private void UpdateInfo()
    {
        if (_model is not { } model)
        {
            _infoBorder.Visibility = Visibility.Collapsed;
            _infoText.Text = string.Empty;
            return;
        }
        var size = model.Mesh.Bounds.Size;
        // 幅・奥行き・高さ（上の軸に合わせる）
        var (w, d, h) = _camera.Up == UpAxis.Z ? (size.X, size.Y, size.Z) : (size.X, size.Z, size.Y);
        _infoText.Text = string.Format(CultureInfo.InvariantCulture, "{0:N0} 三角形 · {1} × {2} × {3} mm",
            model.Mesh.TriangleCount, FormatLength(w), FormatLength(d), FormatLength(h));
        if (model.Notes.Count > 0) _infoText.Text += " · 一部未反映";
        var tip = model.UnitsAssumed ? "幅 × 奥行き × 高さ（単位をファイルが持たないため mm とみなしています）" : "幅 × 奥行き × 高さ";
        _infoBorder.ToolTip = string.Join('\n', [tip, .. model.Notes]);
        _infoBorder.Visibility = Visibility.Visible;
    }

    internal static string FormatLength(float value)
    {
        var v = (double)value;
        var format = v >= 1000 ? "N0" : v >= 100 ? "0.#" : v >= 1 ? "0.##" : "0.###";
        return v.ToString(format, CultureInfo.InvariantCulture);
    }

    // ---- 描画 ----

    private void RequestRender(bool interactive)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var pw = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        var ph = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        if (pw <= 0 || ph <= 0) return;
        var scale = interactive ? _interactiveScale : 1;
        var w = Math.Max(1, (int)Math.Ceiling(pw * scale));
        var h = Math.Max(1, (int)Math.Ceiling(ph * scale));
        var ss = interactive || (long)pw * ph * 4 > MaxSupersamplePixels ? 1 : 2;
        var request = new RenderRequest(_model?.Mesh, _camera, w, h, ss, scale, _style with { ShowEdges = _showEdges }, interactive);
        lock (_renderLock)
        {
            _pending = request;
            if (_rendering) return;
            _rendering = true;
        }
        Task.Run(RenderLoopAsync);
    }

    private async Task RenderLoopAsync()
    {
        while (true)
        {
            RenderRequest? request;
            lock (_renderLock)
            {
                request = _pending;
                _pending = null;
                if (request is null)
                {
                    _rendering = false;
                    return;
                }
            }
            var length = request.Width * request.Height;
            if (_buffer.Length < length) _buffer = new uint[length];
            var sw = Stopwatch.StartNew();
            try
            {
                _rasterizer.Render(request.Mesh, request.Camera, request.Width, request.Height, request.Supersample, request.Style, _buffer);
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OutOfMemoryException or AggregateException)
            {
                Debug.WriteLine(ex);
                continue;
            }
            var ms = sw.Elapsed.TotalMilliseconds;
            try
            {
                await Dispatcher.InvokeAsync(() => Present(request, ms), DispatcherPriority.Render);
            }
            catch (TaskCanceledException)
            {
                // アプリの終了
                lock (_renderLock) _rendering = false;
                return;
            }
        }
    }

    private void Present(RenderRequest request, double ms)
    {
        // 片付けた後に届いた描画は出さない
        if (!ReferenceEquals(request.Mesh, _model?.Mesh)) return;
        if (_bitmap is null || _bitmap.PixelWidth != request.Width || _bitmap.PixelHeight != request.Height)
        {
            _bitmap = new WriteableBitmap(request.Width, request.Height, 96, 96, PixelFormats.Bgr32, null);
            _image.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, request.Width, request.Height), _buffer, request.Width * 4, 0);
        LastRenderMs = ms;
        LastRenderDescription = string.Format(CultureInfo.InvariantCulture, "{0}x{1} x{2}{3} {4:0.0} ms",
            request.Width, request.Height, request.Supersample, request.Interactive ? " (操作中)" : string.Empty, ms);
        lock (_renderLock) _lastPresentedStatic = !request.Interactive;
        if (request.Interactive)
        {
            // 次の操作中の解像度: 遅ければ半分に、十分速ければ戻す
            if (request.Scale >= 1 && ms > TargetFrameMs) _interactiveScale = 0.5;
            else if (request.Scale < 1 && ms * 4 < TargetFrameMs * 0.7) _interactiveScale = 1;
        }
    }

    // ---- マウス・キー ----

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (IsOnToolbar(e.OriginalSource)) return;
        Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            FitAll();
            e.Handled = true;
            return;
        }
        if (_model is null || _dragButton is not null) return;
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right or MouseButton.Middle)
        {
            _dragButton = e.ChangedButton;
            _dragLast = e.GetPosition(this);
            CaptureMouse();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragButton is not { } button) return;
        var p = e.GetPosition(this);
        var dx = p.X - _dragLast.X;
        var dy = p.Y - _dragLast.Y;
        if (dx == 0 && dy == 0) return;
        _dragLast = p;
        _camera = button == MouseButton.Left ? _camera.Orbit(dx, dy) : _camera.Pan(dx, dy, ActualHeight);
        RequestRender(interactive: true);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragButton == e.ChangedButton)
        {
            EndDrag();
            RequestRender(interactive: false);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right && !IsOnToolbar(e.OriginalSource))
        {
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragButton is null) return;
        _dragButton = null;
        RequestRender(interactive: false);
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // 右ドラッグは平行移動（メニューは出さない）
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_model is null) return;
        var p = e.GetPosition(this);
        var factor = Math.Pow(0.85, e.Delta / 120.0);
        _camera = _camera.ZoomAt(factor, p.X, p.Y, ActualWidth, ActualHeight, _model.Mesh.Bounds.Radius * 0.005f);
        RequestRender(interactive: true);
        _settleTimer.Stop();
        _settleTimer.Start();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.F:
                FitAll();
                break;
            case Key.D1 or Key.NumPad1:
                ApplyPreset(ViewPreset.Front);
                break;
            case Key.D3 or Key.NumPad3:
                ApplyPreset(ViewPreset.Right);
                break;
            case Key.D7 or Key.NumPad7:
                ApplyPreset(ViewPreset.Top);
                break;
            case Key.D0 or Key.NumPad0:
                ApplyPreset(ViewPreset.Isometric);
                break;
            case Key.E:
                ShowEdges = !ShowEdges;
                break;
            case Key.P:
                Perspective = !Perspective;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void EndDrag()
    {
        _dragButton = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private bool IsOnToolbar(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, _toolbarBorder) || ReferenceEquals(d, _infoBorder)) return true;
            if (ReferenceEquals(d, this)) return false;
        }
        return false;
    }

    // ---- ツールバーの部品 ----

    private Button AddButton(string text, string tooltip, double width, Action action)
    {
        var button = new Button { Content = text, ToolTip = tooltip, Width = width, Style = ToolbarButtonStyle };
        button.Click += (_, _) =>
        {
            action();
            Focus();
        };
        _toolbar.Children.Add(button);
        return button;
    }

    private Border AddSeparator()
    {
        var sep = new Border { Width = 1, Margin = new Thickness(2, 4, 2, 4) };
        _toolbar.Children.Add(sep);
        return sep;
    }

    private static Style? _buttonStyle;
    private static Style? _toggleStyle;

    /// <summary>ツールバーのボタン（高さ 24、押せる所の背景だけ変える）。</summary>
    public static Style ToolbarButtonStyle => _buttonStyle ??= ParseStyle("Button", string.Empty);

    private static Style ToolbarToggleStyle => _toggleStyle ??= ParseStyle("ToggleButton",
        "<Trigger Property='IsChecked' Value='True'><Setter TargetName='Bd' Property='Background' Value='#40508CDC' /></Trigger>");

    private static Style ParseStyle(string type, string extraTriggers)
    {
        var xaml = $$"""
            <Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='{{type}}'>
              <Setter Property='Height' Value='24' />
              <Setter Property='FontSize' Value='12' />
              <Setter Property='Focusable' Value='False' />
              <Setter Property='Background' Value='Transparent' />
              <Setter Property='Foreground' Value='{Binding (TextElement.Foreground), RelativeSource={RelativeSource AncestorType=StackPanel} }' />
              <Setter Property='Cursor' Value='Hand' />
              <Setter Property='Template'>
                <Setter.Value>
                  <ControlTemplate TargetType='{{type}}'>
                    <Border x:Name='Bd' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='{TemplateBinding Background}' CornerRadius='3'>
                      <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' />
                    </Border>
                    <ControlTemplate.Triggers>
                      {{extraTriggers}}
                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#28808080' /></Trigger>
                      <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#48808080' /></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        return (Style)XamlReader.Parse(xaml);
    }
}
