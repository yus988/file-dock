using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FileDock.App.Docking;

namespace FileDock.App.Workspace;

/// <summary>
/// 既定レイアウト（DESIGN 4.1）: 横並びの分割で、左列（幅 20%）= 縦並びの分割（クイックアクセス 60% / タグ 40%）、中央 = フォルダタブのグループ、右 = プレビュー（幅 28%）。
/// パネルの Id は固定（workspace.json の復元で中身を結びつける）。
/// </summary>
internal static class DefaultLayout
{
    public const string QuickAccessId = "FileDock.Panel.QuickAccess";
    public const string TagsId = "FileDock.Panel.Tags";

    public const string QuickAccessTitle = "クイックアクセス";
    public const string TagsTitle = "タグ";

    public const double SideColumnRatio = 0.2;

    /// <summary>既定の木と、フォルダタブを入れるグループ（空）。</summary>
    public static (DockLayout Layout, DockGroup DocumentGroup) Build(DockItem quickAccess, DockItem tags)
    {
        var quickGroup = new DockGroup();
        DockOperations.AddTab(quickGroup, quickAccess);
        var tagsGroup = new DockGroup();
        DockOperations.AddTab(tagsGroup, tags);
        var side = new DockSplit(DockOrientation.Vertical);
        side.Add(quickGroup, 0.6);
        side.Add(tagsGroup, 0.4);

        var documents = new DockGroup();
        var root = new DockSplit(DockOrientation.Horizontal);
        root.Add(side, SideColumnRatio);
        root.Add(documents, 1 - SideColumnRatio);
        return (new DockLayout(root), documents);
    }

    /// <summary>パネルのタブ（中身は同じインスタンスをずっと使う）。iconBrush はアイコンの色（テーマの PanelIconBrush）。</summary>
    public static DockItem CreatePanelItem(string id, object content, Brush iconBrush) => new(id, DockItemKind.Panel, content)
    {
        Title = id == TagsId ? TagsTitle : QuickAccessTitle,
        ToolTip = id == TagsId ? TagsTitle : QuickAccessTitle,
        Icon = PanelIcon(id, iconBrush),
    };

    /// <summary>パネルのタブのアイコン（テーマが変わったら作り直す）。</summary>
    public static ImageSource PanelIcon(string id, Brush brush) => GlyphIcon(brush, id switch
    {
        TagsId => "",
        PreviewId => "",
        _ => "",
    });

    // ---- プレビュー パネル（DESIGN 4.14） ----

    public const string PreviewId = "FileDock.Panel.Preview";
    public const string PreviewTitle = "プレビュー";

    /// <summary>既定レイアウトでのプレビューの幅（ルートに対する比率）。</summary>
    public const double PreviewRatio = 0.28;

    /// <summary>既定の木のルート（横並び）の右端にプレビューのグループを足す。幅はフォルダのグループから取る（左の列の幅は変えない）。</summary>
    public static void AddPreview(DockLayout layout, DockItem preview)
    {
        var group = new DockGroup();
        DockOperations.AddTab(group, preview);
        if (layout.Root is DockSplit { Orientation: DockOrientation.Horizontal } root && root.Children.Count > 0)
        {
            var last = root.ChildList.Count - 1;
            root.RatioList[last] = Math.Max(0.1, root.RatioList[last] - PreviewRatio);
            root.Add(group, PreviewRatio);
            root.Normalize();
            return;
        }
        DockOperations.SplitRoot(layout, preview, DockSide.Right, PreviewRatio);
    }

    public static DockItem CreatePreviewItem(object content, Brush iconBrush) => new(PreviewId, DockItemKind.Panel, content)
    {
        Title = PreviewTitle,
        ToolTip = $"{PreviewTitle}（Alt+P）",
        Icon = PanelIcon(PreviewId, iconBrush),
    };

    /// <summary>Segoe Fluent Icons の字形を 16px のアイコンにする（パネルのタブ用）。</summary>
    private static ImageSource GlyphIcon(Brush brush, string glyph)
    {
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12, Brushes.Black, 1.0);
        var geometry = text.BuildGeometry(new Point((16 - text.Width) / 2, (16 - text.Height) / 2));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(brush, null, geometry));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
