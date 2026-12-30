using System.Globalization;
using System.Text;
using System.Xml;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Documents.Sheets;

/// <summary>Excel のブック（OOXML）を開く。シートの中身は XlsxSheetReader が、頼まれた時に開き直して読む。</summary>
internal static class XlsxReader
{
    public static Workbook Open(string path, SheetLimits limits, CancellationToken cancellationToken)
    {
        var budget = new ExtractionBudget(limits.MaxEntryBytes, limits.MaxTotalBytes);
        var stamp = Stamp(path);
        using var package = new OoxmlPackage(path, budget, cancellationToken);
        var workbookPart = package.Relations("").Values.FirstOrDefault(r => r.Type == "officeDocument").Part ?? "xl/workbook.xml";
        var root = package.LoadXml(workbookPart) ?? throw new InvalidDataException("workbook.xml が無い");
        var relations = package.Relations(workbookPart);

        var date1904 = XmlNames.IsTrue(root.Child("workbookPr").Attr("date1904"));
        var sheets = new List<(string Name, string Part, bool IsChart)>();
        foreach (var e in root.Child("sheets").Children("sheet"))
        {
            if (sheets.Count >= limits.MaxSheets) break;
            if (e.Attr("state") is "hidden" or "veryHidden") continue;
            if (e.RelationId("id") is not { } id || !relations.TryGetValue(id, out var relation)) continue;
            if (relation.Type is not ("worksheet" or "chartsheet")) continue; // マクロのシートなどは中身が表ではない
            sheets.Add((e.Attr("name") ?? "", relation.Part, relation.Type == "chartsheet"));
        }
        if (sheets.Count == 0) throw new DocumentReadException("表示できるシートがありません");

        string? PartOf(string type) => relations.Values.FirstOrDefault(r => r.Type == type).Part;
        var styles = XlsxStyles.Read(package, PartOf("styles"), PartOf("theme"));
        var strings = ReadSharedStrings(package, PartOf("sharedStrings"), styles.Palette, limits, cancellationToken);

        return new Workbook([.. sheets.Select(s => s.Name)], (index, ct) => SheetReader.Guard(() =>
        {
            var (name, part, isChart) = sheets[index];
            if (isChart) return new Sheet(name, styles.Styles, styles.NormalFont, []) { HasChart = true };
            // 書式・共有文字列は開いた時のものなので、書き換わったファイルと混ぜない
            if (Stamp(path) != stamp) throw new DocumentReadException("ファイルが変更されたため、開き直すと表示できます");
            using var reopened = new OoxmlPackage(path, budget, ct);
            return new XlsxSheetReader(reopened, styles, strings, date1904, limits, ct).Read(name, part);
        }));
    }

    private static (DateTime, long) Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
    }

    /// <summary>共有文字列（string か RichText）。</summary>
    private static List<object> ReadSharedStrings(OoxmlPackage package, string? part, SheetPalette palette, SheetLimits limits, CancellationToken cancellationToken)
    {
        var result = new List<object>();
        if (part is null) return result;
        using var reader = package.OpenXml(part);
        if (reader is null) return result;
        var total = 0L;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "si") continue;
            if ((result.Count & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var value = ReadStringItem(reader, palette, limits.MaxCellText);
            total += (value as string ?? ((RichText)value).Text).Length;
            if (total > limits.MaxSharedText) throw new DocumentReadException("文字が多すぎるため表示できません");
            result.Add(value);
        }
        return result;
    }

    /// <summary>
    /// 文字列の要素（si・is）を読む。reader は要素の先頭にいて、終わりで戻る。
    /// ふりがな（rPh）は本文ではないので読まない。
    /// </summary>
    public static object ReadStringItem(XmlReader reader, SheetPalette palette, int maxLength)
    {
        if (reader.IsEmptyElement) return string.Empty;
        var depth = reader.Depth;
        string? single = null;
        StringBuilder? all = null;
        List<RichTextRun>? runs = null;
        SheetFont? runFont = null;
        var inRun = false;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "rPh" or "phoneticPr":
                        reader.Skip();
                        continue;
                    case "r":
                        inRun = true;
                        runFont = null;
                        break;
                    case "rPr":
                        runFont = XlsxStyles.ReadFont((System.Xml.Linq.XElement)System.Xml.Linq.XNode.ReadFrom(reader), palette);
                        continue;
                    case "t":
                        var text = Unescape(ReadText(reader, maxLength - (all?.Length ?? single?.Length ?? 0)));
                        if (inRun)
                        {
                            all ??= new StringBuilder(single);
                            (runs ??= []).Add(new RichTextRun(all.Length, text.Length, runFont));
                            all.Append(text);
                        }
                        else if (all is not null) all.Append(text);
                        else single = single is null ? text : single + text;
                        break;
                }
            }
            reader.Read();
        }
        if (all is null) return single ?? string.Empty;
        // 途中で書式が変わらないものは、ただの文字列と同じ（メモリを節約）
        return runs!.TrueForAll(r => r.Font is null) ? all.ToString() : new RichText(all.ToString(), runs);
    }

    /// <summary>要素の中の文字を maxLength 文字まで読む。reader は要素の終わりで戻る。</summary>
    public static string ReadText(XmlReader reader, int maxLength)
    {
        if (reader.IsEmptyElement) return string.Empty;
        var depth = reader.Depth;
        string? first = null;
        StringBuilder? sb = null;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)) continue;
            var length = sb?.Length ?? first?.Length ?? 0;
            if (length >= maxLength) continue;
            var value = reader.Value;
            if (length + value.Length > maxLength) value = value[..(maxLength - length)];
            if (first is null) first = value;
            else (sb ??= new StringBuilder(first)).Append(value);
        }
        return sb?.ToString() ?? first ?? string.Empty;
    }

    /// <summary>XML に書けない文字の書き方（_x000D_ など）を戻す。</summary>
    internal static string Unescape(string text)
    {
        if (!text.Contains("_x", StringComparison.Ordinal)) return text;
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && i + 6 < text.Length && text[i + 1] == 'x' && text[i + 6] == '_'
                && ushort.TryParse(text.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                if (code != '\r') sb.Append((char)code); // 改行は LF だけにそろえる
                i += 6;
            }
            else
            {
                sb.Append(text[i]);
            }
        }
        return sb.ToString();
    }
}
