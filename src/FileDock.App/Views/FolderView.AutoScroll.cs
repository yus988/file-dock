using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>
/// 一覧の中ボタン（DESIGN 4.3）: 名前（詳細表示の名前のセル、アイコン・タイル表示の項目）の上では従来どおり新しいタブで開く。
/// それ以外（空き部分・ほかの列・アイコンの間）では自動スクロール（AutoScroller）。
/// </summary>
public partial class FolderView
{
    private AutoScroller? _autoScroller;

    private void InitializeAutoScroll()
    {
        // マウスは FolderView が捕まえる（AutoScroller の説明）。終わるきっかけのイベントも FolderView で受ける
        _autoScroller = new AutoScroller(this, List, () => ListScrollViewer, AutoScrollVerticalUnit);
        List.PreviewMouseDown += OnListPreviewMouseDownAutoScroll;
        PreviewMouseDown += OnPreviewMouseDownAutoScroll;
        PreviewMouseMove += (_, e) =>
        {
            if (_autoScroller.IsActive) _autoScroller.OnMouseMove(e.GetPosition(List));
        };
        PreviewMouseUp += (_, e) =>
        {
            if (!_autoScroller.IsActive || e.ChangedButton != MouseButton.Middle) return;
            _autoScroller.OnMiddleButtonUp();
            e.Handled = true;
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (!_autoScroller.IsActive) return;
            _autoScroller.Stop();
            e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!_autoScroller.IsActive) return;
            _autoScroller.Stop();
            if (e.Key == Key.Escape) e.Handled = true;
        };
    }

    /// <summary>縦の位置の 1 単位のピクセル数: 詳細表示は項目単位（行の高さ）、アイコン表示はピクセル単位。</summary>
    private double AutoScrollVerticalUnit()
    {
        if (IsIconMode || ListScrollViewer is not { CanContentScroll: true }) return 1;
        for (var i = 0; i < List.Items.Count; i++)
        {
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement { ActualHeight: > 0 } row) return row.ActualHeight;
        }
        return 22;
    }

    private void OnListPreviewMouseDownAutoScroll(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _autoScroller is not { IsActive: false } scroller) return;
        if (e.OriginalSource is not DependencyObject d || IsNameHit(d)) return; // 名前の上は OnListMouseDown（新しいタブ）
        if (FindAncestor<GridViewColumnHeader>(d) is not null || FindAncestor<ScrollBar>(d) is not null) return;
        if (scroller.Start(e.GetPosition(List))) e.Handled = true;
    }

    /// <summary>続けている自動スクロールは、次のクリック（どのボタンでも）で終える。そのクリックは一覧へ渡さない。</summary>
    private void OnPreviewMouseDownAutoScroll(object sender, MouseButtonEventArgs e)
    {
        if (_autoScroller is not { IsActive: true } scroller || scroller.IsPressed) return;
        scroller.Stop();
        e.Handled = true;
    }

    /// <summary>名前の上か: 詳細表示は名前の列のセル、アイコン・タイル表示は項目のセル全体。</summary>
    private bool IsNameHit(DependencyObject source)
    {
        if (ItemFromSource(source) is null) return false;
        if (IsIconMode) return true;
        // 名前の列の幅の中か（文字の上でなくてよい。2026-10-18 ユーザー指示: 文字の右の空きでも選べるように）。
        // 列は並べ替えられるので、表示順に幅を足して名前の列の左右を出す
        if (FindAncestor<ListViewItem>(source) is not { } row || FindDescendant<GridViewRowPresenter>(row) is not { } presenter) return false;
        var x = Mouse.GetPosition(presenter).X;
        var left = 0.0;
        foreach (var col in Columns.Columns)
        {
            // 先頭の列なら、行の左の余白も名前の列に含める
            if (ReferenceEquals(col, NameColumn)) return (left == 0 || x >= left) && x < left + col.ActualWidth;
            left += col.ActualWidth;
        }
        return false;
    }

    // ---- キャプチャ用（DESIGN 6） ----

    /// <summary>一覧の中央で中ボタンを押して離した状態（続ける自動スクロール）にし、起点から offset の位置で seconds 秒ぶん動かす。</summary>
    internal string StartAutoScrollForCapture(Vector offset, double seconds)
    {
        if (_autoScroller is not { } scroller) return "なし";
        var before = ListScrollViewer?.VerticalOffset ?? 0;
        if (!scroller.Start(new Point(List.ActualWidth / 2, List.ActualHeight / 2), forCapture: true)) return "始められません（スクロールできない）";
        scroller.OnMiddleButtonUp();
        scroller.AdvanceForCapture(offset, seconds);
        UpdateLayout();
        return $"縦の位置 {before:0.##} → {ListScrollViewer?.VerticalOffset:0.##}（続けて表示中: {scroller.IsActive}）";
    }
}
