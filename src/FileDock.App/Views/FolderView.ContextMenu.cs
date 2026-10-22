using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Paths;
using FileDock.Shell;

namespace FileDock.App.Views;

public partial class FolderView
{
    private void OnListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var source = e.OriginalSource as DependencyObject;
        if (source is not null && (FindAncestor<GridViewColumnHeader>(source) is not null
                                   || FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(source) is not null))
            return;
        if (source is not null && FindAncestor<TextBox>(source) is not null) return;

        var keyboard = e.CursorLeft < 0 || e.CursorTop < 0;
        if (keyboard)
        {
            ShowContextMenuForKeyboard();
            return;
        }

        // 詳細表示の名前以外の列は空き部分と同じ（背景のメニュー。2026-10-18 ユーザー指示: 何も無いところの右クリックで新規作成）
        var item = IsOutsideNameInRow(source) ? null : ItemFromSource(source);
        var screen = List.PointToScreen(Mouse.GetPosition(List));
        // Shift+右クリックだけが拡張メニュー（整理しない。DESIGN 4.6.1）
        var extended = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (item is null)
        {
            List.SelectedItems.Clear();
            ShowBackgroundMenu(screen, extended);
        }
        else
        {
            if (!List.SelectedItems.Contains(item)) SelectOnly([item]);
            ShowItemMenu(SelectedItems, screen, extended);
        }
    }

    /// <summary>アプリケーションキー / Shift+F10。選択があれば選択の、無ければ背景のメニュー。
    /// Shift+F10 の Shift は拡張メニューの意味ではないので、どちらも整理した通常のメニューを出す。</summary>
    private void ShowContextMenuForKeyboard()
    {
        var sel = SelectedItems;
        Point screen;
        if (sel.Count > 0 && List.ItemContainerGenerator.ContainerFromItem(sel[0]) is ListViewItem c && c.IsVisible)
            screen = c.PointToScreen(new Point(24, c.ActualHeight));
        else
            screen = List.PointToScreen(new Point(24, 32));
        if (sel.Count > 0) ShowItemMenu(sel, screen, extended: false);
        else ShowBackgroundMenu(screen, extended: false);
    }

    private void ShowItemMenu(IReadOnlyList<FileItemViewModel> items, Point screen, bool extended)
    {
        if (OwnerWindow is not { } w) return;
        var live = items.Where(i => !i.IsMissing).ToList();
        if (live.Count == 0)
        {
            // 実体が無い項目（タグ結果）: シェルのメニューは出せないので独自項目だけ
            var extras = BuildItemExtras(items);
            ShowFallbackMenu(extras);
            return;
        }
        try
        {
            _services.ContextMenu.ShowForItems(w, live.Select(i => i.FullPath).ToList(), screen,
                BuildItemExtras(live), extended, verb => OnItemVerb(verb, live), BuildMenuCuration(background: false));
            LogSlowMenu(live[0].FullPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("コンテキストメニューの表示に失敗", ex);
            ShowToast("メニューを表示できませんでした", isError: true);
        }
    }

    private void ShowBackgroundMenu(Point screen, bool extended)
    {
        if (ViewModel.Mode != ItemSourceKind.Folder || ViewModel.CurrentPath is not { } folder || ViewModel.ErrorMessage is not null) return;
        if (OwnerWindow is not { } w) return;
        try
        {
            _services.ContextMenu.ShowForFolderBackground(w, folder, screen, BuildBackgroundExtras(folder), extended,
                verb => OnBackgroundVerb(verb, folder), BuildMenuCuration(background: true));
            LogSlowMenu(folder);
        }
        catch (Exception ex)
        {
            AppLog.Error("コンテキストメニューの表示に失敗", ex);
            ShowToast("メニューを表示できませんでした", isError: true);
        }
    }

    /// <summary>メニューの組み立てが遅かったら段階ごとの時間をログへ（右クリックが遅い原因の調査用）。</summary>
    private static void LogSlowMenu(string path)
    {
        if (ShellContextMenu.LastBuildMs >= 300)
            AppLog.Info($"右クリックメニューの組み立てに {ShellContextMenu.LastBuildMs:0} ms: {path}（{ShellContextMenu.LastBuildTimings}）");
    }

    /// <summary>キャプチャ・確認用: メニューを出さずに組み立ての時間を測る。</summary>
    internal string MeasureMenuForCapture(IReadOnlyList<string> paths, bool background)
        => OwnerWindow is { } w ? ShellContextMenu.MeasureBuild(w, paths, background, BuildMenuCuration(background)) : "ウィンドウがありません";

    /// <summary>キャプチャ・確認用: 整理したメニューと後から読み込む拡張のサブメニューの項目。</summary>
    internal string DumpDeferredMenuForCapture(IReadOnlyList<string> paths, bool background)
        => OwnerWindow is { } w ? ShellContextMenu.DumpDeferred(w, paths, background, BuildMenuCuration(background)) : "ウィンドウがありません";

    private static string EscapeMenuText(string text) => text.Replace("&", "&&");

    /// <summary>
    /// 「パスをコピー」（既定の形式ですぐコピー）と「ほかの形式でパスをコピー ▸」。
    /// サブメニューを開く手間を省くため、既定の形式は 1 クリックにした（2026-10-23 ユーザー指示）。
    /// </summary>
    private ShellMenuItem[] BuildPathCopyItems(IReadOnlyList<string> paths)
    {
        var def = _services.Settings.DefaultPathCopyFormat;
        ShellMenuItem Item(string text, PathCopyFormat f) => new(text, () => CopyPaths(paths, f), IsChecked: f == def);
        return
        [
            new(def == PathCopyFormat.Plain ? "パスをコピー" : $"パスをコピー（{PathCopyFormatName(def)}）", () => CopyPaths(paths, def)),
            new("ほかの形式でパスをコピー", Children:
            [
                Item("通常（C:\\…）", PathCopyFormat.Plain),
                Item("引用符付き（\"C:\\…\"）", PathCopyFormat.Quoted),
                Item("スラッシュ区切り（C:/…）", PathCopyFormat.ForwardSlash),
                Item("名前のみ", PathCopyFormat.NameOnly),
            ]),
        ];
    }

    private static string PathCopyFormatName(PathCopyFormat f) => f switch
    {
        PathCopyFormat.Quoted => "引用符付き",
        PathCopyFormat.ForwardSlash => "スラッシュ区切り",
        PathCopyFormat.NameOnly => "名前のみ",
        _ => "通常",
    };

    private IReadOnlyList<ShellMenuItem> BuildItemExtras(IReadOnlyList<FileItemViewModel> items)
    {
        var paths = items.Select(i => i.FullPath).ToList();
        var list = new List<ShellMenuItem>(BuildPathCopyItems(paths));

        var live = items.Where(i => !i.IsMissing).ToList();
        if (live.Count > 0)
        {
            var tagItems = new List<ShellMenuItem>();
            foreach (var tag in _services.Tags.Tags)
            {
                var t = tag;
                tagItems.Add(new ShellMenuItem(EscapeMenuText(t.Name), () => ToggleTag(live, t),
                    IsChecked: live.All(i => i.HasTag(t.Id)), DotColor: t.MediaColor));
            }
            if (tagItems.Count > 0) tagItems.Add(ShellMenuItem.Separator);
            tagItems.Add(new ShellMenuItem("新しいタグ...", () => CreateTagAndApply(live)));
            tagItems.Add(new ShellMenuItem("タグをすべて外す", () => ClearTags(live), IsEnabled: live.Any(i => i.TagIds.Count > 0)));
            list.Add(new ShellMenuItem("タグ", Children: tagItems));
        }
        else if (items.Any(i => i.TagIds.Count > 0))
        {
            // 見つからない項目: タグを付けることはせず、外すことだけできる（全体の整理を使わずに 1 件ずつ片付けられるように）
            var tagItems = new List<ShellMenuItem>();
            foreach (var tag in _services.Tags.Tags)
            {
                var t = tag;
                if (!items.All(i => i.HasTag(t.Id))) continue;
                tagItems.Add(new ShellMenuItem(EscapeMenuText(t.Name), () => ToggleTag(items, t), IsChecked: true, DotColor: t.MediaColor));
            }
            if (tagItems.Count > 0) tagItems.Add(ShellMenuItem.Separator);
            tagItems.Add(new ShellMenuItem("タグをすべて外す", () => ClearTags(items)));
            list.Add(new ShellMenuItem("タグ", Children: tagItems));
        }

        var folders = live.Select(ResolveFolderTarget).OfType<string>().ToList();
        if (folders.Count > 0 && folders.Count == live.Count)
        {
            list.Add(new ShellMenuItem("新しいタブで開く", () =>
            {
                foreach (var f in folders.Take(32)) _tabs.OpenFolderTab(f, activate: folders.Count == 1);
            }));
            if (folders.Count == 1)
                list.Add(new ShellMenuItem("お気に入りに追加", () => Favorites.Add(_services, folders[0], this)));
        }
        if (ViewModel.Mode != ItemSourceKind.Folder && items.Count == 1)
        {
            var it = items[0];
            list.Add(new ShellMenuItem("場所を開く", () =>
            {
                var parent = Path.GetDirectoryName(it.FullPath);
                if (parent is not null) _tabs.OpenOrReuseFolderTab(parent, activate: true, selectItem: it.FullPath);
            }));
        }
        if (live.Count > 0)
            list.Add(new ShellMenuItem("エクスプローラーで表示", () => _services.Launcher.RevealInExplorer(live[0].FullPath)));
        return list;
    }

    private IReadOnlyList<ShellMenuItem> BuildBackgroundExtras(string folder) =>
    [
        new("新しいフォルダー", CreateNewFolder),
        new("新しいテキスト ドキュメント", CreateNewTextFile),
        // 背景のシェルメニュー（CreateViewObject）には「貼り付け」が無いので独自に出す
        new("貼り付け", () => PasteFiles(folder), IsEnabled: _services.Clipboard.ContainsShellPasteData()),
        .. BuildPathCopyItems([folder]),
        new("ターミナルで開く", () => _services.Launcher.OpenTerminal(folder)),
        new("このフォルダーをお気に入りに追加", () => Favorites.Add(_services, folder, this)),
    ];

    /// <summary>
    /// シェルの項目が選ばれたとき。true を返すとシェルでは実行しない。
    /// メニューの後始末が終わってから処理するため、アプリ側の処理はディスパッチャーに積む。
    /// </summary>
    private bool OnItemVerb(string verb, IReadOnlyList<FileItemViewModel> items)
    {
        WatchPinVerb(verb);
        switch (verb.ToLowerInvariant())
        {
            case "rename":
                if (items.Count == 1)
                {
                    var item = items[0];
                    Dispatcher.InvokeAsync(() => BeginRename(item), DispatcherPriority.Background);
                    return true;
                }
                return false;
            case "open":
            case "explore":
            case "opennewwindow":
                if (items.Count == 1 && ResolveFolderTarget(items[0]) is { } folder)
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (ViewModel.Mode == ItemSourceKind.Folder) _ = ViewModel.NavigateTo(folder);
                        else if (verb.Equals("opennewwindow", StringComparison.OrdinalIgnoreCase)) _tabs.OpenFolderTab(folder);
                        else _tabs.OpenOrReuseFolderTab(folder);
                    });
                    return true;
                }
                return false;
            case "delete":
                var permanent = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                var paths = items.Select(i => i.FullPath).ToList();
                Dispatcher.InvokeAsync(() => DeletePaths(paths, permanent), DispatcherPriority.Background);
                return true;
            case "paste":
                // CF_HDROP のときだけアプリで貼り付ける。それ以外（Outlook の添付、MTP の写真など）はシェルに任せる
                if (!_services.Clipboard.ContainsFiles()) return false;
                var target = items.Count == 1 && items[0].IsDirectory ? items[0].FullPath : ViewModel.CurrentPath;
                if (target is null) return false;
                Dispatcher.InvokeAsync(() => PasteFiles(target), DispatcherPriority.Background);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// クイック アクセスへのピン留め・解除はシェルに実行させ、終わったころにクイック アクセスの区分を読み直させる
    /// （ピン留めの書き込みはシェルが非同期に行うので、少し待ってから 2 回）。
    /// </summary>
    private void WatchPinVerb(string verb)
    {
        if (!verb.Equals("pintohome", StringComparison.OrdinalIgnoreCase) && !verb.Equals("unpinfromhome", StringComparison.OrdinalIgnoreCase)) return;
        Dispatcher.InvokeAsync(async () =>
        {
            foreach (var delay in new[] { 500, 1500 })
            {
                await Task.Delay(delay);
                _services.NotifyQuickAccessPinsMayHaveChanged();
            }
        });
    }

    private bool OnBackgroundVerb(string verb, string folder)
    {
        WatchPinVerb(verb);
        switch (verb.ToLowerInvariant())
        {
            case "paste":
                if (!_services.Clipboard.ContainsFiles()) return false;
                Dispatcher.InvokeAsync(() => PasteFiles(folder), DispatcherPriority.Background);
                return true;
            case "refresh":
                Dispatcher.InvokeAsync(ViewModel.Refresh);
                return true;
            default:
                return false;
        }
    }

    /// <summary>シェルのメニューを出せないとき（実体の無い項目）の WPF メニュー。</summary>
    private void ShowFallbackMenu(IReadOnlyList<ShellMenuItem> items)
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        foreach (var i in items) menu.Items.Add(ToWpfItem(i));
        menu.PlacementTarget = List;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static object ToWpfItem(ShellMenuItem item)
    {
        if (item.IsSeparator) return new Separator();
        var mi = new MenuItem
        {
            Header = new TextBlock { Text = item.Text.Replace("&&", "&") },
            IsChecked = item.IsChecked,
            IsEnabled = item.IsEnabled,
        };
        if (item.Children is { } children)
        {
            foreach (var c in children) mi.Items.Add(ToWpfItem(c));
        }
        else if (item.OnClick is { } onClick)
        {
            mi.Click += (_, _) => onClick();
        }
        return mi;
    }
}
