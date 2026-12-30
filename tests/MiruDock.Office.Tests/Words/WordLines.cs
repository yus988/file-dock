using System.Globalization;
using System.IO;
using System.Text;
using MiruDock.Documents;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;
using MiruDock.Office.Words;
using MiruDock.Office.Words.Layout;

namespace MiruDock.Office.Tests.Words;

/// <summary>割り付けた行 1 つ（位置は紙の左上からのポイント。縦書きの本文は、行の座標のまま）。</summary>
internal sealed record PlacedLine(int Page, double X, double Baseline, string Text, double Width);

/// <summary>割り付けの結果を、行の並びで取り出す。</summary>
internal static class WordLines
{
    public static IReadOnlyList<PlacedLine> Of(WordPages pages) => [.. pages.Pages.SelectMany((page, i) => Lines(page.Text, 0, 0, double.NegativeInfinity, double.PositiveInfinity, i + 1))];

    /// <summary>package の中身を組んで、use に渡す（描画のスレッドで動かす）。</summary>
    public static Task<T> With<T>(byte[] file, Func<WordPages, T> use) => OfficeThread.Run(() =>
    {
        using var package = new OoxmlPackage(new MemoryStream(file), new ExtractionBudget(1L << 28, 1L << 30), CancellationToken.None);
        using var pages = new WordPages(package, CancellationToken.None);
        return use(pages);
    });

    private static IEnumerable<PlacedLine> Lines(Frame frame, double x, double y, double from, double to, int page)
    {
        foreach (var item in frame.Items)
        {
            if (item is LineItem line && line.Top >= from - 0.1 && line.Bottom <= to + 0.1)
                yield return new PlacedLine(page, (x + line.X) * 0.75, (y + line.Baseline) * 0.75, TextOf(line.Line), line.Line.Width * 0.75);
            else if (item is TableRowItem row && row.Top >= from - 0.1 && row.Bottom <= to + 0.1)
                foreach (var (inner, left, top, start, end) in row.Placements())
                    foreach (var nested in Lines(inner, x + left, y + top, start, end, page)) yield return nested;
        }
    }

    private static string TextOf(TextLine line)
    {
        var text = new StringBuilder();
        foreach (var glyph in line.Glyphs)
            if (glyph.Kind is GlyphKind.Text or GlyphKind.Space && glyph.CodePoint > 0) text.Append(char.ConvertFromUtf32(glyph.CodePoint));
            else if (glyph.Kind == GlyphKind.Tab) text.Append('\t');
        return text.ToString();
    }
}

/// <summary>手元の文書の割り付けを、行の並びのファイルにする（正解の PDF と突き合わせる用。ふだんは何もしない）。環境変数は RenderSamples と同じ。</summary>
public class DumpWordLines
{
    [Fact]
    public async Task DumpRequestedDocuments()
    {
        if (Environment.GetEnvironmentVariable("MIRUDOCK_WORD_LINES") is not { Length: > 0 } folder || Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_INPUTS") is not { Length: > 0 } inputs) return;
        Directory.CreateDirectory(folder);
        foreach (var path in inputs.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = await WordLines.With(await File.ReadAllBytesAsync(path), WordLines.Of);
            await File.WriteAllLinesAsync(Path.Combine(folder, Path.GetFileName(path) + ".txt"), lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Page}\t{l.X:F2}\t{l.Baseline:F2}\t{l.Width:F2}\t{l.Text.Replace('\t', ' ')}")));
        }
    }
}
