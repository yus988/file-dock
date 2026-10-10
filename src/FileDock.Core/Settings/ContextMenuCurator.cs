using System.Text;
using System.Text.RegularExpressions;

namespace FileDock.Core.Settings;

/// <summary>
/// 右クリックメニューのシェル項目を規則で振り分ける（DESIGN 4.6.1）。純粋な判定だけを持ち、メニューには触れない。
/// </summary>
public static class ContextMenuCurator
{
    /// <summary>上に表示。</summary>
    public const string Top = "top";

    /// <summary>メニューに出さない。</summary>
    public const string Hidden = "hidden";

    /// <summary>どの規則にも当たらない項目の行き先。</summary>
    public const string Other = "その他";

    public const string VerbPrefix = "verb:";
    public const string RegexPrefix = "re:";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// 既定の規則（AppSettings.ContextMenuRules が null のとき）。上から評価し、最初に一致したものを使う。
    /// 実機（Windows 11 日本語版 + Git / TortoiseGit / Dropbox / 7-Zip / VS Code）のメニューで確かめて調整した。
    /// </summary>
    public static IReadOnlyList<ContextMenuRule> DefaultRules { get; } =
    [
        // 上に表示（正規動詞で判定。表示名は言語・拡張で変わる）
        new("verb:open", Top),
        new("verb:edit", Top),
        new("verb:print", Top),
        new("verb:cut", Top),
        new("verb:copy", Top),
        new("verb:paste", Top),
        new("verb:link", Top),
        new("verb:delete", Top),
        new("verb:rename", Top),
        new("verb:properties", Top),
        new("新規作成", Top),

        // 非表示
        new("CRC SHA", Hidden),
        new("アクセスを許可する", Hidden),
        new("Give access to", Hidden),
        new("以前のバージョンの復元", Hidden),
        new("ライブラリに追加", Hidden),

        // 開く
        new("verb:openas", "開く"),
        new("で開く", "開く"),
        new("Open with", "開く"),
        new("Open in", "開く"),
        new("Git Bash", "開く"),
        new("Git GUI", "開く"),
        new("ターミナル", "開く"),
        new("Terminal", "開く"),
        new("PowerShell", "開く"),
        new("コマンド プロンプト", "開く"),
        new("cmd", "開く"),
        new("WSL", "開く"),
        new("Code", "開く"),
        new("で編集", "開く"),
        new("VLC", "開く"),
        new("Warp", "開く"),
        new("re:^Open ", "開く"),

        // Git
        new("TortoiseGit", "Git"),
        new("Git", "Git"),

        // Dropbox
        new("Dropbox", "Dropbox"),
    ];

    /// <summary>既定のサブメニューの並び。</summary>
    public static IReadOnlyList<string> DefaultGroupOrder { get; } = GroupOrder(DefaultRules);

    /// <summary>規則に出てくる順のサブメニュー名。「その他」は規則に無ければ末尾。</summary>
    public static IReadOnlyList<string> GroupOrder(IEnumerable<ContextMenuRule> rules)
    {
        var order = new List<string>();
        foreach (var r in rules)
        {
            var t = NormalizeTarget(r.Target);
            if (t is Top or Hidden) continue;
            if (!order.Contains(t, StringComparer.OrdinalIgnoreCase)) order.Add(t);
        }
        if (!order.Contains(Other, StringComparer.OrdinalIgnoreCase)) order.Add(Other);
        return order;
    }

    /// <summary>
    /// 1 項目の行き先（Top / Hidden / サブメニュー名）。既定の項目（太字。ダブルクリックと同じ動作）は常に上に表示する。
    /// text はメニューの表示名そのまま（&amp; のアクセラレータ付きでよい）、verb は正規動詞（無ければ空）。
    /// </summary>
    public static string Classify(IEnumerable<ContextMenuRule> rules, string text, string verb, bool isDefault = false)
    {
        if (isDefault) return Top;
        var name = NormalizeText(text);
        foreach (var rule in rules)
        {
            if (Matches(rule.Match, name, verb)) return NormalizeTarget(rule.Target);
        }
        return Other;
    }

    /// <summary>規則の Match が項目に当たるか。name は NormalizeText 済みの表示名。</summary>
    public static bool Matches(string? match, string name, string verb)
    {
        if (string.IsNullOrWhiteSpace(match)) return false;
        var m = match.Trim();
        if (m.StartsWith(VerbPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var v = m[VerbPrefix.Length..].Trim();
            return v.Length > 0 && string.Equals(v, verb?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        if (m.StartsWith(RegexPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var pattern = m[RegexPrefix.Length..];
            if (pattern.Length == 0) return false;
            try
            {
                return Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException)
            {
                return false; // 書きかけの正規表現は「当たらない」扱い
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
        var needle = NormalizeText(m);
        return needle.Length > 0 && name.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// メニューの表示名から照合・表示用の名前を作る。末尾の "(&amp;X)" と単独の &amp; を除き（"&amp;&amp;" は "&amp;"）、
    /// タブ以降（ショートカットキーの表示）を落とし、前後の空白を詰める。
    /// </summary>
    public static string NormalizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var s = text;
        int tab = s.IndexOf('\t');
        if (tab >= 0) s = s[..tab];
        // "プログラムから開く(&H)" の "(&H)"
        s = Regex.Replace(s, @"\s*[\(（]&[^\)）]?[\)）]", string.Empty);
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '&')
            {
                if (i + 1 < s.Length && s[i + 1] == '&')
                {
                    sb.Append('&');
                    i++;
                }
                continue;
            }
            sb.Append(s[i]);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Target の表記ゆれを吸収する（空は「その他」、top / hidden は小文字）。</summary>
    public static string NormalizeTarget(string? target)
    {
        var t = target?.Trim() ?? string.Empty;
        if (t.Length == 0) return Other;
        if (t.Equals(Top, StringComparison.OrdinalIgnoreCase)) return Top;
        if (t.Equals(Hidden, StringComparison.OrdinalIgnoreCase)) return Hidden;
        return t;
    }
}
