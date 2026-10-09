using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Paths;

namespace FileDock.App.Views;

public partial class FolderView
{
    private const string PreferredDropEffectFormat = "Preferred DropEffect";

    private Point? _dragStart;
    private FileItemViewModel? _deferredSelect;
    private FileItemViewModel? _dropHighlight;
    private bool _isDragging;
    private bool _rightDrag;

    private void InitializeDragDrop()
    {
        List.PreviewMouseLeftButtonDown += OnListPreviewLeftDown;
        List.PreviewMouseMove += OnListPreviewMouseMove;
        List.PreviewMouseLeftButtonUp += OnListPreviewLeftUp;
        List.DragEnter += OnListDragOver;
        List.DragOver += OnListDragOver;
        List.DragLeave += OnListDragLeave;
        List.Drop += OnListDrop;
    }

    // ---- ドラッグの開始 ----

    private void OnListPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _deferredSelect = null;
        if (e.OriginalSource is not DependencyObject d) return;
        if (FindAncestor<TextBox>(d) is not null || FindAncestor<ButtonBase>(d) is not null) return;
        var item = ItemFromSource(d);
        if (item is null) return;
        _dragStart = e.GetPosition(List);

        // 複数選択中の選択済み項目を押したときは、選択の解除をボタンを離すまで遅らせる（複数のままドラッグできるように）
        if (e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
            && List.SelectedItems.Count > 1 && List.SelectedItems.Contains(item))
        {
            _deferredSelect = item;
            FocusItem(item);
            e.Handled = true;
        }
    }

    private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _isDragging) return;
        var pos = e.GetPosition(List);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _dragStart = null;
        _deferredSelect = null;
        var paths = SelectedItems.Where(i => !i.IsMissing).Select(i => i.FullPath).ToArray();
        if (paths.Length == 0) return;

        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, paths);
        // DROPEFFECT_COPY | DROPEFFECT_MOVE（どちらも可。実際の効果はドロップ先が決める）
        data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(3)));
        _isDragging = true;
        try
        {
            DragDrop.DoDragDrop(List, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception ex)
        {
            AppLog.Error("ドラッグに失敗", ex);
        }
        finally
        {
            _isDragging = false;
            ClearDropHighlight();
        }
    }

    private void OnListPreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_deferredSelect is { } item)
        {
            SelectOnly([item]);
            FocusItem(item);
        }
        _deferredSelect = null;
        _dragStart = null;
    }

    // ---- ドロップの受け付け ----

    private sealed record DropPlan(string TargetFolder, string[] Sources, DragDropEffects Effect, FileItemViewModel? TargetItem);

    private DropPlan? PlanDrop(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } sources) return null;

        var item = ItemFromSource(e.OriginalSource);
        string? target = null;
        FileItemViewModel? targetItem = null;
        if (item is { IsDirectory: true, IsMissing: false })
        {
            target = item.FullPath;
            targetItem = item;
        }
        else if (ViewModel.Mode == ItemSourceKind.Folder && ViewModel.ErrorMessage is null)
        {
            target = ViewModel.CurrentPath;
        }
        if (target is null) return null;

        var ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        var shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        try
        {
            // 自分自身・自分の配下へは入れない
            if (sources.Any(s => PathUtil.IsSameOrDescendant(s, target))) return new DropPlan(target, sources, DragDropEffects.None, targetItem);

            DragDropEffects effect;
            if (ctrl) effect = DragDropEffects.Copy;
            else if (shift) effect = DragDropEffects.Move;
            else
            {
                var sameVolume = sources.All(s => string.Equals(Path.GetPathRoot(s), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase));
                effect = sameVolume ? DragDropEffects.Move : DragDropEffects.Copy;
            }
            if ((e.AllowedEffects & effect) == 0)
                effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                    : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.None;

            // 同じフォルダへの移動は何もしない
            if (effect == DragDropEffects.Move && sources.All(s => Path.GetDirectoryName(s) is { } p && PathUtil.PathEquals(p, target)))
                effect = DragDropEffects.None;
            return new DropPlan(target, sources, effect, targetItem);
        }
        catch (Exception)
        {
            return new DropPlan(target, sources, DragDropEffects.None, targetItem);
        }
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        // 右ボタンのドラッグか（Drop の時点ではボタンが離れていて KeyStates に出ないので、ここで覚える）
        _rightDrag = (e.KeyStates & DragDropKeyStates.RightMouseButton) != 0;
        var plan = PlanDrop(e);
        e.Effects = plan?.Effect ?? DragDropEffects.None;
        SetDropHighlight(plan is { Effect: not DragDropEffects.None } ? plan.TargetItem : null);
        e.Handled = true;
    }

    private void OnListDragLeave(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        _rightDrag = false;
    }

    private void OnListDrop(object sender, DragEventArgs e)
    {
        var plan = PlanDrop(e);
        ClearDropHighlight();
        e.Handled = true;
        if (_rightDrag)
        {
            // 右ドラッグ: エクスプローラーと同じく、離した所で「ここにコピー / ここに移動 / キャンセル」を選ばせる
            _rightDrag = false;
            e.Effects = DragDropEffects.None;
            if (plan is not null && !plan.Sources.Any(s => PathUtil.IsSameOrDescendant(s, plan.TargetFolder)))
            {
                var allowed = e.AllowedEffects;
                Dispatcher.InvokeAsync(() => ShowRightDropMenu(plan, allowed), DispatcherPriority.Background);
            }
            return;
        }
        if (plan is null || plan.Effect == DragDropEffects.None)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        // 移動はこちらで済ませるので、ドラッグ元には None を返す（元を消させない）
        e.Effects = plan.Effect == DragDropEffects.Copy ? DragDropEffects.Copy : DragDropEffects.None;
        // OLE のドラッグ処理の中でファイル操作のダイアログを出さないよう、後で実行する
        Dispatcher.InvokeAsync(() => ExecuteDrop(plan), DispatcherPriority.Background);
    }

    private async void ExecuteDrop(DropPlan plan)
    {
        if (OwnerWindow is not { } w) return;
        var existing = await Task.Run(() => FileOperationTags.ExistingDestinations(plan.Sources, plan.TargetFolder));
        var result = plan.Effect == DragDropEffects.Copy
            ? await _services.FileOperations.CopyAsync(w, plan.Sources, plan.TargetFolder)
            : await _services.FileOperations.MoveAsync(w, plan.Sources, plan.TargetFolder);
        AfterTransfer(result, plan.TargetFolder, existing);
    }

    private void ShowRightDropMenu(DropPlan plan, DragDropEffects allowed)
    {
        var sameFolder = plan.Sources.All(s => Path.GetDirectoryName(s) is { } p && PathUtil.PathEquals(p, plan.TargetFolder));
        var canCopy = (allowed & DragDropEffects.Copy) != 0;
        var canMove = (allowed & DragDropEffects.Move) != 0 && !sameFolder;
        var menu = new ContextMenu { FontFamily = FontFamily };

        MenuItem Item(string text, DragDropEffects effect, bool enabled)
        {
            var mi = new MenuItem
            {
                Header = text,
                IsEnabled = enabled,
                // 左ドラッグなら行われる動作を太字に（エクスプローラーと同じ）
                FontWeight = plan.Effect == effect ? FontWeights.Bold : FontWeights.Normal,
            };
            mi.Click += (_, _) => ExecuteDrop(plan with { Effect = effect });
            return mi;
        }

        menu.Items.Add(Item("ここにコピー(_C)", DragDropEffects.Copy, canCopy));
        menu.Items.Add(Item("ここに移動(_M)", DragDropEffects.Move, canMove));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "キャンセル" });
        menu.PlacementTarget = List;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void SetDropHighlight(FileItemViewModel? item)
    {
        if (ReferenceEquals(_dropHighlight, item)) return;
        if (_dropHighlight is not null) _dropHighlight.IsDropTarget = false;
        _dropHighlight = item;
        if (item is not null) item.IsDropTarget = true;
    }

    private void ClearDropHighlight() => SetDropHighlight(null);
}
