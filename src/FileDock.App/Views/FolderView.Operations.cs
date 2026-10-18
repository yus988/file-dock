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
    private FileItemViewModel? _renamingItem;
    /// <summary>名前変更の開始時に入力欄へ入れた文字列（何も変えずに確定したら何もしない）。</summary>
    private string? _renameOriginal;
    /// <summary>拡張子を隠した状態で始めた（確定時に元の拡張子を足す）。</summary>
    private bool _renameAppendsExtension;

    // ---- パスのコピーと移動 ----

    /// <summary>Ctrl+Shift+C: 選択項目、未選択なら現在のフォルダ。</summary>
    public void CopySelectionOrFolderPath()
    {
        var sel = SelectedItems;
        if (sel.Count > 0) CopyPaths(sel.Select(i => i.FullPath).ToList());
        else if (ViewModel.CurrentPath is { } p) CopyPaths([p]);
    }

    /// <summary>パスをクリップボードへ（形式省略時は設定の既定形式）。結果をトーストで知らせる。</summary>
    public void CopyPaths(IReadOnlyList<string> paths, PathCopyFormat? format = null)
    {
        if (paths.Count == 0) return;
        var text = PathFormatter.Format(paths, format ?? _services.Settings.DefaultPathCopyFormat);
        if (_services.Clipboard.SetText(text))
        {
            ShowToast(paths.Count == 1 ? $"パスをコピーしました: {text}" : $"{paths.Count:N0} 件のパスをコピーしました");
        }
        else
        {
            ShowToast("クリップボードを開けませんでした", isError: true);
        }
    }

    /// <summary>Ctrl+Shift+G: クリップボードのパスへ移動。解釈できなければアドレスバーを編集状態にする。</summary>
    public void GoToClipboardPath()
    {
        var text = _services.Clipboard.GetText();
        if (PathInput.TryParse(text, out var target, _services.ResolveShellPath))
        {
            NavigateToTarget(target, PathInput.Normalize(text, _services.ResolveShellPath));
            return;
        }
        if (ViewModel.Mode == ItemSourceKind.Folder) BeginAddressEdit(text?.Trim() ?? string.Empty);
        ShowToast(string.IsNullOrWhiteSpace(text) ? "クリップボードにテキストがありません" : "クリップボードの内容をパスとして解釈できませんでした", isError: true);
    }

    private void OnHoverCopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileItemViewModel item }) CopyPaths([item.FullPath]);
        e.Handled = true;
    }

    // ---- クリップボードのファイル ----

    private void CopyFilesToClipboard(bool cut)
    {
        var paths = SelectedItems.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
        if (paths.Count == 0) return;
        if (_services.Clipboard.SetFiles(paths, cut))
            ShowToast(cut ? $"{paths.Count:N0} 個の項目を切り取りました" : $"{paths.Count:N0} 個の項目をコピーしました");
        else
            ShowToast("クリップボードを開けませんでした", isError: true);
    }

    /// <summary>
    /// エクスプローラー互換のクリップボードから貼り付ける。
    /// CF_HDROP が無く、シェルなら貼り付けられる内容（Outlook の添付、MTP の写真など）はシェルの「貼り付け」に任せる。
    /// </summary>
    public async void PasteFiles(string? targetFolder)
    {
        if (targetFolder is null || OwnerWindow is not { } w) return;
        var files = _services.Clipboard.GetFiles();
        if (files is null || files.Paths.Count == 0)
        {
            if (_services.Clipboard.ContainsShellPasteData() && _services.ContextMenu.InvokeVerb(w, targetFolder, "paste"))
                return;
            ShowToast("貼り付けるファイルがクリップボードにありません", isError: true);
            return;
        }
        if (files.IsCut && files.Paths.All(p => Path.GetDirectoryName(p) is { } parent && PathUtil.PathEquals(parent, targetFolder)))
            return; // 同じフォルダーへの切り取り貼り付けは何もしない（エクスプローラーと同じ）
        var existing = await Task.Run(() => FileOperationTags.ExistingDestinations(files.Paths, targetFolder));
        var result = files.IsCut
            ? await _services.FileOperations.MoveAsync(w, files.Paths, targetFolder)
            : await _services.FileOperations.CopyAsync(w, files.Paths, targetFolder);
        AfterTransfer(result, targetFolder, existing);
        // 移動の間に他アプリでコピーされた内容は消さない（貼り付けた切り取りがまだ入っているときだけ空にする）
        if (files.IsCut && result.Succeeded && !result.Aborted && !_services.Clipboard.ClearIfCurrent(files))
            AppLog.Info("クリップボードの内容が変わっていたため空にしませんでした");
    }

    /// <summary>コピー・移動の後始末: タグの追従、エラー表示、現在のフォルダに入った項目の選択。</summary>
    private void AfterTransfer(FileOperationResult result, string targetFolder, IReadOnlySet<string> existingDestinations)
    {
        FileOperationTags.Follow(_services.TagStore, result, existingDestinations);
        if (!result.Succeeded && !result.Aborted)
            ShowToast(result.ErrorMessage is { Length: > 0 } m ? $"操作に失敗しました: {m}" : "操作に失敗しました", isError: true);
        else if (result.Succeeded && result.ErrorMessage is { Length: > 0 } skipped)
            ShowToast($"一部の項目を処理できませんでした: {skipped}", isError: true);

        if (ViewModel.CurrentPath is { } cur && PathUtil.PathEquals(cur, targetFolder))
        {
            var dests = result.Mappings.Select(m => m.DestinationPath).OfType<string>().ToList();
            foreach (var d in dests.Take(200)) ViewModel.UpsertNow(d);
            if (dests.Count > 0) ViewModel.SelectWhenAvailable(dests);
        }
    }

    // ---- 削除 ----

    private void DeleteSelection(bool permanent)
    {
        var paths = SelectedItems.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
        DeletePaths(paths, permanent);
    }

    private async void DeletePaths(IReadOnlyList<string> paths, bool permanent)
    {
        if (paths.Count == 0 || OwnerWindow is not { } w) return;
        // 削除後に選択を残す位置（エクスプローラーと同じく次の項目）
        var nextIndex = List.SelectedIndex;
        var source = ViewModel.Source;
        var result = await _services.FileOperations.DeleteAsync(w, paths, permanent);
        if (!result.Succeeded && !result.Aborted)
        {
            ShowToast(result.ErrorMessage is { Length: > 0 } m ? $"削除できませんでした: {m}" : "削除できませんでした", isError: true);
            return;
        }
        if (result.Aborted) return;
        if (result.ErrorMessage is { Length: > 0 } skipped)
            ShowToast($"一部の項目を削除できませんでした: {skipped}", isError: true);
        // 監視の反映を待たずに一覧から消す
        foreach (var p in paths) ViewModel.RemoveIfGone(p);
        if (!ReferenceEquals(source, ViewModel.Source)) return; // 削除の間に別の場所へ移った
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (List.Items.Count == 0) return;
            var idx = Math.Clamp(nextIndex, 0, List.Items.Count - 1);
            if (List.SelectedItems.Count == 0 && List.Items[idx] is FileItemViewModel item)
            {
                SelectOnly([item]);
                FocusItem(item);
            }
        }, DispatcherPriority.ContextIdle);
    }

    // ---- 新規作成 ----

    public void CreateNewFolder()
    {
        if (ViewModel.CurrentPath is not { } folder) return;
        try
        {
            var path = _services.FileOperations.CreateFolder(folder);
            StartRenameAfterCreate(path);
        }
        catch (Exception ex)
        {
            ShowToast($"フォルダーを作成できませんでした: {ex.Message}", isError: true);
        }
    }

    public void CreateNewTextFile()
    {
        if (ViewModel.CurrentPath is not { } folder) return;
        try
        {
            var path = _services.FileOperations.CreateFile(folder);
            StartRenameAfterCreate(path);
        }
        catch (Exception ex)
        {
            ShowToast($"ファイルを作成できませんでした: {ex.Message}", isError: true);
        }
    }

    private void StartRenameAfterCreate(string path)
    {
        var item = ViewModel.UpsertNow(path);
        if (item is null)
        {
            ViewModel.SelectWhenAvailable([path], beginRename: true);
            return;
        }
        if (!List.Items.Contains(item))
        {
            // 絞り込みで見えない: 絞り込みを外す
            FilterBox.Text = string.Empty;
            ViewModel.FilterText = string.Empty;
        }
        SelectOnly([item]);
        List.ScrollIntoView(item);
        Dispatcher.InvokeAsync(() => BeginRename(item), DispatcherPriority.Background);
    }

    // ---- インライン名前変更 ----

    public void BeginRename(FileItemViewModel item)
    {
        if (item.IsMissing || !List.Items.Contains(item)) return;
        if (_renamingItem is not null && !ReferenceEquals(_renamingItem, item)) CancelRename(_renamingItem);
        SelectOnly([item]);
        List.ScrollIntoView(item);
        List.UpdateLayout();
        item.EditName = ViewModel.ShowExtensions || item.IsDirectory ? item.Name : item.DisplayName;
        _renameOriginal = item.EditName;
        // 拡張子を隠しているときだけ元の拡張子を足す（".gitignore" のように DisplayName が Name と同じなら足さない）
        _renameAppendsExtension = !ViewModel.ShowExtensions && !item.IsDirectory && item.DisplayName != item.Name;
        _renamingItem = item;
        item.IsRenaming = true;
    }

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible || box.DataContext is not FileItemViewModel item || !item.IsRenaming) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!item.IsRenaming) return;
            box.Focus();
            Keyboard.Focus(box);
            var name = box.Text;
            var dot = name.LastIndexOf('.');
            // 拡張子を除いた部分を選ぶ（フォルダ・先頭ドットの名前は全体）
            if (!item.IsDirectory && ViewModel.ShowExtensions && dot > 0) box.Select(0, dot);
            else box.SelectAll();
            // 始めた直後に別の処理（メニューを閉じた後のフォーカスの復元など）に取られたら、もう一度入力欄へ
            Dispatcher.InvokeAsync(() =>
            {
                if (item.IsRenaming && box.IsVisible && !box.IsKeyboardFocusWithin && OwnerWindow is { IsActive: true }) Keyboard.Focus(box);
            }, DispatcherPriority.ContextIdle);
        }, DispatcherPriority.Input);
    }

    /// <summary>名前の変更中の入力欄へフォーカスを戻す（入力欄が見つかれば true）。</summary>
    private bool RefocusRenameBox()
    {
        if (_renamingItem is not { IsRenaming: true } item
            || List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem container
            || FindDescendant<TextBox>(container) is not { IsVisible: true } box) return false;
        Keyboard.Focus(box);
        return box.IsKeyboardFocusWithin;
    }

    private void OnRenameBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FileItemViewModel item }) return;
        if (e.Key == Key.Enter)
        {
            CommitRename(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelRename(item);
            FocusItem(item);
            e.Handled = true;
        }
    }

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FileItemViewModel item } box || !item.IsRenaming) return;
        // 他アプリへの切り替え（ウィンドウの非アクティブ化）や入力欄のメニューでは確定しない（エクスプローラーと同じ）。
        // ウィンドウに戻ったら入力欄へフォーカスを戻す
        if (e.NewFocus is null or System.Windows.Controls.ContextMenu or MenuItem || OwnerWindow is { IsActive: false })
        {
            if (OwnerWindow is { } w)
            {
                EventHandler? onActivated = null;
                onActivated = (_, _) =>
                {
                    w.Activated -= onActivated;
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (item.IsRenaming && box.IsVisible && !box.IsKeyboardFocusWithin) Keyboard.Focus(box);
                    }, DispatcherPriority.Input);
                };
                w.Activated += onActivated;
            }
            return;
        }
        // フォーカスを失ったら確定（ダイアログが出うるので後で）
        Dispatcher.InvokeAsync(() => CommitRename(item, refocus: false), DispatcherPriority.Background);
    }

    private void CancelRename(FileItemViewModel item)
    {
        item.IsRenaming = false;
        if (ReferenceEquals(_renamingItem, item)) _renamingItem = null;
    }

    private async void CommitRename(FileItemViewModel item, bool refocus = true)
    {
        if (!item.IsRenaming) return;
        var original = _renameOriginal;
        var appendExtension = _renameAppendsExtension;
        CancelRename(item);

        var edited = item.EditName.Trim();
        // 空・変更なしは取り消し（空のまま確定して ".txt" にしない）
        if (edited.Length == 0 || string.Equals(edited, original, StringComparison.Ordinal))
        {
            if (refocus) FocusItem(item);
            return;
        }
        var newName = appendExtension ? edited + Path.GetExtension(item.Name) : edited;
        if (newName == item.Name)
        {
            if (refocus) FocusItem(item);
            return;
        }
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowToast("名前に次の文字は使えません: \\ / : * ? \" < > |", isError: true);
            if (refocus) FocusItem(item);
            return;
        }
        if (OwnerWindow is not { } w) return;

        var oldPath = item.FullPath;
        var result = await _services.FileOperations.RenameAsync(w, oldPath, newName);
        if (!result.Succeeded || result.Aborted)
        {
            if (!result.Aborted)
                ShowToast(result.ErrorMessage is { Length: > 0 } m ? $"名前を変更できませんでした: {m}" : "名前を変更できませんでした", isError: true);
            if (refocus) FocusItem(item);
            return;
        }
        FileOperationTags.Follow(_services.TagStore, result);
        var newPath = result.Mappings.FirstOrDefault(m => m.Kind == FileOperationKind.Rename)?.DestinationPath
                      ?? Path.Combine(Path.GetDirectoryName(oldPath) ?? string.Empty, newName);
        var updated = ViewModel.ApplyRename(oldPath, newPath) ?? item;
        if (List.Items.Contains(updated))
        {
            SelectOnly([updated]);
            List.ScrollIntoView(updated);
            if (refocus) _ = Dispatcher.InvokeAsync(() =>
            {
                // 名前の変更を待つ間に別のペインへ移っていたら取らない
                if (IsVisible && ReferenceEquals(_tabs.ActiveFolderView, this)) FocusItem(updated);
            }, DispatcherPriority.Loaded);
        }
    }

    // ---- タグ ----

    /// <summary>Ctrl+1〜7（並び順のタグをトグル）/ Ctrl+0（すべて外す）。</summary>
    private void HandleTagKey(int number)
    {
        var all = SelectedItems;
        if (number == 0)
        {
            // 見つからない項目からも外せる（タグタブの古い項目を 1 件ずつ片付ける）
            if (all.Count > 0) ClearTags(all);
            return;
        }
        var tags = _services.Tags.Tags;
        if (number > 7 || number > tags.Count) return;
        var tag = tags[number - 1];
        var sel = all.Where(i => !i.IsMissing).ToList();
        if (sel.Count == 0)
        {
            // 見つからない項目にはタグを付けない。全員が持っているタグを外すことだけできる
            if (all.Count > 0 && all.All(i => i.HasTag(tag.Id))) ToggleTag(all, tag);
            return;
        }
        ToggleTag(sel, tag);
    }

    private void ToggleTag(IReadOnlyList<FileItemViewModel> items, TagInfo tag)
    {
        var paths = items.Select(i => i.FullPath).ToList();
        try
        {
            if (items.All(i => i.HasTag(tag.Id)))
            {
                _services.TagStore.RemoveTag(paths, tag.Id);
                ShowToast($"タグ「{tag.Name}」を外しました");
            }
            else
            {
                _services.TagStore.AddTag(paths, tag.Id);
                ShowToast($"タグ「{tag.Name}」を付けました");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの変更に失敗", ex);
            ShowToast($"タグを変更できませんでした: {ex.Message}", isError: true);
        }
    }

    private void ClearTags(IReadOnlyList<FileItemViewModel> items)
    {
        try
        {
            _services.TagStore.ClearTags(items.Select(i => i.FullPath).ToList());
            ShowToast("タグをすべて外しました");
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの削除に失敗", ex);
            ShowToast($"タグを外せませんでした: {ex.Message}", isError: true);
        }
    }

    /// <summary>「新しいタグ…」: 名前と色を選んで作り、対象に付ける。</summary>
    private void CreateTagAndApply(IReadOnlyList<FileItemViewModel> items)
    {
        if (OwnerWindow is not { } w) return;
        var created = NewTagDialog.Prompt(w, _services.TagStore);
        if (created is null) return;
        var tag = _services.Tags.Find(created.Id)
                  ?? new TagInfo(created.Id, created.Name, created.Color, created.SortOrder,
                      TagPalette.ToBrush(created.Color), TagPalette.ToColor(created.Color));
        if (items.Count == 0) return;
        try
        {
            _services.TagStore.AddTag(items.Select(i => i.FullPath).ToList(), tag.Id);
            ShowToast($"タグ「{tag.Name}」を付けました");
        }
        catch (Exception ex)
        {
            ShowToast($"タグを付けられませんでした: {ex.Message}", isError: true);
        }
    }
}
