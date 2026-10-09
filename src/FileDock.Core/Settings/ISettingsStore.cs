namespace FileDock.Core.Settings;

public interface ISettingsStore
{
    /// <summary>
    /// 設定・セッション・レイアウト・タグ DB を置くフォルダ。
    /// 既定は %APPDATA%\FileDock。環境変数 FILEDOCK_DATA_DIR があればそちら（テスト・キャプチャ用に本番データを汚さないため）。
    /// </summary>
    string DataDirectory { get; }

    /// <summary>無い・壊れている場合は既定値（壊れていたら .bak に退避）。</summary>
    AppSettings Load();

    /// <summary>一時ファイルに書いてから置き換える（書き込み途中で落ちても壊さない）。</summary>
    void Save(AppSettings settings);
}
