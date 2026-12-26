using System.Diagnostics;
using FileDock.Documents.Conversion;
using Xunit.Abstractions;

namespace FileDock.Documents.Tests.Conversion;

/// <summary>
/// この PC の Word・PowerPoint・LibreOffice・Edge で実際に変換する確認。ふだんは走らない。
/// FILEDOCK_CONVERT_INPUTS に文書のパスを | で並べ、FILEDOCK_CONVERT_CACHE にキャッシュの場所（AppData の外）を入れて実行する。
/// </summary>
public sealed class RealConversionTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ConvertListedFiles()
    {
        var inputs = Environment.GetEnvironmentVariable("FILEDOCK_CONVERT_INPUTS");
        var cache = Environment.GetEnvironmentVariable("FILEDOCK_CONVERT_CACHE");
        if (string.IsNullOrEmpty(inputs) || string.IsNullOrEmpty(cache)) return;
        using var converter = new DocumentConverter(cache, output.WriteLine);
        var problems = new List<string>();
        foreach (var path in inputs.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var target = Path.GetExtension(path).ToLowerInvariant() is ".xls" or ".ods" ? ConversionTarget.Xlsx : ConversionTarget.Pdf;
            var watch = Stopwatch.StartNew();
            try
            {
                var result = await converter.ConvertAsync(path, target, null, CancellationToken.None);
                output.WriteLine($"{Path.GetFileName(path)}: {result.EngineName} {watch.ElapsedMilliseconds} ms{(result.FromCache ? "（キャッシュ）" : "")} -> {result.Path}（{new FileInfo(result.Path).Length:N0} バイト）");
            }
            catch (DocumentReadException ex)
            {
                output.WriteLine($"{Path.GetFileName(path)}: {watch.ElapsedMilliseconds} ms 失敗: {ex.Message}");
                if (!path.Contains("bad", StringComparison.OrdinalIgnoreCase)) problems.Add(path);
            }
        }
        Assert.Empty(problems);
    }
}
