using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.Model3D.Drawing;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Wpf;

/// <summary>
/// 2 次元の図面（DXF）を見る表示部品。線は拡大しても滑らかなまま（拡大率に合わせて描き直す）。
/// 描画は UI スレッドの外で、頼みはまとめて最新だけ描く。描き終わるまでは、前の絵を動かして・伸ばして追従させる。
/// 操作: ドラッグ（左・中・右）で移動、ホイールでカーソルの位置へ拡大縮小、ダブルクリックで全体。
/// キー: F 全体・B 地の明暗。矢印キーと Space は扱わない（親の前後の項目・開閉に使うため）。
/// </summary>
public sealed class DrawingViewport : UserControl
{
    private readonly Image _image;
    private readonly MatrixTransform _imageTransform = new();
    private readonly Grid _root;
    private readonly Border _toolbarBorder;
    private readonly StackPanel _toolbar;
    private readonly ContentControl _extraHost;
    private readonly Border _extraSeparator;
    private readonly Border _infoBorder;
    private readonly TextBlock _infoText;
    private readonly TextBlock _statusText;
    private readonly object _renderLock = new();

    private DrawingScene? _scene;
    private DrawingView _view = new(default, 1);
    // 利用者が動かすまでは、大きさが変わっても全体を収め続ける
    private bool _fitted = true;
    private double _fitScale = 1;
    private bool? _darkOverride;
    private bool _hostDark;
    private DrawingPalette _palette = DrawingPalette.Light;
    private WriteableBitmap? _bitmap;
    private DrawingView _bitmapView;
    private uint[] _buffer = [];
    private RenderRequest? _pending;
    private bool _rendering;
    private bool _presentedLatest;
    private int _loadGeneration;
    private MouseButton? _dragButton;
    private Point _dragLast;

    private sealed record RenderRequest(DrawingScene? Scene, DrawingView View, int Width, int Height, double Dpi, DrawingPalette Palette);

    public DrawingViewport()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        _image = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _imageTransform,
        };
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
        AddButton("明暗", "地の明暗を切り替え（B）", 32, ToggleBackground);
        _extraSeparator = new Border { Width = 1, Margin = new Thickness(2, 4, 2, 4), Visibility = Visibility.Collapsed };
        _toolbar.Children.Add(_extraSeparator);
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
            BorderThickness = new Thickness(1),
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
        };

        _root = new Grid();
        _root.Children.Add(_image);
        _root.Children.Add(_statusText);
        _root.Children.Add(_toolbarBorder);
        _root.Children.Add(_infoBorder);
        Content = _root;

        Loaded += (_, _) => RefreshTheme();
        SizeChanged += (_, _) =>
        {
            if (_fitted) SetFit();
            Changed();
        };
        RefreshTheme();
    }

    // ---- 公開の状態 ----

    /// <summary>表示中の図面（無ければ null）。</summary>
    public DrawingModel? Drawing => _scene?.Model;

    public DrawingView View => _view;

    /// <summary>読み込み中のファイル（ファイルを手放す頼みの判断用）。</summary>
    public string? LoadingPath { get; private set; }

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

    /// <summary>直近の描画の大きさとかかった時間（確認用）。</summary>
    public string LastRenderDescription { get; private set; } = "-";

    /// <summary>描画の頼みが残っておらず、今の見え方を描き終えているか（キャプチャ用）。</summary>
    public bool IsRenderIdle
    {
        get
        {
            lock (_renderLock) return !_rendering && _pending is null && _presentedLatest;
        }
    }

    // ---- 読み込み ----

    public static bool IsSupported(string path) => Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase);

    /// <summary>ファイルを読み込んで表示する（UI スレッドから呼ぶ）。失敗しても表示はしない（呼び出し側が注記を出す）。</summary>
    public async Task<ModelLoadResult> LoadAsync(string path, CancellationToken cancellationToken)
    {
        Clear();
        var generation = ++_loadGeneration;
        LoadingPath = path;
        ShowStatus("読み込み中…");
        DrawingScene? scene = null;
        string? error = null;
        try
        {
            scene = await Task.Run(() =>
            {
                var model = DxfReader.Read(path, cancellationToken);
                if (model.Bounds.IsEmpty) throw new ModelLoadException(EmptyMessage(model));
                return DrawingScene.Create(model, cancellationToken);
            }, cancellationToken);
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
            error = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"ファイルを読めません（{ex.Message}）";
        }
        catch (OutOfMemoryException)
        {
            error = "メモリが足りないため表示できません";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            Debug.WriteLine(ex);
            error = $"DXF を読めません（{ex.Message}）";
        }
        if (generation != _loadGeneration || cancellationToken.IsCancellationRequested) return ModelLoadResult.CanceledResult;
        LoadingPath = null;
        ShowStatus(null);
        if (scene is null) return new ModelLoadResult(false, false, error, null);
        _scene = scene;
        SetFit();
        UpdateInfo();
        Changed();
        return new ModelLoadResult(true, false, null, null);
    }

    private static string EmptyMessage(DrawingModel model) => model.Skipped.Count == 0
        ? "図形がありません"
        : $"表示できる図形がありません（{Describe(model.Skipped)} は対応していない種類です）";

    private static string Describe(IReadOnlyDictionary<string, int> skipped) => string.Join("、", skipped.Select(p => $"{p.Key} {p.Value:N0} 個"));

    /// <summary>表示を空にして図面を手放す（読み込み中なら結果を捨てる）。</summary>
    public void Clear()
    {
        _loadGeneration++;
        LoadingPath = null;
        _scene = null;
        _fitted = true;
        EndDrag();
        ShowStatus(null);
        UpdateInfo();
        lock (_renderLock)
        {
            _pending = null;
            _presentedLatest = false;
        }
        _bitmap = null;
        _image.Source = null;
    }

    /// <summary>中央に一行の知らせを出す（null で消す）。</summary>
    public void ShowStatus(string? text)
    {
        _statusText.Text = text ?? string.Empty;
        _statusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- 見え方 ----

    public void FitAll()
    {
        SetFit();
        Changed();
    }

    /// <summary>全体を収めた大きさの factor 倍で、図面の (fx, fy)（全体の中の割合。左下が 0）を中央にする。キャプチャ用。</summary>
    public void SetViewForCapture(double factor, double fx, double fy)
    {
        if (_scene is not { } scene) return;
        SetFit();
        var b = scene.Bounds;
        _view = new DrawingView(new Point2(b.MinX + b.Width * fx, b.MinY + b.Height * fy), _view.Scale * factor);
        _fitted = false;
        Changed();
    }

    /// <summary>(x, y) を中心に factor 倍に拡大する（ホイールと同じ）。キャプチャ用。</summary>
    public void ZoomForCapture(double factor, double x, double y)
    {
        _view = _view.ZoomAt(factor, x, y, ActualWidth, ActualHeight);
        _fitted = false;
        Changed();
    }

    /// <summary>ドラッグで動かしたのと同じだけ移動する。キャプチャ用。</summary>
    public void PanForCapture(double dx, double dy)
    {
        _view = _view.Pan(dx, dy);
        _fitted = false;
        Changed();
    }

    private void SetFit()
    {
        _fitted = true;
        if (_scene is not { } scene || ActualWidth <= 0 || ActualHeight <= 0) return;
        _view = DrawingView.Fit(scene.Bounds, ActualWidth, ActualHeight);
        _fitScale = _view.Scale;
    }

    public void ToggleBackground()
    {
        _darkOverride = !(_darkOverride ?? _hostDark);
        RefreshTheme();
    }

    /// <summary>ホストのテーマ（ContentBackgroundBrush の明るさ）を読み直す。テーマが切り替わったらホストが呼ぶ。</summary>
    public void RefreshTheme()
    {
        var host = (TryFindResource("ContentBackgroundBrush") as SolidColorBrush)?.Color;
        var hostDark = host is { } h && DrawingPalette.Luminance(h) < 0.2;
        // テーマが変わったら、手で選んだ明暗は忘れて合わせる
        if (hostDark != _hostDark) _darkOverride = null;
        _hostDark = hostDark;
        var dark = _darkOverride ?? _hostDark;
        _palette = dark ? DrawingPalette.Dark : DrawingPalette.Light;
        // 地はパネルと続きに見えるよう、明暗が同じならホストの色のまま
        if (host is { } same && dark == _hostDark) _palette = _palette with { Background = Color.FromRgb(same.R, same.G, same.B) };
        var fg = dark ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x24, 0x27, 0x2C);
        var panel = new SolidColorBrush(dark ? Color.FromArgb(0xD8, 0x2A, 0x2D, 0x32) : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));
        var border = new SolidColorBrush(dark ? Color.FromArgb(0x60, 0x90, 0x90, 0x90) : Color.FromArgb(0x30, 0x00, 0x00, 0x00));
        _root.Background = new SolidColorBrush(_palette.Background);
        _toolbarBorder.Background = panel;
        _toolbarBorder.BorderBrush = border;
        _extraSeparator.Background = border;
        _infoBorder.Background = panel;
        _toolbar.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(fg));
        _infoText.Foreground = new SolidColorBrush(fg);
        _statusText.Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xB0, 0xB0, 0xB0) : Color.FromRgb(0x60, 0x66, 0x70));
        Changed();
    }

    private void UpdateInfo()
    {
        if (_scene?.Model is not { } model)
        {
            _infoBorder.Visibility = Visibility.Collapsed;
            _infoText.Text = string.Empty;
            return;
        }
        var size = model.ShapeBounds.IsEmpty ? model.Bounds : model.ShapeBounds;
        var unit = model.Unit is { } u ? " " + u : "（単位の指定なし）";
        var text = string.Format(CultureInfo.InvariantCulture, "{0} × {1}{2} · 図形 {3:N0}",
            ModelViewport.FormatLength((float)size.Width), ModelViewport.FormatLength((float)size.Height), unit, model.EntityCount);
        var tip = "幅 × 高さ（文字を除く）";
        if (model.Skipped.Count > 0)
        {
            text += " · 表示していない種類あり";
            tip += $"\n表示していない種類: {Describe(model.Skipped)}";
        }
        if (model.Truncated)
        {
            text += " · 大きいため一部だけ表示";
            tip += "\n図形が多すぎるため、途中までを表示しています";
        }
        if (model.Damaged)
        {
            text += " · ファイルが途中で壊れているため一部だけ表示";
            tip += "\n壊れている所より前の図形だけを表示しています";
        }
        _infoText.Text = text;
        _infoBorder.ToolTip = tip;
        _infoBorder.Visibility = Visibility.Visible;
    }

    // ---- 描画 ----

    /// <summary>見え方が変わった: 今の絵を追従させて、描き直しを頼む。</summary>
    private void Changed()
    {
        FollowView();
        RequestRender();
    }

    private void FollowView()
    {
        if (_bitmap is null || _scene is null || _bitmapView.Scale <= 0) return;
        var k = _view.Scale / _bitmapView.Scale;
        // 絵の中央（= 描いたときの中心）が、今の見え方のどこに来るか
        var x = (_bitmapView.Center.X - _view.Center.X) * _view.Scale + ActualWidth / 2;
        var y = (_view.Center.Y - _bitmapView.Center.Y) * _view.Scale + ActualHeight / 2;
        _imageTransform.Matrix = new Matrix(k, 0, 0, k, x - _image.Width / 2 * k, y - _image.Height / 2 * k);
    }

    private void RequestRender()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var w = (int)Math.Round(ActualWidth * dpi);
        var h = (int)Math.Round(ActualHeight * dpi);
        if (w <= 0 || h <= 0 || _scene is null) return;
        var request = new RenderRequest(_scene, _view, w, h, dpi, _palette);
        lock (_renderLock)
        {
            _pending = request;
            _presentedLatest = false;
            if (_rendering) return;
            _rendering = true;
        }
        _ = RenderLoopAsync();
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
            if (_buffer.Length < request.Width * request.Height) _buffer = new uint[request.Width * request.Height];
            var buffer = _buffer;
            var sw = Stopwatch.StartNew();
            var pixels = request.View with { Scale = request.View.Scale * request.Dpi };
            try
            {
                await DrawingRenderThread.Dispatcher.InvokeAsync(
                    () => DrawingRenderThread.Render(request.Scene, pixels, request.Width, request.Height, request.Dpi, request.Palette, buffer),
                    DispatcherPriority.Normal);
            }
            catch (TaskCanceledException)
            {
                // アプリの終了
                lock (_renderLock) _rendering = false;
                return;
            }
            catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException)
            {
                Debug.WriteLine(ex);
                continue;
            }
            Present(request, sw.Elapsed.TotalMilliseconds);
        }
    }

    private void Present(RenderRequest request, double ms)
    {
        // 片付けた後に届いた描画は出さない
        if (!ReferenceEquals(request.Scene, _scene)) return;
        if (_bitmap is null || _bitmap.PixelWidth != request.Width || _bitmap.PixelHeight != request.Height)
        {
            _bitmap = new WriteableBitmap(request.Width, request.Height, 96, 96, PixelFormats.Bgr32, null);
            _image.Source = _bitmap;
            _image.Width = request.Width / request.Dpi;
            _image.Height = request.Height / request.Dpi;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, request.Width, request.Height), _buffer, request.Width * 4, 0);
        _bitmapView = request.View;
        FollowView();
        LastRenderDescription = string.Format(CultureInfo.InvariantCulture, "{0}x{1} {2:0.0} ms", request.Width, request.Height, ms);
        lock (_renderLock) _presentedLatest = _pending is null;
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
        if (_scene is null || _dragButton is not null) return;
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
        if (_dragButton is null) return;
        var p = e.GetPosition(this);
        var (dx, dy) = (p.X - _dragLast.X, p.Y - _dragLast.Y);
        if (dx == 0 && dy == 0) return;
        _dragLast = p;
        _view = _view.Pan(dx, dy);
        _fitted = false;
        Changed();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragButton == e.ChangedButton)
        {
            EndDrag();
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
        _dragButton = null;
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // 右ドラッグは移動（メニューは出さない）
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_scene is null) return;
        var p = e.GetPosition(this);
        var scale = Math.Clamp(_view.Scale * Math.Pow(1.2, e.Delta / 120.0), _fitScale * 0.1, _fitScale * 5000);
        _view = _view.ZoomAt(scale / _view.Scale, p.X, p.Y, ActualWidth, ActualHeight);
        _fitted = false;
        Changed();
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
            case Key.B:
                ToggleBackground();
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
        for (var d = source as DependencyObject; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, _toolbarBorder) || ReferenceEquals(d, _infoBorder)) return true;
            if (ReferenceEquals(d, this)) return false;
        }
        return false;
    }

    private void AddButton(string text, string tooltip, double width, Action action)
    {
        var button = new Button { Content = text, ToolTip = tooltip, Width = width, Style = ModelViewport.ToolbarButtonStyle };
        button.Click += (_, _) =>
        {
            action();
            Focus();
        };
        _toolbar.Children.Add(button);
    }
}
