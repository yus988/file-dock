using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Docking;
using FileDock.App.Views;
using FileDock.App.Workspace;
using FileDock.Model3D.Wpf;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui movie:&lt;台本&gt;|&lt;出力の頭&gt;: 台本どおりに操作し、1 コマずつ描いて動画にする（紹介動画用。作り方は tools/promo-video/README.md）。
/// ウィンドウは画面の外にあり、マウス・キーは使わない。操作はアプリの中の同じ処理を呼ぶ。時間は台本の秒数で決まり、描く速さには左右されない。
/// 出力: &lt;頭&gt;.mkv（違うコマだけを並べた、可逆に近い動画）と &lt;頭&gt;.json（時間のコマごとの、使うコマの番号・カーソルの位置・ボタン・目印）。
/// カーソル・字幕は、後で tools/promo-video/compose.py が重ねる。環境変数 FILEDOCK_FFMPEG に ffmpeg のパスが要る。
/// </summary>
internal sealed class MovieCapture : IDisposable
{
    private readonly MainWindow _window;
    private readonly FrameworkElement _root;
    private readonly string _output;
    private readonly List<double[]> _frames = [];
    private readonly List<object> _marks = [];
    private double _fps = 60;
    private double _scale = 3;
    private Process? _encoder;
    private RenderTargetBitmap? _bitmap;
    private byte[] _pixels = [];
    private byte[] _last = [];
    private int _unique;
    private Point _cursor = new(-100, -100);
    private bool _down;

    private MovieCapture(MainWindow window, string output)
    {
        _window = window;
        _root = (FrameworkElement)window.Content;
        _output = output;
    }

    public static async Task<bool> TryApply(MainWindow window, string state)
    {
        if (!state.StartsWith("movie:", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = state["movie:".Length..].Split('|');
        using var movie = new MovieCapture(window, Path.GetFullPath(parts[1]));
        var lineNumber = 0;
        foreach (var raw in await File.ReadAllLinesAsync(parts[0]))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            try
            {
                await movie.Run(Split(line));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{parts[0]} の {lineNumber} 行目「{line}」: {ex.Message}", ex);
            }
        }
        movie.Finish();
        return true;
    }

    /// <summary>空白で区切る（"…" の中の空白はそのまま）。</summary>
    private static List<string> Split(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"') quoted = !quoted;
            else if (c == ' ' && !quoted)
            {
                if (current.Length > 0) result.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private FolderView View => _window.Tabs.ActiveFolderView!;

    private PreviewPanel Panel => _window.QuickLook is { IsOpen: true } ql ? ql.Panel : _window.PreviewPanel;

    private async Task Run(List<string> a)
    {
        switch (a[0])
        {
            case "fps":
                _fps = Number(a[1]);
                break;
            case "scale":
                // ウィンドウ全体を、その倍率の画面にあるものとして描く（文字・3D・ページ・アイコンが、その細かさになる）
                _scale = Number(a[1]);
                VisualTreeHelper.SetRootDpi(_window, new DpiScale(_scale, _scale));
                ModelViewport.MaxSupersamplePixels = 60_000_000;
                await Task.Delay(300);
                break;
            case "panels":
                // panels <プレビューの幅の比>: 左のパネルを隠し、一覧とプレビューだけにする
                _window.ShowOnlyListAndPreviewForCapture(Number(a[1]));
                await Task.Delay(300);
                break;
            case "goto":
                await View.NavigateTo(a[1]);
                await Task.Delay(500);
                break;
            case "opentab":
                _window.Tabs.OpenFolderTab(a[1], activate: a.Count > 2);
                await Task.Delay(500);
                break;
            case "activate":
                _window.Tabs.ActivateTab(_window.Tabs.AllFolderViews[int.Parse(a[1], CultureInfo.InvariantCulture) - 1]);
                await Settle(8, record: false);
                break;
            case "prepare":
                // 撮らずに選んで、表示し終わるまで待つ
                Select(a[1]);
                await Settle(60, record: false);
                break;
            case "view3d":
                Panel.ModelView!.SetView((float)Number(a[1]), (float)Number(a[2]));
                if (a.Count > 3) Panel.ModelView.ZoomForCapture(1 / Number(a[3]), Panel.ModelView.ActualWidth / 2, Panel.ModelView.ActualHeight / 2);
                await Settle(10, record: false);
                break;
            case "page0":
                Panel.PagesView.GoToPage(int.Parse(a[1], CultureInfo.InvariantCulture) - 1);
                await Settle(10, record: false);
                break;
            case "pagelist":
                Panel.PagesView.ShowPageList = a[1] == "on";
                await Settle(10, record: false);
                break;
            case "rec":
                StartEncoder();
                Snap();
                break;
            case "mark":
                _marks.Add(new { name = a[1], frame = _frames.Count });
                break;
            case "cursor":
                _cursor = Target(a[1]);
                break;
            case "move":
                await Move([_cursor, Target(a[1])], Number(a[2]), _ => Task.CompletedTask);
                break;
            case "click":
                _down = true;
                Emit(4);
                _down = false;
                Emit(1);
                break;
            case "select":
                Select(a[1]);
                await Settle(a.Count > 2 ? Number(a[2]) : 20, record: true);
                break;
            case "hold":
                Emit(Frames(a[1]));
                break;
            case "live":
                // 画面が自分で動く間（アニメーションなど）を、実時間で撮る
                for (var i = Frames(a[1]); i > 0; i--)
                {
                    await Task.Delay((int)(1000 / _fps));
                    await Step();
                }
                break;
            case "orbit":
                await Orbit(a);
                break;
            case "zoom3d":
                await Zoom(a, (f, p, view) => ((ModelViewport)view).ZoomForCapture(f, p.X, p.Y), Panel.ModelView!, inverse: true);
                break;
            case "zoomdxf":
                await Zoom(a, (f, p, view) => ((DrawingViewport)view).ZoomForCapture(f, p.X, p.Y), Panel.DrawingView!, inverse: false);
                break;
            case "pandxf":
                await Drag(a, Panel.DrawingView!, (dx, dy) => Panel.DrawingView!.PanForCapture(dx, dy));
                break;
            case "page":
                if (a[1] == "next") Panel.PagesView.MovePage(1);
                else if (a[1] == "prev") Panel.PagesView.MovePage(-1);
                else Panel.PagesView.GoToPage(int.Parse(a[1], CultureInfo.InvariantCulture) - 1);
                await Settle(10, record: true);
                break;
            case "scrollpages":
                await ScrollPages(Number(a[1]), Number(a[2]));
                break;
            case "sheet":
                Panel.MoveSheetForCapture(int.Parse(a[1], CultureInfo.InvariantCulture));
                await Settle(10, record: true);
                break;
            case "play":
                await Play(Number(a[1]), a.Count > 2 ? Number(a[2]) : 0.1);
                break;
            case "pause":
                Panel.PausePlayback();
                await Settle(5, record: true);
                break;
            case "key":
                CaptureRunner.PressKey(_window.QuickLook is { IsOpen: true } ql ? ql : View.List, Enum.Parse<Key>(a[1]));
                await Settle(20, record: true);
                break;
            case "dragtab":
                await DragTab(a);
                break;
            default:
                throw new ArgumentException("知らない命令");
        }
    }

    /// <summary>クリックと同じに、選んでフォーカスも移す（枠が前の項目に残らないように）。</summary>
    private void Select(string name)
    {
        View.SelectByNames([name]);
        View.List.UpdateLayout();
        if (View.CurrentItem is { } item && View.List.ItemContainerGenerator.ContainerFromItem(item) is UIElement container) container.Focus();
    }

    private int Frames(string seconds) => Math.Max(1, (int)Math.Round(Number(seconds) * _fps));

    // ---- 位置 ----

    /// <summary>
    /// 場所の書き方: x,y（ウィンドウの中の DIP）、item:名前、tab:番号、next・prev・play・list（ボタン）、seek:比、
    /// model:横,縦・drawing:横,縦・pages:横,縦・preview:横,縦（その部分の中の比）。
    /// </summary>
    private Point Target(string text)
    {
        var colon = text.IndexOf(':');
        var (kind, value) = colon < 0 ? (text, string.Empty) : (text[..colon], text[(colon + 1)..]);
        switch (kind)
        {
            case "item":
                var item = View.ViewModel.Items.First(i => string.Equals(i.Name, value, StringComparison.OrdinalIgnoreCase));
                var container = (FrameworkElement)View.List.ItemContainerGenerator.ContainerFromItem(item);
                var at = container.TranslatePoint(new Point(0, container.ActualHeight * 0.6), _root);
                return at with { X = at.X + 118 };
            case "tab":
                var header = _window.DockManager.MainHost.GroupControls.SelectMany(g => g.TabBoundsIn(_root)).ElementAt(int.Parse(value, CultureInfo.InvariantCulture) - 1);
                return new Point(header.Left + header.Width * 0.45, header.Top + header.Height * 0.55);
            case "next": return Inside(Panel.PagesView.NextButton, 0.5, 0.6);
            case "prev": return Inside(Panel.PagesView.PreviousButton, 0.5, 0.6);
            case "list": return Inside(Panel.PagesView.ListButton, 0.5, 0.6);
            case "play": return Inside(Panel.PlayButton, 0.5, 0.6);
            case "seek": return Inside(Panel.SeekSlider, Number(value), 0.5);
            case "model": return Fraction(Panel.ModelView!, value);
            case "drawing": return Fraction(Panel.DrawingView!, value);
            case "pages": return Fraction(Panel.PagesView, value);
            case "preview": return Fraction(Panel, value);
            case "text":
                // プレビューの中の、その文字の部品（シートのタブなど）
                var found = Descendants(Panel).OfType<TextBlock>().First(t => t.IsVisible && t.Text == value);
                return Inside(found, 0.5, 0.65);
            default:
                var xy = text.Split(',');
                return new Point(Number(xy[0]), Number(xy[1]));
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private Point Fraction(FrameworkElement element, string value)
    {
        var xy = value.Split(',');
        return Inside(element, Number(xy[0]), Number(xy[1]));
    }

    private Point Inside(FrameworkElement element, double fx, double fy) =>
        element.TranslatePoint(new Point(element.ActualWidth * fx, element.ActualHeight * fy), _root);

    // ---- 動き ----

    private static double Ease(double t) => t * t * t * (t * (t * 6 - 15) + 10);

    /// <summary>点を順に通る滑らかな線（Catmull-Rom）の、長さの割合 t の位置。</summary>
    private static Func<double, Point> Path_(IReadOnlyList<Point> points)
    {
        if (points.Count == 2) return t => points[0] + (points[1] - points[0]) * t;
        var samples = new List<Point>();
        for (var i = 0; i + 1 < points.Count; i++)
        {
            Point p0 = points[Math.Max(0, i - 1)], p1 = points[i], p2 = points[i + 1], p3 = points[Math.Min(points.Count - 1, i + 2)];
            for (var k = 0; k < 40; k++)
            {
                var t = k / 40.0;
                double F(double a, double b, double c, double d) => 0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);
                samples.Add(new Point(F(p0.X, p1.X, p2.X, p3.X), F(p0.Y, p1.Y, p2.Y, p3.Y)));
            }
        }
        samples.Add(points[^1]);
        var lengths = new double[samples.Count];
        for (var i = 1; i < samples.Count; i++) lengths[i] = lengths[i - 1] + (samples[i] - samples[i - 1]).Length;
        return t =>
        {
            var target = t * lengths[^1];
            var i = Array.BinarySearch(lengths, target);
            if (i < 0) i = ~i;
            if (i <= 0) return samples[0];
            if (i >= samples.Count) return samples[^1];
            var span = lengths[i] - lengths[i - 1];
            return span <= 0 ? samples[i] : samples[i - 1] + (samples[i] - samples[i - 1]) * ((target - lengths[i - 1]) / span);
        };
    }

    /// <summary>カーソルを動かす。1 コマごとに onMove（前のコマからの差）を呼んでから描く。</summary>
    private async Task Move(IReadOnlyList<Point> points, double seconds, Func<Vector, Task> onMove, bool render = false)
    {
        var path = Path_(points);
        var n = Math.Max(1, (int)Math.Round(seconds * _fps));
        for (var i = 1; i <= n; i++)
        {
            var p = path(Ease(i / (double)n));
            var delta = p - _cursor;
            _cursor = p;
            await onMove(delta);
            if (render) await Step();
            else Emit(1);
        }
    }

    /// <summary>orbit 秒 場所 場所…: 今のカーソルの位置から、場所を順に通ってドラッグし、3D を回す。</summary>
    private Task Orbit(List<string> a) => Drag(a, Panel.ModelView!, (dx, dy) => Panel.ModelView!.OrbitForCapture(dx, dy));

    private async Task Drag(List<string> a, FrameworkElement view, Action<double, double> apply)
    {
        _ = view;
        _down = true;
        await Move([_cursor, .. a.Skip(2).Select(Target)], Number(a[1]), d =>
        {
            apply(d.X, d.Y);
            return Task.CompletedTask;
        }, render: true);
        _down = false;
        Emit(1);
    }

    /// <summary>zoom3d・zoomdxf 秒 倍率: カーソルの位置を中心に拡大する（ホイール）。</summary>
    private async Task Zoom(List<string> a, Action<double, Point, FrameworkElement> apply, FrameworkElement view, bool inverse)
    {
        var n = Frames(a[1]);
        var total = Math.Log(Number(a[2]));
        var at = _root.TranslatePoint(_cursor, view);
        double before = 0;
        for (var i = 1; i <= n; i++)
        {
            var now = Ease(i / (double)n);
            var factor = Math.Exp(total * (now - before));
            before = now;
            apply(inverse ? 1 / factor : factor, at, view);
            await Step();
        }
    }

    private async Task ScrollPages(double seconds, double fraction)
    {
        var n = Math.Max(1, (int)Math.Round(seconds * _fps));
        var pages = Panel.PagesView;
        var from = pages.ScrollFractionForCapture;
        for (var i = 1; i <= n; i++)
        {
            pages.ScrollToFraction(from + (fraction - from) * Ease(i / (double)n));
            await Step();
        }
    }

    /// <summary>動画・音声を、ゆっくり再生しながら、再生位置がコマの時刻に来るたびに描く。</summary>
    private async Task Play(double seconds, double rate)
    {
        Panel.StartSlowPlaybackForCapture(rate);
        var start = Panel.PlaybackPositionForCapture;
        var n = Math.Max(1, (int)Math.Round(seconds * _fps));
        // 再生を始めた直後は、最初の絵が届くまで黒い。届いてから撮る
        await Task.Delay(800);
        var watch = Stopwatch.StartNew();
        for (var i = 1; i <= n; i++)
        {
            var due = start + TimeSpan.FromSeconds(i / _fps);
            while (Panel.PlaybackPositionForCapture < due)
            {
                if (watch.Elapsed.TotalSeconds > seconds / rate * 4 + 20) throw new TimeoutException($"再生が進みません（{Panel.PlaybackPositionForCapture}）");
                await Task.Delay(2);
            }
            Panel.UpdatePositionForCapture();
            await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            Snap();
            Emit(1);
        }
        Console.Out.WriteLine($"movie: 再生 {seconds} 秒を {watch.Elapsed.TotalSeconds:0.0} 秒で撮影（位置 {Panel.PlaybackPositionForCapture}）");
    }

    /// <summary>dragtab 秒 場所…: カーソルの下のタブをつかみ、場所を順に通って最後の場所で離す。行き先は本物の判定で決める。</summary>
    private async Task DragTab(List<string> a)
    {
        var dock = _window.DockManager;
        var host = dock.MainHost;
        var surface = host.Surface;
        var grabbed = _root.TranslatePoint(_cursor, surface);
        DockItem? item = null;
        foreach (var control in host.GroupControls)
        {
            var index = control.TabBoundsIn(surface).ToList().FindIndex(r => r.Contains(grabbed));
            if (index >= 0) item = control.Group.Items[index];
        }
        if (item is null) throw new InvalidOperationException("カーソルの下にタブがありません");
        _down = true;
        Emit(3);
        DockDropTarget? target = null;
        await Move([_cursor, .. a.Skip(2).Select(Target)], Number(a[1]), _ =>
        {
            var p = _root.TranslatePoint(_cursor, surface);
            var resolved = host.Resolve(p, item);
            target = resolved?.Target;
            host.ShowPreview(resolved?.Preview ?? new DockPreview(Rect.Empty, Rect.Empty, p, item.Title, item.Icon));
            return Task.CompletedTask;
        }, render: true);
        Emit((int)(_fps * 0.15));
        _down = false;
        host.ShowPreview(null);
        if (target is { } t) dock.Drop(item, t, host.Layout, default);
        await Settle(10, record: true);
        Console.Out.WriteLine($"movie: タブ「{item.Title}」を {target?.Zone} へ");
    }

    // ---- 描く ----

    /// <summary>プレビューが出そろうまで待つ。record なら、その間の変わり方もコマに入れる（最大 maxSeconds）。</summary>
    private async Task Settle(double maxSeconds, bool record)
    {
        var watch = Stopwatch.StartNew();
        var quiet = 0;
        var least = 260.0;
        while (watch.Elapsed.TotalSeconds < maxSeconds && quiet < 3)
        {
            await Task.Delay(record ? 15 : 60);
            await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var before = _unique;
            if (record)
            {
                Snap();
                Emit(1);
            }
            // 選択の反映は 120ms まとめられる
            // 動画の最初のコマは、開いた後に少し遅れて出る
            if (Panel.MediaPath is not null && !Panel.IsMediaReadyForCapture) least = watch.ElapsedMilliseconds + 500;
            quiet = watch.ElapsedMilliseconds > least && IsIdle() && before == _unique ? quiet + 1 : 0;
        }
    }

    private bool IsIdle()
    {
        var p = Panel;
        return p.ModelState != "loading" && p.DrawingState != "loading" && p.ViewerState != "loading" && p.DocumentState is not ("loading" or "converting" or "converted")
               && p.IsMediaReadyForCapture && p.IsPagesIdle && (p.ModelState != "shown" || p.ModelView!.IsRenderIdle) && (p.DrawingState != "shown" || p.DrawingView!.IsRenderIdle);
    }

    private async Task Step()
    {
        var watch = Stopwatch.StartNew();
        do await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        while (!IsIdle() && watch.ElapsedMilliseconds < 3000 && await Yield());
        Snap();
        Emit(1);
    }

    private static async Task<bool> Yield()
    {
        await Task.Delay(1);
        return true;
    }

    private void StartEncoder()
    {
        _root.UpdateLayout();
        // 縦横を偶数にする（端の 1 画素は、背景で埋まる）
        var w = (int)Math.Ceiling(_root.ActualWidth * _scale) + 1 & ~1;
        var h = (int)Math.Ceiling(_root.ActualHeight * _scale) + 1 & ~1;
        _bitmap = new RenderTargetBitmap(w, h, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        _pixels = new byte[w * h * 4];
        _last = new byte[w * h * 4];
        Directory.CreateDirectory(Path.GetDirectoryName(_output)!);
        var ffmpeg = Environment.GetEnvironmentVariable("FILEDOCK_FFMPEG") ?? throw new InvalidOperationException("環境変数 FILEDOCK_FFMPEG に ffmpeg.exe のパスが要ります");
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgr0", "-s", $"{w}x{h}", "-r", "60", "-i", "-",
            "-c:v", "libx264rgb", "-preset", "ultrafast", "-qp", "4", "-g", "30", _output + ".mkv" }) info.ArgumentList.Add(arg);
        _encoder = Process.Start(info)!;
        _encoder.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data)) Console.Error.WriteLine("ffmpeg: " + e.Data);
        };
        _encoder.BeginErrorReadLine();
    }

    /// <summary>今の画面を描き、前と違えばコマに足す。</summary>
    private void Snap()
    {
        if (_encoder is null || _bitmap is null) return;
        _root.UpdateLayout();
        _bitmap.Clear();
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(_window.Background ?? Brushes.White, null, new Rect(0, 0, _root.ActualWidth + 2, _root.ActualHeight + 2));
        _bitmap.Render(background);
        _bitmap.Render(_root);
        if (AdornerLayer.GetAdornerLayer(_root) is { } adorners) _bitmap.Render(adorners);
        _bitmap.CopyPixels(_pixels, _bitmap.PixelWidth * 4, 0);
        if (_unique > 0 && _pixels.AsSpan().SequenceEqual(_last)) return;
        (_pixels, _last) = (_last, _pixels);
        _encoder.StandardInput.BaseStream.Write(_last);
        _unique++;
    }

    /// <summary>今の絵を、その数のコマだけ続ける。撮り始める前（rec の前）は何もしない（前の場面の終わりの状態を、同じ命令で作れるように）。</summary>
    private void Emit(int count)
    {
        if (_encoder is null) return;
        for (var i = 0; i < count; i++) _frames.Add([_unique - 1, Math.Round(_cursor.X, 2), Math.Round(_cursor.Y, 2), _down ? 1 : 0]);
    }

    private void Finish()
    {
        if (_encoder is null) return;
        _encoder.StandardInput.Close();
        _encoder.WaitForExit();
        File.WriteAllText(_output + ".json", JsonSerializer.Serialize(new
        {
            fps = _fps,
            scale = _scale,
            width = _bitmap!.PixelWidth,
            height = _bitmap.PixelHeight,
            unique = _unique,
            marks = _marks,
            frames = _frames,
        }));
        Console.Out.WriteLine($"movie: {_output}.mkv {_frames.Count / _fps:0.00} 秒、違うコマ {_unique}、{_bitmap.PixelWidth}x{_bitmap.PixelHeight}、ffmpeg = {_encoder.ExitCode}");
    }

    public void Dispose()
    {
        if (_encoder is { HasExited: false })
        {
            try
            {
                _encoder.StandardInput.Close();
                if (!_encoder.WaitForExit(5000)) _encoder.Kill();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ExternalException)
            {
                // 失敗の途中の片付け
            }
        }
        _encoder?.Dispose();
    }
}
