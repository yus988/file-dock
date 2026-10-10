using FileDock.App.Services;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Views;

public partial class FolderView
{
    /// <summary>右クリックメニューの整理（DESIGN 4.6.1）。設定でオフなら null。規則はメニューを開いた時点のものを使う。</summary>
    private ShellMenuCuration? BuildMenuCuration()
    {
        var settings = _services.Settings;
        if (!settings.CurateContextMenu) return null;
        IReadOnlyList<ContextMenuRule> rules = settings.ContextMenuRules?.ToList() ?? (IReadOnlyList<ContextMenuRule>)ContextMenuCurator.DefaultRules;
        return new ShellMenuCuration
        {
            Classify = e => ContextMenuCurator.Classify(rules, e.Text, e.Verb, e.IsDefault),
            GroupOrder = ContextMenuCurator.GroupOrder(rules),
            Observed = entries => ContextMenuObservations.Shared.Record(entries.Select(x => (x.Text, x.Verb))),
        };
    }
}
