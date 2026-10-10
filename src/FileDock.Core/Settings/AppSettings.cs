using FileDock.Core.Paths;

namespace FileDock.Core.Settings;

public sealed record FavoriteFolder(string Name, string Path);

/// <summary>settings.json に保存する設定。未知のキーは無視、欠けたキーは既定値。</summary>
public sealed class AppSettings
{
    public bool RestoreSessionOnStartup { get; set; } = true;
    public bool ShowHiddenFiles { get; set; }
    public bool ShowFileExtensions { get; set; } = true;

    /// <summary>タブ名の最大幅（半角換算の文字数。全角は 2）。超えたら中央を「…」で省略。</summary>
    public int TabTitleMaxUnits { get; set; } = 24;

    /// <summary>一覧のフォントサイズ（WPF の DIP）。</summary>
    public double ListFontSize { get; set; } = 13;

    public PathCopyFormat DefaultPathCopyFormat { get; set; } = PathCopyFormat.Plain;

    /// <summary>null なら DataDirectory\tags.db。</summary>
    public string? TagDatabasePath { get; set; }

    public List<FavoriteFolder> Favorites { get; set; } = [];

    /// <summary>ポーリング（FileSystemWatcher の保険）の間隔。ネットワークドライブ・監視失敗時のみ使う。</summary>
    public int PollingIntervalSeconds { get; set; } = 3;

    /// <summary>空なら %USERPROFILE%。</summary>
    public string? StartupFolder { get; set; }

    /// <summary>GPU で描画する。既定はソフトウェア描画（環境によってハードウェア描画で表示が乱れたため）。再起動で反映。</summary>
    public bool UseHardwareRendering { get; set; }
}
