namespace MiruDock.Core.Settings;

/// <summary>
/// 前の名前（FileDock。2026-12-30 まで）で保存したデータの扱い（DESIGN 8.2）。
/// 場所を選ぶだけの <see cref="ResolveDataDirectory"/> は何も動かさない（mirudock-tag など、どこから呼ばれてもよい）。
/// 実際に移すのは、インストールした MiruDock だけ（<see cref="MoveDataDirectory"/>）。
/// </summary>
public static class FormerName
{
    public const string Name = "FileDock";
    public const string CurrentName = "MiruDock";

    // どれかがあれば、使っているデータのフォルダー（logs だけのフォルダーは数えない）
    private static readonly string[] DataFiles = ["settings.json", "tags.db", "workspace.json", "folderviews.json"];

    /// <summary>使うデータのフォルダー。まだ移していなければ、前の名前のフォルダーをそのまま使う。</summary>
    public static string ResolveDataDirectory(string appData)
    {
        var current = Path.Combine(appData, CurrentName);
        var former = Path.Combine(appData, Name);
        return !HasData(current) && HasData(former) ? former : current;
    }

    /// <summary>
    /// 前の名前のデータを今の名前のフォルダーへ移す。移したら true。今の名前のデータが既にあるとき・前のデータが無いときは
    /// 何もしない。使用中などで移せなければ例外（IOException・UnauthorizedAccessException）で、データは前の場所に残る。
    /// </summary>
    public static bool MoveDataDirectory(string appData)
    {
        var current = Path.Combine(appData, CurrentName);
        var former = Path.Combine(appData, Name);
        if (HasData(current) || !HasData(former)) return false;
        if (!Directory.Exists(current))
        {
            Directory.Move(former, current); // 名前を変えるだけ（途中の状態ができない）
            return true;
        }
        // logs だけの今のフォルダーがある: よけてから名前を変え、戻せるようにする
        var aside = current + ".before-move";
        for (var i = 2; Directory.Exists(aside); i++) aside = $"{current}.before-move{i}";
        Directory.Move(current, aside);
        try
        {
            Directory.Move(former, current);
        }
        catch
        {
            Directory.Move(aside, current);
            throw;
        }
        return true;
    }

    /// <summary>保存した画面の配置の中の、前の名前のパネルの Id（FileDock.Panel.Preview など）を今の Id に読み替える。</summary>
    public static string UpdatePanelIds(string workspaceJson) =>
        workspaceJson.Replace($"\"{Name}.Panel.", $"\"{CurrentName}.Panel.", StringComparison.Ordinal);

    private static bool HasData(string dir) => DataFiles.Any(f => File.Exists(Path.Combine(dir, f)));
}
