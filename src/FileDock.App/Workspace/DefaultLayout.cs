using System.Windows;
using System.Windows.Controls;
using AvalonDock.Layout;

namespace FileDock.App.Workspace;

/// <summary>
/// 既定レイアウト（DESIGN 4.1）: 左に「クイックアクセス」（上）と「タグ」（下）、右に文書領域。
/// パネルの ContentId は固定（layout.xml の復元で中身を結びつける）。
/// </summary>
internal static class DefaultLayout
{
    public const string QuickAccessId = "FileDock.Panel.QuickAccess";
    public const string TagsId = "FileDock.Panel.Tags";

    public const string QuickAccessTitle = "クイックアクセス";
    public const string TagsTitle = "タグ";

    public static (LayoutRoot Root, LayoutDocumentPane DocumentPane) Build(object quickAccess, object tags)
    {
        var documentPane = new LayoutDocumentPane();
        var root = new LayoutRoot();
        var panel = new LayoutPanel { Orientation = Orientation.Horizontal };

        var side = new LayoutAnchorablePaneGroup
        {
            Orientation = Orientation.Vertical,
            DockWidth = new GridLength(230),
            DockMinWidth = 140,
        };
        var quickPane = new LayoutAnchorablePane(CreateAnchorable(QuickAccessId, QuickAccessTitle, quickAccess))
        {
            DockHeight = new GridLength(1.5, GridUnitType.Star),
        };
        var tagsPane = new LayoutAnchorablePane(CreateAnchorable(TagsId, TagsTitle, tags))
        {
            DockHeight = new GridLength(1, GridUnitType.Star),
        };
        side.Children.Add(quickPane);
        side.Children.Add(tagsPane);

        panel.Children.Add(side);
        panel.Children.Add(new LayoutDocumentPaneGroup(documentPane));
        root.RootPanel = panel;
        return (root, documentPane);
    }

    public static LayoutAnchorable CreateAnchorable(string id, string title, object content) => new()
    {
        ContentId = id,
        Title = title,
        Content = content,
        CanClose = false,
        CanHide = true,
        AutoHideWidth = 230,
        FloatingWidth = 260,
        FloatingHeight = 420,
    };

    public static string TitleOf(string id) => id == TagsId ? TagsTitle : QuickAccessTitle;
}
