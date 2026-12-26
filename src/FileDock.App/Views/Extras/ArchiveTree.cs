using System.Globalization;
using FileDock.Core.Text;
using FileDock.Documents.Archives;

namespace FileDock.App.Views.Extras;

/// <summary>圧縮ファイルの一覧を、折りたためる木の行にする（画面の部品を使わない）。</summary>
internal sealed class ArchiveTree
{
    /// <summary>これ以下の項目の数なら、最初から全部開く。</summary>
    public const int ExpandAllLimit = 200;

    public sealed class Node
    {
        public required string Name { get; init; }
        public required int Depth { get; init; }
        public bool IsFolder { get; set; }
        public bool IsExpanded { get; set; }
        public long Size { get; set; }
        public DateTime? Modified { get; set; }
        public List<Node> Children { get; } = [];
    }

    /// <summary>画面の 1 行（開閉のたびに作り直す）。</summary>
    public sealed record Row(Node Node)
    {
        public string Name => Node.Name;
        public double Indent => Node.Depth * 16;
        // E76C 右向き・E70D 下向き・E8B7 フォルダ・E7C3 ファイル
        public string Chevron => !Node.IsFolder || Node.Children.Count == 0 ? string.Empty : Node.IsExpanded ? "\uE70D" : "\uE76C";
        public string Icon => Node.IsFolder ? "\uE8B7" : "\uE7C3";
        public string SizeText => Node.IsFolder || Node.Size < 0 ? string.Empty : SizeFormatter.FormatShort(Node.Size);
        public string ModifiedText => Node.Modified?.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private readonly Node _root = new() { Name = string.Empty, Depth = -1, IsFolder = true, IsExpanded = true };

    public ArchiveTree(IReadOnlyList<ArchiveEntry> entries, CancellationToken cancellationToken)
    {
        // フォルダの項目が無い書庫もあるので、パスの途中はフォルダとして作る
        var index = new Dictionary<string, Node>(StringComparer.Ordinal);
        var count = 0;
        foreach (var entry in entries)
        {
            if ((++count & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var parent = _root;
            var path = entry.Path;
            var start = 0;
            while (true)
            {
                var slash = path.IndexOf('/', start);
                var last = slash < 0;
                var key = last ? path : path[..slash];
                var folder = !last || entry.IsFolder;
                // ファイルは同じ名前が 2 つあれば両方出す。フォルダは 1 つにまとめる
                if (!folder || !index.TryGetValue(key, out var node))
                {
                    node = new Node { Name = path[start..(last ? path.Length : slash)], Depth = parent.Depth + 1, IsFolder = folder };
                    parent.Children.Add(node);
                    if (folder) index[key] = node;
                }
                if (last)
                {
                    node.Modified = entry.Modified;
                    node.Size = entry.Size;
                    break;
                }
                parent = node;
                start = slash + 1;
            }
        }

        var all = entries.Count <= ExpandAllLimit;
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            // フォルダを先に、名前の順
            node.Children.Sort((a, b) => a.IsFolder != b.IsFolder
                ? (a.IsFolder ? -1 : 1)
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            foreach (var child in node.Children)
            {
                if (!child.IsFolder) continue;
                // 1 段目を開く（1 段目のフォルダの中身まで見える）
                child.IsExpanded = all || child.Depth == 0;
                stack.Push(child);
            }
        }
    }

    /// <summary>開いているフォルダの中身を上から順に並べる。</summary>
    public List<Row> VisibleRows()
    {
        var rows = new List<Row>();
        var stack = new Stack<Node>();
        Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            rows.Add(new Row(node));
            if (node.IsExpanded) Push(node);
        }
        return rows;

        void Push(Node node)
        {
            for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
    }
}
