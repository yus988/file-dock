using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace FileDock.Documents.Conversion;

/// <summary>
/// HTML・SVG を、画面なしの Edge（無ければ Chrome）で PDF にする。ふだんの閲覧とは別のプロファイルで動かし、通信は全部止める
/// （見るだけのつもりで選んだファイルが、外の画像・スクリプトを読みに行かないように）。同じフォルダの画像・スタイルは読める。
/// </summary>
internal sealed partial class BrowserEngine(string profileDirectory) : IDocumentEngine
{
    // 画面で見るのに近い幅。高さは A4 の比（途中で切れても続けて見える）
    private const int PageWidth = 1200;
    private const int PageHeight = 1697;

    private readonly Lazy<string?> _program = new(FindProgram);

    public string Id => "web";
    public string Name => "Edge";
    public bool CanRun => _program.Value is not null;
    public bool RunsToCompletion => false;

    public bool Supports(string extension, ConversionTarget target) =>
        target == ConversionTarget.Pdf && extension.ToLowerInvariant() is ".html" or ".htm" or ".xhtml" or ".mht" or ".mhtml" or ".svg";

    /// <summary>元のファイルのフォルダ（相対パスの画像・スタイルの基準）。変換の前に設定する。</summary>
    public string? SourceFolder { get; set; }

    public async Task ConvertAsync(string input, string output, ConversionTarget target, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(output)!;
        var page = input;
        switch (Path.GetExtension(input).ToLowerInvariant())
        {
            case ".svg":
                page = Path.Combine(folder, "svg.html");
                await File.WriteAllTextAsync(page, SvgPage(input), cancellationToken);
                break;
            case ".html" or ".htm" or ".xhtml":
                page = Path.Combine(folder, "page" + Path.GetExtension(input));
                await File.WriteAllBytesAsync(page, PreparePage(await File.ReadAllBytesAsync(input, cancellationToken), SourceFolder), cancellationToken);
                break;
        }
        await ExternalProcess.RunAsync(_program.Value!, Arguments(profileDirectory, page, output), folder, TimeSpan.FromSeconds(40), cancellationToken);
        if (!File.Exists(output)) throw new EngineException("Edge で変換できません");
    }

    internal static IReadOnlyList<string> Arguments(string profile, string page, string output) =>
    [
        "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
        "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-domain-reliability", "--mute-audio",
        // 通信を止める: 名前を引かせない・存在しない代理サーバーへ向ける（この PC の中の宛先も含む）
        "--host-resolver-rules=MAP * ~NOTFOUND", "--proxy-server=127.0.0.1:9", "--proxy-bypass-list=<-loopback>",
        "--user-data-dir=" + profile, "--no-pdf-header-footer", "--virtual-time-budget=4000",
        "--print-to-pdf=" + output, new Uri(page).AbsoluteUri,
    ];

    /// <summary>
    /// 相対パスの基準と紙の大きさを、写しの head に足す（元のページに @page があれば、後から書かれたそちらが勝つ）。
    /// 文字コードに関係なく入れられるよう、ASCII だけをバイトのまま差し込む（UTF-16 のページはそのまま使う）。
    /// </summary>
    internal static byte[] PreparePage(byte[] html, string? sourceFolder)
    {
        if (html.Length >= 2 && (html[0], html[1]) is (0xFF, 0xFE) or (0xFE, 0xFF)) return html;
        var head = Encoding.Latin1.GetString(html, 0, Math.Min(html.Length, 64 * 1024));
        var tag = HeadTag().Match(head);
        if (!tag.Success) tag = HtmlTag().Match(head);
        if (!tag.Success) tag = Doctype().Match(head);
        var at = tag.Success ? tag.Index + tag.Length : html.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        var insert = new StringBuilder();
        if (sourceFolder is not null && !BaseTag().IsMatch(head))
            insert.Append("<base href=\"").Append(new Uri(sourceFolder.TrimEnd('\\', '/') + "/").AbsoluteUri.Replace("&", "&amp;").Replace("\"", "%22")).Append("\" />");
        insert.Append(CultureInfo.InvariantCulture, $"<style>@page{{size:{PageWidth}px {PageHeight}px;margin:0}}html{{-webkit-print-color-adjust:exact;print-color-adjust:exact}}</style>");
        var bytes = Encoding.ASCII.GetBytes(insert.ToString());
        return [.. html.AsSpan(0, at), .. bytes, .. html.AsSpan(at)];
    }

    [GeneratedRegex(@"<head(\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadTag();

    [GeneratedRegex(@"<html(\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"<!doctype[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Doctype();

    [GeneratedRegex(@"<base\s", RegexOptions.IgnoreCase)]
    private static partial Regex BaseTag();

    /// <summary>SVG は画像として埋める（中のスクリプトは動かず、外部の参照も読まれない）。紙は絵の大きさ。</summary>
    internal static string SvgPage(string svg)
    {
        var (width, height) = SvgSize(svg);
        var source = new Uri(svg).AbsoluteUri;
        return string.Create(CultureInfo.InvariantCulture,
            $"<!doctype html><html><head><style>@page{{size:{width}px {height}px;margin:0}}html,body{{margin:0}}img{{display:block;width:{width}px;height:{height}px}}</style></head><body><img src=\"{source}\"></body></html>");
    }

    /// <summary>絵の大きさ（px）: width・height（単位付き）、無ければ viewBox。小さいアイコンは読める大きさまで広げる。</summary>
    internal static (double Width, double Height) SvgSize(string path)
    {
        double width = 0, height = 0, boxWidth = 0, boxHeight = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            reader.MoveToContent();
            width = Length(reader.GetAttribute("width"));
            height = Length(reader.GetAttribute("height"));
            var box = (reader.GetAttribute("viewBox") ?? string.Empty).Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (box.Length == 4)
            {
                _ = double.TryParse(box[2], NumberStyles.Float, CultureInfo.InvariantCulture, out boxWidth);
                _ = double.TryParse(box[3], NumberStyles.Float, CultureInfo.InvariantCulture, out boxHeight);
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // 大きさが分からなければ既定で出す
        }
        if (width <= 0 && height <= 0) (width, height) = (boxWidth, boxHeight);
        else if (width <= 0) width = boxHeight > 0 ? height * boxWidth / boxHeight : height;
        else if (height <= 0) height = boxWidth > 0 ? width * boxHeight / boxWidth : width;
        if (!(width > 0 && height > 0)) (width, height) = (800, 600);
        // PDF の紙は 200 インチまで。小さすぎる紙は丸めの誤差が見えるので、長い辺を 400 px 以上にする
        var scale = 1.0;
        var longSide = Math.Max(width, height);
        if (longSide < 400) scale = 400 / longSide;
        else if (longSide > 14_000) scale = 14_000 / longSide;
        return (Math.Max(1, Math.Round(width * scale)), Math.Max(1, Math.Round(height * scale)));
    }

    private static double Length(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var match = LengthPattern().Match(text.Trim());
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return 0;
        return match.Groups[2].Value.ToLowerInvariant() switch
        {
            "" or "px" => value,
            "pt" => value * 96 / 72,
            "pc" => value * 16,
            "mm" => value * 96 / 25.4,
            "cm" => value * 96 / 2.54,
            "in" => value * 96,
            "em" or "rem" => value * 16,
            _ => 0, // % など
        };
    }

    [GeneratedRegex(@"^([0-9.eE+-]+?)(px|pt|pc|mm|cm|in|em|rem|%)?$")]
    private static partial Regex LengthPattern();

    private static string? FindProgram()
    {
        foreach (var name in new[] { "msedge.exe", "chrome.exe" })
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name);
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }
}
