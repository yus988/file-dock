using System.Windows;

namespace FileDock.App.Docking;

/// <summary>ドロップ先の判定とプレビューの矩形（DESIGN 4.1）。座標だけを扱う（テスト対象）。</summary>
public static class DockZoneMath
{
    /// <summary>グループの中身のうち「その辺に分割」になる端の割合。</summary>
    public const double EdgeFraction = 0.2;

    /// <summary>ウィンドウの外周のうち「ウィンドウ全体の端に分割」になる幅。</summary>
    public const double RootBand = 24;

    /// <summary>上端だけはタブ帯と重なるので細くする（タブ帯への挿入を残すため）。</summary>
    public const double RootTopBand = 8;

    /// <summary>ルートの端に分割するときのプレビューの帯（ウィンドウの幅・高さに対する割合）。</summary>
    public const double RootPreviewFraction = 0.3;

    /// <summary>グループの中身の上の点 → 左右上下（端 20%、角は近い辺）か中央。</summary>
    public static DockZone ContentZone(Rect content, Point p)
    {
        if (content.Width <= 0 || content.Height <= 0) return DockZone.Center;
        var fx = (p.X - content.Left) / content.Width;
        var fy = (p.Y - content.Top) / content.Height;
        var candidates = new (DockZone Zone, double Distance)[]
        {
            (DockZone.Left, fx),
            (DockZone.Right, 1 - fx),
            (DockZone.Top, fy),
            (DockZone.Bottom, 1 - fy),
        };
        var best = candidates.Where(c => c.Distance < EdgeFraction).OrderBy(c => c.Distance).FirstOrDefault();
        return best == default ? DockZone.Center : best.Zone;
    }

    /// <summary>ウィンドウ（ドッキング領域）の外周の帯にあればルートの端、無ければ null。</summary>
    public static DockZone? RootZone(Rect host, Point p)
    {
        if (!host.Contains(p)) return null;
        var left = p.X - host.Left;
        var right = host.Right - p.X;
        var top = p.Y - host.Top;
        var bottom = host.Bottom - p.Y;
        var candidates = new List<(DockZone Zone, double Distance)>();
        if (left < RootBand) candidates.Add((DockZone.RootLeft, left));
        if (right < RootBand) candidates.Add((DockZone.RootRight, right));
        if (top < RootTopBand) candidates.Add((DockZone.RootTop, top));
        if (bottom < RootBand) candidates.Add((DockZone.RootBottom, bottom));
        return candidates.Count == 0 ? null : candidates.OrderBy(c => c.Distance).First().Zone;
    }

    /// <summary>タブ帯の x → 挿入位置（各タブの中央より左ならその前）。</summary>
    public static int TabInsertIndex(IReadOnlyList<Rect> tabs, double x)
    {
        for (var i = 0; i < tabs.Count; i++)
        {
            if (x < tabs[i].Left + tabs[i].Width / 2) return i;
        }
        return tabs.Count;
    }

    /// <summary>挿入位置の縦線の x（タブ間。末尾なら最後のタブの右端、タブが無ければ帯の左端）。</summary>
    public static double TabMarkerX(IReadOnlyList<Rect> tabs, int index, Rect strip)
    {
        if (tabs.Count == 0) return strip.Left + 2;
        if (index <= 0) return tabs[0].Left;
        if (index >= tabs.Count) return tabs[^1].Right;
        return tabs[index].Left;
    }

    /// <summary>プレビューの矩形。group はグループ全体（タブ帯 + 中身）、host はドッキング領域全体。</summary>
    public static Rect PreviewRect(DockZone zone, Rect group, Rect host) => zone switch
    {
        DockZone.Left => new Rect(group.Left, group.Top, group.Width / 2, group.Height),
        DockZone.Right => new Rect(group.Left + group.Width / 2, group.Top, group.Width / 2, group.Height),
        DockZone.Top => new Rect(group.Left, group.Top, group.Width, group.Height / 2),
        DockZone.Bottom => new Rect(group.Left, group.Top + group.Height / 2, group.Width, group.Height / 2),
        DockZone.Center => group,
        DockZone.RootLeft => new Rect(host.Left, host.Top, host.Width * RootPreviewFraction, host.Height),
        DockZone.RootRight => new Rect(host.Right - host.Width * RootPreviewFraction, host.Top, host.Width * RootPreviewFraction, host.Height),
        DockZone.RootTop => new Rect(host.Left, host.Top, host.Width, host.Height * RootPreviewFraction),
        DockZone.RootBottom => new Rect(host.Left, host.Bottom - host.Height * RootPreviewFraction, host.Width, host.Height * RootPreviewFraction),
        _ => Rect.Empty,
    };
}
