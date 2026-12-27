using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Office.Drawings;

namespace FileDock.Office.Words.Formats;

/// <summary>罫線 1 本。Width は全体の太さ（二重線などは、間も含む）。None は「線なし」の指定。</summary>
internal sealed record BorderLine(string Kind, double Line, double Space, Color? Color)
{
    public static BorderLine None { get; } = new("nil", 0, 0, null);

    public bool IsVisible => Kind is not ("nil" or "none") && Line > 0;

    public double Width => !IsVisible ? 0 : Kind switch
    {
        "double" => Line * 3,
        "triple" => Line * 5,
        "thinThickSmallGap" or "thickThinSmallGap" => Line + Units.Point(1.5),
        "thinThickMediumGap" or "thickThinMediumGap" or "thinThickLargeGap" or "thickThinLargeGap" => Line * 2,
        "thinThickThinMediumGap" or "wave" or "doubleWave" => Line * 3,
        "thinThickThinSmallGap" or "thinThickThinLargeGap" => Line + Units.Point(3),
        _ => Line,
    };

    public static BorderLine? Read(XElement? element, WordColors colors)
    {
        if (element is null) return null;
        var kind = element.W("val") ?? "none";
        if (kind is "nil" or "none") return None;
        // sz は 1/8 ポイント（絵の飾り罫はポイント）。0 は「いちばん細い線」
        var size = Math.Clamp(element.Int("sz") ?? 4, 0, 255);
        var line = Units.Point(Math.Max(size, 2) / 8.0);
        return new BorderLine(kind, line, Units.Point(Math.Clamp(element.Int("space") ?? 0, 0, 100)), colors.Read(element, "color"));
    }

    /// <summary>同じ場所の 2 本から、出す方（太い方。同じなら暗い方）。</summary>
    public static BorderLine? Stronger(BorderLine? a, BorderLine? b)
    {
        if (a is not { IsVisible: true }) return b is { IsVisible: true } ? b : a ?? b;
        if (b is not { IsVisible: true }) return a;
        if (Math.Abs(a.Width - b.Width) > 0.01) return a.Width > b.Width ? a : b;
        return Weight(a) <= Weight(b) ? a : b;

        static int Weight(BorderLine line) => line.Color is { } c ? c.R + c.B + 2 * c.G : 0;
    }

    /// <summary>area は線が占める細長い範囲（横線なら高さ、縦線なら幅が Width）。</summary>
    public void Draw(DrawingContext dc, Rect area, bool horizontal)
    {
        if (!IsVisible || area.Width <= 0 || area.Height <= 0) return;
        var brush = ColorReader.Brush(Color ?? Colors.Black);
        switch (Kind)
        {
            case "double" or "triple":
                var count = Kind == "double" ? 2 : 3;
                for (var i = 0; i < count; i++) Strip(i * 2 * Line, Line);
                break;
            case "thinThickSmallGap" or "thinThickMediumGap" or "thinThickLargeGap":
                Strip(0, Units.Point(0.75));
                Strip(Width - Line * 0.75, Line * 0.75);
                break;
            case "thickThinSmallGap" or "thickThinMediumGap" or "thickThinLargeGap":
                Strip(0, Line * 0.75);
                Strip(Width - Units.Point(0.75), Units.Point(0.75));
                break;
            case "thinThickThinMediumGap":
                Strip(0, Line / 2);
                Strip(Line, Line);
                Strip(Line * 2.5, Line / 2);
                break;
            case "thinThickThinSmallGap" or "thinThickThinLargeGap":
                Strip(0, Units.Point(0.75));
                Strip(Units.Point(1.5), Line);
                Strip(Width - Units.Point(0.75), Units.Point(0.75));
                break;
            case "wave" or "doubleWave":
                Wave();
                break;
            default:
                if (Dashes() is not { } dashes)
                {
                    Strip(0, Width);
                    break;
                }
                var pen = new Pen(brush, Line) { DashStyle = new DashStyle(dashes, 0), DashCap = PenLineCap.Flat };
                pen.Freeze();
                if (horizontal) dc.DrawLine(pen, new Point(area.X, area.Y + area.Height / 2), new Point(area.Right, area.Y + area.Height / 2));
                else dc.DrawLine(pen, new Point(area.X + area.Width / 2, area.Y), new Point(area.X + area.Width / 2, area.Bottom));
                break;
        }

        void Strip(double offset, double thickness) =>
            dc.DrawRectangle(brush, null, horizontal ? new Rect(area.X, area.Y + offset, area.Width, thickness) : new Rect(area.X + offset, area.Y, thickness, area.Height));

        void Wave()
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                const double step = 2.5;
                var length = Math.Min(20_000, horizontal ? area.Width : area.Height);
                g.BeginFigure(area.TopLeft, false, false);
                var up = false;
                for (var x = step; x < length; x += step, up = !up)
                    g.LineTo(horizontal ? new Point(area.X + x, area.Y + (up ? 0 : step)) : new Point(area.X + (up ? 0 : step), area.Y + x), true, true);
            }
            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(brush, Math.Min(Line, 1)), geometry);
        }
    }

    // 長さの割合は Word の PDF から
    private double[]? Dashes() => Kind switch
    {
        "dotted" => [1, 1],
        "dashed" => [3, 1],
        "dashSmallGap" => [4, 1.5],
        "dotDash" => [3, 1, 1, 1],
        "dotDotDash" => [3, 1, 1, 1, 1, 1],
        "dashDotStroked" => [4, 2],
        _ => null,
    };
}

/// <summary>四辺（と、内側の横・縦）の罫線。null は「書いていない」。</summary>
internal sealed record Borders(BorderLine? Top = null, BorderLine? Left = null, BorderLine? Bottom = null, BorderLine? Right = null, BorderLine? InsideH = null, BorderLine? InsideV = null)
{
    public static Borders Empty { get; } = new();

    public static Borders? Read(XElement? element, WordColors colors)
    {
        if (element is null) return null;
        BorderLine? top = null, left = null, bottom = null, right = null, horizontal = null, vertical = null;
        foreach (var item in element.Elements())
        {
            var line = BorderLine.Read(item, colors);
            switch (item.Name.LocalName)
            {
                case "top": top = line; break;
                case "left" or "start": left = line; break;
                case "bottom": bottom = line; break;
                case "right" or "end": right = line; break;
                case "insideH" or "between": horizontal = line; break;
                case "insideV" or "bar": vertical = line; break;
            }
        }
        return new Borders(top, left, bottom, right, horizontal, vertical);
    }

    /// <summary>upper に書いてあるものを優先して重ねる。</summary>
    public static Borders? Over(Borders? lower, Borders? upper)
    {
        if (lower is null || upper is null) return upper ?? lower;
        return new Borders(upper.Top ?? lower.Top, upper.Left ?? lower.Left, upper.Bottom ?? lower.Bottom, upper.Right ?? lower.Right, upper.InsideH ?? lower.InsideH, upper.InsideV ?? lower.InsideV);
    }
}
