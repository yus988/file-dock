using System.IO;
using System.Text;
using FileDock.App.Services;
using FileDock.App.Views;

namespace FileDock.App.Tests;

/// <summary>プレビューの中身（DESIGN 4.14）: 音声の波形・PDF・一覧の ▶ の対象判定。</summary>
public sealed class PreviewContentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    public PreviewContentTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }

    [Fact]
    public void Waveform_DecodesWavIntoPeaksAndDuration()
    {
        // 前半は無音、後半は大きな正弦波（2 秒、モノラル 16bit 8kHz）
        var path = Path.Combine(_dir, "tone.wav");
        WriteWav(path, 8000, 2.0, t => t < 1.0 ? 0 : 0.8 * Math.Sin(2 * Math.PI * 440 * t));

        var w = WaveformDecoder.Decode(path, 100, CancellationToken.None);

        Assert.NotNull(w);
        Assert.InRange(w!.Duration.TotalSeconds, 1.95, 2.05);
        Assert.InRange(w.Peaks.Length, 95, 100);
        Assert.True(w.Peaks.Take(40).Max() < 0.05, "前半は無音");
        Assert.True(w.Peaks.Skip(55).Min() > 0.6, "後半は大きい");
    }

    [Fact]
    public void Waveform_UnreadableFileGivesNull()
    {
        var path = Path.Combine(_dir, "broken.mp3");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("not audio at all"));
        Assert.Null(WaveformDecoder.Decode(path, 100, CancellationToken.None));
    }

    [Fact]
    public void Waveform_CancellationStopsDecoding()
    {
        var path = Path.Combine(_dir, "long.wav");
        WriteWav(path, 8000, 5.0, t => 0.5 * Math.Sin(2 * Math.PI * 220 * t));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => WaveformDecoder.Load(path, cts.Token));
    }

    [Fact]
    public void WaveformGeometry_StaysInsideTheArea()
    {
        var peaks = Enumerable.Range(0, 1000).Select(i => (float)(i % 10) / 9).ToArray();
        var g = WaveformView.BuildGeometry(peaks, 300, 120);
        var b = g.Bounds;
        Assert.True(b.Left >= 0 && b.Right <= 300.5, $"横: {b}");
        Assert.True(b.Top >= 0 && b.Bottom <= 120, $"縦: {b}");
        Assert.True(b.Height > 100, "最大のピークは高さいっぱい近くまで");
    }

    [Fact]
    public async Task Pdf_OpensRendersAndDoesNotLockTheFile()
    {
        var path = Path.Combine(_dir, "doc.pdf");
        File.WriteAllBytes(path, MinimalPdf(3));

        using var doc = await PdfPreviewDocument.OpenAsync(path, CancellationToken.None);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(3, doc.PageSizes.Count);
        Assert.Equal(842.0 / 595.0, doc.PageSizes[0].Height / doc.PageSizes[0].Width, 2);

        // 開いている間もファイルは手放している（名前変更・削除ができる）
        var moved = path + ".moved";
        File.Move(path, moved);
        File.Delete(moved);

        var page = await doc.RenderPageAsync(1, 300, CancellationToken.None);
        Assert.NotNull(page);
        Assert.Equal(300, page!.PixelWidth);
        Assert.InRange(page.PixelHeight, 420, 430);
    }

    [Fact]
    public async Task Pdf_BrokenFileGivesOneLineNote()
    {
        var path = Path.Combine(_dir, "broken.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("%PDF-1.4\nnot really\n"));
        var ex = await Assert.ThrowsAsync<PdfOpenException>(() => PdfPreviewDocument.OpenAsync(path, CancellationToken.None));
        Assert.DoesNotContain("\n", ex.Message);
    }

    [Theory]
    [InlineData(@"C:\m\song.MP3", true)]
    [InlineData(@"C:\m\clip.mp4", true)]
    [InlineData(@"C:\m\doc.pdf", false)]
    [InlineData(@"C:\m\photo.png", false)]
    [InlineData(@"C:\m\noext", false)]
    public void PlayButton_OnlyForAudioAndVideo(string path, bool expected) =>
        Assert.Equal(expected, MediaPlayButton.IsMediaPath(path));

    private static void WriteWav(string path, int sampleRate, double seconds, Func<double, double> signal)
    {
        var count = (int)(sampleRate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8);
        w.Write(36 + count * 2);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(sampleRate);
        w.Write(sampleRate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(count * 2);
        for (var i = 0; i < count; i++) w.Write((short)(Math.Clamp(signal((double)i / sampleRate), -1, 1) * short.MaxValue));
    }

    /// <summary>A4 のページを pages 枚持つ最小の PDF。</summary>
    private static byte[] MinimalPdf(int pages)
    {
        var objects = new List<string> { "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pagesId = 1 + 2 * pages + 1;
        var kids = new List<int>();
        for (var i = 0; i < pages; i++)
        {
            var content = $"BT /F1 36 Tf 72 700 Td (Page {i + 1}) Tj ET\n0.2 0.5 0.85 rg 72 300 451 300 re f\n";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}endstream");
            objects.Add($"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 595 842] /Contents {objects.Count} 0 R /Resources << /Font << /F1 1 0 R >> >> >>");
            kids.Add(objects.Count);
        }
        objects.Add($"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {pages} >>");
        objects.Add($"<< /Type /Catalog /Pages {pagesId} 0 R >>");
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root {objects.Count} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
