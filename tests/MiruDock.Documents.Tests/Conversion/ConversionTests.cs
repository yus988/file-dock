using System.IO.Compression;
using System.Text;
using MiruDock.Documents.Conversion;

namespace MiruDock.Documents.Tests.Conversion;

public sealed class ConversionTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Zip(string name, params (string Name, string Text)[] entries)
    {
        var path = _temp.File(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
        return path;
    }

    private static string ReadEntry(string path, string name)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private const string RelsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string TypePrefix = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    // ---- 外部への参照 ----

    [Fact]
    public async Task SafeCopy_BlocksExternalReferences_ButKeepsHyperlinksAndInternalParts()
    {
        var rels = $"""
            <Relationships xmlns="{RelsNamespace}">
              <Relationship Id="r1" Type="{TypePrefix}image" Target="http://example.com/track.png" TargetMode="External"/>
              <Relationship Id="r2" Type="{TypePrefix}attachedTemplate" Target="\\server\share\t.dotm" TargetMode="external"/>
              <Relationship Id="r3" Type="{TypePrefix}hyperlink" Target="https://example.com/" TargetMode="External"/>
              <Relationship Id="r4" Type="{TypePrefix}image" Target="media/image1.png"/>
            </Relationships>
            """;
        var source = Zip("a.docx", ("word/document.xml", "<x/>"), ("word/_rels/document.xml.rels", rels));
        var before = File.ReadAllBytes(source);
        Directory.CreateDirectory(_temp.File("work"));

        var copy = await SafeCopy.CreateAsync(source, _temp.File("work"), CancellationToken.None);

        var result = ReadEntry(copy, "word/_rels/document.xml.rels");
        Assert.DoesNotContain("track.png", result);
        Assert.DoesNotContain("server", result);
        Assert.Contains("https://example.com/", result);
        Assert.Contains("media/image1.png", result);
        Assert.Equal(before, File.ReadAllBytes(source)); // 元のファイルは変えない
    }

    [Fact]
    public void BlockExternalReferences_DuplicateEntries_AllReplaced()
    {
        var bad = $"""<Relationships xmlns="{RelsNamespace}"><Relationship Id="r1" Type="{TypePrefix}image" Target="http://example.com/a" TargetMode="External"/></Relationships>""";
        var path = Zip("dup.docx", ("_rels/.rels", bad), ("_rels/.rels", bad));
        SafeCopy.BlockExternalReferences(path);
        using var zip = ZipFile.OpenRead(path);
        var entry = Assert.Single(zip.Entries);
        using var reader = new StreamReader(entry.Open());
        Assert.DoesNotContain("example.com", reader.ReadToEnd());
    }

    [Fact]
    public void BlockExternalReferences_DtdIsRejected()
    {
        var path = Zip("dtd.docx", ("_rels/.rels", "<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>"));
        Assert.Throws<DocumentReadException>(() => SafeCopy.BlockExternalReferences(path));
    }

    [Fact]
    public async Task SafeCopy_DropsTheInternetMark()
    {
        var source = Zip("m.docx", ("word/document.xml", "<x/>"));
        File.WriteAllText(source + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Assert.True(MarkOfTheWeb.IsFromInternet(source));
        Directory.CreateDirectory(_temp.File("work"));
        Assert.False(MarkOfTheWeb.IsFromInternet(await SafeCopy.CreateAsync(source, _temp.File("work"), CancellationToken.None)));
    }

    [Theory]
    [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/", true)]
    [InlineData("[ZoneTransfer]\nzoneid=4", true)]
    [InlineData("[ZoneTransfer]\r\nZoneId=2", false)]
    [InlineData("[ZoneTransfer]\r\nZoneId=0", false)]
    [InlineData("", false)]
    public void HasInternetZone(string content, bool expected) => Assert.Equal(expected, MarkOfTheWeb.HasInternetZone(content));

    [Fact]
    public void IsFromInternet_WithoutMarkOrFile_IsFalse()
    {
        Assert.False(MarkOfTheWeb.IsFromInternet(Zip("n.docx", ("a", "b"))));
        Assert.False(MarkOfTheWeb.IsFromInternet(_temp.File("missing.docx")));
    }

    [Fact]
    public async Task SafeCopy_EncryptedDocument_IsReportedAsPasswordProtected()
    {
        // 名前が読み込みの区切り（1 MB）をまたいでも見つかる
        var bytes = new byte[(1 << 20) + 4096];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(bytes, 0);
        Encoding.Unicode.GetBytes("EncryptedPackage").CopyTo(bytes, (1 << 20) - 10);
        File.WriteAllBytes(_temp.File("secret.docx"), bytes);
        Directory.CreateDirectory(_temp.File("work"));
        var ex = await Assert.ThrowsAsync<DocumentReadException>(() => SafeCopy.CreateAsync(_temp.File("secret.docx"), _temp.File("work"), CancellationToken.None));
        Assert.Contains("パスワード", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task SafeCopy_EmptyOrBrokenZip_IsReported(int length)
    {
        File.WriteAllBytes(_temp.File("broken.pptx"), new byte[length]);
        Directory.CreateDirectory(_temp.File("work"));
        await Assert.ThrowsAsync<DocumentReadException>(() => SafeCopy.CreateAsync(_temp.File("broken.pptx"), _temp.File("work"), CancellationToken.None));
    }

    [Fact]
    public async Task SafeCopy_EncryptedLegacyDocuments_AreReportedBeforeOfficeOpensThem()
    {
        Directory.CreateDirectory(_temp.File("work"));
        async Task<bool> IsRejected(string name, string stream, byte[] head)
        {
            var compound = new CompoundBuilder();
            compound.Stream(stream, [.. head, .. new byte[200]]);
            File.WriteAllBytes(_temp.File(name), compound.Build());
            try
            {
                await SafeCopy.CreateAsync(_temp.File(name), _temp.File("work"), CancellationToken.None);
                return false;
            }
            catch (DocumentReadException ex)
            {
                Assert.Equal(SafeCopy.PasswordMessage, ex.Message);
                return true;
            }
        }
        byte[] CurrentUser(uint token) => [0, 0, 0xF6, 0x0F, 20, 0, 0, 0, 20, 0, 0, 0, .. BitConverter.GetBytes(token)];
        byte[] Fib(ushort flags) => [0xEC, 0xA5, 0xC1, 0, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(flags)];
        Assert.True(await IsRejected("a.ppt", "Current User", CurrentUser(0xF3D1C4DF)));
        Assert.False(await IsRejected("b.ppt", "Current User", CurrentUser(0xE391C05F)));
        Assert.True(await IsRejected("a.doc", "WordDocument", Fib(0x0300)));
        Assert.False(await IsRejected("b.doc", "WordDocument", Fib(0x0200)));
    }

    // ---- キャッシュ ----

    [Fact]
    public void Cache_KeyChangesWithContentAndTarget()
    {
        var path = _temp.File("k.docx");
        File.WriteAllText(path, "a");
        var first = ConversionCache.KeyFor(path, ConversionTarget.Pdf);
        Assert.Equal(first, ConversionCache.KeyFor(path.ToUpperInvariant(), ConversionTarget.Pdf));
        Assert.NotEqual(first, ConversionCache.KeyFor(path, ConversionTarget.Xlsx));
        File.WriteAllText(path, "ab");
        Assert.NotEqual(first, ConversionCache.KeyFor(path, ConversionTarget.Pdf));
    }

    [Fact]
    public void Cache_TrimsOldestAndExpired()
    {
        var cache = new ConversionCache(_temp.File("cache"), maxBytes: 250, maxAge: TimeSpan.FromDays(10));
        string Put(string key, int daysAgo)
        {
            var made = _temp.File("made");
            File.WriteAllBytes(made, new byte[100]);
            var path = cache.Put(key, "word", ConversionTarget.Pdf, made);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysAgo));
            return path;
        }
        var expired = Put("a", 11);
        var old = Put("b", 5);
        Assert.False(File.Exists(expired));
        var middle = Put("c", 2);
        var newest = Put("d", 0);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(middle));
        Assert.Equal(newest, cache.TryGet("d", "word", ConversionTarget.Pdf));
        Assert.Null(cache.TryGet("d", "lo", ConversionTarget.Pdf));
    }

    // ---- 候補の順 ----

    [Theory]
    [InlineData("a.docx", ConversionTarget.Pdf, "word,lo")]
    [InlineData("a.PPTX", ConversionTarget.Pdf, "ppt,lo")]
    [InlineData("a.odt", ConversionTarget.Pdf, "lo,word")]
    [InlineData("a.xls", ConversionTarget.Xlsx, "lo,excel")]
    [InlineData("a.xlsx", ConversionTarget.Pdf, "lo,excel")]
    [InlineData("a.html", ConversionTarget.Pdf, "web")]
    [InlineData("a.svg", ConversionTarget.Pdf, "web")]
    [InlineData("a.txt", ConversionTarget.Pdf, "")]
    public void EnginesFor_Order(string path, ConversionTarget target, string expected) =>
        Assert.Equal(expected, string.Join(',', new DocumentConverter(_temp.Path).EnginesFor(path, target).Select(e => e.Id)));

    // ---- HTML・SVG ----

    [Theory]
    [InlineData("<!DOCTYPE html><html><head lang=\"ja\"><title>a</title></head></html>", "<head lang=\"ja\">")]
    [InlineData("<html><body>a</body></html>", "<html>")]
    [InlineData("<!doctype html><p>a", "<!doctype html>")]
    [InlineData("<p>a</p>", "")]
    [InlineData("<header>x</header>", "")]
    public void PreparePage_InsertsAfterHead(string html, string expectedBefore)
    {
        var text = Encoding.UTF8.GetString(BrowserEngine.PreparePage(Encoding.UTF8.GetBytes(html), @"C:\日本 語\a&b"));
        var at = html.IndexOf(expectedBefore, StringComparison.Ordinal) + expectedBefore.Length;
        Assert.StartsWith(html[..at] + "<base href=\"file:///C:/", text);
        Assert.Contains("%20", text);
        Assert.Contains("a&amp;b/\"", text);
        Assert.EndsWith(html[at..], text);
    }

    [Fact]
    public void PreparePage_KeepsExistingBaseAndUtf16()
    {
        Assert.DoesNotContain("file:///", Encoding.UTF8.GetString(BrowserEngine.PreparePage("<head><base href=\"x/\"></head>"u8.ToArray(), @"C:\a")));
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<html></html>")).ToArray();
        Assert.Equal(utf16, BrowserEngine.PreparePage(utf16, @"C:\a"));
    }

    [Theory]
    [InlineData("width=\"800\" height=\"600\"", 800, 600)]
    [InlineData("width=\"10in\" height=\"96mm\"", 960, 363)]
    [InlineData("viewBox=\"0 0 24 12\"", 400, 200)]
    [InlineData("width=\"100%\" height=\"100%\" viewBox=\"0,0,1000,500\"", 1000, 500)]
    [InlineData("width=\"500\" viewBox=\"0 0 10 20\"", 500, 1000)]
    [InlineData("", 800, 600)]
    [InlineData("width=\"100000\" height=\"50000\"", 14000, 7000)]
    public void SvgSize(string attributes, double width, double height)
    {
        var path = _temp.File("a.svg");
        File.WriteAllText(path, $"<svg xmlns=\"http://www.w3.org/2000/svg\" {attributes}/>");
        Assert.Equal((width, height), BrowserEngine.SvgSize(path));
    }

    [Fact]
    public void BrowserArguments_BlockTheNetwork()
    {
        var arguments = BrowserEngine.Arguments(@"C:\p", @"C:\a b\page.html", @"C:\out.pdf");
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", arguments);
        Assert.Contains("--proxy-server=127.0.0.1:9", arguments);
        Assert.Equal("file:///C:/a%20b/page.html", arguments[^1]);
    }

    // ---- 本文だけの取り出し ----

    [Fact]
    public void OfficeText_ReadsWordParagraphsAndSlidesInOrder()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var word = Zip("t.docx", ("word/document.xml",
            $"<w:document xmlns:w=\"{w}\"><w:body><w:p/><w:p/><w:p><w:r><w:t>見出し</w:t></w:r><w:r><w:tab/><w:t xml:space=\"preserve\"> 続き</w:t></w:r></w:p><w:p/><w:p/><w:p><w:r><w:t>本文</w:t></w:r></w:p><w:p/></w:body></w:document>"));
        Assert.Equal(["見出し\t 続き", "", "本文"], OfficeText.Read(word));

        string Slide(string text) => $"<p xmlns:a=\"{a}\"><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p>";
        var slides = Zip("t.pptx", ("ppt/slides/slide10.xml", Slide("十")), ("ppt/slides/slide2.xml", Slide("二")), ("ppt/slides/_rels/slide2.xml.rels", "<x/>"));
        Assert.Equal(["── スライド 2 ──", "二", "", "── スライド 10 ──", "十"], OfficeText.Read(slides));
    }

    [Fact]
    public void OfficeText_BrokenFileIsNull()
    {
        File.WriteAllText(_temp.File("x.docx"), "これは zip ではない");
        Assert.Null(OfficeText.Read(_temp.File("x.docx")));
    }
}
