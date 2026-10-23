namespace FileDock.Shell;

/// <summary>シェルが作った最上位のメニュー項目 1 つ（整理の判定材料）。</summary>
/// <param name="Verb">正規動詞（GCS_VERBW）。取れなければ空文字。</param>
/// <param name="Text">表示名（&amp; のアクセラレータ付きのまま）。owner-draw などで取れなければ空文字。</param>
/// <param name="HasSubmenu">サブメニューを持つ（「送る」「新規作成」、拡張のサブメニューなど）。</param>
/// <param name="IsDefault">既定の項目（太字）。</param>
public sealed record ShellMenuEntry(string Verb, string Text, bool HasSubmenu, bool IsDefault);

/// <summary>
/// 右クリックメニューのシェル項目の整理（DESIGN 4.6.1）。QueryContextMenu 後の最上位の項目を
/// 「上に表示」・非表示・自前のサブメニューへ振り分ける。コマンド ID は変えない。
/// </summary>
public sealed class ShellMenuCuration
{
    /// <summary>Classify がこれ（または null / 空）を返したら上に表示。</summary>
    public const string Top = "top";

    /// <summary>Classify がこれを返したらメニューから外す。</summary>
    public const string Hidden = "hidden";

    /// <summary>項目の行き先: Top / Hidden / サブメニュー名。</summary>
    public required Func<ShellMenuEntry, string?> Classify { get; init; }

    /// <summary>サブメニューの並び。ここに無い名前は後ろに出てきた順で続ける。</summary>
    public IReadOnlyList<string> GroupOrder { get; init; } = [];

    /// <summary>整理する前の最上位の項目（区切りを除く、シェルの順）。設定画面の「最近のメニューに出た項目」用。</summary>
    public Action<IReadOnlyList<ShellMenuEntry>>? Observed { get; init; }

    /// <summary>false なら Observed だけ呼び、メニューは並べ替えない（整理をオフにしていても記録は取る）。</summary>
    public bool Rearrange { get; init; } = true;

    /// <summary>
    /// 遅いシェル拡張の読み込み方（DESIGN 4.6.2）。並べ替えるメニュー（Rearrange、Shift なし）だけで使う。
    /// </summary>
    public IReadOnlyList<ShellHandlerRule> HandlerRules { get; init; } = [];

    /// <summary>
    /// ShowLazy の「残り全部」（LazyShellGroup = "*"）から外す正規動詞（FileDock の項目で出している物）。既定の項目（太字）も外す。
    /// </summary>
    public IReadOnlyCollection<string> RestExcludedVerbs { get; init; } = [];

    /// <summary>「残り全部」から外すサブメニュー名（FileDock が別に出している物。例: Dropbox）。</summary>
    public IReadOnlyCollection<string> RestExcludedGroups { get; init; } = [];

    /// <summary>「残り全部」でサブメニューにせず、中身をそのまま並べるサブメニュー名（「その他」）。</summary>
    public string? RestFlattenedGroup { get; init; }
}

/// <summary>シェル拡張（ContextMenuHandlers の CLSID）1 つの読み込み方。</summary>
/// <param name="Group">null なら読み込まない。名前なら、そのサブメニューを最初に開いたときに読み込んで末尾に足す（無ければ作る）。</param>
public sealed record ShellHandlerRule(Guid Clsid, string? Group);
