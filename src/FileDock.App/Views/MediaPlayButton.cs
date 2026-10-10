using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Preview;

namespace FileDock.App.Views;

/// <summary>
/// 一覧の音声・動画の項目に重ねて出す ▶ / ■ ボタン（DESIGN 4.14）。行にマウスを載せたとき（再生中の項目は常に）表示する。
/// クリックでその項目を選んでプレビューで再生、再生中なら止める。表示の切替は Visibility.Hidden で、周りの要素を動かさない。
/// 表示条件（音声・動画か、名前変更中・見つからない項目でないか、再生中か）は自分で見る（テンプレートの変更を最小にするため）。
/// </summary>
public sealed class MediaPlayButton : Button
{
    // 塗りの ▶ / ■（アイコン フォントの再生・停止は線画なので、記号のフォントで出す）
    private const string PlayGlyph = "▶";
    private const string StopGlyph = "■";
    private static readonly FontFamily SymbolFont = new("Segoe UI Symbol");

    public static readonly DependencyProperty IsRowHoveredProperty = DependencyProperty.Register(
        nameof(IsRowHovered), typeof(bool), typeof(MediaPlayButton),
        new PropertyMetadata(false, (d, _) => ((MediaPlayButton)d).Refresh()));

    private FileItemViewModel? _item;
    private bool _subscribed;

    public MediaPlayButton()
    {
        Visibility = Visibility.Hidden;
        Content = PlayGlyph;
        FontFamily = SymbolFont;
        DataContextChanged += (_, _) => Attach(DataContext as FileItemViewModel);
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
    }

    /// <summary>行（ListViewItem）にマウスが載っているか（テンプレートで IsMouseOver をつなぐ）。</summary>
    public bool IsRowHovered
    {
        get => (bool)GetValue(IsRowHoveredProperty);
        set => SetValue(IsRowHoveredProperty, value);
    }

    /// <summary>その名前・パスが音声・動画か（拡張子で判定）。</summary>
    internal static bool IsMediaPath(string path) =>
        PreviewClassifier.FromExtension(path) is { } kind && PreviewClassifier.IsMedia(kind);

    private void Subscribe(bool on)
    {
        if (on == _subscribed) return;
        _subscribed = on;
        // 静的なイベントなので、外れた行のボタンが残り続けないよう Unloaded で必ず外す
        if (on)
        {
            MediaPlaybackHub.PlayingChanged += OnPlayingChanged;
            if (_item is not null) _item.PropertyChanged += OnItemPropertyChanged;
        }
        else
        {
            MediaPlaybackHub.PlayingChanged -= OnPlayingChanged;
            if (_item is not null) _item.PropertyChanged -= OnItemPropertyChanged;
        }
        Refresh();
    }

    private void Attach(FileItemViewModel? item)
    {
        if (ReferenceEquals(item, _item)) return;
        if (_subscribed && _item is not null) _item.PropertyChanged -= OnItemPropertyChanged;
        _item = item;
        if (_subscribed && _item is not null) _item.PropertyChanged += OnItemPropertyChanged;
        Refresh();
    }

    private void OnPlayingChanged(object? sender, EventArgs e) => Refresh();

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FileItemViewModel.IsRenaming) or nameof(FileItemViewModel.IsMissing) or nameof(FileItemViewModel.Entry))
            Refresh();
    }

    private void Refresh()
    {
        var item = _item;
        var media = item is { IsDirectory: false, IsMissing: false, IsRenaming: false } && IsMediaPath(item.FullPath);
        var playing = media && MediaPlaybackHub.IsPlaying(item!.FullPath);
        var forced = media && MediaPlaybackHub.ForcedHoverPath is { } f && string.Equals(f, item!.FullPath, StringComparison.OrdinalIgnoreCase);
        Visibility = media && (IsRowHovered || playing || forced) ? Visibility.Visible : Visibility.Hidden;
        Content = playing ? StopGlyph : PlayGlyph;
        ToolTip = playing ? "停止" : "プレビューで再生";
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_item is not { } item) return;
        if (MediaPlaybackHub.IsPlaying(item.FullPath))
        {
            MediaPlaybackHub.RequestStop();
            return;
        }
        if (FolderView.FindAncestor<FolderView>(this) is { } view) MediaPlaybackHub.RequestPlay(view, item);
    }
}
