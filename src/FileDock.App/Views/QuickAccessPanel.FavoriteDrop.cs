using System.IO;
using System.Windows;
using System.Windows.Media;
using FileDock.App.Services;

namespace FileDock.App.Views;

/// <summary>
/// フォルダーのドロップでお気に入りに追加（DESIGN 4.8）。ファイルが混ざるとき・全部お気に入りにあるときは受け付けない（カーソルで分かる）。
/// 効果は Link（無ければ Copy）だけを返し、Move は返さない（ドロップ元に元のフォルダーを消させない）。
/// </summary>
public partial class QuickAccessPanel
{
    private IDataObject? _favoriteDragData;
    private string[]? _favoriteDragFolders;

    private void OnFavoriteDragOver(object sender, DragEventArgs e)
    {
        var accept = NewFavoriteFolders(e.Data).Length > 0;
        e.Effects = !accept ? DragDropEffects.None
            : (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link
            : e.AllowedEffects & DragDropEffects.Copy;
        e.Handled = true;
        SetFavoriteDropHighlight(e.Effects != DragDropEffects.None);
    }

    private void OnFavoriteDragLeave(object sender, DragEventArgs e) => SetFavoriteDropHighlight(false);

    private void OnFavoriteDrop(object sender, DragEventArgs e)
    {
        SetFavoriteDropHighlight(false);
        var folders = NewFavoriteFolders(e.Data);
        _favoriteDragData = null;
        _favoriteDragFolders = null;
        e.Handled = true;
        if (folders.Length == 0)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
        // 設定の保存・一覧の描き直しはドロップ元（エクスプローラーなど）を待たせないよう後で行う
        Dispatcher.BeginInvoke(() => Favorites.AddRange(_services, folders));
    }

    /// <summary>ドロップされたフォルダーのうち、まだお気に入りに無い物。フォルダー以外が混ざれば空。</summary>
    private string[] NewFavoriteFolders(IDataObject data)
    {
        // DragOver は何度も来るので、同じドラッグの間はフォルダーかどうかの判定を使い回す
        if (!ReferenceEquals(data, _favoriteDragData))
        {
            _favoriteDragData = data;
            _favoriteDragFolders = ReadDroppedFolders(data);
        }
        return _favoriteDragFolders is { } folders ? folders.Where(f => !Favorites.Contains(_services, f)).ToArray() : [];
    }

    private static string[]? ReadDroppedFolders(IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return null;
            return paths.All(Directory.Exists) ? paths : null;
        }
        catch (Exception ex)
        {
            // ドロップ元によっては取り出しで COM の例外になる
            AppLog.Error("ドロップの中身を読めない", ex);
            return null;
        }
    }

    private void SetFavoriteDropHighlight(bool on)
    {
        if (on) FavoriteDropArea.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "DropHighlightBrush");
        else FavoriteDropArea.Background = Brushes.Transparent;
    }
}
