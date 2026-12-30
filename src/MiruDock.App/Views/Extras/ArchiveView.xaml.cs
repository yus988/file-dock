using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MiruDock.App.Services;
using MiruDock.Core.Text;
using MiruDock.Documents;
using MiruDock.Documents.Archives;

namespace MiruDock.App.Views.Extras;

/// <summary>圧縮ファイル・ディスク イメージの中の一覧（フォルダを折りたためる木。中身は展開しない）。</summary>
public partial class ArchiveView : UserControl
{
    private ArchiveTree? _tree;
    private int _version;

    public ArchiveView() => InitializeComponent();

    /// <summary>読み込んで表示する（読み取りは UI スレッドの外）。</summary>
    public async Task<PreviewLoadResult> LoadAsync(string path, CancellationToken ct)
    {
        Clear();
        var version = _version;
        try
        {
            var (contents, tree) = await Task.Run(() =>
            {
                var read = ArchiveListing.Read(path, ct);
                return (read, new ArchiveTree(read.Entries, ct));
            }, ct);
            if (version != _version || ct.IsCancellationRequested) return PreviewLoadResult.Cancelled;
            _tree = tree;
            Rows.ItemsSource = tree.VisibleRows();
            SummaryText.Text = Summarize(contents);
            return PreviewLoadResult.Ok;
        }
        catch (OperationCanceledException)
        {
            return PreviewLoadResult.Cancelled;
        }
        catch (DocumentReadException ex)
        {
            return version == _version ? PreviewLoadResult.Failed(ex.Message) : PreviewLoadResult.Cancelled;
        }
    }

    public void Clear()
    {
        _version++;
        _tree = null;
        Rows.ItemsSource = null;
        SummaryText.Text = string.Empty;
        ScrollToTop();
    }

    /// <summary>下端の「N 個のファイル・合計 X（圧縮後 Y）」。</summary>
    internal static string Summarize(ArchiveContents contents)
    {
        var text = $"{contents.FileCount.ToString("#,0", CultureInfo.InvariantCulture)} 個のファイル";
        // 大きさの分からない項目だけのときは合計を出さない
        if (contents.TotalSize > 0 || contents.Entries.All(e => e.IsFolder || e.Size >= 0))
            text += $"・合計 {SizeFormatter.FormatShort(contents.TotalSize)}";
        if (contents.CompressedSize is { } compressed) text += $"（圧縮後 {SizeFormatter.FormatShort(compressed)}）";
        if (contents.Truncated) text += "・途中まで表示";
        if (contents.SkippedSome) text += "・名前を読めない項目は省略";
        return text;
    }

    private void ScrollToTop()
    {
        if (Rows.Template?.FindName("Scroll", Rows) is ScrollViewer scroll) scroll.ScrollToTop();
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ArchiveTree.Row row }) return;
        e.Handled = true;
        Toggle(row.Node);
    }

    internal void Toggle(ArchiveTree.Node node)
    {
        if (_tree is null || !node.IsFolder || node.Children.Count == 0) return;
        var scroll = Rows.Template?.FindName("Scroll", Rows) as ScrollViewer;
        var offset = scroll?.VerticalOffset ?? 0;
        node.IsExpanded = !node.IsExpanded;
        Rows.ItemsSource = _tree.VisibleRows();
        // 開閉した行の位置を動かさない
        scroll?.ScrollToVerticalOffset(offset);
    }
}
