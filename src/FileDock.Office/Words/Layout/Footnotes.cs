using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>脚注・文末脚注の中身。</summary>
internal sealed class NoteStore
{
    private readonly WordDocument _document;
    private readonly NoteNumbers _numbers;
    private readonly Dictionary<string, XElement> _footnotes;
    private readonly Dictionary<string, XElement> _endnotes;
    private readonly Dictionary<string, List<Block>> _blocks = [];
    private readonly Dictionary<(string Id, double Width), Frame> _frames = [];

    public NoteStore(WordDocument document, NoteNumbers numbers)
    {
        (_document, _numbers) = (document, numbers);
        _footnotes = Notes("footnotes", "footnote");
        _endnotes = Notes("endnotes", "endnote");

        Dictionary<string, XElement> Notes(string part, string name)
        {
            var result = new Dictionary<string, XElement>();
            foreach (var note in document.Load(part).Children(name))
                if (note.W("id") is { } id) result.TryAdd(id, note);
            return result;
        }
    }

    private List<Block> Blocks(XElement? note, string? label, string part)
    {
        if (note is null || _document.PartOfType(part) is not { } name) return [];
        _numbers.Current = label;
        return new BodyReader(_document, _document.Scope(name), _numbers).ReadBlocks(note, BlockContext.Body);
    }

    public Frame Footnote(string id, double width)
    {
        if (_frames.TryGetValue((id, width), out var known)) return known;
        if (!_blocks.TryGetValue(id, out var blocks)) _blocks[id] = blocks = Blocks(_footnotes.GetValueOrDefault(id), _numbers.Label(id, true), "footnotes");
        return _frames[(id, width)] = FrameLayout.Create(_document, blocks, width);
    }

    /// <summary>本文と脚注の間の線。</summary>
    public Frame Separator(double width)
    {
        const string key = "separator";
        if (_frames.TryGetValue((key, width), out var known)) return known;
        var note = _footnotes.Values.FirstOrDefault(n => n.W("type") == "separator");
        return _frames[(key, width)] = FrameLayout.Create(_document, Blocks(note, null, "footnotes"), width);
    }

    /// <summary>文末脚注（文書の最後に続けて置く段落）。</summary>
    public List<Block> Endnotes()
    {
        var result = new List<Block>();
        foreach (var id in _numbers.Endnotes) result.AddRange(Blocks(_endnotes.GetValueOrDefault(id), _numbers.Label(id, false), "endnotes"));
        if (result.Count > 0) result.InsertRange(0, Blocks(_endnotes.Values.FirstOrDefault(n => n.W("type") == "separator"), null, "endnotes"));
        return result;
    }
}

/// <summary>1 つの段の下に置く脚注。</summary>
internal sealed class ColumnNotes(NoteStore store, double width) : INotes
{
    public List<string> Ids { get; private init; } = [];

    public double Height => Ids.Count == 0 ? 0 : store.Separator(width).Height + Ids.Sum(id => store.Footnote(id, width).Height);

    public double HeightFor(IReadOnlyList<string> ids)
    {
        // もう場所を取ってある脚注の分も含めた、全体の高さ
        if (ids.Count == 0 && Ids.Count == 0) return 0;
        return store.Separator(width).Height + Ids.Concat(ids).Sum(id => store.Footnote(id, width).Height);
    }

    public void Add(IReadOnlyList<string> ids) => Ids.AddRange(ids);

    public ColumnNotes Copy() => new(store, width) { Ids = [.. Ids] };

    /// <summary>段の下端 bottom に揃えて置く。</summary>
    public void Place(Frame target, double x, double bottom)
    {
        if (Ids.Count == 0) return;
        var y = bottom - Height;
        foreach (var frame in Ids.Select(id => store.Footnote(id, width)).Prepend(store.Separator(width)))
        {
            var top = y;
            target.Items.Add(new DrawnItem(top, top + frame.Height, dc => frame.Draw(dc, x, top)));
            y += frame.Height;
        }
    }
}
