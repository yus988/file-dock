using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvalonDock.Controls;
using AvalonDock.Layout;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Workspace;

public sealed partial class TabManager
{
    /// <summary>
    /// 文書タブの右クリックメニュー（DESIGN 4.1）。AvalonDock の英語の既定メニューを置き換える。
    /// 分割・フローティングは AvalonDock 自身のコマンド（LayoutItem の NewVerticalTabGroupCommand 等）を使う。
    /// </summary>
    private void InitializeDocumentContextMenu()
    {
        var menu = new ContextMenu();
        // 開く直前に対象のタブに合わせて組み立てる（空だと開かないので仮の項目を入れておく）
        menu.Items.Add(new MenuItem { Header = "…" });
        menu.Opened += OnDocumentMenuOpened;
        _dock.DocumentContextMenu = menu;
    }

    private void OnDocumentMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menu.Items.Clear();
        var doc = FindMenuDocument(menu);
        if (doc?.Content is not FolderView view)
        {
            menu.IsOpen = false;
            return;
        }
        var layoutItem = _dock.GetLayoutItemFromModel(doc);
        var folder = FolderOf(view);
        var pane = doc.Parent as LayoutDocumentPane;
        var siblings = pane?.Children.OfType<LayoutDocument>().ToList() ?? [];

        MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? string.Empty };
            mi.Click += (_, _) => action();
            return mi;
        }

        MenuItem Command(string header, ICommand? command)
        {
            var mi = new MenuItem { Header = header };
            var can = command is not null && command.CanExecute(null);
            mi.IsEnabled = can;
            if (command is not null) mi.Click += (_, _) => { if (command.CanExecute(null)) command.Execute(null); };
            return mi;
        }

        menu.Items.Add(Item("パスをコピー", () => view.CopyPaths([folder!]), folder is not null, "Ctrl+Shift+C"));
        menu.Items.Add(Item("タブを複製", () => DuplicateTab(view)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("閉じる", () => CloseTab(view), gesture: "Ctrl+W"));
        menu.Items.Add(Item("他のタブを閉じる", () =>
        {
            foreach (var v in _views.Where(v => !ReferenceEquals(v, view)).ToList()) CloseTab(v);
        }, _views.Count > 1));
        var rightOf = siblings.Skip(siblings.IndexOf(doc) + 1).Select(d => d.Content).OfType<FolderView>().ToList();
        menu.Items.Add(Item("右側のタブを閉じる", () =>
        {
            foreach (var v in rightOf) CloseTab(v);
        }, rightOf.Count > 0));
        menu.Items.Add(Item("閉じたタブを開き直す", () => ReopenClosedTab(), _closed.Count > 0, "Ctrl+Shift+T"));
        menu.Items.Add(new Separator());
        // AvalonDock の NewVertical/HorizontalTabGroupCommand は親グループの向きを丸ごと変え、上下＋左右の分割を崩すので使わない
        menu.Items.Add(Item("新しい縦グループへ移動", () => MoveToNewGroup(view, sideBySide: true), siblings.Count > 1 && doc.CanMove));
        menu.Items.Add(Item("新しい横グループへ移動", () => MoveToNewGroup(view, sideBySide: false), siblings.Count > 1 && doc.CanMove));
        menu.Items.Add(Command("フローティング", layoutItem?.FloatCommand));
        if (doc.IsFloating)
            menu.Items.Add(Command("文書領域に戻す", layoutItem?.DockAsDocumentCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("お気に入りに追加", () => Favorites.Add(_services, folder!, view), folder is not null));
        menu.Items.Add(Item("エクスプローラーで開く", () => _services.Launcher.RevealInExplorer(folder!), folder is not null));
        menu.Items.Add(Item("ターミナルで開く", () => _services.Launcher.OpenTerminal(folder!), folder is not null));
    }

    /// <summary>メニューの対象タブ。DataContext（LayoutItem）か、配置先のタブ見出しから求める。</summary>
    private static LayoutDocument? FindMenuDocument(ContextMenu menu)
    {
        switch (menu.DataContext)
        {
            case LayoutDocumentItem { Model: LayoutDocument d1 }:
                return d1;
            case LayoutDocument d2:
                return d2;
        }
        var target = menu.PlacementTarget as DependencyObject;
        var tab = FolderView.FindAncestor<LayoutDocumentTabItem>(target);
        if (tab?.Model is LayoutDocument d3) return d3;
        if (target is FrameworkElement { DataContext: LayoutDocument d4 }) return d4;
        if (target is FrameworkElement { DataContext: LayoutDocumentItem { Model: LayoutDocument d5 } }) return d5;
        return null;
    }

    private void DuplicateTab(FolderView view)
    {
        if (CaptureState(view) is not { } state) return;
        if (state.Kind == TabState.TagKind && state.TagId is { } id)
        {
            // 同じタグのタブは 1 つにまとめる方針なので、複製は新しいタブとして明示的に作る
            // 並べ替えは読み込みを始める前に決める（OpenState と同じ順。後から変えると読み込み結果に上書きされる）
            var copy = CreateTab(true, null);
            copy.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            _ = copy.ViewModel.ShowSource(CreateTagSource(id));
            ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (state.Path is { } path)
        {
            var copy = CreateTab(true, null);
            copy.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            _ = copy.ViewModel.NavigateTo(path, view.ViewModel.SelectedItems.FirstOrDefault()?.FullPath);
        }
    }
}
