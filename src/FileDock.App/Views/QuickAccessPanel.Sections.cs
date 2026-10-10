using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileDock.App.Views;

/// <summary>区分の折りたたみ（AppSettings.CollapsedQuickAccessSections）と、アプリに戻ったときのピン留めの読み直し（DESIGN 4.8）。</summary>
public partial class QuickAccessPanel
{
    public const string QuickSectionKey = "quick";
    public const string FavoritesSectionKey = "favorites";
    public const string DrivesSectionKey = "drives";

    // Segoe Fluent Icons / MDL2 の ChevronDown・ChevronRight
    private const string ExpandedGlyph = "";
    private const string CollapsedGlyph = "";

    // アプリの切り替えが続いても、シェルの列挙はこの間隔より頻繁にしない
    private static readonly TimeSpan PinnedRefreshInterval = TimeSpan.FromSeconds(3);

    private bool _quickLoading;
    private string? _quickSignature; // null = まだ描いていない（ピン留めが 0 件でも最初は説明を出す）
    private DateTime _lastPinnedRefresh = DateTime.MinValue;
    private (string Key, TextBlock Chevron, FrameworkElement Body)[] _sections = [];

    private void InitializeSections()
    {
        _sections =
        [
            (QuickSectionKey, QuickChevron, QuickBody),
            (FavoritesSectionKey, FavoriteChevron, FavoriteBody),
            (DrivesSectionKey, DriveChevron, DriveBody),
        ];
        ApplySectionStates();
        _services.SettingsChanged += (_, _) => ApplySectionStates();

        if (Application.Current is { } app) app.Activated += OnApplicationActivated;
        // FileDock 自身のシェルのメニューでピン留めを変えたとき（アプリの切り替えが起きないので間隔の制限なしで読む）
        _services.QuickAccessPinsMayHaveChanged += (_, _) =>
        {
            _lastPinnedRefresh = DateTime.UtcNow;
            _ = LoadQuickAccessAsync();
        };
    }

    private void ApplySectionStates()
    {
        var collapsed = _services.Settings.CollapsedQuickAccessSections;
        foreach (var (key, chevron, body) in _sections)
        {
            var isCollapsed = collapsed.Contains(key, StringComparer.OrdinalIgnoreCase);
            chevron.Text = isCollapsed ? CollapsedGlyph : ExpandedGlyph;
            body.Visibility = isCollapsed ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void OnSectionHeaderClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string key) return;
        e.Handled = true;
        _services.UpdateSettings(s => s.CollapsedQuickAccessSections = ToggleSection(s.CollapsedQuickAccessSections, key));
    }

    /// <summary>折りたたみの切り替え（新しいリストを返す。大文字小文字は無視）。</summary>
    public static List<string> ToggleSection(IEnumerable<string> collapsed, string key)
    {
        var list = collapsed.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var removed = list.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) list.Add(key);
        return list;
    }

    private void OnApplicationActivated(object? sender, EventArgs e)
    {
        // エクスプローラーでピン留めを変えて戻ってきたときに反映する。変わっていなければ描き直さない
        var now = DateTime.UtcNow;
        if (now - _lastPinnedRefresh < PinnedRefreshInterval) return;
        _lastPinnedRefresh = now;
        _ = LoadQuickAccessAsync();
    }
}
