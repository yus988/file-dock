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

    /// <summary>「〇〇で開く」などをまとめるサブメニュー（右クリックの「ほかのアプリで開く ▸」の中身。DESIGN 4.6.3）。</summary>
    public const string OpenGroup = "開く";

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

        // Dropbox の IExplorerCommand（表示名に「Dropbox」を含まない「共有…」「オンラインのみにする」など）。
        // 動詞は AppxManifest の desktop3:Verb の CLSID。表示名の「共有」「コピー」は Windows 自身の項目と重なるので動詞で判定する
        new("verb:{7F4C5B83-2680-40AF-9AE9-2161AA759EF2}", "Dropbox"), // 共有…
        new("verb:{96120EDD-B791-4FF1-A6C8-7F88878F209E}", "Dropbox"), // ファイル情報...
        new("verb:{8BAA20BD-6EE8-40B6-A512-8B2C8A1B2935}", "Dropbox"), // コピーを転送...（Dropbox 内）
        new("verb:{73961F92-4E9C-11EE-BE56-0242AC120002}", "Dropbox"), // コピーを転送...（Dropbox 外）
        new("verb:{0430E2DE-632B-4AD1-8F62-A53D61AE9C63}", "Dropbox"), // オンラインのみにする
        new("verb:{2828BABC-4936-4609-9F99-9AE9D9B33BBC}", "Dropbox"), // フォルダへのアクセスを管理
        new("verb:{3340B3D7-438C-4FC9-81BF-8D9D81B05730}", "Dropbox"), // Dropbox リンクをコピー
        new("verb:{5B08737B-ABBA-47F5-B30E-F09D24936792}", "Dropbox"), // Dropbox.com で表示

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

    /// <summary>シェル拡張を読み込まない（ContextMenuHandlerRule.Target）。</summary>
    public const string SkipHandler = "skip";

    /// <summary>シェル拡張を毎回読み込む（既定の規則を止めるとき）。</summary>
    public const string LoadHandler = "load";

    /// <summary>
    /// 既定の拡張の読み込み方（AppSettings.ContextMenuHandlerRules が null のとき）。2026-10-23 に実機で測った
    /// （右クリックが毎回 1〜3 秒かかった。DESIGN 4.6.2）:
    /// TortoiseGit は Git の作業フォルダーで毎回 0.6〜1.5 秒（初期化で状態を調べる）→ 読み込まない（右クリックで Git は使わない。
    /// 2026-10-23 ユーザー指示。「Git」を開いたときに読み込む設定にもできる）。
    /// Dropbox の旧式の拡張（DropboxExt）は毎回 0.25〜0.3 秒かかり、項目を 1 つも足さない（Dropbox の項目は
    /// パッケージの IExplorerCommand が出す）→ 読み込まない。
    /// </summary>
    public static IReadOnlyList<ContextMenuHandlerRule> DefaultHandlerRules { get; } =
    [
        new("{10A0FDD2-B0C0-4CD4-A7AE-E594CE3B91C8}", "TortoiseGit", SkipHandler),
        new("{ECD97DE5-3C8F-4ACB-AEEE-CCAB78F7711C}", "Dropbox（旧式の拡張）", SkipHandler),
    ];

    /// <summary>
    /// 拡張の規則を (CLSID, 行き先) にする。行き先 null は読み込まない。「毎回読み込む」・CLSID の読めない規則は含めない。
    /// 同じ CLSID は先の規則を使う。
    /// </summary>
    public static IReadOnlyList<(Guid Clsid, string? Group)> ResolveHandlerRules(IEnumerable<ContextMenuHandlerRule> rules)
    {
        var result = new List<(Guid, string?)>();
        var seen = new HashSet<Guid>();
        foreach (var r in rules)
        {
            if (!Guid.TryParse(r.Clsid?.Trim(), out var clsid) || !seen.Add(clsid)) continue;
            var target = r.Target?.Trim() ?? "";
            if (target.Length == 0 || target.Equals(LoadHandler, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add((clsid, target.Equals(SkipHandler, StringComparison.OrdinalIgnoreCase) ? null : target));
        }
        return result;
    }

    /// <summary>既定のサブメニューの並び。</summary>
    public static IReadOnlyList<string> DefaultGroupOrder { get; } = ["開く", "Git", "Dropbox", Other];

    /// <summary>
    /// サブメニューの並び: 既定の並び（開く・Git・Dropbox）→ 規則にだけ出てくる名前（規則に出てくる順）→「その他」。
    /// 規則の優先順位（上から評価）とは切り離す。規則を先頭に足しても、既にあるサブメニューの並びは変わらない。
    /// </summary>
    public static IReadOnlyList<string> GroupOrder(IEnumerable<ContextMenuRule> rules)
    {
        var order = DefaultGroupOrder.Where(g => !g.Equals(Other, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var r in rules)
        {
            var t = NormalizeTarget(r.Target);
            if (t is Top or Hidden || t.Equals(Other, StringComparison.OrdinalIgnoreCase)) continue;
            if (!order.Contains(t, StringComparer.OrdinalIgnoreCase)) order.Add(t);
        }
        order.Add(Other);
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
