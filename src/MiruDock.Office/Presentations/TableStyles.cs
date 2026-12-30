using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Presentations;

/// <summary>
/// 表のスタイル（ppt/tableStyles.xml）。PowerPoint は使っているスタイルの中身を書き出すが、ほかのソフトが作ったファイルは
/// 番号だけのことがあるので、よく使うもの（中間スタイル 2 と、枠線だけのもの）は中身を持っておく。
/// </summary>
internal sealed class TableStyles
{
    private readonly Dictionary<string, XElement> _styles = new(StringComparer.OrdinalIgnoreCase);

    public TableStyles(XElement? root)
    {
        foreach (var (id, accent) in new[]
                 {
                     ("{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}", "accent1"), ("{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}", "accent2"), ("{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}", "accent3"),
                     ("{00A15C55-8517-42AA-B614-E9B94910E393}", "accent4"), ("{7DF18680-E054-41AD-8BC1-D1AEF772440D}", "accent5"), ("{93296810-A885-4BE3-A3E7-6D5BEEA58F35}", "accent6"),
                     ("{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}", "dk1"),
                 })
            _styles[id] = MediumStyle(accent);
        _styles["{5940675A-B579-460E-94D1-54222C63F5DA}"] = XElement.Parse(
            "<tblStyle><wholeTbl><tcTxStyle><schemeClr val='tx1'/></tcTxStyle><tcStyle><tcBdr>" + string.Concat(new[] { "left", "right", "top", "bottom", "insideH", "insideV" }.Select(e => Border(e, 12700, "tx1"))) + "</tcBdr></tcStyle></wholeTbl></tblStyle>");
        foreach (var style in root.Children("tblStyle"))
            if (style.Attr("styleId") is { } id && style.Elements().Any()) _styles[id] = style;
    }

    public XElement? this[string? id] => id is not null && _styles.TryGetValue(id.Trim(), out var style) ? style : null;

    private static string Border(string edge, int width, string color) => $"<{edge}><ln w='{width}'><solidFill><schemeClr val='{color}'/></solidFill></ln></{edge}>";

    private static XElement MediumStyle(string accent)
    {
        string Fill(string inner) => $"<fill><solidFill><schemeClr val='{accent}'>{inner}</schemeClr></solidFill></fill>";
        const string White = "<tcTxStyle b='on'><schemeClr val='lt1'/></tcTxStyle>";
        return XElement.Parse(
            "<tblStyle><wholeTbl><tcTxStyle><schemeClr val='dk1'/></tcTxStyle><tcStyle><tcBdr>" + string.Concat(new[] { "left", "right", "top", "bottom", "insideH", "insideV" }.Select(e => Border(e, 12700, "lt1"))) + "</tcBdr>" + Fill("<tint val='20000'/>") + "</tcStyle></wholeTbl>"
            + $"<band1H><tcStyle>{Fill("<tint val='40000'/>")}</tcStyle></band1H><band1V><tcStyle>{Fill("<tint val='40000'/>")}</tcStyle></band1V>"
            + $"<lastCol>{White}<tcStyle>{Fill("")}</tcStyle></lastCol><firstCol>{White}<tcStyle>{Fill("")}</tcStyle></firstCol>"
            + $"<lastRow>{White}<tcStyle><tcBdr>{Border("top", 38100, "lt1")}</tcBdr>{Fill("")}</tcStyle></lastRow><firstRow>{White}<tcStyle><tcBdr>{Border("bottom", 38100, "lt1")}</tcBdr>{Fill("")}</tcStyle></firstRow></tblStyle>");
    }
}
