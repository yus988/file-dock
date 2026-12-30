using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiruDock.Office.Tests;

/// <summary>試験用の小さな .pptx（スライド 1 枚ずつの中身だけを渡す）。</summary>
internal sealed class PptxBuilder
{
    public const string Namespaces = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";
    private const string Relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    private readonly List<string> _slides = [];
    private readonly Dictionary<string, byte[]> _extra = [];

    public string Master { get; set; } = "";
    public string Layout { get; set; } = "";
    public string TextStyles { get; set; } = "";
    public string SlideAttributes { get; set; } = "";
    public string SlideRelations { get; set; } = "";

    public PptxBuilder Slide(string shapes, string background = "")
    {
        _slides.Add($"<p:sld {Namespaces} {SlideAttributes}><p:cSld>{background}<p:spTree>{shapes}</p:spTree></p:cSld></p:sld>");
        return this;
    }

    public PptxBuilder RawSlide(string xml)
    {
        _slides.Add(xml);
        return this;
    }

    public PptxBuilder Part(string name, byte[] data)
    {
        _extra[name] = data;
        return this;
    }

    /// <summary>位置（ポイント）と塗りだけの図形。</summary>
    public static string Shape(double x, double y, double width, double height, string fill, string extra = "", string geometry = "rect", string transform = "") =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"s\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm {transform}><a:off x=\"{x * 12700}\" y=\"{y * 12700}\"/><a:ext cx=\"{width * 12700}\" cy=\"{height * 12700}\"/></a:xfrm><a:prstGeom prst=\"{geometry}\"><a:avLst/></a:prstGeom>{fill}</p:spPr>{extra}</p:sp>";

    public static string Solid(string rgb) => $"<a:solidFill><a:srgbClr val=\"{rgb}\"/></a:solidFill>";

    public string Save(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        static string Relations(string items) => $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{items}</Relationships>";
        static string Item(string id, string type, string target) => $"<Relationship Id=\"{id}\" Type=\"{Relation}{type}\" Target=\"{target}\"/>";
        Add("_rels/.rels", Relations(Item("rId1", "officeDocument", "ppt/presentation.xml")));
        Add("ppt/presentation.xml", $"<p:presentation {Namespaces}><p:sldIdLst>{string.Concat(_slides.Select((_, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 1}\"/>"))}</p:sldIdLst><p:sldSz cx=\"{720 * 12700}\" cy=\"{540 * 12700}\"/></p:presentation>");
        Add("ppt/_rels/presentation.xml.rels", Relations(string.Concat(_slides.Select((_, i) => Item($"rId{i + 1}", "slide", $"slides/slide{i + 1}.xml")))));
        for (var i = 0; i < _slides.Count; i++)
        {
            Add($"ppt/slides/slide{i + 1}.xml", _slides[i]);
            Add($"ppt/slides/_rels/slide{i + 1}.xml.rels", Relations(Item("rIdL", "slideLayout", "../slideLayouts/slideLayout1.xml") + SlideRelations));
        }
        Add("ppt/slideLayouts/slideLayout1.xml", $"<p:sldLayout {Namespaces}><p:cSld><p:spTree>{Layout}</p:spTree></p:cSld></p:sldLayout>");
        Add("ppt/slideLayouts/_rels/slideLayout1.xml.rels", Relations(Item("rId1", "slideMaster", "../slideMasters/slideMaster1.xml")));
        Add("ppt/slideMasters/slideMaster1.xml", $"<p:sldMaster {Namespaces}><p:cSld><p:spTree>{Master}</p:spTree></p:cSld><p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>{TextStyles}</p:sldMaster>");
        foreach (var (name, data) in _extra)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        return path;
    }
}

/// <summary>描いた画像の画素を見る（位置はポイント）。</summary>
internal sealed class Pixels
{
    private readonly byte[] _data;
    private readonly int _width;
    private readonly double _scale;

    public Pixels(BitmapSource image, double pageWidthInPoints)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        _width = converted.PixelWidth;
        Height = converted.PixelHeight;
        _data = new byte[_width * 4 * Height];
        converted.CopyPixels(_data, _width * 4, 0);
        _scale = _width / pageWidthInPoints;
    }

    public int Height { get; }

    public Color At(double x, double y)
    {
        var i = ((int)(y * _scale) * _width + (int)(x * _scale)) * 4;
        return Color.FromRgb(_data[i + 2], _data[i + 1], _data[i]);
    }

    /// <summary>範囲の中の、暗い画素（文字）の広がり（ポイント）。無ければ null。</summary>
    public (double Left, double Top, double Right, double Bottom)? Dark(double x, double y, double width, double height)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (var py = (int)(y * _scale); py < (int)((y + height) * _scale) && py < Height; py++)
        for (var px = (int)(x * _scale); px < (int)((x + width) * _scale) && px < _width; px++)
        {
            var i = (py * _width + px) * 4;
            if (_data[i] + _data[i + 1] + _data[i + 2] > 380) continue;
            (left, right) = (Math.Min(left, px), Math.Max(right, px + 1));
            (top, bottom) = (Math.Min(top, py), Math.Max(bottom, py + 1));
        }
        return right < left ? null : (left / _scale, top / _scale, right / _scale, bottom / _scale);
    }
}
