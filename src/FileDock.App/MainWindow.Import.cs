using System.IO;
using System.Windows;
using FileDock.App.Services;
using FileDock.Core.Settings;
using Microsoft.Win32;

namespace FileDock.App;

/// <summary>ファイル &gt; お気に入りを取り込む（DESIGN 4.8）。</summary>
public partial class MainWindow
{
    private bool _importRunning;

    private async void OnImportTablacusFavoritesClick(object sender, RoutedEventArgs e)
    {
        if (_importRunning) return;
        _importRunning = true;
        try
        {
            var known = _services.KnownLocations;
            var path = await Task.Run(() => TablacusImport.FindMenusXml(known));
            if (path is null)
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Tablacus Explorer の menus.xml を選択",
                    Filter = "Tablacus Explorer のメニュー (menus.xml)|menus.xml|XML ファイル (*.xml)|*.xml",
                    CheckFileExists = true,
                };
                if (dialog.ShowDialog(this) != true) return;
                path = dialog.FileName;
            }

            var existing = _services.Settings.Favorites.ToList();
            FavoriteImportPlan plan;
            try
            {
                plan = await Task.Run(() => TablacusImport.BuildPlan(path, existing, known));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                MessageBox.Show(this, $"menus.xml を読めませんでした。\n\n{path}\n{ex.Message}", "お気に入りの取り込み",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var added = 0;
            if (plan.ToAdd.Count > 0) _services.UpdateSettings(s => added = TablacusImport.Apply(s, plan));
            _tabs.ActiveFolderView?.ShowToast($"お気に入りに {added} 件追加しました");
            MessageBox.Show(this, TablacusImport.FormatSummary(plan, added, path), "お気に入りの取り込み",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppLog.Error("お気に入りの取り込みに失敗", ex);
            MessageBox.Show(this, $"取り込みに失敗しました。\n\n{ex.Message}", "お気に入りの取り込み", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _importRunning = false;
        }
    }
}
