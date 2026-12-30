using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiruDock.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // 本体（App.ApplyRenderMode の既定）と同じソフトウェア描画。環境によってハードウェア描画で欠け・ちらつきが出る
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        // --update: MiruDock の「ヘルプ > 更新を確認」から起動された（DESIGN 8.1）。「更新」だけの画面で、入れた後に MiruDock を起動する
        var update = args.Any(a => string.Equals(a, "--update", StringComparison.OrdinalIgnoreCase));
        return new Application().Run(new SetupWindow(update));
    }
}

/// <summary>インストーラーの画面（1 枚。インストール → 起動。--update では更新して、そのまま MiruDock を起動して閉じる）。</summary>
internal sealed class SetupWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 40, Margin = new Thickness(0, 12, 0, 0) };
    private readonly CheckBox _desktop = new() { Content = "デスクトップにショートカットを作成", Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _primary = new() { MinWidth = 120, Padding = new Thickness(12, 4, 12, 4), IsDefault = true };
    private readonly Button _secondary = new() { Content = "キャンセル", MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
    private readonly bool _updateMode;
    private bool _installed;

    public SetupWindow(bool updateMode)
    {
        _updateMode = updateMode;
        Title = updateMode ? "MiruDock の更新" : "MiruDock のインストール";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI");
        FontSize = 14;

        var newVersion = Installer.PayloadVersion();
        var current = Installer.InstalledVersion();
        var former = current is null ? Installer.FormerVersion() : null;
        _desktop.IsChecked = System.IO.File.Exists(Installer.DesktopLink);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "MiruDock", FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = $"版: {newVersion ?? "（入れるファイルなし）"}", Margin = new Thickness(0, 4, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = former is not null
                ? $"FileDock は MiruDock に名前が変わりました。インストール済みの FileDock（{former}）を MiruDock に更新します。設定・タグ・タブはそのまま引き継ぎます。"
                : current is null
                ? $"インストール先: {Installer.InstallDir}\nこのユーザーだけに入れます（管理者の権限は不要）。"
                : $"インストール済みの版（{current}）を更新します。設定・タグ・タブはそのまま引き継ぎます。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        });
        // 更新ではショートカットの選択を出さない（今のデスクトップのショートカットの有無をそのまま引き継ぐ）
        if (!updateMode) panel.Children.Add(_desktop);
        panel.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_primary);
        buttons.Children.Add(_secondary);
        panel.Children.Add(buttons);
        Content = panel;

        _primary.Content = current is null && former is null && !updateMode ? "インストール" : "更新";
        _primary.Click += OnPrimary;
        _secondary.Click += (_, _) => Close();
        if (!Installer.HasPayload)
        {
            _primary.IsEnabled = false;
            _status.Text = "このビルドには入れるファイルが入っていません（tools\\build-setup.ps1 で作ります）。";
        }
    }

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_installed)
        {
            Installer.Launch();
            Close();
            return;
        }
        _primary.IsEnabled = false;
        _secondary.IsEnabled = false;
        _desktop.IsEnabled = false;
        var desktop = _desktop.IsChecked == true;
        try
        {
            await Task.Run(() => Installer.Install(desktop, text => Dispatcher.Invoke(() => _status.Text = text)));
            _installed = true;
            if (_updateMode)
            {
                Installer.Launch();
                Close();
                return;
            }
            _status.Text = "インストールしました。スタートメニューの「MiruDock」から起動できます。";
            _primary.Content = "MiruDock を起動";
            _secondary.Content = "閉じる";
        }
        catch (Exception ex)
        {
            _status.Text = $"インストールできませんでした: {ex.Message}";
        }
        finally
        {
            _primary.IsEnabled = true;
            _secondary.IsEnabled = true;
        }
    }
}
