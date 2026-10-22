using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>設定画面の「右クリックメニュー」（DESIGN 4.6.1・4.6.2）。</summary>
public sealed partial class SettingsWindow
{
    private const string TopLabel = "上に表示";
    private const string HiddenLabel = "非表示";
    private const string DefaultItemLabel = "上に表示（既定）";

    private List<ContextMenuRule> _menuRules = [];
    private ListBox? _ruleList;
    private ListBox? _recentList;
    private TextBox? _ruleMatch;
    private ComboBox? _ruleTarget;
    private List<ContextMenuHandlerRule> _handlerRules = [];
    private StackPanel? _handlerRows;

    private UIElement BuildContextMenuSection()
    {
        _menuRules = S.ContextMenuRules?.ToList() ?? ContextMenuCurator.DefaultRules.ToList();
        var panel = new StackPanel();
        panel.Children.Add(Section("右クリックメニュー"));
        panel.Children.Add(Check("シェルの項目を整理する（よく使う項目を上に、残りをサブメニューへ）", S.CurateContextMenu,
            v => Update(s => s.CurateContextMenu = v)));
        panel.Children.Add(Note("Shift+右クリックでは整理せず、すべての項目を出します。"));

        panel.Children.Add(new TextBlock
        {
            Text = "規則（上から順に調べ、最初に当たったものを使います）",
            Margin = new Thickness(0, 8, 0, 3),
            TextWrapping = TextWrapping.Wrap,
        });
        _ruleList = new ListBox { Height = 210, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(_ruleList, ScrollBarVisibility.Disabled);
        ForwardWheelAtEdges(_ruleList);
        _ruleList.SelectionChanged += (_, _) =>
        {
            if (_ruleList.SelectedItem is ListBoxItem { Tag: ContextMenuRule r }) FillEditor(r.Match, r.Target);
        };
        panel.Children.Add(_ruleList);

        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        buttons.Children.Add(SmallButton("上へ", () => MoveRule(-1)));
        buttons.Children.Add(SmallButton("下へ", () => MoveRule(1)));
        buttons.Children.Add(SmallButton("削除", DeleteRule));
        var reset = SmallButton("既定に戻す", ResetRules);
        DockPanel.SetDock(reset, Dock.Right);
        reset.Margin = new Thickness(0);
        buttons.Children.Add(reset);
        panel.Children.Add(buttons);

        // 規則の編集欄（一覧・最近の項目で選んだものが入る）
        var editor = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddCell(editor, new TextBlock { Text = "一致する名前", Margin = new Thickness(0, 0, 0, 3) }, 0, 0);
        AddCell(editor, new TextBlock { Text = "置き場所", Margin = new Thickness(8, 0, 0, 3) }, 0, 1);
        _ruleMatch = new TextBox { Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center };
        _ruleMatch.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) ApplyRuleFromEditor();
        };
        AddCell(editor, _ruleMatch, 1, 0);
        _ruleTarget = new ComboBox { IsEditable = true, Width = 130, Margin = new Thickness(8, 0, 0, 0) };
        AddCell(editor, _ruleTarget, 1, 1);
        var apply = new Button { Content = "規則にする", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        apply.Click += (_, _) => ApplyRuleFromEditor();
        AddCell(editor, apply, 1, 2);
        panel.Children.Add(editor);
        panel.Children.Add(Note("名前の一部（大文字小文字・& は区別しない）、verb:動詞、re:正規表現 で指定します。置き場所は一覧から選ぶか、新しいサブメニュー名を入力します。"));

        panel.Children.Add(new TextBlock
        {
            Text = "最近のメニューに出た項目（選ぶと上の欄に入ります）",
            Margin = new Thickness(0, 10, 0, 3),
            TextWrapping = TextWrapping.Wrap,
        });
        _recentList = new ListBox { Height = 170, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(_recentList, ScrollBarVisibility.Disabled);
        ForwardWheelAtEdges(_recentList);
        _recentList.SelectionChanged += (_, _) =>
        {
            if (_recentList.SelectedItem is ListBoxItem { Tag: ObservedMenuEntry e })
                FillEditor(ContextMenuObservations.MatchFor(e), Classify(e));
        };
        panel.Children.Add(_recentList);
        panel.Children.Add(Note("「上に表示（既定）」は太字の既定の項目（ダブルクリックと同じ動作）で、規則に関係なく上に出ます。"));

        // 遅いシェル拡張（DESIGN 4.6.2）
        _handlerRules = S.ContextMenuHandlerRules?.ToList() ?? ContextMenuCurator.DefaultHandlerRules.ToList();
        var handlerHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 3), LastChildFill = true };
        var resetHandlers = SmallButton("既定に戻す", ResetHandlerRules);
        resetHandlers.Margin = new Thickness(0);
        DockPanel.SetDock(resetHandlers, Dock.Right);
        handlerHeader.Children.Add(resetHandlers);
        handlerHeader.Children.Add(new TextBlock { Text = "遅い拡張の読み込み", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(handlerHeader);
        _handlerRows = new StackPanel();
        panel.Children.Add(_handlerRows);
        panel.Children.Add(Note("右クリックのメニューを遅くしていた拡張です。後から読み込むと、そのサブメニューを開いたときに読み込みます。Shift+右クリックでは、いつもすべて読み込みます。"));

        RefreshHandlerRows();
        RefreshRuleList(-1);
        RefreshRecentList();
        RefreshTargetChoices();
        return panel;
    }

    private string Classify(ObservedMenuEntry e) => ContextMenuCurator.Classify(_menuRules, e.Text, e.Verb);

    private void RefreshHandlerRows()
    {
        if (_handlerRows is null) return;
        _handlerRows.Children.Clear();
        for (int i = 0; i < _handlerRules.Count; i++)
        {
            var index = i;
            var rule = _handlerRules[i];
            var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AddCell(row, new TextBlock
            {
                Text = rule.Name,
                ToolTip = rule.Clsid,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }, 0, 0);
            // 行き先の候補: 読み込みなし / 毎回 / 各サブメニューを開いたとき
            var choices = new List<(string Label, string Target)>
            {
                ("読み込みなし", ContextMenuCurator.SkipHandler),
                ("毎回読み込み", ContextMenuCurator.LoadHandler),
            };
            foreach (var g in ContextMenuCurator.GroupOrder(_menuRules))
                choices.Add(($"後から読み込み（「{g}」を開いたとき）", g));
            var current = rule.Target?.Trim() ?? "";
            if (current.Length > 0 && !choices.Any(c => c.Target.Equals(current, StringComparison.OrdinalIgnoreCase)))
                choices.Add(($"後から読み込み（「{current}」を開いたとき）", current));
            var combo = new ComboBox { Width = 260, Margin = new Thickness(8, 0, 0, 0) };
            foreach (var c in choices) combo.Items.Add(new ComboBoxItem { Content = c.Label, Tag = c.Target });
            combo.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Target.Equals(current, StringComparison.OrdinalIgnoreCase)));
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is not ComboBoxItem { Tag: string target }) return;
                _handlerRules[index] = _handlerRules[index] with { Target = target };
                var copy = _handlerRules.ToList();
                Update(s => s.ContextMenuHandlerRules = copy);
            };
            AddCell(row, combo, 0, 1);
            _handlerRows.Children.Add(row);
        }
    }

    private void ResetHandlerRules()
    {
        _handlerRules = ContextMenuCurator.DefaultHandlerRules.ToList();
        Update(s => s.ContextMenuHandlerRules = null);
        RefreshHandlerRows();
    }

    private static string TargetLabel(string target) => ContextMenuCurator.NormalizeTarget(target) switch
    {
        ContextMenuCurator.Top => TopLabel,
        ContextMenuCurator.Hidden => HiddenLabel,
        var t => t,
    };

    private static string ParseTargetLabel(string label)
    {
        var t = label.Trim();
        if (t == TopLabel) return ContextMenuCurator.Top;
        if (t == HiddenLabel) return ContextMenuCurator.Hidden;
        return ContextMenuCurator.NormalizeTarget(t);
    }

    private void FillEditor(string match, string target)
    {
        if (_ruleMatch is null || _ruleTarget is null) return;
        _ruleMatch.Text = match;
        _ruleTarget.Text = TargetLabel(target);
    }

    /// <summary>
    /// 編集欄の内容を規則にする。一覧で選んでいる規則と同じ名前なら、その場で置き場所を変える。
    /// それ以外は同じ名前の規則を外して先頭へ入れる（先に当たる規則に負けないように）。
    /// </summary>
    private void ApplyRuleFromEditor()
    {
        if (_ruleMatch is null || _ruleTarget is null || _ruleList is null) return;
        var match = _ruleMatch.Text.Trim();
        if (match.Length == 0) return;
        var rule = new ContextMenuRule(match, ParseTargetLabel(_ruleTarget.Text));
        int selected = _ruleList.SelectedIndex;
        int index;
        if (selected >= 0 && selected < _menuRules.Count && string.Equals(_menuRules[selected].Match, match, StringComparison.OrdinalIgnoreCase))
        {
            _menuRules[selected] = rule;
            index = selected;
        }
        else
        {
            _menuRules.RemoveAll(r => string.Equals(r.Match.Trim(), match, StringComparison.OrdinalIgnoreCase));
            _menuRules.Insert(0, rule);
            index = 0;
        }
        SaveRules(index);
    }

    private void MoveRule(int delta)
    {
        if (_ruleList is null) return;
        int i = _ruleList.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _menuRules.Count) return;
        (_menuRules[i], _menuRules[j]) = (_menuRules[j], _menuRules[i]);
        SaveRules(j);
    }

    private void DeleteRule()
    {
        if (_ruleList is null) return;
        int i = _ruleList.SelectedIndex;
        if (i < 0 || i >= _menuRules.Count) return;
        _menuRules.RemoveAt(i);
        SaveRules(Math.Min(i, _menuRules.Count - 1));
    }

    private void ResetRules()
    {
        _menuRules = ContextMenuCurator.DefaultRules.ToList();
        Update(s => s.ContextMenuRules = null);
        RefreshRuleList(-1);
        RefreshRecentList();
        RefreshTargetChoices();
    }

    private void SaveRules(int select)
    {
        var copy = _menuRules.ToList();
        Update(s => s.ContextMenuRules = copy);
        RefreshRuleList(select);
        RefreshRecentList();
        RefreshTargetChoices();
    }

    private void RefreshRuleList(int select)
    {
        if (_ruleList is null) return;
        _ruleList.Items.Clear();
        foreach (var r in _menuRules)
            _ruleList.Items.Add(new ListBoxItem { Tag = r, Content = TwoColumns(r.Match, TargetLabel(r.Target), null) });
        if (select >= 0 && select < _ruleList.Items.Count)
        {
            _ruleList.SelectedIndex = select;
            _ruleList.ScrollIntoView(_ruleList.Items[select]);
        }
    }

    private void RefreshRecentList()
    {
        if (_recentList is null) return;
        var keep = (_recentList.SelectedItem as ListBoxItem)?.Tag as ObservedMenuEntry;
        _recentList.Items.Clear();
        var recent = ContextMenuObservations.Shared.Snapshot();
        if (recent.Count == 0)
        {
            _recentList.Items.Add(new ListBoxItem
            {
                IsEnabled = false,
                Content = Subtle(new TextBlock { Text = "まだありません。右クリックメニューを開くと、ここに出ます。", TextWrapping = TextWrapping.Wrap }),
            });
            return;
        }
        foreach (var e in recent)
        {
            var placement = e.IsDefault ? DefaultItemLabel : TargetLabel(Classify(e));
            var item = new ListBoxItem { Tag = e, Content = TwoColumns(e.Text.Length > 0 ? e.Text : "（名前なし）", placement, e.Verb) };
            _recentList.Items.Add(item);
            if (keep == e) item.IsSelected = true;
        }
    }

    private void RefreshTargetChoices()
    {
        if (_ruleTarget is null) return;
        var text = _ruleTarget.Text;
        _ruleTarget.Items.Clear();
        var choices = new List<string> { TopLabel };
        foreach (var g in ContextMenuCurator.GroupOrder(_menuRules))
            if (!choices.Contains(g, StringComparer.OrdinalIgnoreCase)) choices.Add(g);
        choices.Add(HiddenLabel);
        foreach (var c in choices) _ruleTarget.Items.Add(c);
        _ruleTarget.Text = text;
    }

    /// <summary>左に名前（＋小さく動詞）、右に置き場所。</summary>
    private static Grid TwoColumns(string left, string right, string? verb)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        name.Inlines.Add(new System.Windows.Documents.Run(left));
        if (!string.IsNullOrEmpty(verb))
        {
            var run = new System.Windows.Documents.Run("  " + verb);
            run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SubtleTextBrush");
            name.Inlines.Add(run);
        }
        name.ToolTip = string.IsNullOrEmpty(verb) ? left : $"{left}\n動詞: {verb}";
        grid.Children.Add(name);
        var target = Subtle(new TextBlock { Text = right, Margin = new Thickness(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(target, 1);
        grid.Children.Add(target);
        return grid;
    }

    private static Button SmallButton(string text, Action onClick)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static TextBlock Note(string text) => Subtle(new TextBlock
    {
        Text = text,
        Margin = new Thickness(0, 2, 0, 4),
        TextWrapping = TextWrapping.Wrap,
    });

    private static void AddCell(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    /// <summary>一覧の端まで来たらホイールを外側（設定画面のスクロール）へ回す。</summary>
    private static void ForwardWheelAtEdges(ListBox list)
    {
        list.PreviewMouseWheel += (_, e) =>
        {
            var sv = FindDescendant<ScrollViewer>(list);
            bool atTop = sv is null || sv.VerticalOffset <= 0;
            bool atBottom = sv is null || sv.VerticalOffset >= sv.ScrollableHeight;
            if ((e.Delta > 0 && !atTop) || (e.Delta < 0 && !atBottom)) return;
            e.Handled = true;
            if (VisualTreeHelper.GetParent(list) is UIElement parent)
                parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = list });
        };
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }
}
