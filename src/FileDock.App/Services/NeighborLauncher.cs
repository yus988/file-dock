using System.IO;
using FileDock.App.ViewModels;
using FileDock.Core.Paths;
using FileDock.Core.Preview;
using Windows.Storage;
using Windows.Storage.Search;
using Windows.System;

namespace FileDock.App.Services;

/// <summary>
/// 画像・動画・音声を、同じフォルダの並び（NeighboringFilesQuery）を付けて既定のアプリで開く（DESIGN 4.3）。
/// エクスプローラーから開いたときと同じく、フォト等の左右キーで前後のファイルへ移れるようにする。
/// </summary>
public static class NeighborLauncher
{
    /// <summary>並びを付けて開く対象か。フォルダのタブの、ローカルの画像・動画・音声だけ（ネットワーク上は WinRT が扱えないことがある）。</summary>
    internal static bool ShouldUseNeighbors(ItemSourceKind mode, string path)
        => mode == ItemSourceKind.Folder
           && PreviewClassifier.FromExtension(path) is PreviewKind.Image or PreviewKind.Video or PreviewKind.Audio
           && !PathUtil.IsNetworkPath(path);

    /// <summary>
    /// 一覧の並べ替えの列に当たるシェルのプロパティ。当たるものが無ければ null。
    /// ライブラリ外のフォルダでは名前・更新日時・サイズ以外のプロパティで並べると列挙が E_INVALIDARG になる
    /// （作成日時・種類・拡張子。開く前の確かめで失敗し、ShellExecuteEx に戻る）。
    /// </summary>
    internal static string? SortProperty(SortColumn column) => column switch
    {
        SortColumn.Name => "System.ItemNameDisplay",
        SortColumn.Date => "System.DateModified",
        SortColumn.Created => "System.DateCreated",
        SortColumn.Type => "System.ItemTypeText",
        SortColumn.Size => "System.Size",
        SortColumn.Extension => "System.FileExtension",
        _ => null,
    };

    /// <summary>
    /// path の親フォルダのファイルを、一覧と同じ並びで列挙するクエリ。列挙できなければ（並べ替えの列が使えない等）null。
    /// </summary>
    internal static async Task<StorageFileQueryResult?> CreateQueryAsync(StorageFolder folder, SortColumn column, bool descending)
    {
        if (SortProperty(column) is not { } property) return null;
        var options = new QueryOptions { FolderDepth = FolderDepth.Shallow };
        options.SortOrder.Clear();
        options.SortOrder.Add(new SortEntry { PropertyName = property, AscendingOrder = !descending });
        var query = folder.CreateFileQueryWithOptions(options);
        // 使えない並べ替えは作るときではなく列挙で失敗する。開いた先で失敗させないよう、ここで 1 件だけ列挙して確かめる
        try
        {
            await query.GetFilesAsync(0, 1);
        }
        catch (ArgumentException)
        {
            return null;
        }
        return query;
    }

    /// <summary>
    /// 並びを付けて開く。開けたら true。開けなかったら false（ログに理由を残す。呼び出し側は ShellExecuteEx で開き直す）。
    /// Launcher.LaunchFileAsync は UI スレッドから呼ぶ決まりなので、UI スレッドで await する（待つ間 UI は止まらない）。
    /// </summary>
    public static async Task<bool> TryLaunchAsync(IntPtr ownerHwnd, string path, SortColumn column, bool descending)
    {
        try
        {
            var parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent)) return false;
            var file = await StorageFile.GetFileFromPathAsync(path);
            var folder = await StorageFolder.GetFolderFromPathAsync(parent);
            // 作成日時・種類・拡張子などシェルが並べられない列では、左右で送れることを優先して名前順で渡す（一覧の並びとは違う）
            var query = await CreateQueryAsync(folder, column, descending)
                        ?? (column != SortColumn.Name ? await CreateQueryAsync(folder, SortColumn.Name, descending) : null);
            if (query is null)
            {
                AppLog.Info($"並びを付けて開けない並べ替え（{column}）のため ShellExecuteEx で開く: {path}");
                return false;
            }
            var options = new LauncherOptions { NeighboringFilesQuery = query };
            // デスクトップ アプリでは LauncherOptions に持ち主のウィンドウを渡す（IInitializeWithWindow、1903 以降）
            if (ownerHwnd != IntPtr.Zero) WinRT.Interop.InitializeWithWindow.Initialize(options, ownerHwnd);
            if (await Launcher.LaunchFileAsync(file, options)) return true;
            AppLog.Info($"LaunchFileAsync が false を返したため ShellExecuteEx で開く: {path}");
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error($"並びを付けて開けなかったため ShellExecuteEx で開く: {path}", ex);
            return false;
        }
    }
}
