using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FileDock.ModelViewer;

/// <summary>
/// FileDock 3D Viewer（FileDock3D.exe）。STL・OBJ・3MF・STEP・IGES を回して見る・DXF の図面を見る単体のビューアー。FileDock と同じフォルダに置く。
/// 使い方: FileDock3D.exe [ファイル]
/// 確認用: FileDock3D.exe ファイル --capture 出力.png [--capture-size 幅x高さ] [--view 方位角:仰角] [--zoom 倍率:横:縦] [--theme light|dark]
///   （--zoom は DXF 用: 全体を収めた倍率 × 倍率で、全体の中の (横, 縦)（0〜1、左下が 0）を中央にする）
///   窓を画面に出さずに描き、描き終わったら PNG に保存して終わる。
/// </summary>
public partial class App : Application
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // FileDock と同じく既定はソフトウェア描画（環境によってハードウェア描画で欠け・ちらつきが出たため）
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        string? file = null, capture = null, theme = null;
        (int W, int H) size = (1280, 800);
        (float Az, float El)? view = null;
        (double Factor, double X, double Y)? zoom = null;
        for (var i = 0; i < e.Args.Length; i++)
        {
            var arg = e.Args[i];
            var next = i + 1 < e.Args.Length ? e.Args[i + 1] : null;
            switch (arg)
            {
                case "--capture" when next is not null:
                    capture = Path.GetFullPath(next);
                    i++;
                    break;
                case "--capture-size" when next is not null && TryParsePair(next, 'x', out var w, out var h):
                    size = ((int)w, (int)h);
                    i++;
                    break;
                case "--view" when next is not null && TryParsePair(next, ':', out var az, out var el):
                    view = ((float)az, (float)el);
                    i++;
                    break;
                case "--zoom" when next?.Split(':') is { Length: 3 } z && TryParsePair($"{z[0]}:{z[1]}", ':', out var factor, out var zx)
                                   && TryParsePair($"0:{z[2]}", ':', out _, out var zy):
                    zoom = (factor, zx, zy);
                    i++;
                    break;
                case "--theme" when next is not null:
                    theme = next;
                    i++;
                    break;
                default:
                    if (!arg.StartsWith("--", StringComparison.Ordinal)) file ??= arg;
                    break;
            }
        }

        var dark = theme is not null ? theme.Equals("dark", StringComparison.OrdinalIgnoreCase) : ReadAppsUseLightTheme() == 0;
        ApplyTheme(dark);

        var window = new MainWindow();
        if (capture is not null)
        {
            if (file is null)
            {
                Console.Error.WriteLine("--capture にはファイルが要ります");
                Shutdown(1);
                return;
            }
            _ = window.RunCaptureAsync(file, capture, size.W, size.H, view, zoom);
            return;
        }
        window.Show();
        if (file is not null) _ = window.OpenAsync(file);
    }

    private static bool TryParsePair(string text, char separator, out double a, out double b)
    {
        a = b = 0;
        var parts = text.Split(separator);
        return parts.Length == 2
               && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a)
               && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b);
    }

    /// <summary>FileDock のテーマに合わせた色（ModelViewport は ContentBackgroundBrush の明るさで明暗を決める）。</summary>
    private void ApplyTheme(bool dark)
    {
        Resources["ContentBackgroundBrush"] = Frozen(dark ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White);
        Resources["TextBrush"] = Frozen(dark ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x1F, 0x1F, 0x1F));
        Resources["ToolbarBackgroundBrush"] = Frozen(dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xF3, 0xF3, 0xF3));
        Resources["SeparatorBrush"] = Frozen(dark ? Color.FromRgb(0x3C, 0x3C, 0x3C) : Color.FromRgb(0xDD, 0xDD, 0xDD));
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>HKCU の AppsUseLightTheme（0 = ダーク、1 = ライト）。読めなければ null（読むだけ）。</summary>
    private static int? ReadAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value ? value : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
