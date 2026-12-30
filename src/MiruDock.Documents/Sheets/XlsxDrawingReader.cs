using System.Globalization;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Documents.Sheets;

/// <summary>シートの図（xl/drawings/drawingN.xml）から、貼られた画像の位置と中身を読む。図形・グループの中は対象外。</summary>
internal sealed class XlsxDrawingReader(OoxmlPackage package, SheetLimits limits, CancellationToken cancellationToken)
{
    private const double EmuPerDip = 9525;

    /// <summary>画像を images に足し、グラフがあれば true を返す。</summary>
    public bool Read(string part, List<SheetImage> images)
    {
        if (package.LoadXml(part) is not { } root) return false;
        var relations = package.Relations(part);
        var data = new Dictionary<string, byte[]?>();
        var total = 0L;
        foreach (var anchor in root.Elements().Where(e => e.Name.LocalName is "twoCellAnchor" or "oneCellAnchor" or "absoluteAnchor"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (images.Count >= limits.MaxImages) break;
            if (anchor.Child("pic") is not { } pic) continue;
            var fill = pic.Child("blipFill");
            // embed だけを使う。link は外部のファイルなので読まない
            if (fill?.Child("blip")?.RelationId("embed") is not { } id || !relations.TryGetValue(id, out var relation)) continue;
            if (!data.TryGetValue(relation.Part, out var bytes))
            {
                bytes = package.ReadBytes(relation.Part, limits.MaxImageBytes - total);
                data[relation.Part] = bytes;
                total += bytes?.Length ?? 0;
            }
            if (bytes is null) continue;

            var from = Corner(anchor.Child("from"));
            var to = Corner(anchor.Child("to"));
            var position = anchor.Child("pos");
            var size = anchor.Child("ext");
            var crop = fill.Child("srcRect");
            images.Add(new SheetImage(bytes, from, to, Dip(position.Attr("x")), Dip(position.Attr("y")), Dip(size.Attr("cx")), Dip(size.Attr("cy")),
                (Ratio(crop.Attr("l")), Ratio(crop.Attr("t")), Ratio(crop.Attr("r")), Ratio(crop.Attr("b")))));
        }
        return root.Descendants().Any(e => e.Name.LocalName == "graphicData" && e.Attr("uri") is { } uri && uri.Contains("chart", StringComparison.OrdinalIgnoreCase));
    }

    private static ImageCorner? Corner(XElement? element)
    {
        if (element is null) return null;
        var row = (int)Math.Clamp(Value(element.Child("row")?.Value), 0, CellAddress.MaxRows - 1);
        var column = (int)Math.Clamp(Value(element.Child("col")?.Value), 0, CellAddress.MaxColumns - 1);
        return new ImageCorner(row, column, Dip(element.Child("colOff")?.Value), Dip(element.Child("rowOff")?.Value));
    }

    private static double Value(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;

    private static double Dip(string? emu) => Math.Clamp(Value(emu) / EmuPerDip, -1e7, 1e7);

    private static double Ratio(string? thousandths) => Math.Clamp(Value(thousandths) / 100_000, 0, 1);
}
