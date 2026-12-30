using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiruDock.Model3D.IO;
using MiruDock.Model3D.Wpf;
using Microsoft.Win32;

namespace MiruDock.ModelViewer;

/// <summary>
/// ビューアーの窓: 上に「開く」とファイルのパス、下に 3D モデルの表示（ModelViewport）か 2 次元の図面の表示（DrawingViewport。DXF）。ファイルは引数・窓へのドロップ・「開く」で開く。
/// タイトルはファイル名と版（例「part.stl — MiruDock 3D Viewer 1.0.0（fd9c4a8）」）。
/// </summary>
public sealed class MainWindow : Window
{
    private const string AppName = "MiruDock 3D Viewer";

    private readonly ModelViewport _viewport;
    private readonly DrawingViewport _drawing;
    private readonly TextBlock _pathText;
    private CancellationTokenSource? _loadCts;

    public MainWindow()
    {
        Width = 1100;
        Height = 760;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/MiruDock.ico"));
        SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");

        var openButton = new Button
        {
            Content = "開く",
            ToolTip = "ファイルを開く（Ctrl+O）",
            Width = 56,
            Style = ModelViewport.ToolbarButtonStyle,
        };
        openButton.SetResourceReference(ForegroundProperty, "TextBrush");
        openButton.Click += (_, _) => ChooseFile();
        _pathText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            Opacity = 0.8,
        };
        _pathText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var bar = new DockPanel { LastChildFill = true, Margin = new Thickness(6, 4, 6, 4) };
        DockPanel.SetDock(openButton, Dock.Left);
        bar.Children.Add(openButton);
        bar.Children.Add(_pathText);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.SetResourceReference(Border.BackgroundProperty, "ToolbarBackgroundBrush");
        barBorder.SetResourceReference(Border.BorderBrushProperty, "SeparatorBrush");

        _viewport = new ModelViewport();
        _drawing = new DrawingViewport { Visibility = Visibility.Collapsed };
        var views = new Grid();
        views.Children.Add(_viewport);
        views.Children.Add(_drawing);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(barBorder, Dock.Top);
        root.Children.Add(barBorder);
        root.Children.Add(views);
        Content = root;

        UpdateTitle(null);
        _viewport.ShowStatus("ファイルを開くか、ここへドロップしてください");
        Loaded += (_, _) => _viewport.Focus();
        Closed += (_, _) => _loadCts?.Cancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.O && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                ChooseFile();
                e.Handled = true;
            }
        };
    }

    /// <summary>ファイルを開いて出す。失敗したら中央に一行の知らせを出す。</summary>
    public async Task<ModelLoadResult> OpenAsync(string path)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        path = Path.GetFullPath(path);
        _pathText.Text = path;
        UpdateTitle(path);
        var isDrawing = DrawingViewport.IsSupported(path);
        _viewport.Visibility = isDrawing ? Visibility.Collapsed : Visibility.Visible;
        _drawing.Visibility = isDrawing ? Visibility.Visible : Visibility.Collapsed;
        ModelLoadResult result;
        if (isDrawing)
        {
            _viewport.Clear();
            _drawing.Focus();
            result = await _drawing.LoadAsync(path, ct);
            if (!result.Success && !result.Canceled) _drawing.ShowStatus(result.Message);
        }
        else
        {
            _drawing.Clear();
            _viewport.Focus();
            result = await _viewport.LoadAsync(path, ct);
            if (!result.Success && !result.Canceled) _viewport.ShowStatus(result.Message);
        }
        return result;
    }

    private void ChooseFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "3D モデル・図面を開く",
            Filter = "3D モデル・図面|*.stl;*.obj;*.3mf;*.step;*.stp;*.iges;*.igs;*.fbx;*.blend;*.f3d;*.dxf|すべてのファイル|*.*",
        };
        if (_pathText.Text is { Length: > 0 } current && Path.GetDirectoryName(current) is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;
        if (dialog.ShowDialog(this) == true) _ = OpenAsync(dialog.FileName);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = DroppedFile(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (DroppedFile(e) is { } path) _ = OpenAsync(path);
        e.Handled = true;
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && File.Exists(files[0]) ? files[0] : null;

    private void UpdateTitle(string? path)
    {
        var app = $"{AppName} {VersionText}";
        Title = path is null ? app : $"{Path.GetFileName(path)} — {app}";
    }

    /// <summary>版（InformationalVersion の「1.0.0+commit」を「1.0.0（commit の先頭 7 文字）」にする）。</summary>
    internal static string VersionText
    {
        get
        {
            var info = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
            var plus = info.IndexOf('+');
            if (plus < 0) return info;
            var hash = info[(plus + 1)..];
            return $"{info[..plus]}（{hash[..Math.Min(7, hash.Length)]}）";
        }
    }

    // ---- 確認用のキャプチャ ----

    /// <summary>窓を画面の外に出して描き、描き終わったら PNG に保存してアプリを終える。</summary>
    public async Task RunCaptureAsync(string file, string output, int width, int height, (float Az, float El)? view, (double Factor, double X, double Y)? zoom)
    {
        var exitCode = 0;
        try
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            Width = width;
            Height = height;
            ShowInTaskbar = false;
            ShowActivated = false;
            Show();
            var sw = Stopwatch.StartNew();
            var result = await OpenAsync(file);
            var loadMs = sw.ElapsedMilliseconds;
            if (result.Model is not null && view is { } v) _viewport.SetView(v.Az, v.El);
            if (_drawing.Drawing is not null && zoom is { } z) _drawing.SetViewForCapture(z.Factor, z.X, z.Y);
            var wait = Stopwatch.StartNew();
            await Task.Delay(100);
            while (wait.Elapsed < TimeSpan.FromSeconds(15) && !(_drawing.Drawing is null ? _viewport.IsRenderIdle : _drawing.IsRenderIdle)) await Task.Delay(30);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (result.Model is { } m)
                Console.Out.WriteLine($"MiruDock3D: {Path.GetFileName(file)} tris={m.Mesh.TriangleCount:N0} load={loadMs}ms render={_viewport.LastRenderDescription}");
            else if (_drawing.Drawing is { } d)
                Console.Out.WriteLine(FormattableString.Invariant($"MiruDock3D: {Path.GetFileName(file)} entities={d.EntityCount} size={d.ShapeBounds.Width:0.###}x{d.ShapeBounds.Height:0.###}{d.Unit} skipped=[{string.Join(", ", d.Skipped.Select(p => $"{p.Key} {p.Value}"))}] load={loadMs}ms render={_drawing.LastRenderDescription}"));
            else
                Console.Out.WriteLine($"MiruDock3D: {Path.GetFileName(file)}: {result.Message}");
            SaveSnapshot(output);
            Console.Out.WriteLine($"saved: {output}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            exitCode = 1;
        }
        Application.Current.Shutdown(exitCode);
    }

    private void SaveSnapshot(string output)
    {
        if (Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        var h = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var stream = File.Create(output);
        encoder.Save(stream);
    }
}
