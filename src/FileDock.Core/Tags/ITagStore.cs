namespace FileDock.Core.Tags;

/// <summary>
/// Finder 風タグの永続ストア。パスは大文字小文字を区別せず比較する。
/// 実装はスレッドセーフであること（UI スレッドとバックグラウンドの両方から呼ばれる）。
/// </summary>
public interface ITagStore : IDisposable
{
    /// <summary>変更後に、変更を行ったスレッドで発火する。購読側が UI スレッドへ戻すこと。</summary>
    event EventHandler<TagsChangedEventArgs>? TagsChanged;

    /// <summary>DB ファイルの場所。</summary>
    string DatabasePath { get; }

    // ---- タグ定義 ----
    IReadOnlyList<TagDefinition> GetTags();
    TagDefinition? FindTag(long tagId);
    TagDefinition? FindTagByName(string name);

    /// <summary>末尾に追加。名前が既存と重複（大文字小文字無視）したら ArgumentException。</summary>
    TagDefinition CreateTag(string name, TagColor color);
    void UpdateTag(long tagId, string name, TagColor color);

    /// <summary>タグとその全付与を削除。</summary>
    void DeleteTag(long tagId);
    void ReorderTags(IReadOnlyList<long> orderedTagIds);

    // ---- 付与 ----
    IReadOnlyList<long> GetTagIds(string path);

    /// <summary>folderPath 直下の子のうちタグ付きのものだけ。キーはフルパス（OrdinalIgnoreCase の辞書）。</summary>
    IReadOnlyDictionary<string, IReadOnlyList<long>> GetTagIdsInFolder(string folderPath);

    void AddTag(IReadOnlyCollection<string> paths, long tagId);
    void RemoveTag(IReadOnlyCollection<string> paths, long tagId);
    void ClearTags(IReadOnlyCollection<string> paths);

    /// <summary>タグ付きの全パス。実体が無いものは NTFS ファイル ID で移動先を探して DB を更新してから返す。パス順。</summary>
    IReadOnlyList<TaggedPath> GetPathsWithTag(long tagId);

    /// <summary>tagId → 付与件数。</summary>
    IReadOnlyDictionary<long, int> GetTagCounts();

    // ---- パスの追従（アプリ内操作・監視で検知した変更の後に呼ぶ） ----

    /// <summary>名前変更・移動。フォルダなら配下の付与も書き換える。
    /// replacesDestination: アプリ内の操作で newPath にあった別のファイルを上書きした（置き換えられたファイルの付与を消す）。</summary>
    void NotifyMoved(string oldPath, string newPath, bool replacesDestination = false);

    /// <summary>コピー。フォルダなら配下の付与も複製する（Finder と同じくタグはコピーに引き継ぐ）。</summary>
    void NotifyCopied(string sourcePath, string destinationPath, bool replacesDestination = false);

    /// <summary>
    /// 実体が無く再発見もできない付与を削除し、削除件数を返す。tagId を渡すとそのタグの付与だけ。
    /// 外したドライブ・つながらないネットワーク上の項目（オフライン）は消さない。
    /// </summary>
    int PruneMissing(long? tagId = null);

    /// <summary>PruneMissing(tagId) で消える件数（削除はしない。確認用）。</summary>
    int CountMissing(long tagId);
}
