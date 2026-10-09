using System.Diagnostics.CodeAnalysis;

namespace FileDock.Core.Paths;

/// <summary>
/// アドレスバー入力・クリップボードの文字列を、移動できるパスに解釈する。
/// 「コピーしたパスを貼っても開けない」問題の対策の中心。
/// </summary>
public static class PathInput
{
    private static readonly (char Open, char Close)[] Enclosures =
    [
        ('"', '"'), ('\'', '\''), ('\u201C', '\u201D'), ('\u2018', '\u2019'),
        ('「', '」'), ('『', '』'), ('<', '>'),
    ];

    private static readonly char[] InvalidPathChars = ['"', '<', '>', '|', '*', '?', '\0'];

    /// <summary>
    /// ディスクを見ない文字列の正規化。解釈できなければ null。
    /// 対応: 前後の空白・改行、複数行なら最初の空でない行、"…" '…' “…” 「…」 の囲み、
    /// file:/// URI（%xx デコード、file://server/share → UNC）、/ → \、%ENV% 展開、先頭 ~ → ユーザーフォルダ、
    /// \?\ と \?\UNC\ の除去、末尾の \ の除去（ルートは C:\ を保つ）、"C:" → "C:\"。
    /// shell:Downloads のような shell: 形式は shellPathResolver に渡して解決する（null なら未対応扱い）。
    /// </summary>
    /// <remarks>shell: 形式は入力全体（例 "shell:Downloads\sub"）を shellPathResolver に渡す。</remarks>
    public static string? Normalize(string? raw, Func<string, string?>? shellPathResolver = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var s = FirstNonEmptyLine(raw);
        if (s is null) return null;
        s = StripEnclosures(s);
        if (s.Length == 0) return null;

        if (s.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            if (shellPathResolver is null) return null;
            string? resolved;
            try
            {
                resolved = shellPathResolver(s);
            }
            catch (Exception)
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(resolved)
                || resolved.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;
            s = resolved.Trim();
        }

        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            s = FromFileUri(s);
            if (s.Length == 0) return null;
        }

        s = Environment.ExpandEnvironmentVariables(s);

        if (s == "~" || s.StartsWith("~\\", StringComparison.Ordinal) || s.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home)) return null;
            s = home + s[1..];
        }

        s = s.Replace('/', '\\').Trim();

        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s[8..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];

        return NormalizeAbsolute(s);
    }

    /// <summary>
    /// Normalize した上でディスクを見て移動先を決める。
    /// フォルダ → FolderPath=それ。ファイル → FolderPath=親, ItemToSelect=そのファイル。
    /// 存在しなければ、存在する最も近い祖先フォルダへ（ItemToSelect=null）。祖先も無ければ false。
    /// </summary>
    public static bool TryParse(string? raw, [NotNullWhen(true)] out PathTarget? target, Func<string, string?>? shellPathResolver = null)
    {
        target = null;
        var path = Normalize(raw, shellPathResolver);
        if (path is null) return false;

        try
        {
            if (Directory.Exists(path))
            {
                target = new PathTarget(path, null);
                return true;
            }
            if (File.Exists(path))
            {
                var parent = Path.GetDirectoryName(path);
                if (parent is null) return false;
                target = new PathTarget(parent, path);
                return true;
            }
            for (var p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p))
            {
                if (Directory.Exists(p))
                {
                    target = new PathTarget(p, null);
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // 不正な文字などで判定できないものは解釈不能として扱う
        }
        return false;
    }

    private static string? FirstNonEmptyLine(string raw)
    {
        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.None))
        {
            var t = line.Trim();
            if (t.Length > 0) return t;
        }
        return null;
    }

    private static string StripEnclosures(string s)
    {
        var changed = true;
        while (changed && s.Length >= 2)
        {
            changed = false;
            foreach (var (open, close) in Enclosures)
            {
                if (s[0] == open && s[^1] == close)
                {
                    s = s[1..^1].Trim();
                    changed = true;
                    break;
                }
            }
        }
        // 片側だけの引用符（"C:\foo のような貼り間違い）も落とす
        return s.Trim('"', '\u201C', '\u201D').Trim();
    }

    private static string FromFileUri(string s)
    {
        var rest = s[5..].Replace('\\', '/');
        string result;
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            rest = rest[2..];
            if (rest.StartsWith('/'))
            {
                // file:///C:/… （ローカル）
                result = rest.TrimStart('/');
            }
            else if (rest.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase))
            {
                result = rest["localhost/".Length..].TrimStart('/');
            }
            else if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && (rest[1] == ':' || rest[1] == '|'))
            {
                // file://C:/… という不正確だがよくある形
                result = rest;
            }
            else
            {
                result = "//" + rest;
            }
        }
        else
        {
            result = rest.TrimStart('/');
        }

        try
        {
            result = Uri.UnescapeDataString(result);
        }
        catch (Exception)
        {
            // デコードできなければそのまま使う
        }
        // file:///C|/… の旧形式
        if (result.Length >= 2 && char.IsAsciiLetter(result[0]) && result[1] == '|')
            result = result[0] + ":" + result[2..];
        return result;
    }

    private static string? NormalizeAbsolute(string s)
    {
        if (s.Length == 0) return null;

        string root;
        string rest;
        if (s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == ':')
        {
            if (s.Length > 2 && s[2] != '\\') return null; // "C:foo" はカレントディレクトリ相対なので扱わない
            root = char.ToUpperInvariant(s[0]) + @":\";
            rest = s.Length > 3 ? s[3..] : string.Empty;
        }
        else if (s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = s[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            root = @"\\" + parts[0] + "\\" + parts[1];
            rest = string.Join('\\', parts.Skip(2));
        }
        else
        {
            return null;
        }

        if (rest.IndexOfAny(InvalidPathChars) >= 0 || rest.Contains(':')) return null;
        if (root.AsSpan(2).IndexOfAny(InvalidPathChars) >= 0) return null;

        // 区切りの重複（JSON から貼った "C:\\a\\b" など）をまとめる
        var segments = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var combined = segments.Length == 0
            ? root
            : (root.EndsWith('\\') ? root : root + "\\") + string.Join('\\', segments);

        try
        {
            return PathUtil.NormalizeFullPath(combined);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
