using System.IO;
using MiruDock.App.Docking;
using MiruDock.App.Services;

namespace MiruDock.App.Workspace;

/// <summary>
/// workspace.json の保存・読み込み（DESIGN 4.1 / 5）。旧版の layout.xml / session.json は読まない。
/// 読めなければ null（呼び出し側は既定レイアウトにする）。
/// </summary>
internal static class WorkspaceStore
{
    public const string FileName = "workspace.json";

    public static void Save(string dataDirectory, DockManager dock, TabManager tabs, System.Windows.Window mainWindow)
    {
        Directory.CreateDirectory(dataDirectory);
        var mainBounds = mainWindow.WindowState == System.Windows.WindowState.Normal
            ? new System.Windows.Rect(mainWindow.Left, mainWindow.Top, mainWindow.Width, mainWindow.Height)
            : mainWindow.RestoreBounds;
        var data = new WorkspaceData
        {
            ActiveItemId = dock.ActiveItem?.Id ?? tabs.ActiveFolderView?.TabId,
            Main = DockLayoutSerializer.ToData(dock.MainLayout.Root),
            MainWindow = mainBounds.IsEmpty ? null : new MainWindowData
            {
                Left = Math.Round(mainBounds.Left, 1),
                Top = Math.Round(mainBounds.Top, 1),
                Width = Math.Round(mainBounds.Width, 1),
                Height = Math.Round(mainBounds.Height, 1),
                // 最小化中に終了したら最小化前の状態は分からないので、元に戻した状態で開く
                Maximized = mainWindow.WindowState == System.Windows.WindowState.Maximized,
            },
        };
        foreach (var f in dock.FloatingWindows)
        {
            if (f.Host.Layout.IsEmpty) continue;
            var bounds = f.WindowState == System.Windows.WindowState.Normal ? new System.Windows.Rect(f.Left, f.Top, f.Width, f.Height) : f.RestoreBounds;
            data.Floating.Add(new FloatingWindowData
            {
                Left = Math.Round(bounds.Left, 1),
                Top = Math.Round(bounds.Top, 1),
                Width = Math.Round(bounds.Width, 1),
                Height = Math.Round(bounds.Height, 1),
                Root = DockLayoutSerializer.ToData(f.Host.Layout.Root),
            });
        }
        foreach (var item in dock.AllItems)
        {
            if (item.Kind == DockItemKind.Panel)
                data.Items.Add(new DockItemData { Id = item.Id, Kind = DockItemData.PanelKind });
            else if (tabs.CaptureData(item) is { } d)
                data.Items.Add(d);
        }

        var path = Path.Combine(dataDirectory, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, DockLayoutSerializer.ToJson(data));
        File.Move(tmp, path, overwrite: true);
    }

    public static WorkspaceData? Load(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var data = DockLayoutSerializer.FromJson(Core.Settings.FormerName.UpdatePanelIds(File.ReadAllText(path)));
            if (data is null) AppLog.Error("workspace.json を解釈できません（既定レイアウトで起動します）");
            return data;
        }
        catch (Exception ex)
        {
            AppLog.Error("workspace.json を読めません（既定レイアウトで起動します）", ex);
            return null;
        }
    }
}

internal static class SessionPaths
{
    /// <summary>
    /// 存在する最も近い祖先（自身を含む）。どれも無ければユーザーフォルダ。
    /// ネットワークのパスは確認で長く止まりうるのでそのまま返す（開けなければ一覧の場所に表示される）。
    /// </summary>
    public static string NearestExistingFolder(string path)
    {
        try
        {
            if (Core.Paths.PathUtil.IsNetworkPath(path)) return path;
            var p = Core.Paths.PathUtil.NormalizeFullPath(path);
            while (!string.IsNullOrEmpty(p))
            {
                if (Directory.Exists(p)) return p;
                p = Path.GetDirectoryName(p);
            }
        }
        catch (Exception)
        {
            // 解釈できないパスはユーザーフォルダで代用
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}
