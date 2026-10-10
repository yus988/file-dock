using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileDock.App.Views;

namespace FileDock.App.Tests;

/// <summary>VirtualizingWrapPanel を実際の ListBox に載せた確認（STA のスレッドで画面外のウィンドウに出す）。</summary>
public class VirtualizingWrapPanelTests
{
    private const double CellWidth = 50;
    private const double CellHeight = 20;

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }

    private sealed class Host : IDisposable
    {
        public ObservableCollection<string> Items { get; } = new(Enumerable.Range(0, 500).Select(i => $"i{i:D3}"));
        public ListBox List { get; }
        public Window Window { get; }

        public Host(double width)
        {
            var factory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
            factory.SetValue(VirtualizingWrapPanel.ItemWidthProperty, CellWidth);
            factory.SetValue(VirtualizingWrapPanel.ItemHeightProperty, CellHeight);
            List = new ListBox
            {
                ItemsSource = Items,
                ItemsPanel = new ItemsPanelTemplate(factory),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
            };
            VirtualizingPanel.SetIsVirtualizing(List, true);
            VirtualizingPanel.SetVirtualizationMode(List, VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(List, System.Windows.Controls.ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(List, System.Windows.Controls.ScrollBarVisibility.Hidden);
            Window = new Window
            {
                Content = List,
                Width = width,
                Height = 240,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                SizeToContent = SizeToContent.Manual,
            };
            Window.Show();
            Window.UpdateLayout();
        }

        public VirtualizingWrapPanel Panel => FindPanel(List) ?? throw new InvalidOperationException("パネルがありません");

        private static VirtualizingWrapPanel? FindPanel(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is VirtualizingWrapPanel p) return p;
                if (FindPanel(child) is { } found) return found;
            }
            return null;
        }

        /// <summary>要素のある項目がすべて自分の番号の位置に並び、パネルの子が重複していないこと。</summary>
        public void AssertConsistent()
        {
            var panel = Panel;
            var columns = panel.ColumnCount;
            var seen = 0;
            for (var index = 0; index < Items.Count; index++)
            {
                if (List.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem container) continue;
                if (VisualTreeHelper.GetParent(container) != panel) continue;
                seen++;
                Assert.Equal(Items[index], container.DataContext);
                var at = container.TranslatePoint(new Point(0, 0), panel);
                Assert.Equal(index % columns * CellWidth, at.X, 1);
                Assert.Equal(index / columns * CellHeight - panel.VerticalOffset, at.Y, 1);
            }
            Assert.True(seen > 0);
            var children = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(panel)).Select(i => VisualTreeHelper.GetChild(panel, i)).ToList();
            Assert.Equal(children.Count, children.Distinct().Count());
        }

        public void Dispose() => Window.Close();
    }

    [Fact]
    public void MovingItems_KeepsContainersInPlace_WithoutExceptions()
    {
        RunSta(() =>
        {
            using var host = new Host(width: 250); // 5 列
            host.AssertConsistent();
            // 見えている → 後ろ（見えている）、後ろ → 前、見えている → 見えない、見えない → 見えている、見えない同士
            foreach (var (from, to) in new[] { (2, 20), (20, 2), (3, 400), (400, 3), (25, 5), (160, 170), (165, 2) })
            {
                host.Items.Move(from, to);
                host.Window.UpdateLayout();
                host.AssertConsistent();
            }
            // 移動の後のスクロールでも崩れない
            host.Panel.SetVerticalOffset(150);
            host.Window.UpdateLayout();
            host.AssertConsistent();
            host.Items.Move(40, 10);
            host.Window.UpdateLayout();
            host.AssertConsistent();
        });
    }

    [Fact]
    public void ChangingColumnCount_KeepsTheTopItemVisible()
    {
        RunSta(() =>
        {
            using var host = new Host(width: 250);
            host.Panel.ScrollToIndexTop(300);
            host.Window.UpdateLayout();
            Assert.Equal(300, host.Panel.FirstVisibleIndex);

            var before = host.Panel.ColumnCount;
            foreach (var width in new[] { 550.0, 150.0 }) // 列を増やす・減らす
            {
                host.Window.Width = width;
                host.Window.UpdateLayout();
                var columns = host.Panel.ColumnCount;
                Assert.NotEqual(before, columns);
                before = columns;
                var top = host.Panel.FirstVisibleIndex;
                Assert.InRange(300, top, top + columns - 1); // 上端の行に 300 が残る
            }
        });
    }
}
