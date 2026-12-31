using System.IO;
using System.Windows;
using System.Windows.Threading;
using MiruDock.App.Docking;
using MiruDock.App.Services;
using MiruDock.App.Views;
using MiruDock.App.Workspace;

namespace MiruDock.App.Capture;

/// <summary>--capture-panel-drag（StartupOptions.CapturePanelDrags）: パネル項目のドラッグのプレビューとドロップ後の配置（DESIGN 4.1）。</summary>
public static partial class CaptureRunner
{
    private static async Task ApplyPanelDrags(MainWindow window, StartupOptions o)
    {
        if (o.CapturePanelDrags.Count == 0) return;
        var dock = window.DockManager;
        var tabs = window.Tabs as TabManager ?? throw new InvalidOperationException("TabManager がありません");
        for (var n = 0; n < o.CapturePanelDrags.Count; n++)
        {
            var spec = o.CapturePanelDrags[n];
            var parts = spec.Split(':');
            if (parts.Length < 4) throw new ArgumentException($"--capture-panel-drag は 項目:グループ:行き先 の形式で指定します: {spec}");
            window.UpdateLayout();
            var item = await PanelItemFor(window, parts[0], parts[1], spec);
            var payload = tabs.CreateExternalPayload(item) ?? throw new ArgumentException($"--capture-panel-drag の項目を開けません: {spec}");
            var zoneText = string.Join(':', parts.Skip(3));

            if (zoneText.Equals("float", StringComparison.OrdinalIgnoreCase))
            {
                if (!o.CaptureDrop)
                {
                    Console.Error.WriteLine($"--capture-panel-drag {spec}: float のプレビューは無い（ウィンドウの外）。--capture-drop と使う");
                    continue;
                }
                // メインウィンドウ（画面外）のさらに右の、どのウィンドウの上でもない点
                var outside = window.PointToScreen(new Point(window.ActualWidth + 120, 80));
                var floated = payload.Drop(new DockDropTarget(DockZone.Float), null, outside);
                Console.Out.WriteLine($"--capture-drop {spec}: {(floated ? "フローティングウィンドウに開きました" : "変化なし")}");
                await Idle(window);
                if (floated && dock.FloatingWindows.LastOrDefault() is { } created)
                {
                    await Task.Delay(800);
                    SaveSibling(created, "-float");
                }
                continue;
            }

            var (host, group, floating) = ResolveGroup(dock, parts[2], spec);
            var (zone, tabIndex) = ParseZone(zoneText, spec);
            var dragged = DockDragManager.DraggedItemOf(payload);
            var point = host.PointFor(zone, group, tabIndex) ?? throw new ArgumentException($"--capture-panel-drag の行き先を求められません: {spec}");
            if (payload.Existing is not null)
            {
                // 既に開いているタブ: 行き先は使わず、そのタブをアクティブにするだけ（DESIGN 4.1）
                if (o.CaptureDrop)
                {
                    var activated = payload.Drop(null, null, default);
                    Console.Out.WriteLine($"--capture-drop {spec}: {(activated ? "既存のタブをアクティブにしました" : "変化なし")}");
                    await Idle(window);
                }
                else if (n == o.CapturePanelDrags.Count - 1)
                {
                    host.ShowPreview(DockDragManager.ExistingTabPreview(point, dragged));
                    Console.Out.WriteLine($"--capture-panel-drag {spec}: {DockDragManager.ExistingTabHint}");
                }
                continue;
            }
            var resolved = host.Resolve(point, dragged, isNew: true);
            if (resolved is not { } r)
            {
                Console.Error.WriteLine($"--capture-panel-drag {spec}: 行き先なし（何も変わらない組み合わせ）");
                continue;
            }
            var target = r.Target;
            if (target.Zone != zone || (group is not null && target.Group is not null && !ReferenceEquals(target.Group, group)) || (zone == DockZone.Tab && target.TabIndex != tabIndex))
                Console.Error.WriteLine($"--capture-panel-drag {spec}: 判定が指定と違います（{target.Zone} / タブ位置 {target.TabIndex}）");
            if (o.CaptureDrop)
            {
                var opened = payload.Drop(target, host.Layout, default);
                Console.Out.WriteLine($"--capture-drop {spec}: {(opened ? "開きました" : "変化なし")}");
                await Idle(window);
                if (floating is not null)
                {
                    await Task.Delay(800);
                    SaveSibling(floating, "-floatdrop");
                }
            }
            else if (n == o.CapturePanelDrags.Count - 1)
            {
                host.ShowPreview(r.Preview);
                Console.Out.WriteLine($"--capture-panel-drag {spec}: {target.Zone}{(target.Zone == DockZone.Tab ? $" {target.TabIndex}" : string.Empty)}");
                if (floating is not null)
                {
                    await Task.Delay(400);
                    SaveSibling(floating, "-floatdrag");
                }
            }
        }
    }

    private static async Task Idle(Window window) => await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static void SaveSibling(Window window, string suffix)
    {
        var path = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + suffix + ".png");
        Save(window, path);
        Console.Out.WriteLine($"保存しました: {path}");
    }

    /// <summary>"qa" "fav" "drive" + 番号（1 始まり）、または "tag" + タグ名。</summary>
    private static async Task<PanelItemPayload> PanelItemFor(MainWindow window, string kind, string arg, string spec)
    {
        var dock = window.DockManager;
        if (kind.Equals("tag", StringComparison.OrdinalIgnoreCase))
        {
            var tag = window.Services.TagStore.FindTagByName(arg) ?? throw new ArgumentException($"--capture-panel-drag のタグがありません: {spec}");
            return new PanelItemPayload(tag.Name, null, TagId: tag.Id);
        }
        var (panel, section, index) = await PanelRowFor(dock, kind, arg, spec);
        return panel.PayloadAt(section, index) ?? throw new ArgumentException($"パネルの項目がありません: {spec}");
    }

    /// <summary>"qa" "fav" "drive" + 番号（1 始まり）の行。ピン留め・ドライブは非同期に読むので、読み終わるまで待つ。</summary>
    private static async Task<(QuickAccessPanel Panel, string Section, int Index)> PanelRowFor(DockManager dock, string kind, string arg, string spec)
    {
        var section = kind.ToLowerInvariant() switch
        {
            "qa" => QuickAccessPanel.QuickSectionKey,
            "fav" => QuickAccessPanel.FavoritesSectionKey,
            "drive" => QuickAccessPanel.DrivesSectionKey,
            _ => throw new ArgumentException($"パネルの項目は qa / fav / drive です: {spec}"),
        };
        if (!int.TryParse(arg, out var number) || number < 1) throw new ArgumentException($"パネルの項目の番号が不正です: {spec}");
        var panel = dock.AllItems.FirstOrDefault(i => i.Id == DefaultLayout.QuickAccessId)?.Content as QuickAccessPanel
                    ?? throw new ArgumentException("クイックアクセス パネルがありません");
        for (var i = 0; i < 50 && !panel.IsSectionLoaded(section); i++) await Task.Delay(100);
        return (panel, section, number - 1);
    }

    /// <summary>"N" = メインウィンドウの N 番目のグループ、"fK.N" = K 番目のフローティングウィンドウの N 番目、"-" = グループなし（メイン）。</summary>
    private static (DockHost Host, DockGroup? Group, Window? Floating) ResolveGroup(DockManager dock, string text, string spec)
    {
        if (text == "-") return (dock.MainHost, null, null);
        DockHost host = dock.MainHost;
        Window? floating = null;
        var groupText = text;
        if (text.StartsWith('f') || text.StartsWith('F'))
        {
            var dot = text.IndexOf('.');
            if (dot < 0 || !int.TryParse(text[1..dot], out var k) || k < 1 || k > dock.FloatingWindows.Count)
                throw new ArgumentException($"--capture-panel-drag のフローティングウィンドウの番号が範囲外です（1〜{dock.FloatingWindows.Count}）: {spec}");
            var w = dock.FloatingWindows[k - 1];
            host = w.Host;
            floating = w;
            groupText = text[(dot + 1)..];
        }
        var groups = host.Layout.Groups.ToList();
        if (!int.TryParse(groupText, out var g) || g < 1 || g > groups.Count)
            throw new ArgumentException($"--capture-panel-drag のグループ番号が範囲外です（1〜{groups.Count}）: {spec}");
        return (host, groups[g - 1], floating);
    }
}
