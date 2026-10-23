using FileDock.App.Services;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Views;

public partial class FolderView
{
    /// <summary>通常の右クリックで FileDock が自分で出しているシェルの動詞（「その他のオプション」に重ねない）。</summary>
    private static readonly string[] NativeMenuVerbs =
        ["open", "explore", "cut", "copy", "paste", "link", "delete", "rename", "properties", "pintohome", "copyaspath"];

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
            // 「その他のオプション ▸」（DESIGN 4.6.3）: FileDock の項目で出している物は重ねない。「その他」は中身をそのまま並べる
            RestExcludedVerbs = NativeMenuVerbs,
            RestExcludedGroups = ["Dropbox"],
            RestFlattenedGroup = ContextMenuCurator.Other,
        };
    }

    /// <summary>
    /// 起動後に 1 回、今のフォルダー（項目と背景）のシェルのメニューを裏で組み立てておく（DESIGN 4.6.3）。
    /// プロセスで最初の組み立てではパッケージのアプリの項目（Code で開く など）が欠け、拡張の読み込みも遅いため。
    /// 整理の規則は読み込まない拡張を決めるのにだけ使う（記録・並べ替えはしない。Observed は UI スレッド専用）。
    /// </summary>
    internal void WarmUpContextMenu()
    {
        if (ViewModel.CurrentPath is not { } folder || !System.IO.Directory.Exists(folder)) return;
        var curation = BuildMenuCuration(background: false);
        _services.ContextMenu.WarmUp([(folder, false), (folder, true)], new ShellMenuCuration
        {
            Classify = _ => null,
            Rearrange = curation.Rearrange,
            HandlerRules = curation.HandlerRules,
        });
    }
}
