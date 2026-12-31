using System.Windows;
using System.Windows.Controls;
using MiruDock.App.Workspace;

namespace MiruDock.App.Views;

/// <summary>項目のドラッグで新しいタブとして開く（DESIGN 4.1「パネル項目のドラッグで開く」）。ファイルとしてのドラッグにはしない。</summary>
public partial class QuickAccessPanel
{
    private void AttachItemDrag()
    {
        if (_tabs is not IPanelItemDragHost host) return;
        foreach (var list in new ItemsControl[] { QuickList, FavoriteList, DriveList }) host.AttachPanelItemDrag(list, PayloadOf);
    }

    private static PanelItemPayload? PayloadOf(DependencyObject source)
    {
        var context = source switch
        {
            FrameworkElement fe => fe.DataContext,
            FrameworkContentElement fce => fce.DataContext,
            _ => null,
        };
        return context is LocationItem item ? PayloadOf(item) : null;
    }

    private static PanelItemPayload PayloadOf(LocationItem item) => new(item.Name, item.Icon, FolderPath: item.Path);

    /// <summary>キャプチャ用: 区分（quick / favorites / drives）の index 番目（0 始まり）の項目。</summary>
    internal PanelItemPayload? PayloadAt(string section, int index) => RowAt(section, index) is { } row ? PayloadOf(row) : null;

    /// <summary>キャプチャ用: 区分の index 番目の行の右クリックのメニュー（表示はしない）。</summary>
    internal ContextMenu? MenuAt(string section, int index) => RowAt(section, index) is { } row ? BuildRowMenu(row) : null;

    private LocationItem? RowAt(string section, int index)
    {
        var list = section switch
        {
            QuickSectionKey => _quick,
            FavoritesSectionKey => _favorites,
            DrivesSectionKey => _drives,
            _ => null,
        };
        return list is not null && index >= 0 && index < list.Count ? list[index] : null;
    }

    /// <summary>キャプチャ用: 非同期の読み込み（ピン留め・ドライブ）が済んだか。</summary>
    internal bool IsSectionLoaded(string section) => section switch
    {
        QuickSectionKey => _quickSignature is not null,
        DrivesSectionKey => _driveSignature.Length > 0,
        _ => true,
    };
}
