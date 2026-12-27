using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;
using FileDock.Office.Words.Figures;
using FileDock.Office.Words.Formats;

namespace FileDock.Office.Words.Reading;

/// <summary>段落の中の文字・フィールド・図を読む部分。</summary>
internal sealed partial class BodyReader
{
    /// <summary>改ページ・段の区切りの印（BreakInline の Kind）。</summary>
    public const int PageBreak = 1;
    public const int ColumnBreak = 2;

    private sealed record RunState(ParagraphBlock Paragraph, RunFormat Style, bool OnDark, int Depth)
    {
        public List<Inline> Target { get; init; } = Paragraph.Inlines;
    }

    /// <summary>読んでいる途中のフィールド。段落をまたぐこと（目次など）がある。</summary>
    private sealed class Field
    {
        public StringBuilder Code { get; } = new();
        public bool InResult { get; set; }
        public FieldTag? Tag { get; set; }
        public bool Emitted { get; set; }

        /// <summary>命令の中に入れ子になった STYLEREF。</summary>
        public FieldTag? Inner { get; set; }
    }

    private const int MaxFields = 200;

    private readonly Stack<Field> _fields = new();

    private void ReadInlines(XElement container, RunState state, int depth = 0)
    {
        if (depth > MaxDepth) return;
        foreach (var item in container.Elements())
        {
            switch (item.Name.LocalName)
            {
                case "r":
                    ReadRun(item, state);
                    break;
                case "hyperlink" or "smartTag" or "customXml" or "ins" or "moveTo" or "dir" or "bdo":
                    ReadInlines(item, state, depth + 1);
                    break;
                case "sdt" when item.Child("sdtContent") is { } content:
                    ReadInlines(content, state, depth + 1);
                    break;
                case "fldSimple":
                    var field = new Field { InResult = true, Tag = ReadFieldCode(item.W("instr") ?? "") };
                    _fields.Push(field);
                    ReadInlines(item, state, depth + 1);
                    if (field is { Tag: not null and not { Kind: FieldKind.StyleText }, Emitted: false } && IsVisible) EmitField(field, state, _styles.ToCharStyle(Resolve(state.Style, null), state.OnDark));
                    // 中のフィールドが閉じられていなくても、自分の分までを確実に外す
                    while (_fields.TryPop(out var top) && !ReferenceEquals(top, field)) { }
                    break;
                case "oMath" or "oMathPara":
                    if (IsVisible) AddMath(item, state);
                    break;
            }
        }
    }

    /// <summary>フィールドの命令の中ではない。</summary>
    private bool IsVisible => _fields.All(f => f.InResult);

    private void ReadRun(XElement run, RunState state)
    {
        var format = Resolve(state.Style, run.Child("rPr"));
        CharStyle? cached = null;
        CharStyle Style() => cached ??= _styles.ToCharStyle(format, state.OnDark);
        var border = format.Border is { IsVisible: true } visible ? visible : null;
        var decoration = border is not null || format.Emphasis is not (null or "none") ? new RunDecoration(border, format.Emphasis is "none" ? null : format.Emphasis) : null;

        foreach (var item in run.Elements())
        {
            var name = item.Name.LocalName;
            switch (name)
            {
                case "fldChar":
                    ReadFieldCharacter(item, state, Style());
                    continue;
                case "instrText":
                    if (_fields.TryPeek(out var open) && !open.InResult && open.Code.Length < 10_000) open.Code.Append(item.Value);
                    continue;
                case "rPr" or "delText" or "delInstrText":
                    continue;
            }
            if (!IsVisible || format.Hidden == true) continue;
            if (_fields.FirstOrDefault(f => f.Tag is not null) is { } numbered)
            {
                // ページ番号などは、ファイルに残っている古い値の代わりに、計算した値を 1 つだけ出す
                if (!numbered.Emitted && name is "t" or "sym") EmitField(numbered, state, Style(), item.Value);
                continue;
            }
            switch (name)
            {
                case "t":
                    AddText(state, item.Value, Style(), decoration);
                    break;
                case "tab":
                    state.Target.Add(new TabInline(Style()));
                    break;
                case "ptab":
                    // ページの幅から決まるタブ。位置は、行を組むときに決める
                    (state.Paragraph.PositionTabs ??= []).Add(item.W("alignment") switch { "center" => TabAlignment.Center, "right" => TabAlignment.Right, _ => TabAlignment.Left });
                    state.Target.Add(new TabInline(Style()));
                    break;
                case "br":
                    state.Target.Add(new BreakInline(Style(), item.W("type") switch { "page" => PageBreak, "column" => ColumnBreak, _ => 0 }));
                    break;
                case "cr":
                    state.Target.Add(new BreakInline(Style()));
                    break;
                case "noBreakHyphen":
                    AddText(state, "\u2011", Style(), decoration);
                    break;
                case "sym":
                    if (int.TryParse(item.W("char"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var c) && c is > 0x1F and < 0xFFFE and not (>= 0xD800 and < 0xE000))
                    {
                        var font = item.W("font");
                        AddText(state, ((char)c).ToString(), font is null ? Style() : Style() with { Latin = font, EastAsian = font, Symbol = font }, decoration);
                    }
                    break;
                case "pgNum":
                    EmitField(new Field { Tag = new FieldTag(FieldKind.Page, null) }, state, Style());
                    break;
                case "footnoteReference" or "endnoteReference":
                    AddNoteReference(item, state, Style(), name == "footnoteReference");
                    break;
                case "footnoteRef" or "endnoteRef":
                    if (notes?.Current is { } current) AddText(state, current, Style() with { NoAutoSpace = true }, decoration);
                    break;
                case "separator" or "continuationSeparator":
                    state.Target.Add(new ObjectInline(new NoteSeparator(), Style()));
                    break;
                case "drawing":
                    AddFigures(new DrawingReader(this).Read(item), state, Style());
                    break;
                case "pict" or "object":
                    AddFigures(new VmlReader(this).Read(item), state, Style());
                    break;
                case "ruby":
                    AddRuby(item, state);
                    break;
            }
        }
    }

    private static void AddText(RunState state, string text, CharStyle style, RunDecoration? decoration)
    {
        if (text.Length == 0) return;
        // 文字の中の改行は、空白として扱われる
        if (text.AsSpan().IndexOfAny('\r', '\n') >= 0) text = text.Replace("\r", "").Replace('\n', ' ');
        var target = state.Target;
        // 細かく分かれた同じ書式の文字は、つないでおく
        if (target.Count > 0 && target[^1] is TextInline { Tag: null } last && decoration is null && ReferenceEquals(last.Style, style) && last.Text.Length < 2000) target[^1] = last with { Text = last.Text + text };
        else target.Add(new TextInline(text, style) { Tag = decoration });
    }

    // ---- フィールド ----

    private void ReadFieldCharacter(XElement item, RunState state, CharStyle style)
    {
        switch (item.W("fldCharType"))
        {
            case "begin":
                if (_fields.Count >= MaxFields) return;
                var visible = IsVisible;
                _fields.Push(new Field());
                if (visible && item.Child("ffData")?.Child("checkBox") is { } box) AddText(state, (box.Flag("checked") ?? box.Flag("default")) == true ? "☒" : "☐", style, null);
                break;
            case "separate":
                if (!_fields.TryPeek(out var field)) return;
                field.InResult = true;
                // ヘッダーの見出しは、「見出しがあるときだけ出す」という IF に包まれていることが多い
                field.Tag = ReadFieldCode(field.Code.ToString()) ?? (field.Code.ToString().TrimStart().StartsWith("IF", StringComparison.OrdinalIgnoreCase) ? field.Inner : null);
                break;
            case "end":
                if (!_fields.TryPeek(out var ended)) return;
                if (!ended.InResult) ended.Tag = ReadFieldCode(ended.Code.ToString());
                ended.InResult = true;
                if (ended is { Tag: not null and not { Kind: FieldKind.StyleText }, Emitted: false } && IsVisible) EmitField(ended, state, style);
                _fields.Pop();
                if (ended.Tag?.Kind == FieldKind.StyleText && _fields.TryPeek(out var outer) && !outer.InResult) outer.Inner = ended.Tag;
                break;
        }
    }

    private static void EmitField(Field field, RunState state, CharStyle style, string text = "1")
    {
        field.Emitted = true;
        state.Paragraph.HasFields = true;
        state.Target.Add(new TextInline(text, style) { Tag = field.Tag });
    }

    /// <summary>自分で計算するフィールドなら、その種類。ほかは null（ファイルに残っている結果を出す）。</summary>
    private static FieldTag? ReadFieldCode(string code)
    {
        var words = code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        FieldKind? kind = words.FirstOrDefault()?.ToUpperInvariant() switch { "PAGE" => FieldKind.Page, "NUMPAGES" => FieldKind.PageCount, "SECTIONPAGES" => FieldKind.SectionPages, "SECTION" => FieldKind.Section, _ => null };
        if (Regex.Match(code, "^\\s*STYLEREF\\s+(?:[\"“”]([^\"“”]+)[\"“”]|(\\S+))", RegexOptions.IgnoreCase) is { Success: true } reference)
            return new FieldTag(FieldKind.StyleText, null) { Style = (reference.Groups[1].Value + reference.Groups[2].Value).Trim(), TakesLast = code.Contains(@"\l", StringComparison.Ordinal) };
        if (kind is null) return null;
        var picture = Regex.Match(code, "\\\\#\\s*\"?(0[0#]*)");
        var index = Array.IndexOf(words, @"\*");
        var name = index >= 0 && index + 1 < words.Length ? words[index + 1] : "";
        var format = name switch
        {
            "roman" => "lowerRoman",
            "ROMAN" or "Roman" => "upperRoman",
            "alphabetic" => "lowerLetter",
            "ALPHABETIC" or "Alphabetic" => "upperLetter",
            _ => name.ToUpperInvariant() switch { "ARABIC" => "decimal", "DBCHAR" => "decimalFullWidth", "DBNUM1" => "japaneseCounting", "CIRCLENUM" => "decimalEnclosedCircle", "ARABICDASH" => "numberInDash", "ORDINAL" => "ordinal", _ => null },
        };
        return new FieldTag(kind.Value, format) { Digits = Math.Min(20, picture.Groups[1].Length) };
    }

    // ---- 図・脚注・ルビ・数式 ----

    /// <summary>figures の中身は、文字と一緒に流れるもの（IInlineObject）か、浮いているもの（FloatingFigure）。</summary>
    private static void AddFigures(IEnumerable<object> figures, RunState state, CharStyle style)
    {
        foreach (var item in figures)
            state.Target.Add(item is IInlineObject inline ? new ObjectInline(inline, style) : new AnchorInline(style) { Tag = item });
    }

    private void AddNoteReference(XElement item, RunState state, CharStyle style, bool footnote)
    {
        if (item.W("id") is not { } id || notes is null) return;
        var label = notes.Next(id, footnote);
        if (item.W("customMarkFollows") is not { } custom || WordXml.IsOff(custom)) AddText(state, label, style with { NoAutoSpace = true }, null);
        if (footnote) state.Target.Add(new AnchorInline(style) { Tag = new NoteReference(id) });
    }

    private void AddRuby(XElement ruby, RunState state)
    {
        List<Inline> Read(string name)
        {
            var target = new List<Inline>();
            if (ruby.Child(name) is { } content && state.Depth < MaxDepth) ReadInlines(content, state with { Target = target, Depth = state.Depth + 1 });
            return target;
        }
        var below = Read("rubyBase");
        if (below.Count == 0) return;
        var properties = ruby.Child("rubyPr");
        state.Target.Add(new ObjectInline(new RubyObject(below, Read("rt"), Units.Point((properties?.Child("hpsRaise").Int("val") ?? 0) / 2.0), properties.Val("rubyAlign")), below[0].Style));
    }

    private void AddMath(XElement math, RunState state)
    {
        var format = Resolve(state.Style, math.Descendants().FirstOrDefault(e => e.Name.LocalName == "rPr" && e.Child("rFonts") is not null));
        var style = _styles.ToCharStyle(format with { Ascii = "Cambria Math", Italic = false, Bold = false }, state.OnDark);
        var isAlone = math.Name.LocalName == "oMathPara" || math.Ancestors().FirstOrDefault(e => e.Name.LocalName == "p") is { } p && p.Descendants().All(e => e.Name.LocalName is not ("t" or "drawing" or "pict" or "tab" or "object") || e.Ancestors().Contains(math));
        state.Target.Add(new ObjectInline(MathReader.Read(math, style, isAlone), style));
    }
}
