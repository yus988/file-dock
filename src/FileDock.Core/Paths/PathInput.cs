using System.Diagnostics.CodeAnalysis;

namespace FileDock.Core.Paths;

/// <summary>
/// アドレスバー入力・クリップボードの文字列を、移動できるパスに解釈する。
/// 「コピーしたパスを貼っても開けない」問題の対策の中心。
/// </summary>
public static class PathInput
{
    /// <summary>
    /// ディスクを見ない文字列の正規化。解釈できなければ null。
    /// 対応: 前後の空白・改行、複数行なら最初の空でない行、"…" '…' “…” 「…」 の囲み、
    /// file:/// URI（%xx デコード、file://server/share → UNC）、/ → \、%ENV% 展開、先頭 ~ → ユーザーフォルダ、
    /// \?\ と \?\UNC\ の除去、末尾の \ の除去（ルートは C:\ を保つ）、"C:" → "C:\"。
    /// shell:Downloads のような shell: 形式は shellPathResolver に渡して解決する（null なら未対応扱い）。
    /// </summary>
    public static string? Normalize(string? raw, Func<string, string?>? shellPathResolver = null)
        => throw new NotImplementedException();

    /// <summary>
    /// Normalize した上でディスクを見て移動先を決める。
    /// フォルダ → FolderPath=それ。ファイル → FolderPath=親, ItemToSelect=そのファイル。
    /// 存在しなければ、存在する最も近い祖先フォルダへ（ItemToSelect=null）。祖先も無ければ false。
    /// </summary>
    public static bool TryParse(string? raw, [NotNullWhen(true)] out PathTarget? target, Func<string, string?>? shellPathResolver = null)
        => throw new NotImplementedException();
}
