using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Xunit.Abstractions;

namespace MiruDock.Office.Tests;

/// <summary>
/// 手元の文書を描いて画像にする（目で見比べる用。ふだんは何もしない）。
/// MIRUDOCK_OFFICE_INPUTS に「|」区切りのファイル、MIRUDOCK_OFFICE_OUTPUT に出力のフォルダ、MIRUDOCK_OFFICE_PAGES に「1-3,5」のようなページ、MIRUDOCK_OFFICE_WIDTH に幅（ピクセル）。
/// </summary>
public class RenderSamples(ITestOutputHelper output)
{
    [Fact]
    public async Task RenderRequestedDocuments()
    {
        if (Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_INPUTS") is not { Length: > 0 } inputs) return;
        var folder = Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_OUTPUT")!;
        var width = int.TryParse(Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_WIDTH"), out var w) ? w : 960;
        Directory.CreateDirectory(folder);
        foreach (var path in inputs.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using var document = await OfficeDocument.OpenAsync(path);
                output.WriteLine($"{Path.GetFileName(path)}: {document.PageCount} ページ、開く {watch.ElapsedMilliseconds} ms");
                foreach (var page in Pages(document.PageSizes.Count))
                {
                    watch.Restart();
                    var image = await document.RenderPageAsync(page, width, CancellationToken.None);
                    output.WriteLine($"  {page + 1}: {watch.ElapsedMilliseconds} ms {(image is null ? "描けない: " + document.LastError : "")}");
                    if (image is null) continue;
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    await using var file = File.Create(Path.Combine(folder, $"{Path.GetFileName(path)}-{page + 1}.png"));
                    encoder.Save(file);
                }
            }
            catch (Exception ex)
            {
                output.WriteLine($"{Path.GetFileName(path)}: 失敗 {ex}");
            }
        }
    }

    private static IEnumerable<int> Pages(int count)
    {
        if (Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_PAGES") is not { Length: > 0 } text) return Enumerable.Range(0, Math.Min(count, 6));
        return text.Split(',').SelectMany(part =>
        {
            var ends = part.Split('-').Select(int.Parse).ToArray();
            return Enumerable.Range(ends[0], ends[^1] - ends[0] + 1);
        }).Where(n => n >= 1 && n <= count).Select(n => n - 1);
    }
}
