using System.Text;
using FileDock.Core.Preview;

namespace FileDock.Core.Tests;

public class PreviewClassifierTests
{
    [Theory]
    [InlineData(@"C:\a\photo.JPG", PreviewKind.Image)]
    [InlineData(@"C:\a\clip.mp4", PreviewKind.Video)]
    [InlineData(@"C:\a\song.flac", PreviewKind.Audio)]
    [InlineData(@"C:\a\readme.md", PreviewKind.Text)]
    [InlineData(@"C:\a\.gitignore", PreviewKind.Text)]
    [InlineData(@"C:\a\Makefile", PreviewKind.Text)]
    [InlineData(@"C:\a\doc.pdf", PreviewKind.Pdf)]
    [InlineData(@"C:\a\book.docx", PreviewKind.Document)]
    [InlineData(@"C:\a\part.STL", PreviewKind.Model3D)]
    [InlineData(@"C:\a\plate.3mf", PreviewKind.Model3D)]
    [InlineData(@"C:\a\body.step", PreviewKind.Model3D)]
    [InlineData(@"C:\a\body.stp", PreviewKind.Model3D)]
    [InlineData(@"C:\a\body.iges", PreviewKind.Model3D)]
    [InlineData(@"C:\a\body.igs", PreviewKind.Model3D)]
    [InlineData(@"C:\a\character.FBX", PreviewKind.Model3D)]
    [InlineData(@"C:\a\scene.blend", PreviewKind.Model3D)]
    [InlineData(@"C:\a\case.f3d", PreviewKind.Model3D)]
    [InlineData(@"C:\a\plan.DXF", PreviewKind.Drawing)]
    public void FromExtension_KnownTypes(string path, PreviewKind expected)
    {
        Assert.Equal(expected, PreviewClassifier.FromExtension(path));
    }

    [Theory]
    [InlineData(@"C:\a\data.unknownext")]
    [InlineData(@"C:\a\noext")]
    [InlineData(@"C:\a\app.ts")]
    [InlineData(@"C:\a\mesh.obj")]
    public void FromExtension_UnknownIsNull(string path)
    {
        Assert.Null(PreviewClassifier.FromExtension(path));
    }

    [Fact]
    public void Classify_TsIsTypeScriptWhenText_VideoWhenBinary()
    {
        Assert.Equal(PreviewKind.Text, PreviewClassifier.Classify("app.ts", "export const a = 1;\n"u8));
        Assert.Equal(PreviewKind.Video, PreviewClassifier.Classify("clip.ts", new byte[] { 0x47, 0x40, 0x00, 0x10, 0x00, 0x00 }));
    }

    [Fact]
    public void Classify_ObjIsModelWhenText_OtherWhenBinary()
    {
        // Wavefront OBJ はテキスト、C / C++ のオブジェクト ファイルはバイナリ
        Assert.Equal(PreviewKind.Model3D, PreviewClassifier.Classify("mesh.obj", "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n"u8));
        Assert.Equal(PreviewKind.Other, PreviewClassifier.Classify("main.obj", new byte[] { 0x64, 0x86, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00 }));
        Assert.True(PreviewClassifier.IsModel3DExtension("mesh.OBJ"));
        Assert.True(PreviewClassifier.IsModel3DExtension("part.stl"));
        Assert.False(PreviewClassifier.IsModel3DExtension("photo.jpg"));
    }

    [Fact]
    public void Classify_UnknownExtension_UsesContent()
    {
        Assert.Equal(PreviewKind.Text, PreviewClassifier.Classify("notes.zzz", "こんにちは\r\nabc"u8));
        Assert.Equal(PreviewKind.Other, PreviewClassifier.Classify("blob.zzz", new byte[] { 1, 2, 0, 4 }));
    }

    [Fact]
    public void LooksLikeText_RejectsManyControlCharacters()
    {
        var bytes = Enumerable.Range(0, 100).Select(i => (byte)(i % 3 == 0 ? 0x01 : 'a')).ToArray();
        Assert.False(PreviewClassifier.LooksLikeText(bytes));
        Assert.True(PreviewClassifier.LooksLikeText("a\tb\r\nc\u001b[0m"u8));
    }
}

public class TextPreviewDecoderTests
{
    private static readonly Encoding Sjis = GetSjis();

    private static Encoding GetSjis()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }

    [Fact]
    public void Utf8WithoutBom()
    {
        var r = TextPreviewDecoder.Decode(Encoding.UTF8.GetBytes("日本語 text"), truncated: false);
        Assert.Equal("日本語 text", r.Text);
        Assert.Equal("UTF-8", r.EncodingName);
    }

    [Fact]
    public void Utf8Bom_IsStripped()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("abc")).ToArray();
        var r = TextPreviewDecoder.Decode(bytes, false);
        Assert.Equal("abc", r.Text);
        Assert.Equal("UTF-8 (BOM)", r.EncodingName);
    }

    [Fact]
    public void Utf16LeAndBe()
    {
        var le = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("あいう")).ToArray();
        var be = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("あいう")).ToArray();
        Assert.Equal("あいう", TextPreviewDecoder.Decode(le, false).Text);
        Assert.Equal("あいう", TextPreviewDecoder.Decode(be, false).Text);
        // 打ち切りで 1 バイトだけ残った文字は捨てる
        Assert.Equal("あい", TextPreviewDecoder.Decode(be.AsSpan(0, be.Length - 1), true).Text);
    }

    [Fact]
    public void ShiftJisFallback()
    {
        var r = TextPreviewDecoder.Decode(Sjis.GetBytes("表示テスト ソ"), false);
        Assert.Equal("表示テスト ソ", r.Text);
        Assert.Equal("Shift_JIS", r.EncodingName);
    }

    [Fact]
    public void Truncated_Utf8_DropsSplitCharacterAndStaysUtf8()
    {
        var full = Encoding.UTF8.GetBytes("abcあ");
        var cut = full.AsSpan(0, full.Length - 1); // 「あ」の 3 バイト中 2 バイト
        var r = TextPreviewDecoder.Decode(cut, truncated: true);
        Assert.Equal("abc", r.Text);
        Assert.Equal("UTF-8", r.EncodingName);
        Assert.True(r.Truncated);
    }

    [Fact]
    public void Truncated_ShiftJis_DropsLeadByte()
    {
        var full = Sjis.GetBytes("テスト");
        var r = TextPreviewDecoder.Decode(full.AsSpan(0, full.Length - 1), truncated: true);
        Assert.Equal("テス", r.Text);
        Assert.Equal("Shift_JIS", r.EncodingName);
    }

    [Fact]
    public void ReadFile_ReadsOnlyHeadAndAllowsOtherWriters()
    {
        using var dir = new TempDir();
        var path = dir.Combine("big.txt");
        File.WriteAllText(path, new string('x', 100_000));
        // 他のアプリが書き込み用に開いていても読める
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var r = TextPreviewDecoder.ReadFile(path, 1024);
        Assert.Equal(1024, r.Text.Length);
        Assert.True(r.Truncated);
    }

    [Fact]
    public void ReadFile_ExactLimitIsNotTruncated()
    {
        using var dir = new TempDir();
        var path = dir.File("small.txt", new string('y', 1024));
        var r = TextPreviewDecoder.ReadFile(path, 1024);
        Assert.False(r.Truncated);
    }
}

public class PreviewFormatTests
{
    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(5.9, "0:05")]
    [InlineData(754, "12:34")]
    [InlineData(3723, "1:02:03")]
    [InlineData(-3, "0:00")]
    public void Duration(double seconds, string expected)
    {
        Assert.Equal(expected, PreviewFormat.Duration(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Size_IncludesExactBytes()
    {
        Assert.Equal("512 バイト", PreviewFormat.Size(512));
        Assert.EndsWith("（1,234,567 バイト）", PreviewFormat.Size(1_234_567));
    }

    [Fact]
    public void Counts_Text()
    {
        Assert.Equal("空のフォルダー", PreviewFormat.Counts(new FolderCounts(0, 0, false)));
        Assert.Equal("フォルダー 2 個、ファイル 1,000 個 以上", PreviewFormat.Counts(new FolderCounts(2, 1000, true)));
        Assert.Equal("ファイル 3 個", PreviewFormat.Counts(new FolderCounts(0, 3, false)));
    }

    [Fact]
    public void CountFolder_CountsAndStopsAtLimit()
    {
        using var dir = new TempDir();
        dir.Dir("sub1");
        dir.Dir("sub2");
        for (var i = 0; i < 5; i++) dir.File($"f{i}.txt");
        var hidden = dir.File("hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        Assert.Equal(new FolderCounts(2, 5, false), PreviewFormat.CountFolder(dir.Path, 100, includeHidden: false));
        Assert.Equal(new FolderCounts(2, 6, false), PreviewFormat.CountFolder(dir.Path, 100, includeHidden: true));
        Assert.True(PreviewFormat.CountFolder(dir.Path, 3, includeHidden: true).Truncated);
    }

    [Fact]
    public void CountFolder_MissingFolderIsTruncatedZero()
    {
        var r = PreviewFormat.CountFolder(Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N")), 10, false);
        Assert.Equal(new FolderCounts(0, 0, true), r);
    }
}

public class PreviewFileUriTests
{
    [Theory]
    [InlineData(@"C:\media\pct%41.wav")]
    [InlineData(@"C:\media\sp%20x.wav")]
    [InlineData(@"C:\media\hash#1.wav")]
    [InlineData(@"C:\media\pct%zz.wav")]
    [InlineData(@"C:\media\a b\曲 (1).mp3")]
    [InlineData(@"C:\media\100%.mp4")]
    [InlineData(@"\\server\share\dir\pct%41.wav")]
    public void FileUri_RoundTripsToTheSamePath(string path)
    {
        var uri = PreviewFormat.FileUri(path);
        Assert.True(uri.IsFile);
        Assert.Equal(path, uri.LocalPath);
    }

    [Fact]
    public void FileUri_KeepsPercentEscapesOfUnreservedCharacters()
    {
        // new Uri(path) だと "%41" が "A" に戻って別のファイルになる
        Assert.EndsWith("/pct%2541.wav", PreviewFormat.FileUri(@"C:\m\pct%41.wav").AbsoluteUri);
    }
}

public class TextPreviewLineReaderTests
{
    private static TextPreviewLines Split(string text, bool truncated = false, int maxLines = 100, int maxLineLength = 1000) =>
        TextPreviewLineReader.Split(new TextPreview(text, "UTF-8", truncated), maxLines, maxLineLength);

    [Fact]
    public void Split_AllLineBreaks_NoTrailingEmptyLine()
    {
        Assert.Equal(["a", "", "b", "c"], Split("a\r\n\nb\rc").Lines);
        Assert.Equal(["a", "b"], Split("a\nb\n").Lines);
        Assert.Equal([""], Split("").Lines);
        Assert.False(Split("a\nb").Truncated);
    }

    [Fact]
    public void Split_StopsAtMaxLines()
    {
        var r = Split("1\n2\n3\n4\n", maxLines: 2);
        Assert.Equal(["1", "2"], r.Lines);
        Assert.True(r.Truncated);
        // ちょうど上限で終わるなら打ち切りではない
        Assert.False(Split("1\n2\n", maxLines: 2).Truncated);
    }

    [Fact]
    public void Split_TruncatedByBytes_DropsPartialLastLine()
    {
        var r = Split("first\nsecond\nthi", truncated: true);
        Assert.Equal(["first", "second"], r.Lines);
        Assert.True(r.Truncated);
        // 1 行しか無ければ残す
        Assert.Equal(["only"], Split("only", truncated: true).Lines);
    }

    [Fact]
    public void Split_ClipsLongLines_WithoutSplittingSurrogates()
    {
        var r = Split("abcdef\nxy", maxLineLength: 4);
        Assert.Equal(["abcd…", "xy"], r.Lines);
        Assert.True(r.ClippedLines);
        var emoji = Split("abc😀z", maxLineLength: 4); // 😀 は 3〜4 文字目（サロゲートの組）
        Assert.Equal("abc…", emoji.Lines[0]);
    }

    [Fact]
    public void DisplayCells_WideAndTabs()
    {
        Assert.Equal(3, TextPreviewLineReader.DisplayCells("abc"));
        Assert.Equal(6, TextPreviewLineReader.DisplayCells("日本語"));
        Assert.Equal(2, TextPreviewLineReader.DisplayCells("ｱｲ")); // 半角カナ
        Assert.Equal(8, TextPreviewLineReader.DisplayCells("a\tb\t")); // a→4、b→8
        Assert.Equal(2, TextPreviewLineReader.DisplayCells("😀"));
        Assert.Equal(6, Split("ab\n日本語\nc").LongestLineCells);
    }

    [Fact]
    public void ReadFile_BinaryIsNull_TextIsLines()
    {
        using var dir = new TempDir();
        var bin = dir.Combine("data.txt");
        File.WriteAllBytes(bin, [0x50, 0x4B, 0x03, 0x04, 0x00, 0x00, 0x01]);
        Assert.Null(TextPreviewLineReader.ReadFile(bin));

        var sjis = dir.Combine("sjis.txt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllBytes(sjis, Encoding.GetEncoding(932).GetBytes("一行目\r\n二行目\r\n"));
        var r = TextPreviewLineReader.ReadFile(sjis)!;
        Assert.Equal(["一行目", "二行目"], r.Lines);
        Assert.Equal("Shift_JIS", r.EncodingName);
    }

    [Fact]
    public void ReadFile_CapsBytesAndLines()
    {
        using var dir = new TempDir();
        var path = dir.Combine("long.log");
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 500).Select(i => $"line {i}\n")));
        var byLines = TextPreviewLineReader.ReadFile(path, maxLines: 100)!;
        Assert.Equal(100, byLines.Lines.Count);
        Assert.True(byLines.Truncated);
        var byBytes = TextPreviewLineReader.ReadFile(path, maxBytes: 100)!;
        Assert.True(byBytes.Truncated);
        Assert.All(byBytes.Lines, l => Assert.StartsWith("line ", l));
        Assert.Equal($"line {byBytes.Lines.Count}", byBytes.Lines[^1]);
    }
}
