using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileDock.App.Views;

namespace FileDock.App;

/// <summary>更新の知らせ（DESIGN 8.1）: タイトルバーの「更新があります」と「ヘルプ > 更新を確認」。</summary>
public partial class MainWindow
{
    private Button? _updateNotice;

    private void InitializeUpdateNotice()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = "", // Download
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Margin = new Thickness(0, 1, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock { Text = "更新があります", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        _updateNotice = new Button
        {
            Content = content,
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "新しい版の FileDock があります（クリックで内容と更新）",
            // 知らせが無いときも場所を取っておき、出たときにタイトルを動かさない（DESIGN 4.12）
            Visibility = Visibility.Hidden,
        };
        _updateNotice.SetResourceReference(ForegroundProperty, "AccentBrush");
        _updateNotice.SetResourceReference(BorderBrushProperty, "AccentBrush");
        _updateNotice.Click += (_, _) => UpdateWindow.ShowFor(this, _services, checkNow: false);
        TitleBar.Notice = _updateNotice;

        _services.Updates.UpdateFound += OnUpdateFound;
        Closed += (_, _) => _services.Updates.UpdateFound -= OnUpdateFound;
    }

    private void OnUpdateFound(object? sender, EventArgs e) => ShowUpdateNotice();

    /// <summary>タイトルバーに「更新があります」を出す（キャプチャの確認からも呼ぶ）。</summary>
    internal void ShowUpdateNotice()
    {
        if (_updateNotice is not null) _updateNotice.Visibility = Visibility.Visible;
    }

    private void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => UpdateWindow.ShowFor(this, _services, checkNow: true);
}
