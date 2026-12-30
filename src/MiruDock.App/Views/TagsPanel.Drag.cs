using System.Windows;
using MiruDock.App.Workspace;

namespace MiruDock.App.Views;

/// <summary>タグの項目のドラッグで、そのタグのタブを離した場所に開く（DESIGN 4.1「パネル項目のドラッグで開く」）。</summary>
public partial class TagsPanel
{
    private void AttachItemDrag()
    {
        if (_tabs is IPanelItemDragHost host) host.AttachPanelItemDrag(TagList, PayloadOf);
    }

    private static PanelItemPayload? PayloadOf(DependencyObject source)
    {
        var context = source switch
        {
            FrameworkElement fe => fe.DataContext,
            FrameworkContentElement fce => fce.DataContext,
            _ => null,
        };
        return context is TagRowItem row ? new PanelItemPayload(row.Name, null, TagId: row.Id) : null;
    }
}
