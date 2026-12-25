using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.FileSystem;
using FileDock.Core.Paths;
using FileDock.Core.Preview;
using FileDock.Core.Settings;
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
            var paths = live.Select(i => i.FullPath).ToList();
            // 通常は FileDock の項目だけをすぐ出し、シェルの項目は開いたときに読み込む（DESIGN 4.6.3）。Shift+右クリックはシェルの全項目
            if (extended)
            {
                _services.ContextMenu.ShowForItems(w, paths, screen, BuildItemExtras(live), extended: true,
                    verb => OnItemVerb(verb, live), BuildMenuCuration(background: false));
                LogSlowMenu(paths[0]);
            }
            else
            {
                _services.ContextMenu.ShowLazy(w, paths, background: false, screen, BuildItemMenu(live),
                    verb => OnItemVerb(verb, live), BuildMenuCuration(background: false));
            }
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
            if (extended)
            {
                _services.ContextMenu.ShowForFolderBackground(w, folder, screen, BuildBackgroundExtras(folder), extended: true,
                    verb => OnBackgroundVerb(verb, folder), BuildMenuCuration(background: true));
                LogSlowMenu(folder);
            }
            else
            {
                _services.ContextMenu.ShowLazy(w, [folder], background: true, screen, BuildBackgroundMenu(folder),
                    verb => OnBackgroundVerb(verb, folder), BuildMenuCuration(background: true));
            }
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

    /// <summary>キャプチャ・確認用: 通常の右クリックのメニューと、開いたときに入るサブメニューの中身・時間。</summary>
    internal string DumpLazyMenuForCapture(IReadOnlyList<FileItemViewModel> items, bool background)
    {
        if (OwnerWindow is not { } w) return "ウィンドウがありません";
        if (background)
        {
            return ViewModel.CurrentPath is { } folder
                ? ShellContextMenu.DumpLazy(w, [folder], true, BuildBackgroundMenu(folder), BuildMenuCuration(background: true))
                : "フォルダーがありません";
        }
        return items.Count == 0
            ? "項目がありません"
            : ShellContextMenu.DumpLazy(w, items.Select(i => i.FullPath).ToList(), false, BuildItemMenu(items), BuildMenuCuration(background: false));
    }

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

    /// <summary>
    /// 通常の右クリック（DESIGN 4.6.3。2026-10-23 ユーザー指示: よく使う項目に絞って、すぐ出す）。シェルの拡張は読まない FileDock の項目だけ。
    /// 「ほかのアプリで開く ▸」「その他のオプション ▸」は開いたときにシェルのメニューを組み立て、「Dropbox ▸」は開いたときに Dropbox のコマンドを作る。
    /// </summary>
    private List<ShellMenuItem> BuildItemMenu(IReadOnlyList<FileItemViewModel> live)
    {
        var paths = live.Select(i => i.FullPath).ToList();
        var single = live.Count == 1 ? live[0] : null;
        var list = new List<ShellMenuItem>
        {
            new("開く", () => OpenSelection(newTab: false), IsDefault: true),
            new("ほかのアプリで開く", LazyShellGroup: ContextMenuCurator.OpenGroup),
        };
        // 3D モデル（STL・OBJ・3MF・STEP・IGES）は単体の 3D ビューアーで開ける
        if (single is { IsDirectory: false } && PreviewClassifier.IsModel3DExtension(single.FullPath))
            list.Add(new ShellMenuItem("3D ビューアーで開く", () => OpenInModelViewer(single.FullPath)));
        // 2 次元の図面（DXF）も同じビューアーで開く
        else if (single is { IsDirectory: false } && PreviewClassifier.IsDrawingExtension(single.FullPath))
            list.Add(new ShellMenuItem("図面ビューアーで開く", () => OpenInModelViewer(single.FullPath)));
        list.AddRange(
        [
            ShellMenuItem.Separator,
            new("切り取り", () => CopyFilesToClipboard(cut: true)),
            new("コピー", () => CopyFilesToClipboard(cut: false)),
        ]);
        if (single is { IsDirectory: true } && _services.Clipboard.ContainsShellPasteData())
            list.Add(new ShellMenuItem("貼り付け", () => PasteFiles(single.FullPath)));
        list.Add(new ShellMenuItem("ショートカットの作成", () => CreateShortcuts(paths)));
        list.Add(new ShellMenuItem("削除", () => DeletePaths(paths, permanent: false)));
        if (single is not null) list.Add(new ShellMenuItem("名前の変更", () => BeginRename(single)));
        list.Add(ShellMenuItem.Separator);

        list.AddRange(BuildPathCopyItems(paths));
        list.AddRange(BuildDropboxItems(paths));
        list.AddRange(BuildTagItems(live, live));
        var folders = live.Select(ResolveFolderTarget).OfType<string>().ToList();
        if (folders.Count > 0 && folders.Count == live.Count)
        {
            list.Add(new ShellMenuItem("新しいタブで開く", () =>
            {
                foreach (var f in folders.Take(32)) _tabs.OpenFolderTab(f, activate: folders.Count == 1);
            }));
            if (folders.Count == 1)
            {
                list.Add(new ShellMenuItem("お気に入りに追加", () => Favorites.Add(_services, folders[0], this)));
                list.Add(new ShellMenuItem("クイック アクセスにピン留め", () => PinToQuickAccess(folders[0])));
            }
        }
        list.Add(new ShellMenuItem("ZIP に圧縮", () => CompressToZip(paths)));
        if (ViewModel.Mode != ItemSourceKind.Folder && single is not null)
            list.Add(new ShellMenuItem("場所を開く", () => OpenLocation(single)));
        list.Add(ShellMenuItem.Separator);
        list.Add(new ShellMenuItem("プロパティ", () => ShowProperties(paths)));
        list.Add(new ShellMenuItem("その他のオプション", LazyShellGroup: ShellMenuItem.RestOfShellMenu));
        return list;
    }

    /// <summary>通常の背景の右クリック（DESIGN 4.6.3）。</summary>
    private List<ShellMenuItem> BuildBackgroundMenu(string folder)
    {
        var list = new List<ShellMenuItem>
        {
            new("新しいフォルダー", CreateNewFolder),
            new("新しいテキスト ドキュメント", CreateNewTextFile),
            new("貼り付け", () => PasteFiles(folder), IsEnabled: _services.Clipboard.ContainsShellPasteData()),
            ShellMenuItem.Separator,
        };
        list.AddRange(BuildPathCopyItems([folder]));
        list.AddRange(BuildDropboxItems([folder]));
        list.Add(new ShellMenuItem("ターミナルで開く", () => _services.Launcher.OpenTerminal(folder)));
        list.Add(new ShellMenuItem("ほかのアプリで開く", LazyShellGroup: ContextMenuCurator.OpenGroup));
        list.Add(new ShellMenuItem("このフォルダーをお気に入りに追加", () => Favorites.Add(_services, folder, this)));
        list.Add(new ShellMenuItem("クイック アクセスにピン留め", () => PinToQuickAccess(folder)));
        list.Add(ShellMenuItem.Separator);
        list.Add(new ShellMenuItem("プロパティ", () => ShowProperties([folder])));
        list.Add(new ShellMenuItem("その他のオプション", LazyShellGroup: ShellMenuItem.RestOfShellMenu));
        return list;
    }

    /// <summary>Dropbox のフォルダーの中なら「Dropbox リンクをコピー」と「Dropbox ▸」（2026-10-23 ユーザー指示: リンクのコピーをよく使う）。</summary>
    private IEnumerable<ShellMenuItem> BuildDropboxItems(IReadOnlyList<string> paths)
    {
        var roots = _services.KnownLocations.GetDropboxRoots();
        if (roots.Count == 0 || !paths.All(p => DropboxCommands.IsInside(p, roots))) yield break;
        yield return new ShellMenuItem("Dropbox リンクをコピー", () =>
        {
            if (_services.ContextMenu.InvokeExplorerCommand(DropboxCommands.CopyLink, paths, out var failure)) return;
            AppLog.Info($"Dropbox リンクをコピーできない: {failure}（{string.Join(", ", paths)}）");
            ShowToast("Dropbox のリンクをコピーできませんでした（Dropbox が起動しているか確かめてください）", isError: true);
        });
        yield return new ShellMenuItem("Dropbox", LazyCommands: DropboxCommands.Menu);
    }

    private IEnumerable<ShellMenuItem> BuildTagItems(IReadOnlyList<FileItemViewModel> items, IReadOnlyList<FileItemViewModel> live)
    {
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
            yield return new ShellMenuItem("タグ", Children: tagItems);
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
            yield return new ShellMenuItem("タグ", Children: tagItems);
        }
    }

    /// <summary>Shift+右クリック（シェルの全項目）と、実体の無い項目の先頭に入れる FileDock の項目。</summary>
    private IReadOnlyList<ShellMenuItem> BuildItemExtras(IReadOnlyList<FileItemViewModel> items)
    {
        var paths = items.Select(i => i.FullPath).ToList();
        var list = new List<ShellMenuItem>(BuildPathCopyItems(paths));

        var live = items.Where(i => !i.IsMissing).ToList();
        list.AddRange(BuildTagItems(items, live));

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
            list.Add(new ShellMenuItem("場所を開く", () => OpenLocation(it)));
        }
        return list;
    }

    private void OpenInModelViewer(string path)
    {
        if (!ModelViewerLauncher.TryOpen(path, out var error)) ShowToast(error, isError: true);
    }

    private void OpenLocation(FileItemViewModel item)
    {
        var parent = Path.GetDirectoryName(item.FullPath);
        if (parent is not null) _tabs.OpenOrReuseFolderTab(parent, activate: true, selectItem: item.FullPath);
    }

    private void ShowProperties(IReadOnlyList<string> paths)
    {
        if (OwnerWindow is { } w) _services.Launcher.ShowProperties(w, paths);
    }

    /// <summary>エクスプローラーの「クイック アクセスにピン留めする」と同じ動詞を実行する（エクスプローラーと同じく、ピン留め済みでも出す）。</summary>
    private void PinToQuickAccess(string folder)
    {
        if (OwnerWindow is not { } w) return;
        if (!_services.ContextMenu.InvokeVerb(w, folder, "pintohome"))
        {
            ShowToast("クイック アクセスにピン留めできませんでした", isError: true);
            return;
        }
        WatchPinVerb("pintohome");
    }

    /// <summary>エクスプローラーと同じ「名前 - ショートカット」を同じフォルダーに作り、選ぶ。</summary>
    private void CreateShortcuts(IReadOnlyList<string> paths)
    {
        var created = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p));
                if (folder is null) continue;
                created.Add(_services.Launcher.CreateShortcut(p, folder));
            }
            catch (Exception ex)
            {
                ShowToast($"ショートカットを作成できませんでした: {ex.Message}", isError: true);
                break;
            }
        }
        if (created.Count == 0) return;
        _services.Undo.Record(created.Select(c => new PathMapping(FileOperationKind.Create, c, c)).ToList());
        ViewModel.SelectWhenAvailable(created, beginRename: false);
    }

    /// <summary>
    /// エクスプローラーの「ZIP ファイルに圧縮する」と同じ名前の ZIP を同じフォルダーに作り、名前の変更を始める（DESIGN 4.6.3）。
    /// 圧縮は別スレッドで行い、一覧は止めない。
    /// </summary>
    private async void CompressToZip(IReadOnlyList<string> paths)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0]));
        if (folder is null) return;
        string zip;
        try
        {
            zip = ZipArchiver.ChooseName(folder, paths);
            ShowToast($"圧縮しています: {Path.GetFileName(zip)}");
            await Task.Run(() => ZipArchiver.Create(zip, paths));
        }
        catch (Exception ex)
        {
            AppLog.Error("ZIP への圧縮に失敗", ex);
            ShowToast($"圧縮できませんでした: {ex.Message}", isError: true);
            return;
        }
        _services.Undo.Record([new PathMapping(FileOperationKind.Create, zip, zip)]);
        if (PathUtil.PathEquals(ViewModel.CurrentPath ?? "", folder)) StartRenameAfterCreate(zip);
        else ShowToast($"圧縮しました: {zip}");
    }

    /// <summary>Shift+右クリック（シェルの全項目）の背景のメニューの先頭に入れる FileDock の項目。</summary>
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
