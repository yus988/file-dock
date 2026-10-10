using System.Windows.Controls;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.Views;

namespace FileDock.App.Workspace;

public sealed partial class TabManager
{
    /// <summary>フォルダ・タグのタブの右クリックメニュー（DESIGN 4.1）。</summary>
    internal ContextMenu? BuildContextMenu(DockItem item)
    {
        if (item.Content is not FolderView view || !_items.ContainsKey(view)) return null;
        var folder = FolderOf(view);
        var siblings = item.Group?.Items.Where(i => i.Content is FolderView).ToList() ?? [];
        var menu = new ContextMenu();

        MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? string.Empty };
            mi.Click += (_, _) => action();
            return mi;
        }

        var canSplit = item.Group is { Items.Count: > 1 };
        menu.Items.Add(Item("パスをコピー", () => view.CopyPaths([folder!]), folder is not null, "Ctrl+Shift+C"));
        menu.Items.Add(Item("タブを複製", () => DuplicateTab(view)));
        var lockItem = new MenuItem { Header = "タブをロック", IsCheckable = true, IsChecked = item.IsLocked };
        lockItem.Click += (_, _) => item.IsLocked = lockItem.IsChecked;
        menu.Items.Add(lockItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("閉じる", () => RequestCloseTab(view), gesture: "Ctrl+W"));
        // 同じグループの中だけ（右側のタブを閉じると同じ範囲。他のグループ・ウィンドウには触れない）。ロック中のタブは黙って残す
        var (otherItems, rightItems) = BulkCloseTargets(siblings, item);
        var others = otherItems.Select(i => i.Content).OfType<FolderView>().ToList();
        menu.Items.Add(Item("他のタブを閉じる", () =>
        {
            foreach (var v in others) CloseTab(v);
        }, others.Count > 0));
        var rightOf = rightItems.Select(i => i.Content).OfType<FolderView>().ToList();
        menu.Items.Add(Item("右側のタブを閉じる", () =>
        {
            foreach (var v in rightOf) CloseTab(v);
        }, rightOf.Count > 0));
        menu.Items.Add(Item("閉じたタブを開き直す", () => ReopenClosedTab(), _closed.Count > 0, "Ctrl+Shift+T"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("右に分割", () => MoveToNewGroup(view, sideBySide: true), canSplit));
        menu.Items.Add(Item("下に分割", () => MoveToNewGroup(view, sideBySide: false), canSplit));
        menu.Items.Add(Item("新しいウィンドウに切り離す", () => FloatTab(view)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("お気に入りに追加", () => Favorites.Add(_services, folder!, view), folder is not null));
        menu.Items.Add(Item("エクスプローラーで開く", () => _services.Launcher.RevealInExplorer(folder!), folder is not null));
        menu.Items.Add(Item("ターミナルで開く", () => _services.Launcher.OpenTerminal(folder!), folder is not null));
        return menu;
    }

    /// <summary>「他のタブを閉じる」「右側のタブを閉じる」の対象（item 自身とロック中のタブを除く）。siblings は同じグループのタブ（並び順）。</summary>
    internal static (List<DockItem> Others, List<DockItem> RightOf) BulkCloseTargets(IReadOnlyList<DockItem> siblings, DockItem item)
    {
        var index = siblings.ToList().IndexOf(item);
        var others = siblings.Where(i => !ReferenceEquals(i, item) && !i.IsLocked).ToList();
        var rightOf = siblings.Skip(index + 1).Where(i => !i.IsLocked).ToList();
        return (others, rightOf);
    }

    private void DuplicateTab(FolderView view)
    {
        if (CaptureState(view) is not { } state) return;
        if (state.Kind == TabState.TagKind && state.TagId is { } id)
        {
            // 同じタグのタブは 1 つにまとめる方針なので、複製は新しいタブとして明示的に作る
            // 並べ替えは読み込みを始める前に決める（OpenState と同じ順。後から変えると読み込み結果に上書きされる）
            var copy = CreateTab(true, null, DockItemKind.Tag);
            copy.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            copy.RestoreTabViewMode(state.ViewMode);
            _ = copy.ViewModel.ShowSource(CreateTagSource(id));
            ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (state.Path is { } path)
        {
            var copy = CreateTab(true, null, DockItemKind.Folder);
            copy.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            _ = copy.ViewModel.NavigateTo(path, view.ViewModel.SelectedItems.FirstOrDefault()?.FullPath);
        }
    }
}
