using System.Windows.Media;
using FileDock.App.ViewModels;

namespace FileDock.App.Docking;

/// <summary>分割の向き。Horizontal = 横並び（左右）、Vertical = 縦並び（上下）。</summary>
public enum DockOrientation
{
    Horizontal,
    Vertical,
}

public enum DockItemKind
{
    Folder,
    Tag,
    Panel,
}

public enum DockSide
{
    Left,
    Right,
    Top,
    Bottom,
}

/// <summary>ドロップの行き先の種類（DESIGN 4.1）。</summary>
public enum DockZone
{
    /// <summary>タブ帯の上: その位置に挿入。</summary>
    Tab,
    Left,
    Right,
    Top,
    Bottom,
    /// <summary>グループの中身の中央: タブとして追加。</summary>
    Center,
    RootLeft,
    RootRight,
    RootTop,
    RootBottom,
    /// <summary>どのウィンドウの上でもない: フローティングウィンドウにする。</summary>
    Float,
}

/// <summary>ドロップの行き先。Group は Tab / 左右上下 / Center のとき、TabIndex は Tab のときの挿入位置（0 始まり）。</summary>
public sealed record DockDropTarget(DockZone Zone, DockGroup? Group = null, int TabIndex = -1)
{
    public bool IsRoot => Zone is DockZone.RootLeft or DockZone.RootRight or DockZone.RootTop or DockZone.RootBottom;

    public bool IsEdge => Zone is DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom;

    public static DockSide SideOf(DockZone zone) => zone switch
    {
        DockZone.Left or DockZone.RootLeft => DockSide.Left,
        DockZone.Right or DockZone.RootRight => DockSide.Right,
        DockZone.Top or DockZone.RootTop => DockSide.Top,
        DockZone.Bottom or DockZone.RootBottom => DockSide.Bottom,
        _ => throw new ArgumentOutOfRangeException(nameof(zone), zone, null),
    };
}

/// <summary>ドッキングの木のノード（DockSplit か DockGroup）。</summary>
public abstract class DockNode
{
    public DockSplit? Parent { get; internal set; }
}

/// <summary>子ノードを横並び / 縦並びに並べる分割。Ratios は各子の比率（合計 1）。</summary>
public sealed class DockSplit : DockNode
{
    internal readonly List<DockNode> ChildList = [];
    internal readonly List<double> RatioList = [];

    public DockSplit(DockOrientation orientation)
    {
        Orientation = orientation;
    }

    public DockOrientation Orientation { get; internal set; }

    public IReadOnlyList<DockNode> Children => ChildList;

    public IReadOnlyList<double> Ratios => RatioList;

    internal void Insert(int index, DockNode child, double ratio)
    {
        child.Parent = this;
        ChildList.Insert(index, child);
        RatioList.Insert(index, ratio);
    }

    internal void Add(DockNode child, double ratio) => Insert(ChildList.Count, child, ratio);

    /// <summary>スプリッターで変えた比率を反映する（数が合わなければ無視）。</summary>
    public void SetRatios(IReadOnlyList<double> ratios)
    {
        if (ratios.Count != RatioList.Count || ratios.Any(r => !(r > 0) || double.IsInfinity(r))) return;
        for (var i = 0; i < ratios.Count; i++) RatioList[i] = ratios[i];
        Normalize();
    }

    internal void Normalize()
    {
        if (RatioList.Count == 0) return;
        for (var i = 0; i < RatioList.Count; i++)
        {
            if (!(RatioList[i] > 0) || double.IsInfinity(RatioList[i])) RatioList[i] = 1.0 / RatioList.Count;
        }
        var sum = RatioList.Sum();
        for (var i = 0; i < RatioList.Count; i++) RatioList[i] /= sum;
    }
}

/// <summary>タブの列とアクティブなタブ。</summary>
public sealed class DockGroup : DockNode
{
    internal readonly List<DockItem> ItemList = [];

    public DockGroup(string? id = null)
    {
        Id = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id;
    }

    public string Id { get; }

    public IReadOnlyList<DockItem> Items => ItemList;

    public DockItem? ActiveItem { get; internal set; }
}

/// <summary>
/// タブ 1 つ。Content（FolderView・パネル）はアイテムが生きている間ずっと同じインスタンスを使う。
/// Title・ToolTip・Icon はタブ見出しの表示（TabManager が設定する）。
/// </summary>
public sealed class DockItem : ObservableBase
{
    private string _title = "…";
    private string? _toolTip;
    private ImageSource? _icon;
    private bool _isLocked;

    public DockItem(string id, DockItemKind kind, object? content = null)
    {
        Id = id;
        Kind = kind;
        Content = content;
    }

    public string Id { get; }

    public DockItemKind Kind { get; }

    public object? Content { get; }

    /// <summary>所属するグループ（レイアウトから外れていれば null）。</summary>
    public DockGroup? Group { get; internal set; }

    public string Title
    {
        get => _title;
        set => Set(ref _title, value);
    }

    public string? ToolTip
    {
        get => _toolTip;
        set => Set(ref _toolTip, value);
    }

    public ImageSource? Icon
    {
        get => _icon;
        set => Set(ref _icon, value);
    }

    /// <summary>
    /// ロック中（DESIGN 4.1）。閉じる操作を受け付けず、フォルダのタブは別のフォルダへ移るとき新しいタブで開く。
    /// フォルダ・タグのタブだけ（パネルには設定しない）。
    /// </summary>
    public bool IsLocked
    {
        get => _isLocked;
        set => Set(ref _isLocked, value && IsDocument);
    }

    /// <summary>フォルダ・タグのタブ（パネル以外）。</summary>
    public bool IsDocument => Kind != DockItemKind.Panel;

    public override string ToString() => $"{Kind}:{Id}";
}

/// <summary>ウィンドウ 1 つ分のドッキングの木。Root は常にある（空なら空のグループ）。</summary>
public sealed class DockLayout
{
    private DockNode _root;

    public DockLayout(DockNode? root = null)
    {
        _root = root ?? new DockGroup();
        _root.Parent = null;
    }

    public DockNode Root
    {
        get => _root;
        internal set
        {
            _root = value;
            _root.Parent = null;
        }
    }

    public bool IsEmpty => Root is DockGroup { Items.Count: 0 };

    /// <summary>深さ優先（左→右、上→下）のグループ。</summary>
    public IEnumerable<DockGroup> Groups => Enumerate(Root).OfType<DockGroup>();

    public IEnumerable<DockItem> Items => Groups.SelectMany(g => g.Items);

    public bool Contains(DockNode node)
    {
        var top = node;
        while (top.Parent is not null) top = top.Parent;
        return ReferenceEquals(top, Root);
    }

    public bool Contains(DockItem item) => item.Group is { } g && Contains(g);

    public static IEnumerable<DockNode> Enumerate(DockNode node)
    {
        yield return node;
        if (node is not DockSplit split) yield break;
        foreach (var child in split.Children)
        {
            foreach (var n in Enumerate(child)) yield return n;
        }
    }
}
