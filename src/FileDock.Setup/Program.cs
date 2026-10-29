using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileDock.Setup;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // 本体（App.ApplyRenderMode の既定）と同じソフトウェア描画。環境によってハードウェア描画で欠け・ちらつきが出る
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        return new Application().Run(new SetupWindow());
    }
}

/// <summary>インストーラーの画面（1 枚。インストール → 起動）。</summary>
internal sealed class SetupWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 40, Margin = new Thickness(0, 12, 0, 0) };
    private readonly CheckBox _desktop = new() { Content = "デスクトップにショートカットを作成", Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _primary = new() { MinWidth = 120, Padding = new Thickness(12, 4, 12, 4), IsDefault = true };
    private readonly Button _secondary = new() { Content = "キャンセル", MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
    private bool _installed;

    public SetupWindow()
    {
        Title = "FileDock のインストール";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI");
        FontSize = 14;

        var newVersion = Installer.PayloadVersion();
        var current = Installer.InstalledVersion();
        _desktop.IsChecked = System.IO.File.Exists(Installer.DesktopLink);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "FileDock", FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = $"版: {newVersion ?? "（入れるファイルなし）"}", Margin = new Thickness(0, 4, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = current is null
                ? $"インストール先: {Installer.InstallDir}\nこのユーザーだけに入れます（管理者の権限は不要）。"
                : $"インストール済みの版（{current}）を更新します。設定・タグ・タブはそのまま引き継ぎます。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        });
        panel.Children.Add(_desktop);
        panel.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_primary);
        buttons.Children.Add(_secondary);
        panel.Children.Add(buttons);
        Content = panel;

        _primary.Content = current is null ? "インストール" : "更新";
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
            _status.Text = "インストールしました。スタートメニューの「FileDock」から起動できます。";
            _primary.Content = "FileDock を起動";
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
