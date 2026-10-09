namespace FileDock.Core.Text;

public static class TabTitleBuilder
{
    /// <summary>
    /// 開いているタブのフォルダパス群から、各タブの表示名を作る（入力と同じ順・同じ数）。
    /// 1) 基本は PathUtil.GetDisplayName。2) 同名が複数あれば "名前 - 親フォルダ名" で区別（それでも重複するなら更に上の階層名）。
    /// 3) 最後に TitleAbbreviator.Abbreviate(…, maxUnits)。
    /// </summary>
    public static IReadOnlyList<string> Build(IReadOnlyList<string> folderPaths, int maxUnits)
        => throw new NotImplementedException();
}
