using System.Windows.Input;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>固定サイズのセルを折り返して並べるときの計算（UI に依存しない。テスト対象）。</summary>
public static class WrapLayout
{
    /// <summary>1 行に入る列数（最低 1）。</summary>
    public static int Columns(double viewportWidth, double itemWidth)
    {
        if (itemWidth <= 0 || double.IsNaN(viewportWidth) || double.IsInfinity(viewportWidth)) return 1;
        return Math.Max(1, (int)Math.Floor((viewportWidth + 0.5) / itemWidth));
    }

    public static int Rows(int count, int columns) => count <= 0 ? 0 : (count + Math.Max(1, columns) - 1) / Math.Max(1, columns);

    /// <summary>
    /// 要素を作る項目の範囲（first..last、両端を含む）。見えている行の前後に bufferRows 行ずつ足す。
    /// 項目が無ければ (0, -1)。
    /// </summary>
    public static (int First, int Last) RealizedRange(double offset, double viewportHeight, double itemHeight, int columns, int count, int bufferRows)
    {
        if (count <= 0 || itemHeight <= 0) return (0, -1);
        columns = Math.Max(1, columns);
        var rows = Rows(count, columns);
        var firstRow = (int)Math.Floor(Math.Max(0, offset) / itemHeight) - bufferRows;
        var lastRow = (int)Math.Ceiling((Math.Max(0, offset) + Math.Max(0, viewportHeight)) / itemHeight) - 1 + bufferRows;
        firstRow = Math.Clamp(firstRow, 0, rows - 1);
        lastRow = Math.Clamp(lastRow, firstRow, rows - 1);
        return (firstRow * columns, Math.Min(count - 1, (lastRow + 1) * columns - 1));
    }

    /// <summary>index の項目が見えるようにする縦のオフセット（見えていれば今のまま）。</summary>
    public static double OffsetToReveal(int index, int columns, double itemHeight, double offset, double viewportHeight)
    {
        if (index < 0 || itemHeight <= 0) return offset;
        var top = index / Math.Max(1, columns) * itemHeight;
        var bottom = top + itemHeight;
        if (top < offset) return top;
        if (bottom > offset + viewportHeight) return Math.Max(0, bottom - viewportHeight);
        return offset;
    }

    /// <summary>
    /// 矢印・Home・End・PageUp・PageDown で移る先の項目番号。動かないキーなら -1。
    /// 上下は列数ぶん、PageUp/Down は見えている行数ぶん移る（端で止まる）。
    /// </summary>
    public static int Navigate(Key key, int current, int count, int columns, int rowsPerPage)
    {
        if (count <= 0) return -1;
        columns = Math.Max(1, columns);
        rowsPerPage = Math.Max(1, rowsPerPage);
        if (current < 0 || current >= count)
            return key is Key.End ? count - 1 : key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.PageUp or Key.PageDown ? 0 : -1;
        return key switch
        {
            Key.Left => Math.Max(0, current - 1),
            Key.Right => Math.Min(count - 1, current + 1),
            Key.Up => current - columns >= 0 ? current - columns : current,
            Key.Down => current + columns < count ? current + columns
                // 最後の行が短いとき、下に項目が無ければ最後の項目へ（エクスプローラーと同じ）
                : current / columns < Rows(count, columns) - 1 ? count - 1 : current,
            Key.Home => 0,
            Key.End => count - 1,
            Key.PageUp => Math.Max(current % columns, current - columns * rowsPerPage),
            Key.PageDown => PageDown(current, count, columns, rowsPerPage),
            _ => -1,
        };
    }

    private static int PageDown(int current, int count, int columns, int rowsPerPage)
    {
        var target = current + columns * rowsPerPage;
        if (target < count) return target;
        // 最後の行の同じ列（無ければ最後の項目）
        var lastRowStart = (Rows(count, columns) - 1) * columns;
        return Math.Min(count - 1, lastRowStart + current % columns);
    }
}

/// <summary>表示モードの並び（Ctrl+ホイールで順に移る）と表示名。</summary>
public static class ViewModes
{
    /// <summary>詳細 ↔ タイル ↔ 中 ↔ 大 ↔ 特大。端で止まる。</summary>
    public static ViewMode Step(ViewMode mode, int direction)
    {
        var next = (int)mode + Math.Sign(direction);
        return (ViewMode)Math.Clamp(next, (int)ViewMode.Details, (int)ViewMode.ExtraLargeIcons);
    }

    public static bool IsIconLike(ViewMode mode) => mode != ViewMode.Details;

    public static string Label(ViewMode mode) => mode switch
    {
        ViewMode.Tiles => "タイル",
        ViewMode.MediumIcons => "中アイコン",
        ViewMode.LargeIcons => "大アイコン",
        ViewMode.ExtraLargeIcons => "特大アイコン",
        _ => "詳細",
    };

    /// <summary>エクスプローラーと同じ Ctrl+Shift+数字。</summary>
    public static string Gesture(ViewMode mode) => mode switch
    {
        ViewMode.ExtraLargeIcons => "Ctrl+Shift+1",
        ViewMode.LargeIcons => "Ctrl+Shift+2",
        ViewMode.MediumIcons => "Ctrl+Shift+3",
        ViewMode.Details => "Ctrl+Shift+6",
        ViewMode.Tiles => "Ctrl+Shift+7",
        _ => string.Empty,
    };

    public static ViewMode? FromDigit(int digit) => digit switch
    {
        1 => ViewMode.ExtraLargeIcons,
        2 => ViewMode.LargeIcons,
        3 => ViewMode.MediumIcons,
        6 => ViewMode.Details,
        7 => ViewMode.Tiles,
        _ => null,
    };

    /// <summary>メニューに並べる順（エクスプローラーと同じく大きい順）。</summary>
    public static IReadOnlyList<ViewMode> MenuOrder { get; } =
        [ViewMode.ExtraLargeIcons, ViewMode.LargeIcons, ViewMode.MediumIcons, ViewMode.Details, ViewMode.Tiles];

    /// <summary>アイコン・サムネイルの一辺（DIP）。</summary>
    public static int ImageSize(ViewMode mode) => mode switch
    {
        ViewMode.MediumIcons => 48,
        ViewMode.LargeIcons => 96,
        ViewMode.ExtraLargeIcons => 192,
        ViewMode.Tiles => 48,
        _ => 16,
    };

    /// <summary>セルの大きさ（DIP）。fontSize は一覧のフォントサイズ（名前 2 行ぶんの高さに使う）。</summary>
    public static (double Width, double Height) CellSize(ViewMode mode, double fontSize)
    {
        var line = Math.Ceiling(fontSize * 1.34);
        return mode switch
        {
            ViewMode.Tiles => (Math.Max(240, Math.Ceiling(fontSize * 20)), Math.Max(60, Math.Ceiling(line * 3 + 10))),
            ViewMode.MediumIcons => (Math.Max(96, Math.Ceiling(fontSize * 7.4)), 48 + 12 + line * 2 + 8),
            ViewMode.LargeIcons => (124, 96 + 12 + line * 2 + 8),
            ViewMode.ExtraLargeIcons => (216, 192 + 12 + line * 2 + 8),
            _ => (0, 0),
        };
    }
}

/// <summary>絞り込みボックスの段階（DESIGN 4.3）。</summary>
public enum FilterBoxStage { Wide, Medium, Narrow, Button }

public static class FilterBoxLayout
{
    /// <summary>ペイン幅がこれ未満ならアイコンだけのボタンにする。</summary>
    public const double ButtonBelowPaneWidth = 520;

    /// <summary>ペイン幅がこれ未満ならタグのチップを隠す（アドレスバーの幅を確保する）。</summary>
    public const double ChipsBelowPaneWidth = 820;

    /// <summary>ボタンから一時的に広げたときの幅。</summary>
    public const double ExpandedWidth = 160;

    public static FilterBoxStage Stage(double paneWidth) => paneWidth switch
    {
        < ButtonBelowPaneWidth => FilterBoxStage.Button,
        < 640 => FilterBoxStage.Narrow,
        < ChipsBelowPaneWidth => FilterBoxStage.Medium,
        _ => FilterBoxStage.Wide,
    };

    public static double BoxWidth(FilterBoxStage stage) => stage switch
    {
        FilterBoxStage.Wide => 190,
        FilterBoxStage.Medium => 150,
        FilterBoxStage.Narrow => 120,
        _ => ExpandedWidth,
    };

    /// <summary>
    /// 収まる最も長いプレースホルダー（途中で切らない）。どれも収まらなければ空。
    /// available は文字に使える幅、measure は文字列の幅を返す関数。
    /// </summary>
    public static string Placeholder(double available, Func<string, double> measure, params string[] candidates)
    {
        foreach (var c in candidates)
            if (measure(c) <= available) return c;
        return string.Empty;
    }
}
