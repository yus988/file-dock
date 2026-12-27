using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;

namespace FileDock.Office.Words.Figures;

/// <summary>数式（m:oMath）を、箱の組み合わせにする。分数・添え字・根号・総和など、よく使うものだけ。</summary>
internal static class MathReader
{
    private const int MaxDepth = 60;

    public static IInlineObject Read(XElement math, CharStyle style)
    {
        // 別行の数式が並んでいるときは、縦に積む
        if (math.Name.LocalName == "oMathPara") return new MathStack([.. math.Children("oMath").Select(m => Row(m, style, 0))], style.Size * 0.3);
        return Row(math, style, 0);
    }

    private static MathRow Row(XElement? container, CharStyle style, int depth)
    {
        var boxes = new List<MathBox>();
        if (depth < MaxDepth)
            foreach (var item in container?.Elements() ?? [])
                if (Item(item, style, depth + 1) is { } box) boxes.Add(box);
        return new MathRow(boxes, style.Size);
    }

    private static MathBox? Item(XElement e, CharStyle style, int depth)
    {
        var small = style with { Size = Math.Max(5, style.Size * 0.72) };
        var properties = e.Child(e.Name.LocalName + "Pr");
        MathBox Part(string name, CharStyle? s = null) => Row(e.Child(name), s ?? style, depth);
        MathBox? Unless(string flag, string name) => properties.Flag(flag) == true ? null : Part(name, small);
        switch (e.Name.LocalName)
        {
            case "r":
                var text = string.Concat(e.Children("t").Select(t => t.Value));
                var upright = e.Elements().Any(p => p.Name.LocalName == "rPr" && (p.Child("sty").W("val") is "p" or "b" || p.Child("nor") is not null));
                return text.Length == 0 ? null : new MathText(upright ? text : Italic(text), style);
            case "f":
                return properties.Val("type") == "lin" ? new MathRow([Part("num"), new MathText("/", style), Part("den")], style.Size) : new MathFraction(Part("num"), Part("den"), style, properties.Val("type") != "noBar");
            case "sSup":
                return new MathScript(Part("e"), Part("sup", small), null, style.Size);
            case "sSub":
                return new MathScript(Part("e"), null, Part("sub", small), style.Size);
            case "sSubSup":
                return new MathScript(Part("e"), Part("sup", small), Part("sub", small), style.Size);
            case "sPre":
                return new MathRow([new MathScript(new MathRow([], style.Size), Part("sup", small), Part("sub", small), style.Size), Part("e")], style.Size);
            case "rad":
                return new MathRadical(Part("e"), Unless("degHide", "deg"), style);
            case "nary":
                var letter = properties.Val("chr") ?? "∫";
                var sign = new MathText(letter, style with { Size = style.Size * 1.5 });
                var aside = properties.Val("limLoc") is { } place ? place == "subSup" : letter is "∫" or "∬" or "∮";
                return new MathRow([aside ? new MathScript(sign, Unless("supHide", "sup"), Unless("subHide", "sub"), style.Size * 1.5) : new MathLimits(sign, Unless("supHide", "sup"), Unless("subHide", "sub")), Part("e")], style.Size);
            case "limLow":
                return new MathLimits(Part("e"), null, Part("lim", small));
            case "limUpp":
                return new MathLimits(Part("e"), Part("lim", small), null);
            case "d":
                var parts = new List<MathBox>();
                foreach (var inner in e.Children("e"))
                {
                    if (parts.Count > 0) parts.Add(new MathText(properties.Val("sepChr") ?? "|", style));
                    parts.Add(Row(inner, style, depth));
                }
                return new MathFence(new MathRow(parts, style.Size), properties.Val("begChr") ?? "(", properties.Val("endChr") ?? ")", style);
            case "func":
                return new MathRow([Part("fName"), new MathSpace(style.Size * 0.15), Part("e")], style.Size);
            case "acc":
                var mark = properties.Val("chr") switch { null or "\u0302" => "ˆ", "\u0303" => "˜", "\u0304" or "\u0305" => "¯", "\u20D7" => "→", "\u0307" => "˙", var other => other };
                return new MathLimits(Part("e"), new MathText(mark, style), null, -style.Size * 0.6);
            case "bar":
                return new MathBar(Part("e"), properties.Val("pos") == "top", style);
            case "m":
                return new MathMatrix([.. e.Children("mr").Select(r => (IReadOnlyList<MathBox>)[.. r.Children("e").Select(c => Row(c, style, depth))])], style.Size);
            case "eqArr":
                return new MathStack([.. e.Children("e").Select(c => Row(c, style, depth))], style.Size * 0.25);
            case "box" or "borderBox" or "groupChr" or "phant":
                return Part("e");
            case "oMath" or "ins" or "hyperlink" or "smartTag":
                return Row(e, style, depth);
            case "sdt":
                return Part("sdtContent");
            default:
                return null;
        }
    }

    /// <summary>変数は斜体にする（Unicode の数式用の斜体の文字に置き換える）。</summary>
    private static string Italic(string text) => string.Concat(text.Select(c => c switch
    {
        'h' => "ℎ",
        >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D44E + c - 'a'),
        >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D434 + c - 'A'),
        >= 'α' and <= 'ω' => char.ConvertFromUtf32(0x1D6FC + c - 'α'),
        '-' => "−",
        _ => c.ToString(),
    }));
}
