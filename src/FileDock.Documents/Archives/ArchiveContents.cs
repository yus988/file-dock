namespace FileDock.Documents.Archives;

/// <summary>圧縮ファイルの中の 1 項目。Path は "/" 区切り（先頭・末尾の区切りなし）。Size が -1 は大きさが分からない。</summary>
public sealed record ArchiveEntry(string Path, long Size, DateTime? Modified, bool IsFolder);

/// <summary>
/// 圧縮ファイルの中身の一覧。FileCount・TotalSize はフォルダを除く項目の数と大きさの合計（大きさの分からないものは足さない）。
/// CompressedSize は圧縮ファイル自体の大きさ（圧縮しない形式は null）。Truncated は上限・時間切れで打ち切った、
/// SkippedSome は名前を読めない項目を飛ばした。
/// </summary>
public sealed record ArchiveContents(
    IReadOnlyList<ArchiveEntry> Entries, int FileCount, long TotalSize, long? CompressedSize, bool Truncated, bool SkippedSome);
