using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Drawings;

/// <summary>
/// 図形を読むときの前提: どの部品（スライド・本文・ヘッダーなど）の中の図形か、そのテーマと色の読み替え、画像の番号の引き方。
/// </summary>
internal sealed class DrawingScope
{
    private readonly Lazy<Dictionary<string, (string Type, string Part)>> _relations;

    public DrawingScope(OoxmlPackage package, string part, Theme theme, ColorMap colors, ImageStore images)
    {
        Package = package;
        Part = part;
        Theme = theme;
        Colors = colors;
        Images = images;
        _relations = new Lazy<Dictionary<string, (string, string)>>(() => package.Relations(part));
    }

    public OoxmlPackage Package { get; }

    /// <summary>この部品の名前（「ppt/slides/slide1.xml」など）。</summary>
    public string Part { get; }

    public Theme Theme { get; }

    public ColorMap Colors { get; }

    public ImageStore Images { get; }

    /// <summary>グループの塗り（子の図形の grpFill が使う）と、その塗りが広がる範囲。</summary>
    public (XElement Fill, Rect Bounds)? GroupFill { get; init; }

    /// <summary>関係の番号（rId3 など）が指す部品。外部を指すもの・無いものは null。</summary>
    public string? PartOf(string? id) => id is not null && _relations.Value.TryGetValue(id, out var relation) ? relation.Part : null;

    public Color? Color(XElement? element, Color? placeholder = null) => ColorReader.Read(element, Theme, Colors, placeholder);

    public BitmapSource? Image(string? id, double width, double height) => PartOf(id) is { } part ? Images.Load(Package, part, width, height) : null;

    /// <summary>テーマの部品の名前。テーマの塗りの型にある画像は、この部品の番号で引く。</summary>
    public string? ThemePart { get; init; }

    public DrawingScope ForTheme => ThemePart is null ? this : new DrawingScope(Package, ThemePart, Theme, Colors, Images) { ThemePart = ThemePart };

    public DrawingScope WithGroupFill(XElement fill, Rect bounds) => new(Package, Part, Theme, Colors, Images) { GroupFill = (fill, bounds), ThemePart = ThemePart };
}
