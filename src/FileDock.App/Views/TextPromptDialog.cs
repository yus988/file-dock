using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>1 行の文字列を入力する小さなダイアログ（お気に入りの名前変更など）。</summary>
public sealed class TextPromptDialog : Window
{
    private readonly TextBox _box;

    private TextPromptDialog(string title, string label, string initial)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Yu Gothic UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
        _box = new TextBox { Text = initial, Padding = new Thickness(4, 3, 4, 3) };
        root.Children.Add(_box);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 84, Padding = new Thickness(8, 3, 8, 3) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) =>
        {
            _box.Focus();
            Keyboard.Focus(_box);
            _box.SelectAll();
        };
    }

    /// <summary>モーダルで表示し、入力された文字列（キャンセルなら null）を返す。</summary>
    public static string? Prompt(Window owner, string title, string label, string initial)
    {
        var dlg = new TextPromptDialog(title, label, initial) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg._box.Text : null;
    }
}
