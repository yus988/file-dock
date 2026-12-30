using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using FileDock.Shell;

namespace FileDock.App.Capture;

/// <summary>
/// 紹介動画・画像の撮影用（環境変数 FILEDOCK_PLAIN_ICONS=1 のキャプチャだけ）: ファイルのアイコンを、種類の名前を書いた無地の紙にする。
/// 撮る PC に入っているほかのアプリのアイコンを写さないため。フォルダは Windows のまま。
/// </summary>
internal sealed class PlainIconProvider(IIconProvider inner) : IIconProvider
{
    private readonly ConcurrentDictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);

    public static bool Enabled => Environment.GetEnvironmentVariable("FILEDOCK_PLAIN_ICONS") == "1";

    public ImageSource? TryGetCached(string path, bool isDirectory, IconSize size) => isDirectory ? inner.TryGetCached(path, true, size) : IconFor(path);

    public Task<ImageSource> GetIconAsync(string path, bool isDirectory, IconSize size) => isDirectory ? inner.GetIconAsync(path, true, size) : Task.FromResult(IconFor(path));

    public string GetTypeName(string path, bool isDirectory) => inner.GetTypeName(path, isDirectory);

    private ImageSource IconFor(string path) => _icons.GetOrAdd(Path.GetExtension(path).TrimStart('.').ToLowerInvariant(), Draw);

    private static ImageSource Draw(string extension)
    {
        var color = extension switch
        {
            "step" or "stp" or "stl" or "obj" or "3mf" => Color.FromRgb(0x1F, 0xB5, 0xA8),
            "dxf" => Color.FromRgb(0x5B, 0x7C, 0xFA),
            "pptx" => Color.FromRgb(0xE8, 0x6A, 0x33),
            "xlsx" or "csv" => Color.FromRgb(0x2E, 0xA0, 0x5A),
            "pdf" => Color.FromRgb(0xD6, 0x45, 0x45),
            "mp4" or "wav" or "mp3" => Color.FromRgb(0x9B, 0x5D, 0xE5),
            "jpg" or "png" => Color.FromRgb(0xE5, 0xA0, 0x00),
            _ => Color.FromRgb(0x7A, 0x86, 0x94),
        };
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32));
            var page = Geometry.Parse("M6,2 H20 L27,9 V28 Q27,30 25,30 H6 Q4,30 4,28 V4 Q4,2 6,2 Z");
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF6)), null, page);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xC3, 0xCA, 0xD2)), null, Geometry.Parse("M20,2 L27,9 H21.5 Q20,9 20,7.5 Z"));
            dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(1, 14, 29, 11.5), 2.5, 2.5);
            var label = new FormattedText(extension.Length > 4 ? extension[..4].ToUpperInvariant() : extension.ToUpperInvariant(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 9.5, Brushes.White, 1.0);
            dc.DrawText(label, new Point(15.5 - label.Width / 2, 19.7 - label.Height / 2));
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
