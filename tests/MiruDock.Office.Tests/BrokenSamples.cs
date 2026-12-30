using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace MiruDock.Office.Tests;

/// <summary>
/// 手元の文書の数値をでたらめに書き換えて描かせ、止まらない・落ちないことを確かめる（自動の試験では動かさない）。
/// MIRUDOCK_OFFICE_BROKEN にファイル（| 区切り）、MIRUDOCK_OFFICE_SECONDS に続ける秒数（既定 50）。
/// </summary>
public class BrokenSamples(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly string[] Extremes = ["0", "-1", "99999999999", "-99999999999", "2147483647", "1e308", "NaN", "", "x", "21600000", "-5400000", "1", "100000", "65535"];

    [Fact]
    public async Task Render()
    {
        if (Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_BROKEN") is not { Length: > 0 } files) return;
        var limit = TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("MIRUDOCK_OFFICE_SECONDS"), out var seconds) ? seconds : 50);
        var random = new Random(7);
        var watch = Stopwatch.StartNew();
        var errors = new Dictionary<string, int>();
        int documents = 0, pages = 0;
        (double Seconds, string Name) worst = (0, "-");
        var folder = Directory.CreateTempSubdirectory("mirudock-broken-").FullName;
        try
        {
            while (watch.Elapsed < limit)
            {
                foreach (var file in files.Split('|').TakeWhile(_ => watch.Elapsed < limit))
                {
                    var target = Path.Combine(folder, $"{documents++}{Path.GetExtension(file)}");
                    Break(file, target, random);
                    try
                    {
                        var opening = Stopwatch.StartNew();
                        using var document = await OfficeDocument.OpenAsync(target);
                        Worst(opening, "開く");
                        for (var i = 0; i < Math.Min(document.PageSizes.Count, 8); i++, pages++)
                        {
                            var drawing = Stopwatch.StartNew();
                            if (await document.RenderPageAsync(i, 300, CancellationToken.None) is null) Add(document.LastError);
                            Worst(drawing, $"{i + 1} ページ");
                        }
                    }
                    catch (Exception ex)
                    {
                        Add(ex.InnerException ?? ex);
                    }

                    void Worst(Stopwatch elapsed, string what)
                    {
                        if (elapsed.Elapsed.TotalSeconds > worst.Seconds) worst = (elapsed.Elapsed.TotalSeconds, $"{Path.GetFileName(file)}（{documents} 個目）{what}");
                    }
                    File.Delete(target);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        output.WriteLine($"文書 {documents}、ページ {pages}、描けない {errors.Values.Sum()}、最長 {worst.Seconds:F1} 秒 {worst.Name}");
        foreach (var (text, count) in errors.OrderByDescending(e => e.Value).Take(15)) output.WriteLine($"{count} × {text}");

        void Add(Exception? error)
        {
            var text = $"{error?.GetType().Name}: {error?.Message} {error?.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("MiruDock"))?.Trim()}";
            errors[text] = errors.GetValueOrDefault(text) + 1;
        }
    }

    private static void Break(string source, string target, Random random)
    {
        File.Copy(source, target);
        using var zip = ZipFile.Open(target, ZipArchiveMode.Update);
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && e.Length < 3_000_000).ToList())
        {
            string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            var rate = random.Next(3) switch { 0 => 0.002, 1 => 0.02, _ => 0.15 };
            text = Regex.Replace(text, "(?<==\")-?[0-9]+(?=\")", m => random.NextDouble() < rate ? Extremes[random.Next(Extremes.Length)] : m.Value);
            if (random.NextDouble() < 0.1) text = Regex.Replace(text, "<(a|w|c|p):[a-zA-Z]+ [^<>]*/>", m => random.NextDouble() < 0.05 ? "" : m.Value);
            using var stream = entry.Open();
            stream.SetLength(0);
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
    }
}
