using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiruDock.App.Services;
using MiruDock.Core.Paths;
using MiruDock.Core.Settings;

namespace MiruDock.App.Views;

/// <summary>
/// 設定画面（DESIGN 4.11）。変更はその場で AppServices.UpdateSettings に渡し（保存 + 全タブへ即時反映）、
/// 「閉じる」で閉じるだけ（取り消しは無い）。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private static SettingsWindow? _open;

    private readonly AppServices _services;
    private bool _loading;

    private SettingsWindow(AppServices services)
    {
        _services = services;
        Title = "設定 - MiruDock";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        // 小さい画面（1366x768、1080p の 150% など）では作業領域に収め、中身をスクロールさせる
        MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 40);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Yu Gothic UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        Content = Build();
    }

    /// <summary>設定画面を開く（既に開いていれば前面へ）。</summary>
    public static void ShowFor(Window owner, AppServices services)
    {
        if (_open is { IsLoaded: true })
        {
            _open.Activate();
            return;
        }
        _open = new SettingsWindow(services) { Owner = owner };
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>キャプチャモード用: 所有者なしで作る（表示位置は呼び出し側が決める）。</summary>
    internal static Window CreateForCapture(AppServices services) => new SettingsWindow(services)
    {
        WindowStartupLocation = WindowStartupLocation.Manual,
        ShowActivated = false,
    };

    private AppSettings S => _services.Settings;

    private void Update(Action<AppSettings> mutate)
    {
        if (_loading) return;
        _services.UpdateSettings(mutate);
    }

    private UIElement Build()
    {
        _loading = true;
        var root = new StackPanel();

        root.Children.Add(Section("起動"));
        root.Children.Add(Check("起動時に前回のタブとレイアウトを復元する", S.RestoreSessionOnStartup, v => Update(s => s.RestoreSessionOnStartup = v)));
        var startup = new TextBox { Text = S.StartupFolder ?? string.Empty, Padding = new Thickness(4, 2, 4, 2) };
        startup.LostFocus += (_, _) =>
        {
            var text = startup.Text.Trim();
            Update(s => s.StartupFolder = text.Length == 0 ? null : text);
        };
        root.Children.Add(Row("復元しないときに開くフォルダー（空ならユーザーフォルダー）", startup));
        root.Children.Add(Check("起動時に新しい版を確認する（GitHub のリリース。「ヘルプ > 更新を確認」でいつでも確認できます）",
            S.CheckUpdatesOnStartup, v => Update(s => s.CheckUpdatesOnStartup = v)));
        var installed = _services.Updates.Installed;
        root.Children.Add(Subtle(new TextBlock
        {
            Text = "この版: " + (installed.IsKnown ? installed.Display + (installed.IsDevBuild ? "（開発版）" : string.Empty) : "不明"),
            Margin = new Thickness(0, 2, 0, 0),
        }));

        root.Children.Add(Section("表示"));
        root.Children.Add(Row("テーマ", ThemeChoice()));
        root.Children.Add(Row("操作中のペインの枠の色", PaneFrameChoice()));
        root.Children.Add(Check("隠しファイルを表示する（Ctrl+H）", S.ShowHiddenFiles, v => Update(s => s.ShowHiddenFiles = v)));
        root.Children.Add(Check("ファイル名拡張子を表示する", S.ShowFileExtensions, v => Update(s => s.ShowFileExtensions = v)));
        root.Children.Add(Check("一覧の空き部分のダブルクリックで上の階層へ", S.DoubleClickBackgroundGoesUp, v => Update(s => s.DoubleClickBackgroundGoesUp = v)));
        root.Children.Add(Row("既定の表示モード（表示モードを記憶していないフォルダー）", ViewModeChoice()));
        root.Children.Add(Check("日時・サイズの列は、最初のクリックで新しい順・大きい順に並べる", S.DateAndSizeSortDescendingFirst,
            v => Update(s => s.DateAndSizeSortDescendingFirst = v)));
        root.Children.Add(Row("タブ名の最大幅（半角換算。全角 1 文字 = 2）",
            Number(S.TabTitleMaxUnits, 4, 120, v => Update(s => s.TabTitleMaxUnits = v))));
        root.Children.Add(Row("一覧のフォントサイズ",
            Number((int)Math.Round(S.ListFontSize), 9, 24, v => Update(s => s.ListFontSize = v))));
        root.Children.Add(Check("GPU で描画する（表示が乱れる場合はオフ）", S.UseHardwareRendering, v => Update(s => s.UseHardwareRendering = v)));
        root.Children.Add(Subtle(new TextBlock
        {
            Text = "描画方式の変更は MiruDock の再起動後に反映されます。",
            Margin = new Thickness(22, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        }));

        root.Children.Add(Section("タブ"));
        root.Children.Add(Row("タブの幅（すべて同じ幅。右端がそろうように少し広がります）",
            Number(S.TabWidth, 90, 320, v => Update(s => s.TabWidth = v))));
        root.Children.Add(Row("タブの並べ方（タブ帯に収まらないとき）", TabRowsChoice()));
        root.Children.Add(Row("最大行数（超えたらその行数のまま横スクロール）",
            Number(S.MaxTabRows, 1, 5, v => Update(s => s.MaxTabRows = v))));
        root.Children.Add(Check("同じフォルダーが開いていれば、そのタブを使う", S.ReuseOpenFolderTab, v => Update(s => s.ReuseOpenFolderTab = v)));
        root.Children.Add(Subtle(new TextBlock
        {
            Text = "他のアプリ・2 つ目の起動から開いたフォルダー、クイックアクセスなどのクリック・ドラッグが対象です。Ctrl+T・中クリック・「新しいタブで開く」は常に新しいタブです。",
            Margin = new Thickness(22, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        }));

        root.Children.Add(BuildDefaultAppSection());

        root.Children.Add(Section("プレビュー"));
        root.Children.Add(Check("プレビューで動画・音声を自動再生する", S.PreviewAutoPlay, v => Update(s => s.PreviewAutoPlay = v)));
        root.Children.Add(Check("Space で大きなプレビュー（クイックルック）", S.QuickLookOnSpace, v => Update(s => s.QuickLookOnSpace = v)));
        root.Children.Add(Check("Word・PowerPoint を自動で変換し、原本どおりに表示する", S.AutoConvertDocuments, v => Update(s => s.AutoConvertDocuments = v)));
        root.Children.Add(Subtle(new TextBlock
        {
            Text = "入っている Office を裏で使います。オフのとき・Office が無いときは、MiruDock が描く簡易表示です。",
            Margin = new Thickness(22, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        }));
        root.Children.Add(Check("インターネットから入手した文書（Word など）も、確かめずに変換してプレビュー", S.ConvertInternetDocuments, v => Update(s => s.ConvertInternetDocuments = v)));
        root.Children.Add(Check("クイックルックをウィンドウいっぱいに表示（オフなら一回り小さく重ねて表示）", S.QuickLookFillWindow, v => Update(s => s.QuickLookFillWindow = v)));

        root.Children.Add(BuildGestureSection());

        root.Children.Add(Section("パスのコピー"));
        var format = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var formats = new (PathCopyFormat Format, string Label)[]
        {
            (PathCopyFormat.Plain, "通常（C:\\…）"),
            (PathCopyFormat.Quoted, "引用符付き（\"C:\\…\"）"),
            (PathCopyFormat.ForwardSlash, "スラッシュ区切り（C:/…）"),
            (PathCopyFormat.NameOnly, "名前のみ"),
        };
        foreach (var (f, label) in formats) format.Items.Add(new ComboBoxItem { Content = label, Tag = f });
        format.SelectedIndex = Math.Max(0, Array.FindIndex(formats, x => x.Format == S.DefaultPathCopyFormat));
        format.SelectionChanged += (_, _) =>
        {
            if (format.SelectedItem is ComboBoxItem { Tag: PathCopyFormat f }) Update(s => s.DefaultPathCopyFormat = f);
        };
        root.Children.Add(Row("既定の形式（Ctrl+Shift+C・ボタン）", format));

        root.Children.Add(Section("自動更新"));
        root.Children.Add(Row("ポーリング間隔（秒。ネットワークドライブ・監視できないときだけ使う）",
            Number(S.PollingIntervalSeconds, 1, 120, v => Update(s => s.PollingIntervalSeconds = v))));

        root.Children.Add(BuildContextMenuSection());

        root.Children.Add(Section("タグ"));
        var dbPath = _services.TagStore.DatabasePath;
        var dbRow = new DockPanel();
        var open = new Button { Content = "フォルダーを開く", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        open.Click += (_, _) => _services.Launcher.RevealInExplorer(dbPath);
        DockPanel.SetDock(open, Dock.Right);
        dbRow.Children.Add(open);
        var dbText = new TextBox
        {
            Text = dbPath,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dbText.SetResourceReference(ForegroundProperty, "TextMediumBrush");
        dbRow.Children.Add(dbText);
        root.Children.Add(Row("タグ DB の場所（変更は settings.json の TagDatabasePath。再起動後に有効）", dbRow));
        root.Children.Add(Subtle(new TextBlock
        {
            Text = $"設定ファイル: {Path.Combine(_services.SettingsStore.DataDirectory, "settings.json")}",
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        }));

        var close = new Button { Content = "閉じる", IsCancel = true, MinWidth = 90, Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 16) };
        close.Click += (_, _) => Close();
        // Esc で閉じたときも、編集中の欄を確定させる（フォーカス移動で LostFocus が走る）
        Closing += (_, _) => close.Focus();

        _loading = false;
        // 「閉じる」はスクロールの外に置いて、画面が低くても常に押せるようにする
        var layout = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(20, 16, 20, 8), Child = root },
        });
        return layout;
    }

    /// <summary>既定の表示モード（DESIGN 4.3.1）。</summary>
    private ComboBox ViewModeChoice()
    {
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var mode in ViewModes.MenuOrder)
            combo.Items.Add(new ComboBoxItem { Content = ViewModes.Label(mode), Tag = mode, IsSelected = mode == S.DefaultViewMode });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: ViewMode m }) Update(s => s.DefaultViewMode = m);
        };
        return combo;
    }

    /// <summary>タブの並べ方（DESIGN 4.1）。</summary>
    private ComboBox TabRowsChoice()
    {
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        combo.Items.Add(new ComboBoxItem { Content = "1 行（スクロール）", Tag = false, IsSelected = !S.WrapTabs });
        combo.Items.Add(new ComboBoxItem { Content = "複数行に折り返す", Tag = true, IsSelected = S.WrapTabs });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: bool wrap }) Update(s => s.WrapTabs = wrap);
        };
        return combo;
    }

    /// <summary>テーマ（DESIGN 4.12）。変更はその場で全ウィンドウへ反映される。</summary>
    private ComboBox ThemeChoice()
    {
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var themes = new (AppTheme Theme, string Label)[]
        {
            (AppTheme.System, "システムに合わせる"),
            (AppTheme.Light, "ライト"),
            (AppTheme.Dark, "ダーク"),
        };
        foreach (var (theme, label) in themes)
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = theme, IsSelected = theme == S.Theme });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: AppTheme t }) Update(s => s.Theme = t);
        };
        return combo;
    }

    private ComboBox PaneFrameChoice()
    {
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var colors = new (PaneFrameColor Color, string Label)[]
        {
            (PaneFrameColor.Purple, "紫（既定）"),
            (PaneFrameColor.Orange, "オレンジ"),
            (PaneFrameColor.Yellow, "黄"),
            (PaneFrameColor.Red, "赤"),
            (PaneFrameColor.Blue, "青（タブの線と同じ）"),
            (PaneFrameColor.None, "枠を出さない"),
        };
        foreach (var (color, label) in colors)
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = color, IsSelected = color == S.ActivePaneFrameColor });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: PaneFrameColor c }) Update(s => s.ActivePaneFrameColor = c);
        };
        return combo;
    }

    /// <summary>補足の文字色（テーマのリソース参照）にする。</summary>
    private static T Subtle<T>(T text) where T : TextBlock
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
        return text;
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 12, 0, 6),
    };

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var cb = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 3, 0, 3) };
        cb.Checked += (_, _) => changed(true);
        cb.Unchecked += (_, _) => changed(false);
        return cb;
    }

    private static FrameworkElement Row(string label, UIElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(control);
        return panel;
    }

    /// <summary>整数の入力欄（範囲外・数字以外は入力確定時に戻す）。</summary>
    private static FrameworkElement Number(int value, int min, int max, Action<int> changed)
    {
        var box = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 2, 4, 2) };
        var current = value;
        void Commit()
        {
            if (int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            {
                v = Math.Clamp(v, min, max);
                if (v != current)
                {
                    current = v;
                    changed(v);
                }
            }
            box.Text = current.ToString(CultureInfo.InvariantCulture);
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Commit();
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(box);
        panel.Children.Add(Subtle(new TextBlock
        {
            Text = $"（{min}〜{max}）",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        }));
        return panel;
    }
}
