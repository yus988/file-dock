using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FileDock.Core.Preview.Syntax;

namespace FileDock.App.Views;

/// <summary>
/// プレビューのテキスト（DESIGN 4.14）: 読み取り専用のエディター風の表示。等幅・左に行番号・折り返しなし。
/// 拡張子で分かる言語は色付けする（SyntaxHighlighter。描く行だけ字句に分け、範囲ごとに文字色を変える）。
/// 見えている行だけを描く（ScrollViewer の中に置く IScrollInfo。ピクセル単位）。
/// マウスで文字単位に選択（ダブルクリックで単語、トリプルクリックで行）、Ctrl+C でコピー、Ctrl+A ですべて選択。
/// 行番号の列は横スクロールしない。横幅は最長行の文字数からの見込みと、描いた行の実際の幅の大きい方。
/// </summary>
public sealed class TextLinesView : FrameworkElement, IScrollInfo
{
    private const double TextPaddingLeft = 8;
    private const double TextPaddingRight = 16;
    private const double GutterPaddingLeft = 10;
    private const double GutterPaddingRight = 8;
    // 見えている行の前後これだけ離れた行の描画用テキストは捨てる
    private const int KeepDistance = 200;

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(TextLinesView),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(TextLinesView),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(TextLinesView),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(nameof(Background), typeof(Brush), typeof(TextLinesView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineNumberBrushProperty = DependencyProperty.Register(nameof(LineNumberBrush), typeof(Brush), typeof(TextLinesView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnFontChanged));

    public static readonly DependencyProperty GutterLineBrushProperty = DependencyProperty.Register(nameof(GutterLineBrush), typeof(Brush), typeof(TextLinesView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(nameof(SelectionBrush), typeof(Brush), typeof(TextLinesView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SyntaxCommentBrushProperty = RegisterSyntaxBrush(nameof(SyntaxCommentBrush));
    public static readonly DependencyProperty SyntaxStringBrushProperty = RegisterSyntaxBrush(nameof(SyntaxStringBrush));
    public static readonly DependencyProperty SyntaxNumberBrushProperty = RegisterSyntaxBrush(nameof(SyntaxNumberBrush));
    public static readonly DependencyProperty SyntaxKeywordBrushProperty = RegisterSyntaxBrush(nameof(SyntaxKeywordBrush));
    public static readonly DependencyProperty SyntaxTypeBrushProperty = RegisterSyntaxBrush(nameof(SyntaxTypeBrush));
    public static readonly DependencyProperty SyntaxKeyBrushProperty = RegisterSyntaxBrush(nameof(SyntaxKeyBrush));

    private static DependencyProperty RegisterSyntaxBrush(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(TextLinesView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnFontChanged));

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public Brush? LineNumberBrush
    {
        get => (Brush?)GetValue(LineNumberBrushProperty);
        set => SetValue(LineNumberBrushProperty, value);
    }

    public Brush? GutterLineBrush
    {
        get => (Brush?)GetValue(GutterLineBrushProperty);
        set => SetValue(GutterLineBrushProperty, value);
    }

    public Brush? SelectionBrush
    {
        get => (Brush?)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public Brush? SyntaxCommentBrush
    {
        get => (Brush?)GetValue(SyntaxCommentBrushProperty);
        set => SetValue(SyntaxCommentBrushProperty, value);
    }

    public Brush? SyntaxStringBrush
    {
        get => (Brush?)GetValue(SyntaxStringBrushProperty);
        set => SetValue(SyntaxStringBrushProperty, value);
    }

    public Brush? SyntaxNumberBrush
    {
        get => (Brush?)GetValue(SyntaxNumberBrushProperty);
        set => SetValue(SyntaxNumberBrushProperty, value);
    }

    public Brush? SyntaxKeywordBrush
    {
        get => (Brush?)GetValue(SyntaxKeywordBrushProperty);
        set => SetValue(SyntaxKeywordBrushProperty, value);
    }

    public Brush? SyntaxTypeBrush
    {
        get => (Brush?)GetValue(SyntaxTypeBrushProperty);
        set => SetValue(SyntaxTypeBrushProperty, value);
    }

    public Brush? SyntaxKeyBrush
    {
        get => (Brush?)GetValue(SyntaxKeyBrushProperty);
        set => SetValue(SyntaxKeyBrushProperty, value);
    }

    /// <summary>コピーの書き込み先（クリップボード）。</summary>
    public Action<string>? CopyText { get; set; }

    private IReadOnlyList<string> _lines = [];
    private int _longestCells;
    private SyntaxHighlighter? _highlighter;
    private readonly Dictionary<int, FormattedText> _texts = [];
    private readonly Dictionary<int, FormattedText> _numbers = [];
    private Typeface? _typeface;
    private double _cellWidth;
    private double _lineHeight;
    private double _measuredWidth;

    private Size _extent;
    private Size _viewport;
    private Vector _offset;

    // 選択（行・文字位置）。_anchor == _caret なら選択なし
    private TextPos _anchor;
    private TextPos _caret;
    private bool _selecting;

    private readonly record struct TextPos(int Line, int Column) : IComparable<TextPos>
    {
        public int CompareTo(TextPos other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    }

    public TextLinesView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        ClipToBounds = true;
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "コピー", InputGestureText = "Ctrl+C" };
        copy.Click += (_, _) => Copy();
        var selectAll = new MenuItem { Header = "すべて選択", InputGestureText = "Ctrl+A" };
        selectAll.Click += (_, _) => SelectAll();
        menu.Items.Add(copy);
        menu.Items.Add(selectAll);
        menu.Opened += (_, _) => copy.IsEnabled = HasSelection;
        ContextMenu = menu;
    }

    /// <summary>
    /// 表示する行（longestCells は最長行の表示幅。半角 = 1、全角 = 2）。highlighter があれば色付けする（同じ lines から作ったもの）。
    /// 先頭へ戻し、選択を外す。
    /// </summary>
    public void SetLines(IReadOnlyList<string> lines, int longestCells, SyntaxHighlighter? highlighter = null)
    {
        _lines = lines;
        _longestCells = longestCells;
        _highlighter = highlighter;
        _texts.Clear();
        _numbers.Clear();
        _measuredWidth = 0;
        _offset = default;
        _anchor = _caret = default;
        _selecting = false;
        InvalidateMeasure();
        InvalidateVisual();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public int LineCount => _lines.Count;

    private bool HasSelection => _anchor != _caret;

    private static void OnFontChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TextLinesView)d;
        view._typeface = null;
        view._texts.Clear();
        view._numbers.Clear();
        view._measuredWidth = 0;
    }

    // ---- 寸法 ----

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private void EnsureMetrics()
    {
        if (_typeface is not null) return;
        _typeface = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var zero = MakeText("0", Foreground);
        _cellWidth = Math.Max(1, zero.WidthIncludingTrailingWhitespace);
        _lineHeight = Math.Ceiling(FontSize * 1.4);
    }

    private FormattedText MakeText(string text, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface!, FontSize, brush, PixelsPerDip);

    private double GutterWidth
    {
        get
        {
            var digits = Math.Max(2, _lines.Count.ToString(CultureInfo.InvariantCulture).Length);
            return Math.Ceiling(GutterPaddingLeft + digits * _cellWidth + GutterPaddingRight);
        }
    }

    private double TextLeft => GutterWidth + TextPaddingLeft;

    private double ContentWidth => Math.Max(_longestCells * _cellWidth, _measuredWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureMetrics();
        var w = double.IsInfinity(availableSize.Width) ? TextLeft + ContentWidth + TextPaddingRight : availableSize.Width;
        var h = double.IsInfinity(availableSize.Height) ? _lines.Count * _lineHeight : availableSize.Height;
        UpdateScrollInfo(new Size(w, h));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UpdateScrollInfo(finalSize);
        return finalSize;
    }

    private void UpdateScrollInfo(Size viewport)
    {
        var extent = new Size(Math.Max(viewport.Width, TextLeft + ContentWidth + TextPaddingRight), _lines.Count * _lineHeight + 4);
        if (viewport == _viewport && extent == _extent) return;
        _viewport = viewport;
        _extent = extent;
        _offset.X = Math.Clamp(_offset.X, 0, Math.Max(0, _extent.Width - _viewport.Width));
        _offset.Y = Math.Clamp(_offset.Y, 0, Math.Max(0, _extent.Height - _viewport.Height));
        ScrollOwner?.InvalidateScrollInfo();
    }

    // ---- 描画 ----

    private FormattedText TextOf(int line)
    {
        if (_texts.TryGetValue(line, out var ft)) return ft;
        ft = MakeText(_lines[line], Foreground);
        if (_highlighter is not null) ApplySyntax(ft, line);
        _texts[line] = ft;
        if (ft.WidthIncludingTrailingWhitespace > _measuredWidth)
        {
            // 見込みより広い行があった: 横の範囲を広げる（描画の後で）
            _measuredWidth = ft.WidthIncludingTrailingWhitespace;
            Dispatcher.InvokeAsync(() => UpdateScrollInfo(_viewport));
        }
        return ft;
    }

    private void ApplySyntax(FormattedText ft, int line)
    {
        foreach (var span in _highlighter!.SpansOf(line))
        {
            if (BrushOf(span.Class) is { } brush) ft.SetForegroundBrush(brush, span.Start, span.Length);
        }
    }

    private Brush? BrushOf(SyntaxClass cls) => cls switch
    {
        SyntaxClass.Comment => SyntaxCommentBrush,
        SyntaxClass.String => SyntaxStringBrush,
        SyntaxClass.Number => SyntaxNumberBrush,
        SyntaxClass.Keyword => SyntaxKeywordBrush,
        SyntaxClass.Type => SyntaxTypeBrush,
        SyntaxClass.Key => SyntaxKeyBrush,
        _ => null,
    };

    private FormattedText NumberOf(int line)
    {
        if (_numbers.TryGetValue(line, out var ft)) return ft;
        ft = MakeText((line + 1).ToString(CultureInfo.InvariantCulture), LineNumberBrush ?? Foreground);
        _numbers[line] = ft;
        return ft;
    }

    private (int First, int Last) VisibleLines()
    {
        if (_lines.Count == 0 || _lineHeight <= 0) return (0, -1);
        var first = Math.Max(0, (int)Math.Floor(_offset.Y / _lineHeight));
        var last = Math.Min(_lines.Count - 1, (int)Math.Ceiling((_offset.Y + _viewport.Height) / _lineHeight));
        return (first, last);
    }

    protected override void OnRender(DrawingContext dc)
    {
        EnsureMetrics();
        var size = new Size(ActualWidth, ActualHeight);
        // 地を塗る（何も無い所でもクリック・ホイールを受ける）
        dc.DrawRectangle(Background ?? Brushes.Transparent, null, new Rect(size));
        var (first, last) = VisibleLines();
        TrimCaches(first, last);
        var gutter = GutterWidth;

        dc.PushClip(new RectangleGeometry(new Rect(gutter, 0, Math.Max(0, size.Width - gutter), size.Height)));
        var (selStart, selEnd) = Ordered();
        for (var i = first; i <= last; i++)
        {
            var y = i * _lineHeight - _offset.Y;
            var ft = TextOf(i);
            var origin = new Point(TextLeft - _offset.X, y + (_lineHeight - ft.Height) / 2);
            if (HasSelection && SelectionBrush is { } selection && i >= selStart.Line && i <= selEnd.Line)
                DrawSelection(dc, selection, ft, i, origin, y, selStart, selEnd);
            dc.DrawText(ft, origin);
        }
        dc.Pop();

        if (GutterLineBrush is { } line)
            dc.DrawRectangle(line, null, new Rect(gutter - 1, 0, 1, size.Height));
        for (var i = first; i <= last; i++)
        {
            var number = NumberOf(i);
            var y = i * _lineHeight - _offset.Y;
            dc.DrawText(number, new Point(gutter - GutterPaddingRight - number.WidthIncludingTrailingWhitespace, y + (_lineHeight - number.Height) / 2));
        }
    }

    private void DrawSelection(DrawingContext dc, Brush brush, FormattedText ft, int line, Point origin, double y, TextPos start, TextPos end)
    {
        var length = _lines[line].Length;
        var from = line == start.Line ? start.Column : 0;
        var to = line == end.Line ? end.Column : length;
        var left = origin.X + XOf(ft, from);
        var right = origin.X + XOf(ft, to);
        // 次の行へ続く選択は、改行の分を少し塗る
        if (line < end.Line) right += _cellWidth / 2;
        if (right > left) dc.DrawRectangle(brush, null, new Rect(left, y, right - left, _lineHeight));
    }

    /// <summary>行頭から column 文字目の前までの幅。</summary>
    private static double XOf(FormattedText ft, int column)
    {
        if (column <= 0) return 0;
        var length = ft.Text.Length;
        if (column >= length) return ft.WidthIncludingTrailingWhitespace;
        return ft.BuildHighlightGeometry(new Point(0, 0), 0, column)?.Bounds.Right ?? 0;
    }

    private void TrimCaches(int first, int last)
    {
        if (_texts.Count < 2 * KeepDistance + 100) return;
        foreach (var key in _texts.Keys.Where(k => k < first - KeepDistance || k > last + KeepDistance).ToList())
        {
            _texts.Remove(key);
            _numbers.Remove(key);
        }
    }

    // ---- 選択・コピー ----

    private (TextPos Start, TextPos End) Ordered() => _anchor.CompareTo(_caret) <= 0 ? (_anchor, _caret) : (_caret, _anchor);

    /// <summary>この位置（この要素の座標）にいちばん近い文字の境目。</summary>
    private TextPos HitTest(Point p)
    {
        if (_lines.Count == 0) return default;
        var line = (int)Math.Floor((p.Y + _offset.Y) / _lineHeight);
        if (line < 0) return new TextPos(0, 0);
        if (line >= _lines.Count) return new TextPos(_lines.Count - 1, _lines[^1].Length);
        var x = p.X + _offset.X - TextLeft;
        var text = _lines[line];
        var ft = TextOf(line);
        if (x <= 0 || text.Length == 0) return new TextPos(line, 0);
        if (x >= ft.WidthIncludingTrailingWhitespace) return new TextPos(line, text.Length);
        // XOf(lo) <= x < XOf(hi) となる境目を二分探索で探す
        int lo = 0, hi = text.Length;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (XOf(ft, mid) <= x) lo = mid;
            else hi = mid;
        }
        var column = x - XOf(ft, lo) > (XOf(ft, hi) - XOf(ft, lo)) / 2 ? hi : lo;
        // サロゲートの組の間には置かない
        if (column > 0 && column < text.Length && char.IsLowSurrogate(text[column])) column--;
        return new TextPos(line, column);
    }

    public void SelectAll()
    {
        if (_lines.Count == 0) return;
        _anchor = new TextPos(0, 0);
        _caret = new TextPos(_lines.Count - 1, _lines[^1].Length);
        InvalidateVisual();
    }

    /// <summary>選んでいる文字列（行の区切りは CRLF）。</summary>
    public string SelectedText
    {
        get
        {
            if (!HasSelection) return string.Empty;
            var (start, end) = Ordered();
            if (start.Line == end.Line) return _lines[start.Line][start.Column..end.Column];
            var sb = new StringBuilder();
            sb.Append(_lines[start.Line].AsSpan(start.Column)).Append("\r\n");
            for (var i = start.Line + 1; i < end.Line; i++) sb.Append(_lines[i]).Append("\r\n");
            sb.Append(_lines[end.Line].AsSpan(0, end.Column));
            return sb.ToString();
        }
    }

    private void Copy()
    {
        if (HasSelection) CopyText?.Invoke(SelectedText);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var pos = HitTest(e.GetPosition(this));
        if (e.ClickCount == 2)
        {
            SelectWord(pos);
        }
        else if (e.ClickCount >= 3)
        {
            _anchor = new TextPos(pos.Line, 0);
            _caret = pos.Line + 1 < _lines.Count ? new TextPos(pos.Line + 1, 0) : new TextPos(pos.Line, _lines.Count == 0 ? 0 : _lines[pos.Line].Length);
        }
        else
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) _anchor = pos;
            _caret = pos;
            _selecting = CaptureMouse();
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void SelectWord(TextPos pos)
    {
        if (_lines.Count == 0) return;
        var text = _lines[pos.Line];
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
        int start = pos.Column, end = pos.Column;
        if (start < text.Length && !IsWord(text[start]) && (start == 0 || !IsWord(text[start - 1])))
        {
            // 単語の外（記号・空白）は 1 文字
            end = start + 1;
        }
        else
        {
            while (start > 0 && IsWord(text[start - 1])) start--;
            while (end < text.Length && IsWord(text[end])) end++;
        }
        _anchor = new TextPos(pos.Line, start);
        _caret = new TextPos(pos.Line, Math.Min(end, text.Length));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_selecting) return;
        var p = e.GetPosition(this);
        // 外へ出たらその方向へ送る
        if (p.Y < 0) SetVerticalOffset(_offset.Y - _lineHeight);
        else if (p.Y > _viewport.Height) SetVerticalOffset(_offset.Y + _lineHeight);
        if (p.X < GutterWidth) SetHorizontalOffset(_offset.X - _cellWidth * 2);
        else if (p.X > _viewport.Width) SetHorizontalOffset(_offset.X + _cellWidth * 2);
        _caret = HitTest(p);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_selecting) return;
        _selecting = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _selecting = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.C when ctrl:
            case Key.Insert when ctrl:
                Copy();
                break;
            case Key.A when ctrl:
                SelectAll();
                break;
            case Key.PageUp:
                PageUp();
                break;
            case Key.PageDown:
                PageDown();
                break;
            case Key.Home when ctrl:
                SetVerticalOffset(0);
                SetHorizontalOffset(0);
                break;
            case Key.End when ctrl:
                SetVerticalOffset(double.MaxValue);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // Shift + ホイールは横
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;
        SetHorizontalOffset(_offset.X - e.Delta / 120.0 * _cellWidth * 6);
        e.Handled = true;
    }

    // ---- IScrollInfo ----

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    public void SetVerticalOffset(double offset)
    {
        var max = Math.Max(0, _extent.Height - _viewport.Height);
        offset = Math.Clamp(double.IsNaN(offset) ? 0 : offset, 0, max);
        if (offset.Equals(_offset.Y)) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateVisual();
    }

    public void SetHorizontalOffset(double offset)
    {
        var max = Math.Max(0, _extent.Width - _viewport.Width);
        offset = Math.Clamp(double.IsNaN(offset) ? 0 : offset, 0, max);
        if (offset.Equals(_offset.X)) return;
        _offset.X = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateVisual();
    }

    private double WheelLines => Math.Max(1, SystemParameters.WheelScrollLines) * _lineHeight;

    public void LineUp() => SetVerticalOffset(_offset.Y - _lineHeight);
    public void LineDown() => SetVerticalOffset(_offset.Y + _lineHeight);
    public void PageUp() => SetVerticalOffset(_offset.Y - Math.Max(_lineHeight, _viewport.Height - _lineHeight));
    public void PageDown() => SetVerticalOffset(_offset.Y + Math.Max(_lineHeight, _viewport.Height - _lineHeight));
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - WheelLines);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + WheelLines);
    public void LineLeft() => SetHorizontalOffset(_offset.X - _cellWidth * 2);
    public void LineRight() => SetHorizontalOffset(_offset.X + _cellWidth * 2);
    public void PageLeft() => SetHorizontalOffset(_offset.X - Math.Max(_cellWidth, _viewport.Width - GutterWidth - _cellWidth * 4));
    public void PageRight() => SetHorizontalOffset(_offset.X + Math.Max(_cellWidth, _viewport.Width - GutterWidth - _cellWidth * 4));
    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - _cellWidth * 6);
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + _cellWidth * 6);

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;

    /// <summary>キャプチャ用: 縦の位置を全体の比（0〜1）で移す。</summary>
    internal void ScrollToFraction(double fraction) => SetVerticalOffset(Math.Clamp(fraction, 0, 1) * Math.Max(0, _extent.Height - _viewport.Height));
}
