using System.Text;
using FileDock.Documents.Mail;

namespace FileDock.Documents.Tests;

public sealed class MailTests : TempDirTest
{
    private static string B(Encoding encoding, string text) => Convert.ToBase64String(encoding.GetBytes(text));

    private MailMessage Eml(string text) => EmlReader.Read(Write("m.eml", Encoding.Latin1.GetBytes(text.ReplaceLineEndings("\r\n"))), CancellationToken.None);

    private static string Latin(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    [Fact]
    public void Eml_HeadersBodyAndAttachments()
    {
        var message = Eml($"""
            From: =?ISO-2022-JP?B?{B(Jis, "山田 太郎")}?= <taro@example.com>
            To: =?Shift_JIS?B?{B(ShiftJis, "佐藤")}?= <sato@example.com>,
             =?EUC-JP?B?{B(CodePagesEncodingProvider.Instance.GetEncoding(51932)!, "鈴木")}?= <suzuki@example.com>
            Cc: =?UTF-8?Q?=E7=94=B0=E4=B8=AD_A?= <tanaka@example.com>
            Subject: =?UTF-8?B?{B(Encoding.UTF8, "打ち合わせの")}?=
             =?UTF-8?B?{B(Encoding.UTF8, "日程")}?=
            Date: Sat, 26 Dec 2026 15:50:00 +0900 (JST)
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="outer"

            preamble
            --outer
            Content-Type: multipart/alternative; boundary=inner

            --inner
            Content-Type: text/plain; charset=iso-2022-jp
            Content-Transfer-Encoding: 7bit

            {Latin(Jis.GetBytes("本文の一行目です。"))}
            {Latin(Jis.GetBytes("二行目"))}
            --inner
            Content-Type: text/html; charset=utf-8

            <p>HTML version</p>
            --inner--
            --outer
            Content-Type: application/pdf
            Content-Disposition: attachment;
             filename*0*=UTF-8''%E8%A6%8B%E7%A9%8D;
             filename*1*=%E6%9B%B8.pdf
            Content-Transfer-Encoding: base64

            {Convert.ToBase64String(new byte[1000])}
            --outer
            Content-Type: image/png; name="=?UTF-8?B?{B(Encoding.UTF8, "図.png")}?="
            Content-Transfer-Encoding: base64

            {Convert.ToBase64String(new byte[5])}
            --outer--
            epilogue
            """);

        Assert.Equal("打ち合わせの日程", message.Subject);
        Assert.Equal("山田 太郎 <taro@example.com>", message.From);
        Assert.Equal("佐藤 <sato@example.com>, 鈴木 <suzuki@example.com>", message.To);
        Assert.Equal("田中 A <tanaka@example.com>", message.Cc);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 15, 50, 0, TimeSpan.FromHours(9)), message.Date);
        Assert.Equal("本文の一行目です。\n二行目", message.Body);
        Assert.Equal([new MailAttachment("見積書.pdf", 1000), new MailAttachment("図.png", 5)], message.Attachments);
    }

    [Fact]
    public void Eml_HtmlOnlyBecomesText()
    {
        var html = "<html><head><title>t</title><style>p{color:red}</style></head><body><p>こんにちは &amp; <a href=\"http://example.com/x?a>b\">リンク</a></p>"
            + "<script>alert(1)</script><ul><li>一</li><li>二</li></ul><img src=\"http://example.com/t.gif\"><table><tr><td>A</td><td>B</td></tr></table>改<br>行</body></html>";
        var message = Eml($"""
            Subject: html
            Content-Type: text/html; charset=shift_jis
            Content-Transfer-Encoding: quoted-printable

            {string.Join("=\n", string.Concat(ShiftJis.GetBytes(html).Select(b => $"={b:X2}")).Chunk(72).Select(c => new string(c)))}
            """);
        Assert.Equal("こんにちは & リンク\n・一\n・二\nA\tB\n改\n行", message.Body);
    }

    [Fact]
    public void Eml_RawEightBitHeaderAndBodyWithoutCharset()
    {
        var message = Eml($"""
            Subject: {Latin(ShiftJis.GetBytes("生の件名"))}
            From: a@example.com

            {Latin(Encoding.UTF8.GetBytes("生の本文"))}
            """);
        Assert.Equal("生の件名", message.Subject);
        Assert.Equal("生の本文", message.Body);
    }

    [Fact]
    public void Eml_DeepNestingStops()
    {
        var sb = new StringBuilder("Subject: deep\nContent-Type: multipart/mixed; boundary=b0\n\n");
        for (var i = 0; i < 200; i++) sb.Append($"--b{i}\nContent-Type: multipart/mixed; boundary=b{i + 1}\n\n");
        sb.Append("--b200\n\nbottom\n");
        var message = Eml(sb.ToString());
        Assert.Equal(string.Empty, message.Body);
    }

    [Theory]
    [InlineData("just some text\nwithout headers\n")]
    [InlineData("")]
    public void Eml_NotAMail(string text) => Assert.Throws<DocumentReadException>(() => Eml(text));

    [Fact]
    public void Html_ManyUnclosedTagsFinishQuickly()
    {
        var html = string.Concat(Enumerable.Repeat("<div <a \"", 20000)) + string.Concat(Enumerable.Repeat("<!--", 20000));
        HtmlText.ToText(html, CancellationToken.None);
    }

    [Fact]
    public void Msg_ReadsPropertiesRecipientsAndAttachments()
    {
        var builder = new CompoundBuilder();
        builder.Stream("__properties_version1.0", Props(32, (0x0039, 0x0040, new DateTime(2026, 12, 26, 6, 50, 0, DateTimeKind.Utc).ToFileTimeUtc())));
        builder.Unicode(0x0037, "件名のテスト");
        builder.Unicode(0x0C1A, "山田 太郎");
        builder.Unicode(0x5D01, "taro@example.com");
        builder.Unicode(0x1000, "本文です。\r\n" + new string('あ', 5000)); // 大きい中身（通常のセクター）
        var to = builder.Storage("__recip_version1.0_#00000000");
        to.Stream("__properties_version1.0", Props(8, (0x0C15, 0x0003, 1L)));
        to.Unicode(0x3001, "佐藤");
        to.Unicode(0x39FE, "sato@example.com");
        var cc = builder.Storage("__recip_version1.0_#00000001");
        cc.Stream("__properties_version1.0", Props(8, (0x0C15, 0x0003, 2L)));
        cc.Unicode(0x3001, "c@example.com");
        var attachment = builder.Storage("__attach_version1.0_#00000000");
        attachment.Unicode(0x3707, "見積書.pdf");
        attachment.Stream("__substg1.0_37010102", new byte[9000]);

        var message = MsgReader.Read(Write("m.msg", builder.Build()), CancellationToken.None);

        Assert.Equal("件名のテスト", message.Subject);
        Assert.Equal("山田 太郎 <taro@example.com>", message.From);
        Assert.Equal("佐藤 <sato@example.com>", message.To);
        Assert.Equal("c@example.com", message.Cc);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 6, 50, 0, TimeSpan.Zero), message.Date);
        Assert.StartsWith("本文です。\nあああ", message.Body);
        Assert.Equal(new MailAttachment("見積書.pdf", 9000), Assert.Single(message.Attachments));
    }

    [Fact]
    public void Msg_AnsiHtmlAndRtfBodies()
    {
        var html = new CompoundBuilder();
        html.Stream("__properties_version1.0", Props(32, (0x3FDE, 0x0003, 932L), (0x3FFD, 0x0003, 932L)));
        html.Stream("__substg1.0_0037001E", ShiftJis.GetBytes("ANSI の件名"));
        html.Stream("__substg1.0_10130102", ShiftJis.GetBytes("<html><body><p>HTML の本文</p></body></html>"));
        var message = MsgReader.Read(Write("h.msg", html.Build()), CancellationToken.None);
        Assert.Equal("ANSI の件名", message.Subject);
        Assert.Equal("HTML の本文", message.Body);

        var rtf = "{\\rtf1\\ansi\\ansicpg932{\\fonttbl{\\f0\\fcharset128 MS Gothic;}}{\\colortbl;}\\f0 \\'96\\'7b\\'95\\'b6\\par{\\*\\htmltag <p>}\\htmlrtf x\\htmlrtf0 \\u26085?\\u26412?}";
        var body = Encoding.ASCII.GetBytes(rtf);
        var compressed = new MemoryStream();
        var w = new BinaryWriter(compressed);
        w.Write(body.Length + 12);
        w.Write(body.Length);
        w.Write(0x414C454D); // 無圧縮
        w.Write(0);
        w.Write(body);
        var builder = new CompoundBuilder();
        builder.Stream("__substg1.0_10090102", compressed.ToArray());
        Assert.Equal("本文\n日本", MsgReader.Read(Write("r.msg", builder.Build()), CancellationToken.None).Body);
    }

    [Fact]
    public void Rtf_DecompressesTheSpecificationExample()
    {
        // MS-OXRTFCP の 3.1 の例
        byte[] data = Convert.FromHexString(
            "2d0000002b0000004c5a4675f1c5c7a703000a007263706731323542320af32068656c090020627705b06c647d0a800fa0");
        Assert.Equal(207, RtfText.Prebuffer.Length);
        var rtf = RtfText.Decompress(data, CancellationToken.None)!;
        Assert.Equal("{\\rtf1\\ansi\\ansicpg1252\\pard hello world}\r\n", Encoding.ASCII.GetString(rtf));
        Assert.Equal("hello world", RtfText.ToText(rtf, CancellationToken.None));
    }

    [Fact]
    public void Msg_FatLoopAndGarbageGiveOneLineReason()
    {
        var builder = new CompoundBuilder();
        builder.Unicode(0x1000, new string('x', 10000));
        var bytes = builder.Build();
        // FAT（最後のセクター）のすべての鎖を自分自身に向ける
        var fat = bytes.Length - 512;
        for (var i = 0; i < 127; i++) BitConverter.GetBytes(i).CopyTo(bytes, fat + 4 * i);
        Assert.Throws<DocumentReadException>(() => MsgReader.Read(Write("loop.msg", bytes), CancellationToken.None));
        Assert.Throws<DocumentReadException>(() => MsgReader.Read(Write("g.msg", new byte[2000]), CancellationToken.None));

        var random = new Random(2);
        var good = builder.Build();
        for (var n = 0; n < 300; n++)
        {
            var broken = (byte[])good.Clone();
            for (var i = 0; i < 8; i++) broken[random.Next(8, broken.Length)] = (byte)random.Next(256);
            try
            {
                MsgReader.Read(Write("f.msg", broken), CancellationToken.None);
            }
            catch (DocumentReadException)
            {
            }
        }
    }

    private static byte[] Props(int header, params (int Id, int Type, long Value)[] items)
    {
        var bytes = new byte[header + 16 * items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            BitConverter.GetBytes((items[i].Id << 16) | items[i].Type).CopyTo(bytes, header + 16 * i);
            BitConverter.GetBytes(items[i].Value).CopyTo(bytes, header + 16 * i + 8);
        }
        return bytes;
    }
}
