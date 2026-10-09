using FileDock.Core.Paths;

namespace FileDock.Core.Text;

public static class TabTitleBuilder
{
    /// <summary>
    /// 開いているタブのフォルダパス群から、各タブの表示名を作る（入力と同じ順・同じ数）。
    /// 1) 基本は PathUtil.GetDisplayName。2) 同名が複数あれば "名前 - 親フォルダ名" で区別（それでも重複するなら更に上の階層名）。
    /// 3) 最後に TitleAbbreviator.Abbreviate(…, maxUnits)。
    /// </summary>
    /// <remarks>更に上の階層まで使うときは "名前 - 祖父\親" の形（パスの順）。同じパスのタブ同士は同じ名前のまま。</remarks>
    public static IReadOnlyList<string> Build(IReadOnlyList<string> folderPaths, int maxUnits)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        var count = folderPaths.Count;

        // names[i][0] = 自身の表示名、[1] = 親、[2] = 祖父 …
        var names = new List<string>[count];
        var keys = new string[count];
        for (var i = 0; i < count; i++)
        {
            var raw = folderPaths[i] ?? string.Empty;
            try
            {
                var ancestry = PathUtil.GetAncestry(raw);
                names[i] = ancestry.Reverse().Select(PathUtil.GetDisplayName).ToList();
                keys[i] = ancestry.Count > 0 ? ancestry[^1] : raw;
            }
            catch (Exception)
            {
                names[i] = [raw];
                keys[i] = raw;
            }
            if (names[i].Count == 0) names[i] = [raw];
        }

        var depth = new int[count];
        var labels = new string[count];
        for (var round = 0; round < 64; round++)
        {
            for (var i = 0; i < count; i++) labels[i] = Label(names[i], depth[i]);

            var changed = false;
            foreach (var group in Enumerable.Range(0, count).GroupBy(i => labels[i], StringComparer.OrdinalIgnoreCase))
            {
                var members = group.ToList();
                if (members.Count < 2) continue;
                if (members.Select(i => keys[i]).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue;
                foreach (var i in members)
                {
                    if (depth[i] + 1 < names[i].Count)
                    {
                        depth[i]++;
                        changed = true;
                    }
                }
            }
            if (!changed) break;
        }

        return labels.Select(l => TitleAbbreviator.Abbreviate(l, maxUnits)).ToArray();
    }

    private static string Label(List<string> names, int depth)
    {
        if (depth == 0) return names[0];
        var ancestors = names.Skip(1).Take(depth).Reverse();
        return names[0] + " - " + string.Join('\\', ancestors);
    }
}
