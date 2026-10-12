using System.Windows;
using System.Windows.Controls;
using FileDock.App.Services;

namespace FileDock.App.Views;

/// <summary>設定画面の「既定のアプリ」（DESIGN 4.11）。状態はレジストリから読み、settings.json には持たない。</summary>
public sealed partial class SettingsWindow
{
    private UIElement BuildDefaultAppSection()
    {
        var registration = FolderOpenerRegistration.CreateForCurrentUser();
        var panel = new StackPanel();
        panel.Children.Add(Section("既定のアプリ"));
        bool enabled;
        try
        {
            enabled = registration.IsEnabled;
        }
        catch (Exception ex)
        {
            AppLog.Error("フォルダーを開くアプリの登録状態を読めませんでした", ex);
            enabled = false;
        }
        var check = new CheckBox { Content = "フォルダを開くときに FileDock を使う（エクスプローラーの代わり）", IsChecked = enabled, Margin = new Thickness(0, 3, 0, 3) };
        var reverting = false;
        void Apply(bool on)
        {
            if (reverting) return;
            try
            {
                if (on)
                {
                    var exe = FolderOpenerRegistration.ResolveExePath(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.ProcessPath, System.IO.File.Exists)
                        ?? throw new InvalidOperationException("FileDock.exe の場所が分かりません。");
                    registration.Enable(exe);
                }
                else
                {
                    registration.Disable();
                }
                // 他のアプリの「エクスプローラーで表示」をタブで受けるのも同じ設定に従う
                if (Owner is MainWindow main) main.ShellWindows.SetEnabled(on);
            }
            catch (Exception ex)
            {
                AppLog.Error($"フォルダーを開くアプリの{(on ? "登録" : "解除")}に失敗", ex);
                if (on)
                {
                    // 途中まで書いた分を戻す（半端な状態でフォルダーが開けなくならないように）
                    try
                    {
                        registration.Disable();
                    }
                    catch (Exception rollback)
                    {
                        AppLog.Error("フォルダーを開くアプリの登録の巻き戻しに失敗", rollback);
                    }
                }
                MessageBox.Show(this, $"{(on ? "設定" : "解除")}できませんでした。\n\n{ex.Message}", "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
                reverting = true;
                check.IsChecked = !on;
                reverting = false;
            }
        }
        check.Checked += (_, _) => Apply(true);
        check.Unchecked += (_, _) => Apply(false);
        panel.Children.Add(check);
        panel.Children.Add(Note("Win+E や『PC』『ごみ箱』などはエクスプローラーのまま"));
        return panel;
    }
}
