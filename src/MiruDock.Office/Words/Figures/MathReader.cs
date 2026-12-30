using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Figures;

/// <summary>数式の中の場所。Level は 0 = 別行の式、1 = 文中の式・分数の中、2 = 添え字、3 = 添え字の添え字。</summary>
internal readonly record struct MathContext(CharStyle Full, int Level, int Depth)
{
    // Cambria Math の MATH テーブルの、添え字の縮小率
    public CharStyle Style => Level switch { <= 1 => Full, 2 => Full with { Size = Full.Size * 0.73 }, _ => Full with { Size = Full.Size * 0.6 } };

    public double Size => Style.Size;

    public bool IsDisplay => Level == 0;

    public MathContext Inner => this with { Level = Math.Min(3, Level + 1) };

    public MathContext Script => this with { Level = Math.Clamp(Level + 1, 2, 3) };

    public MathContext Text => this with { Level = Math.Max(1, Level) };
}

/// <summary>数式（m:oMath）を、箱の組み合わせにする。分数・添え字・根号・総和など、よく使うものだけ。</summary>
internal static class MathReader
{
    private const int MaxDepth = 60;

    /// <param name="isDisplay">式だけの段落。分数や総和を大きく組む。</param>
    public static IInlineObject Read(XElement math, CharStyle style, bool isDisplay)
    {
        var context = new MathContext(style, isDisplay ? 0 : 1, 0);
        // 別行の数式が並んでいるときは、縦に積む
        var body = math.Name.LocalName == "oMathPara" ? new MathStack([.. math.Children("oMath").Select(m => Row(m, context))], style.Size * 0.3) : (MathBox)Row(math, context);
        var alignment = math.Child("oMathParaPr").Val("jc") switch { "left" => "left", "right" => "right", _ => "center" };
        return isDisplay ? new MathDisplay(body, style, alignment) : new MathLine(body, style);
    }

    private static MathRow Row(XElement? container, MathContext context)
    {
        var boxes = new List<MathBox>();
        if (context.Depth < MaxDepth)
            foreach (var item in container?.Elements() ?? [])
                if (item.Name.LocalName == "r") boxes.AddRange(Letters(item, context));
                else if (Item(item, context with { Depth = context.Depth + 1 }) is { } box) boxes.Add(box);
        return new MathRow(Spaced(boxes, context), context.Size);
    }

    /// <summary>文字の並びを、演算子とそれ以外に分ける。</summary>
    private static IEnumerable<MathBox> Letters(XElement run, MathContext context)
    {
        var text = string.Concat(run.Children("t").Select(t => t.Value));
        var upright = run.Elements().Any(p => p.Name.LocalName == "rPr" && (p.Child("sty").W("val") is "p" or "b" || p.Child("nor") is not null));
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && MathText.KindOf(text[i]) == MathKind.Letter) continue;
            if (i > start) yield return new MathText(upright ? text[start..i] : Italic(text[start..i]), context.Style);
            if (i < text.Length) yield return new MathText(text[i] switch { '-' => "−", '*' => "∗", var c => c.ToString() }, context.Style, MathText.KindOf(text[i]));
            start = i + 1;
        }
    }

    /// <summary>演算子の前後を空ける。符号（式の頭や、ほかの演算子の後ろのもの）と、添え字の中は空けない。</summary>
    private static List<MathBox> Spaced(List<MathBox> boxes, MathContext context)
    {
        if (context.Level >= 2 || boxes.All(b => b is not MathText { Kind: not MathKind.Letter })) return boxes;
        var result = new List<MathBox>();
        for (var i = 0; i < boxes.Count; i++)
        {
            var kind = (boxes[i] as MathText)?.Kind ?? MathKind.Letter;
            var isSign = i == 0 || boxes[i - 1] is MathText { Kind: not MathKind.Letter } || i == boxes.Count - 1;
            var space = kind == MathKind.Relation ? context.Size * 5 / 18 : kind == MathKind.Operator && !isSign ? context.Size * 4 / 18 : 0;
            if (space > 0 && i > 0) result.Add(new MathSpace(space));
            result.Add(boxes[i]);
            if (space > 0 && i < boxes.Count - 1) result.Add(new MathSpace(space));
        }
        return result;
    }

    private static MathBox? Item(XElement e, MathContext context)
    {
        var (style, size) = (context.Style, context.Size);
        var properties = e.Child(e.Name.LocalName + "Pr");
        MathBox Part(string name) => Row(e.Child(name), context);
        MathBox Small(string name) => Row(e.Child(name), context.Script);
        MathBox? Unless(string flag, string name) => properties.Flag(flag) == true ? null : Small(name);
        switch (e.Name.LocalName)
        {
            case "f":
                if (properties.Val("type") == "lin") return new MathRow([Part("num"), new MathText("/", style), Part("den")], size);
                return new MathFraction(Row(e.Child("num"), context.Inner), Row(e.Child("den"), context.Inner), context, properties.Val("type") != "noBar");
            case "sSup":
                return new MathScript(Part("e"), Small("sup"), null, size);
            case "sSub":
                return new MathScript(Part("e"), null, Small("sub"), size);
            case "sSubSup":
                return new MathScript(Part("e"), Small("sup"), Small("sub"), size);
            case "sPre":
                return new MathRow([new MathScript(new MathRow([], size), Small("sup"), Small("sub"), size), Part("e")], size);
            case "rad":
                return new MathRadical(Part("e"), Unless("degHide", "deg"), style);
            case "nary":
                var letter = properties.Val("chr") ?? "∫";
                var sign = new MathSign(letter, context);
                var aside = !context.IsDisplay || (properties.Val("limLoc") is { } place ? place == "subSup" : letter is "∫" or "∬" or "∮");
                return new MathRow([aside ? new MathScript(sign, Unless("supHide", "sup"), Unless("subHide", "sub"), size) : new MathLimits(sign, Unless("supHide", "sup"), Unless("subHide", "sub"), size * 0.3), new MathSpace(size * 0.17), Part("e")], size);
            case "limLow":
                return new MathLimits(Part("e"), null, Small("lim"), size * 0.15);
            case "limUpp":
                return new MathLimits(Part("e"), Small("lim"), null, size * 0.15);
            case "d":
                var parts = new List<MathBox>();
                foreach (var inner in e.Children("e"))
                {
                    if (parts.Count > 0) parts.Add(new MathText(properties.Val("sepChr") ?? "|", style));
                    parts.Add(Row(inner, context));
                }
                return new MathFence(new MathRow(parts, size), properties.Val("begChr") ?? "(", properties.Val("endChr") ?? ")", style);
            case "func":
                return new MathRow([Part("fName"), new MathSpace(size * 0.17), Part("e")], size);
            case "acc":
                var mark = properties.Val("chr") switch { null or "\u0302" => "ˆ", "\u0303" => "˜", "\u0304" or "\u0305" => "¯", "\u20D7" => "→", "\u0307" => "˙", var other => other };
                return new MathLimits(Part("e"), new MathText(mark, style), null, size * 0.08);
            case "bar":
                return new MathBar(Part("e"), properties.Val("pos") == "top", style);
            case "m":
                return new MathMatrix([.. e.Children("mr").Select(r => (IReadOnlyList<MathBox>)[.. r.Children("e").Select(c => Row(c, context.Text))])], size);
            case "eqArr":
                return new MathStack([.. e.Children("e").Select(c => Row(c, context.Text))], size * 0.35);
            case "box" or "borderBox" or "groupChr" or "phant":
                return Part("e");
            case "oMath" or "ins" or "hyperlink" or "smartTag":
                return Row(e, context);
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
        _ => c.ToString(),
    }));
}
