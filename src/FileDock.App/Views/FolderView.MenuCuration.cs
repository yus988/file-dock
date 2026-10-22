using FileDock.App.Services;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Views;

public partial class FolderView
{
    /// <summary>
    /// 右クリックメニューの整理（DESIGN 4.6.1）。規則はメニューを開いた時点のものを使う。
    /// 設定でオフでも「最近のメニューに出た項目」は記録する（並べ替えはしない）。
    /// 背景のメニューにはダブルクリックの動作が無いので、既定の項目（太字）でも上に固定しない
    /// （拡張によっては最初の 1、2 回だけ既定を付け、並びが変わってしまうため）。
    /// </summary>
    private ShellMenuCuration BuildMenuCuration(bool background)
    {
        var settings = _services.Settings;
        IReadOnlyList<ContextMenuRule> rules = settings.ContextMenuRules?.ToList() ?? (IReadOnlyList<ContextMenuRule>)ContextMenuCurator.DefaultRules;
        return new ShellMenuCuration
        {
            Classify = e => ContextMenuCurator.Classify(rules, e.Text, e.Verb, e.IsDefault && !background),
            GroupOrder = ContextMenuCurator.GroupOrder(rules),
            Observed = entries => ContextMenuObservations.Shared.Record(entries.Select(x => (x.Text, x.Verb, x.IsDefault && !background))),
            Rearrange = settings.CurateContextMenu,
            HandlerRules = ContextMenuCurator.ResolveHandlerRules(settings.ContextMenuHandlerRules ?? (IEnumerable<ContextMenuHandlerRule>)ContextMenuCurator.DefaultHandlerRules)
                .Select(r => new ShellHandlerRule(r.Clsid, r.Group)).ToList(),
        };
    }
}
