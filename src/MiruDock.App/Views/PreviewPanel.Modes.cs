using System.Windows;

namespace MiruDock.App.Views;

/// <summary>
/// 見方が 2 つある種類の切り替え（上端の帯。DESIGN 4.14）: Markdown・HTML・SVG の「プレビュー | ソース」、Excel の「表 | 印刷イメージ」、
/// CSV の「表 | テキスト」。帯の位置と幅は、どの種類でも・どちらを選んでも同じ。
/// </summary>
public partial class PreviewPanel
{
    private Action<bool>? _modeChosen;
    private bool _settingMode;

    /// <summary>キャプチャ・確認用: 選んでいる見方の名前（帯を出していなければ "-"）。</summary>
    internal string ModeDescription => ModeBar.Visibility != Visibility.Visible ? "-"
        : (string)(FirstModeButton.IsChecked == true ? FirstModeButton : SecondModeButton).Content;

    private void InitializeModes()
    {
        FirstModeButton.Checked += (_, _) => OnModeChecked(first: true);
        SecondModeButton.Checked += (_, _) => OnModeChecked(first: false);
    }

    private void OnModeChecked(bool first)
    {
        if (!_settingMode) _modeChosen?.Invoke(first);
    }

    /// <summary>帯を出す。chosen は、ユーザーが選び替えたときだけ呼ぶ（true = 左）。</summary>
    private void ShowModes(string first, string second, bool firstSelected, Action<bool> chosen)
    {
        _modeChosen = chosen;
        FirstModeButton.Content = first;
        SecondModeButton.Content = second;
        _settingMode = true;
        FirstModeButton.IsChecked = firstSelected;
        SecondModeButton.IsChecked = !firstSelected;
        _settingMode = false;
        ModeBar.Visibility = Visibility.Visible;
    }

    private void ClearModes()
    {
        _modeChosen = null;
        ModeBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>キャプチャ用: 左（true）・右の見方を押したのと同じ。</summary>
    internal void ChooseModeForCapture(bool first) => (first ? FirstModeButton : SecondModeButton).IsChecked = true;
}
