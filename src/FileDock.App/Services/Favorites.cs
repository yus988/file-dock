using FileDock.App.Views;
using FileDock.Core.Paths;
using FileDock.Core.Settings;

namespace FileDock.App.Services;

/// <summary>お気に入り（AppSettings.Favorites）の追加・削除・名前変更・並べ替え。変更は設定に保存し SettingsChanged で各所へ伝わる。</summary>
public static class Favorites
{
    public static void Add(AppServices services, string path, FolderView? toastTarget = null)
    {
        var normalized = PathUtil.NormalizeFullPath(path);
        if (services.Settings.Favorites.Any(f => PathUtil.PathEquals(f.Path, normalized)))
        {
            toastTarget?.ShowToast("すでにお気に入りにあります");
            return;
        }
        services.UpdateSettings(s => s.Favorites.Add(new FavoriteFolder(PathUtil.GetDisplayName(normalized), normalized)));
        toastTarget?.ShowToast($"お気に入りに追加しました: {PathUtil.GetDisplayName(normalized)}");
    }

    public static void Remove(AppServices services, FavoriteFolder favorite)
        => services.UpdateSettings(s => s.Favorites.Remove(favorite));

    public static void Rename(AppServices services, FavoriteFolder favorite, string newName)
    {
        services.UpdateSettings(s =>
        {
            var i = s.Favorites.IndexOf(favorite);
            if (i >= 0) s.Favorites[i] = favorite with { Name = newName };
        });
    }

    public static void Move(AppServices services, FavoriteFolder favorite, int delta)
    {
        services.UpdateSettings(s =>
        {
            var i = s.Favorites.IndexOf(favorite);
            var j = i + delta;
            if (i < 0 || j < 0 || j >= s.Favorites.Count) return;
            s.Favorites.RemoveAt(i);
            s.Favorites.Insert(j, favorite);
        });
    }
}
