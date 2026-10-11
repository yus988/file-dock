using FileDock.App.Views;

namespace FileDock.App.Services;

/// <summary>一覧（FolderView）の Space からクイックルック（DESIGN 4.15）を開く頼み。MainWindow が受けて、その一覧のウィンドウに重ねて出す。</summary>
public static class QuickLookHub
{
    public static event EventHandler<FolderView>? OpenRequested;

    public static void RequestOpen(FolderView view) => OpenRequested?.Invoke(null, view);
}
