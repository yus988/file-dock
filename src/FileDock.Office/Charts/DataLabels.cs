using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Documents.Sheets;

namespace FileDock.Office.Charts;

/// <summary>1 つのデータ ラベル。Offset は手で動かした量（グラフの大きさに対する割合を DIP にしたもの）。</summary>
internal sealed record DataLabel(ChartText Text, string? Position, XElement? Properties, Vector Offset, double FontSize, double Angle, Brush? KeyFill);

/// <summary>データ ラベル。系列と一緒に集めておき、最後にまとめて描く（図形の下に隠れないように）。</summary>
internal sealed class DataLabels(ChartContext context)
{
    private const int MaxLabels = 1000;

    private readonly List<(DataLabel Label, Point Center, Point? Leader)> _placed = [];
    private readonly Dictionary<XElement, Dictionary<string, XElement>> _own = [];

    /// <summary>点のラベル。出さないなら null。key は凡例の印の塗り、percent は円グラフの割合（無ければ NaN）、rounded は 1% 単位に丸めたもの。</summary>
    public DataLabel? Read(ChartGroup group, ChartSeries series, int index, string category, Brush? key, double percent = double.NaN, double rounded = double.NaN)
    {
        if (_placed.Count >= MaxLabels) return null;
        // 系列に無ければ、種類全体の指定を使う
        var all = series.Xml.Child("dLbls") ?? group.Xml.Child("dLbls");
        if (all is null) return null;
        var number = (index * series.Stride).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!_own.TryGetValue(all, out var points))
        {
            points = [];
            foreach (var item in all.Children("dLbl").Take(10_000)) points.TryAdd(item.Child("idx").Attr("val") ?? "", item);
            _own[all] = points;
        }
        var own = points.GetValueOrDefault(number);
        if (own is null ? ChartReader.Flag(all, "delete", false) : ChartReader.Flag(own, "delete", false)) return null;
        XElement? First(string name) => own?.Child(name) ?? all.Child(name);
        bool Show(string name) => First(name) is not null && ChartReader.Flag(own?.Child(name) is null ? all : own, name, false);
        var parts = new List<string>();
        bool name = Show("showCatName"), share = Show("showPercent") && double.IsFinite(percent);
        var format = First("numFmt") is { } f && !XmlNames.IsTrue(f.Attr("sourceLinked")) ? f.Attr("formatCode") : null;
        if (Show("showSerName")) parts.Add(series.Name);
        if (name) parts.Add(category);
        if (Show("showVal") && double.IsFinite(series.Value(index))) parts.Add(NumberFormat.Parse(format ?? series.Format).Format(series.Value(index), context.Data.Date1904).Text);
        if (share)
        {
            var code = format is null or "General" || Show("showVal") ? "0%" : format;
            parts.Add(NumberFormat.Parse(code).Format(code == "0%" && double.IsFinite(rounded) ? rounded : percent).Text);
        }
        if (Show("showBubbleSize") && series.Sizes is { } sizes && index < sizes.Length && double.IsFinite(sizes[index])) parts.Add(NumberFormat.General.Format(sizes[index]).Text);
        var separator = First("separator")?.Value ?? (parts.Count == 2 && name && share ? "\n" : ", ");
        var style = context.TextStyle(false, 1, own, all);
        var width = context.Size.Width * 0.18;
        var text = context.RichText(own?.Child("tx")?.Child("rich"), false, 1, context.Size.Width * 0.3, all);
        if (text is null)
        {
            var plain = string.Join(separator, parts).Trim();
            if (plain.Length == 0) return null;
            text = ChartText.Create(plain, style, width);
        }
        var manual = ChartContext.Manual(own);
        var offset = manual is { } m && (m.X is not null || m.Y is not null) ? new Vector((m.X ?? 0) * context.Size.Width, (m.Y ?? 0) * context.Size.Height) : default;
        var angle = ChartContext.Rotation((own?.Child("txPr") ?? all.Child("txPr"))?.Child("bodyPr")) ?? 0;
        return new DataLabel(text, First("dLblPos").Attr("val"), First("spPr"), offset, style.Size, angle, Show("showLegendKey") ? key : null);
    }

    /// <summary>center を中心に置く。leader は、手で動かしたときの引き出し線の行き先（線を引かないなら null）。</summary>
    public void Place(DataLabel label, Point center, Point? leader = null) => _placed.Add((label, center + label.Offset, label.Offset.Length > label.FontSize * 2 ? leader : null));

    /// <summary>棒のラベル。bar は棒の範囲、direction は棒の伸びる向き。</summary>
    public void PlaceBar(DataLabel label, Rect bar, Vector direction, bool stacked)
    {
        var extent = Half(label, direction) + label.FontSize * 0.46;
        var middle = new Point(bar.X + bar.Width / 2, bar.Y + bar.Height / 2);
        var length = Math.Abs(direction.X * bar.Width + direction.Y * bar.Height) / 2;
        Place(label, (label.Position ?? (stacked ? "ctr" : "outEnd")) switch
        {
            "inEnd" => middle + direction * (length - extent),
            "inBase" => middle - direction * (length - extent),
            "ctr" => middle,
            _ => middle + direction * (length + extent),
        });
    }

    /// <summary>点のラベル。radius は印の半径。</summary>
    public void PlacePoint(DataLabel label, Point at, double radius, string fallback)
    {
        var direction = (label.Position ?? fallback) switch { "t" => new Vector(0, -1), "b" => new Vector(0, 1), "l" => new Vector(-1, 0), "ctr" => default, _ => new Vector(1, 0) };
        Place(label, direction == default ? at : at + direction * (radius + label.FontSize * 0.46 + Half(label, direction)));
    }

    /// <summary>direction の向きの、ラベルの大きさの半分。</summary>
    public static double Half(DataLabel label, Vector direction) => (Math.Abs(direction.X) * label.Text.Width + Math.Abs(direction.Y) * label.Text.Height) / 2;

    public void Draw(DrawingContext dc)
    {
        foreach (var (label, wanted, leader) in _placed)
        {
            var (text, size) = (label.Text, label.FontSize);
            // グラフの外へは出さない
            var center = new Point(Inside(wanted.X, text.Width, context.Size.Width), Inside(wanted.Y, text.Height, context.Size.Height));
            var box = new Rect(center.X - text.Width / 2 - size * 0.3, center.Y - text.Height / 2 - size * 0.1, text.Width + size * 0.6, text.Height + size * 0.2);
            if (leader is { } to && context.Pen([], context.PlainLine) is { } pen)
            {
                var from = new Point(Math.Clamp(to.X, box.X, box.Right), Math.Clamp(to.Y, box.Y, box.Bottom));
                dc.DrawLine(pen, from, to);
            }
            context.Box(dc, label.Properties, null, null, box);
            if (label.KeyFill is { } key) dc.DrawRectangle(key, null, new Rect(box.X - size * 0.6, center.Y - size * 0.275, size * 0.55, size * 0.55));
            text.DrawCentered(dc, center, label.Angle);
        }

        static double Inside(double center, double length, double limit) => length >= limit ? limit / 2 : Math.Clamp(center, length / 2, limit - length / 2);
    }
}
