using System.Windows;
using System.Windows.Media;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Workspace;

/// <summary>パネルの 1 項目（フォルダかタグ）。ドラッグで新しいタブとして開く（DESIGN 4.1）。</summary>
public sealed record PanelItemPayload(string Title, ImageSource? Icon, string? FolderPath = null, long? TagId = null);

/// <summary>パネルの一覧の項目をドラッグで開けるようにする窓口（TabManager が実装）。</summary>
public interface IPanelItemDragHost
{
    /// <summary>
    /// container（パネルの一覧）の項目のドラッグを、タブのドラッグと同じ行き先判定・プレビューで扱い、離した場所に新しいタブとして開く。
    /// payloadOf は押した要素から項目を求める（項目でなければ null）。1 つの container に 1 回だけ呼ぶ。
    /// </summary>
    void AttachPanelItemDrag(UIElement container, Func<DependencyObject, PanelItemPayload?> payloadOf);
}

/// <summary>
/// パネル項目のドラッグで開く（DESIGN 4.1）。
/// タグは、そのタグのタブが既に開いていればそのタブを行き先へ移す（タグのタブは 1 つだけにする方針。クリックで開いたときと同じ）。
/// フォルダも、設定 ReuseOpenFolderTab がオンで同じフォルダのタブが開いていれば、タグと同じくそのタブを移す（DESIGN 4.10）。
/// </summary>
public sealed partial class TabManager : IPanelItemDragHost
{
    public void AttachPanelItemDrag(UIElement container, Func<DependencyObject, PanelItemPayload?> payloadOf) =>
        _dock.Drag.AttachExternalSource(container, source => payloadOf(source) is { } p ? CreateExternalPayload(p) : null);

    private FolderView? FindTagView(long tagId) =>
        _views.FirstOrDefault(v => v.ViewModel.Source is TagItemSource t && t.TagId == tagId);

    private FolderView? ReusableFolderTab(string path) => _services.Settings.ReuseOpenFolderTab ? FindFolderTab(path) : null;

    /// <summary>ドラッグで渡すもの（消えたタグ・パスの無い項目は null）。</summary>
    internal DockExternalPayload? CreateExternalPayload(PanelItemPayload p)
    {
        if (p.TagId is { } tagId)
        {
            if (_services.Tags.Find(tagId) is not { } tag) return null;
            var existing = FindTagView(tagId) is { } v ? GetItem(v) : null;
            return new DockExternalPayload(tag.Name, p.Icon ?? TagIcon(tag.Color, ThemeManager.FindBrush(null, TagRingBrushKey)), DockItemKind.Tag, existing,
                (target, layout, screen) => DropPanelItem(p, target, layout, screen));
        }
        if (string.IsNullOrEmpty(p.FolderPath)) return null;
        var reused = ReusableFolderTab(p.FolderPath) is { } r ? GetItem(r) : null;
        return new DockExternalPayload(p.Title, p.Icon, DockItemKind.Folder, reused,
            (target, layout, screen) => DropPanelItem(p, target, layout, screen));
    }

    /// <summary>離した行き先に開く。開けたら（既存のタグのタブを移した・アクティブにしたときも）true。</summary>
    internal bool DropPanelItem(PanelItemPayload p, DockDropTarget target, DockLayout? layout, Point screen)
    {
        if (p.TagId is { } tagId)
        {
            if (_services.TagStore.FindTag(tagId) is null) return false;
            if (FindTagView(tagId) is { } existing && GetItem(existing) is { } existingItem)
            {
                // 同じ場所へ落とした（何も変わらない）ときもアクティブにする
                if (!_dock.Drop(existingItem, target, layout, screen)) ActivateTab(existing);
                return true;
            }
        }
        else if (string.IsNullOrEmpty(p.FolderPath))
        {
            return false;
        }
        else if (ReusableFolderTab(p.FolderPath) is { } reused && GetItem(reused) is { } reusedItem)
        {
            if (!_dock.Drop(reusedItem, target, layout, screen)) ActivateTab(reused);
            return true;
        }

        var view = CreateDetachedView(null);
        var item = new DockItem(view.TabId, p.TagId is null ? DockItemKind.Folder : DockItemKind.Tag, view) { Title = p.Title, Icon = p.Icon };
        Register(view, item);
        if (!_dock.DropNew(item, target, layout, screen))
        {
            Cleanup(view, remember: false);
            return false;
        }
        SetActive(view);
        if (p.TagId is { } id)
        {
            _ = view.ViewModel.ShowSource(CreateTagSource(id));
            // 開いているタグの表示（タグパネル）のため、Source が決まった後に出し直す（OpenSourceTab と同じ）
            ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _ = view.ViewModel.NavigateTo(p.FolderPath!);
        }
        FocusListLater(view);
        return true;
    }
}
