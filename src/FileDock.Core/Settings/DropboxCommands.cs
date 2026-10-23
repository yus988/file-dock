using FileDock.Core.Paths;

namespace FileDock.Core.Settings;

/// <summary>
/// 右クリックの Dropbox の項目（DESIGN 4.6.3）。Dropbox のパッケージの IExplorerCommand（AppxManifest の desktop3:Verb の CLSID。
/// 2026-10 の実機で確かめた）を FileDock が直接作って実行する（シェルのメニューを組み立てずに済むので速い）。
/// </summary>
public static class DropboxCommands
{
    /// <summary>Dropbox リンクをコピー。</summary>
    public static readonly Guid CopyLink = new("3340B3D7-438C-4FC9-81BF-8D9D81B05730");

    /// <summary>「Dropbox ▸」の並び。表示名・出す出さないは開いたときに各コマンドに聞く。</summary>
    public static IReadOnlyList<Guid> Menu { get; } =
    [
        new("7F4C5B83-2680-40AF-9AE9-2161AA759EF2"), // 共有…
        CopyLink,
        new("5B08737B-ABBA-47F5-B30E-F09D24936792"), // Dropbox.com で表示
        new("96120EDD-B791-4FF1-A6C8-7F88878F209E"), // ファイル情報...
        new("8BAA20BD-6EE8-40B6-A512-8B2C8A1B2935"), // コピーを転送...（Dropbox 内。Dropbox 外の物 {73961F92-…} は出さない）
        new("0430E2DE-632B-4AD1-8F62-A53D61AE9C63"), // オンラインのみにする
        new("2828BABC-4936-4609-9F99-9AE9D9B33BBC"), // フォルダへのアクセスを管理
    ];

    /// <summary>path が Dropbox のフォルダー（roots のどれか）の中か（フォルダー自身は含めない。ルートの外へのリンクは作れないため）。</summary>
    public static bool IsInside(string path, IEnumerable<string> roots)
        => roots.Any(r => PathUtil.IsSameOrDescendant(r, path) && !PathUtil.PathEquals(r, path));
}
