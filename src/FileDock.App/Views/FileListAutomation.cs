using System.Windows.Automation.Peers;
using System.Windows.Controls;
using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>
/// 一覧の UI オートメーション。UI オートメーションのクライアント（支援技術・入力補助など）が聞いている間、
/// WPF はレイアウトのたびに表示中の木をたどって変化を通知する。行ごとにセル・文字・ボタン・入力欄の要素（1 行 20 個ほど）を出すと、
/// 並べ替え（行の作り直し）やタブの切替のたびに数百〜数千の通知が出て、UI スレッドが数秒止まる。
/// 行は名前（表示名）だけを持つ項目として出し、セルの中身は出さない（選択・スクロールのパターンは保つ）。
/// </summary>
internal sealed class FileListViewAutomationPeer(FileListView owner) : ListViewAutomationPeer(owner)
{
    protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new FileItemAutomationPeer(item, this);
}

/// <summary>一覧の 1 行。子の要素を持たない。</summary>
internal sealed class FileItemAutomationPeer(object item, SelectorAutomationPeer owner) : ListBoxItemAutomationPeer(item, owner)
{
    // GridView のグリッドのパターン（GetItem）は子の一覧を数えるので、null ではなく空を返す
    protected override List<AutomationPeer> GetChildrenCore() => [];

    protected override string GetNameCore() => Item is FileItemViewModel f ? f.DisplayName : base.GetNameCore();
}

/// <summary>タブの中身（FolderView）。非表示のタブの中身は UI オートメーションの木に出さない（表示中のタブだけを通知の対象にする）。</summary>
internal sealed class FolderViewAutomationPeer(UserControl owner) : UserControlAutomationPeer(owner)
{
    protected override List<AutomationPeer>? GetChildrenCore() => Owner.IsVisible ? base.GetChildrenCore() : null;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
}
