using System.Globalization;
using FileDock.Core.Settings;

namespace FileDock.App.Services;

/// <summary>
/// コマンドライン。通常: FileDock.exe [パス…]。
/// キャプチャモード（DESIGN 6）: --capture out.png [--data-dir dir] [--open path]... [--open-tag 名前] [--split]
/// [--select 名前] [--capture-size 1400x900] [--capture-delay-ms 1500] [--capture-tag "パス|タグ名"]...
/// [--capture-drag タブ:グループ:行き先]... [--capture-drop] [--theme light|dark]
/// </summary>
public sealed class StartupOptions
{
    public List<string> Paths { get; } = [];

    public string? CapturePath { get; private set; }
    public bool IsCaptureMode => CapturePath is not null;
    public string? DataDirectory { get; private set; }
    public List<string> OpenPaths { get; } = [];
    public List<string> OpenTags { get; } = [];
    public bool Split { get; private set; }
    public string? Select { get; private set; }
    public int CaptureWidth { get; private set; } = 1400;
    public int CaptureHeight { get; private set; } = 900;
    public int CaptureDelayMs { get; private set; } = 1500;

    /// <summary>キャプチャ専用: 開く前に隔離データフォルダのタグ DB へ付与する（"パス|タグ名"。タグが無ければ作る）。</summary>
    public List<(string Path, string TagName)> CaptureTags { get; } = [];

    /// <summary>キャプチャ専用: 起動して落ち着いた後、最初のタブでこのフォルダへ移動し、表示までの時間を記録する（性能確認用）。</summary>
    public string? CaptureNavigate { get; private set; }

    /// <summary>キャプチャ専用: 操作でしか出ない UI 状態（rename / address / toast / filter:文字列）。</summary>
    public List<string> CaptureUi { get; } = [];

    /// <summary>
    /// キャプチャ専用: 隔離データフォルダのワークスペース（workspace.json）を起動時に復元し、
    /// 保存の直前に書き出す（保存・復元の確認用。--data-dir と併用する）。
    /// </summary>
    public bool CaptureSession { get; private set; }

    /// <summary>
    /// キャプチャ専用: タブのドラッグ（"タブ:グループ:行き先"。複数可）。--capture-drop が無ければ最後の 1 つのドラッグ中のプレビューを、
    /// あれば順にドロップした後の配置を撮る。タブ = フォルダ・タグのタブの番号（開いた順、1 始まり）か qa / tags、
    /// グループ = メインウィンドウのグループの番号（左→右・上→下、1 始まり）、
    /// 行き先 = left right top bottom center tab:N（N は挿入位置、0 始まり）root-left root-right root-top root-bottom。
    /// </summary>
    public List<string> CaptureDrags { get; } = [];

    public bool CaptureDrop { get; private set; }

    /// <summary>
    /// キャプチャ専用: パネル項目のドラッグ（"項目:グループ:行き先"。複数可。DESIGN 4.1「パネル項目のドラッグで開く」）。
    /// 項目 = qa:N / fav:N / drive:N（クイックアクセス・お気に入り・ドライブの N 番目、1 始まり）か tag:タグ名、
    /// グループ = --capture-drag と同じ番号か fK.N（K 番目のフローティングウィンドウの N 番目のグループ）。ルートの端・float では - でよい。
    /// 行き先 = --capture-drag と同じ + float（どのウィンドウの上でもない）。--capture-drop があれば順に開いた後の配置を撮る。
    /// </summary>
    public List<string> CapturePanelDrags { get; } = [];

    /// <summary>キャプチャ専用: テーマを固定する（DESIGN 4.12。設定・システムより優先し、保存しない）。</summary>
    public AppTheme? Theme { get; private set; }

    public List<string> Errors { get; } = [];

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var o = new StartupOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Next()
            {
                if (i + 1 < args.Count) return args[++i];
                o.Errors.Add($"{a} に値がありません");
                return null;
            }

            switch (a.ToLowerInvariant())
            {
                case "--capture":
                    o.CapturePath = Next();
                    break;
                case "--data-dir":
                    o.DataDirectory = Next();
                    break;
                case "--open":
                    if (Next() is { } p) o.OpenPaths.Add(p);
                    break;
                case "--open-tag":
                    if (Next() is { } t) o.OpenTags.Add(t);
                    break;
                case "--split":
                    o.Split = true;
                    break;
                case "--select":
                    o.Select = Next();
                    break;
                case "--capture-size":
                    if (Next() is { } size)
                    {
                        var parts = size.Split('x', 'X');
                        if (parts.Length == 2
                            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w)
                            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
                            && w > 100 && h > 100)
                        {
                            o.CaptureWidth = w;
                            o.CaptureHeight = h;
                        }
                        else
                        {
                            o.Errors.Add($"--capture-size の形式が不正です: {size}");
                        }
                    }
                    break;
                case "--capture-delay-ms":
                    if (Next() is { } d)
                    {
                        if (int.TryParse(d, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms >= 0) o.CaptureDelayMs = ms;
                        else o.Errors.Add($"--capture-delay-ms の形式が不正です: {d}");
                    }
                    break;
                case "--capture-session":
                    o.CaptureSession = true;
                    break;
                case "--capture-navigate":
                    o.CaptureNavigate = Next();
                    break;
                case "--capture-ui":
                    if (Next() is { } ui) o.CaptureUi.Add(ui);
                    break;
                case "--capture-drag":
                    if (Next() is { } drag) o.CaptureDrags.Add(drag);
                    break;
                case "--capture-panel-drag":
                    if (Next() is { } panelDrag) o.CapturePanelDrags.Add(panelDrag);
                    break;
                case "--theme":
                    if (Next() is { } theme)
                    {
                        switch (theme.ToLowerInvariant())
                        {
                            case "light":
                                o.Theme = AppTheme.Light;
                                break;
                            case "dark":
                                o.Theme = AppTheme.Dark;
                                break;
                            default:
                                o.Errors.Add($"--theme は light か dark で指定します: {theme}");
                                break;
                        }
                    }
                    break;
                case "--capture-drop":
                    o.CaptureDrop = true;
                    break;
                case "--capture-tag":
                    if (Next() is { } spec)
                    {
                        var bar = spec.LastIndexOf('|');
                        if (bar > 0 && bar < spec.Length - 1) o.CaptureTags.Add((spec[..bar], spec[(bar + 1)..]));
                        else o.Errors.Add($"--capture-tag は \"パス|タグ名\" の形式で指定します: {spec}");
                    }
                    break;
                default:
                    if (a.StartsWith("--", StringComparison.Ordinal)) o.Errors.Add($"不明なオプション: {a}");
                    else o.Paths.Add(a);
                    break;
            }
        }
        return o;
    }
}
