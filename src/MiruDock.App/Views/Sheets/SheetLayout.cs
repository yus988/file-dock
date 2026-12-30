using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Views.Sheets;

/// <summary>
/// シートの配置（行・列の位置、画像の場所と絵。拡大率 1 の DIP）。作るのは UI スレッドの外（行の高さを中身に合わせる計算と画像の復号がある）。
/// </summary>
internal sealed class SheetLayout
{
    // 折り返しの行の高さを実際に測るセルの数。超えたら文字数からの見込みにする（測ると 1 つ数十マイクロ秒かかる）
    private const int MaxMeasuredCells = 5_000;
    // 画像は長い辺をここまでに縮めて持つ
    private const int MaxImagePixels = 2048;
    private const long MaxImageArea = 200_000_000;

    public required Sheet Sheet { get; init; }
    public required SheetAxis Rows { get; init; }
    public required SheetAxis Columns { get; init; }
    public required IReadOnlyList<(Rect Bounds, ImageSource Image)> Images { get; init; }

    /// <summary>読めない形式（EMF など）で描けない画像がある。</summary>
    public bool HasUnreadableImage { get; init; }

    /// <summary>表の終わり（中身・画像のある所まで）。</summary>
    public required Size Used { get; init; }

    public static SheetLayout Create(Sheet sheet, CancellationToken cancellationToken)
    {
        var digit = SheetFonts.DigitWidth(sheet.NormalFont);
        var columns = CreateColumns(sheet, digit);
        var rows = CreateRows(sheet, columns, cancellationToken);
        var images = new List<(Rect, ImageSource)>();
        var decoded = new Dictionary<byte[], BitmapSource?>();
        var unreadable = false;
        var used = new Size(columns.PositionOf(sheet.ColumnCount), rows.PositionOf(sheet.RowCount));
        foreach (var image in sheet.Images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!decoded.TryGetValue(image.Data, out var source)) decoded[image.Data] = source = Decode(image.Data);
            if (source is null)
            {
                unreadable = true;
                continue;
            }
            var bounds = BoundsOf(image, rows, columns);
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            images.Add((bounds, Crop(source, image.Crop)));
            used = new Size(Math.Max(used.Width, bounds.Right), Math.Max(used.Height, bounds.Bottom));
        }
        return new SheetLayout { Sheet = sheet, Rows = rows, Columns = columns, Images = images, HasUnreadableImage = unreadable, Used = used };
    }

    /// <summary>Excel の単位の列の幅をピクセルに（ECMA-376 の col の width の式）。</summary>
    internal static double ColumnPixels(double width, double digit) => Math.Truncate((256 * Math.Clamp(width, 0, 255) + Math.Truncate(128 / digit)) / 256 * digit);

    private static SheetAxis CreateColumns(Sheet sheet, double digit)
    {
        // 幅の指定が無い時の既定は、基準の文字数 + 余白を 8 ピクセルの倍数に切り上げたもの
        var standard = sheet.DefaultColumnWidth is { } w ? ColumnPixels(w, digit) : Math.Ceiling((sheet.BaseColumnWidth * digit + 5) / 8) * 8;
        var sizes = new double[CellAddress.MaxColumns];
        Array.Fill(sizes, standard);
        foreach (var c in sheet.Columns)
        {
            var size = c.Hidden ? 0 : c.Width is { } width ? ColumnPixels(width, digit) : standard;
            for (var i = c.First; i <= c.Last && i < sizes.Length; i++) sizes[i] = size;
        }
        return new SheetAxis(sizes, standard, CellAddress.MaxColumns);
    }

    private static SheetAxis CreateRows(Sheet sheet, SheetAxis columns, CancellationToken cancellationToken)
    {
        var standard = Math.Round(sheet.DefaultRowHeight is { } h ? SheetFonts.Dip(h) : Math.Max(20, SheetFonts.LineHeight(sheet.NormalFont) + 1));
        var lineHeights = new double[sheet.Styles.Count];
        var merged = new HashSet<(int, int)>();
        foreach (var merge in sheet.Merges) merged.Add((merge.Top, merge.Left));
        var sizes = new double[sheet.DefinedRowCount];
        var measured = 0;
        for (var i = 0; i < sizes.Length; i++)
        {
            if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var row = sheet.RowAt(i);
            if (row is null) sizes[i] = sheet.DefaultRowHidden ? 0 : standard;
            else if (row.Hidden) sizes[i] = 0;
            else if (row.Height is { } height) sizes[i] = Math.Round(SheetFonts.Dip(Math.Clamp(height, 0, 409.5)));
            else sizes[i] = Math.Min(546, AutoHeight(row, i));
        }
        return new SheetAxis(sizes, sheet.DefaultRowHidden ? 0 : standard, CellAddress.MaxRows);

        // 高さの書かれていない行（Excel 以外が書いたファイル）は、Excel が開く時と同じく中身に合わせる
        double AutoHeight(SheetRow row, int index)
        {
            var best = standard;
            foreach (ref readonly var cell in row.Cells)
            {
                if (cell.Kind == CellKind.Empty) continue;
                var style = sheet.StyleOf(cell);
                var styleIndex = (uint)cell.Style < (uint)lineHeights.Length ? cell.Style : 0;
                var line = lineHeights[styleIndex];
                if (line == 0) lineHeights[styleIndex] = line = SheetFonts.LineHeight(style.Font);
                var needed = line;
                // 結合したセルの折り返しは、Excel でも行の高さに数えない
                if (style.Wrap && cell.Kind == CellKind.Text && cell.Text is { } text && !merged.Contains((index, cell.Column))) needed = WrappedHeight(text, style, line, columns.SizeOf(cell.Column) - 6);
                // 標準の書体との行の高さの小さな差では広げない
                if (needed > best + 2) best = Math.Ceiling(needed + 1);
            }
            return best;
        }

        double WrappedHeight(string text, CellStyle style, double line, double width)
        {
            if (width <= 0) return line;
            var em = SheetFonts.Dip(style.Font.Size);
            // 1 文字を全角とみても 1 行に収まるなら測らない
            if (text.Length * em <= width && !text.Contains('\n')) return line;
            if (measured++ < MaxMeasuredCells)
            {
                var formatted = SheetFonts.Text(text.Length > 4000 ? text[..4000] : text, style.Font, 1, Brushes.Black, 1);
                formatted.MaxTextWidth = width;
                return formatted.Height;
            }
            var lines = 0.0;
            foreach (var part in text.Split('\n')) lines += Math.Max(1, Math.Ceiling(part.Sum(c => c < 0x1100 ? 0.55 : 1.0) * em / width));
            return lines * line;
        }
    }

    private static Rect BoundsOf(SheetImage image, SheetAxis rows, SheetAxis columns)
    {
        Point Corner(ImageCorner corner) => new(
            columns.PositionOf(corner.Column) + Math.Clamp(corner.OffsetX, 0, columns.SizeOf(corner.Column)),
            rows.PositionOf(corner.Row) + Math.Clamp(corner.OffsetY, 0, rows.SizeOf(corner.Row)));

        var start = image.From is { } from ? Corner(from) : new Point(Math.Max(0, image.X), Math.Max(0, image.Y));
        if (image.To is not { } to) return new Rect(start, new Size(Math.Max(0, image.Width), Math.Max(0, image.Height)));
        var end = Corner(to);
        return end.X > start.X && end.Y > start.Y ? new Rect(start, end) : Rect.Empty;
    }

    private static BitmapSource? Decode(byte[] data)
    {
        try
        {
            // 先に大きさだけを見て、大きいものは縮めて読む
            var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width <= 0 || height <= 0 || (long)width * height > MaxImageArea) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(data);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (Math.Max(width, height) > MaxImagePixels)
            {
                if (width >= height) image.DecodePixelWidth = MaxImagePixels;
                else image.DecodePixelHeight = MaxImagePixels;
            }
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null; // 読めない形式。シートの方に「表示していない画像がある」と出す
        }
    }

    private static ImageSource Crop(BitmapSource source, (double Left, double Top, double Right, double Bottom) crop)
    {
        if (crop == default) return source;
        var x = (int)(crop.Left * source.PixelWidth);
        var y = (int)(crop.Top * source.PixelHeight);
        var width = (int)((1 - crop.Left - crop.Right) * source.PixelWidth);
        var height = (int)((1 - crop.Top - crop.Bottom) * source.PixelHeight);
        if (width < 1 || height < 1) return source;
        var cropped = new CroppedBitmap(source, new Int32Rect(x, y, Math.Min(width, source.PixelWidth - x), Math.Min(height, source.PixelHeight - y)));
        cropped.Freeze();
        return cropped;
    }
}
