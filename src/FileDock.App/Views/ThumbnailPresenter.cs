using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Shell;

namespace FileDock.App.Views;

/// <summary>
/// アイコン表示・タイルのセルの画像（DESIGN 4.3.1）。まずアイコンを出し、シェルのサムネイルが取れたら差し替える。
/// セルが再利用（別の項目に）されたり画面から外れたら、取得を取り消す。縦横比を保って中央に置く（小さい画像は拡大しない）。
/// </summary>
public sealed class ThumbnailPresenter : Image
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(FileItemViewModel), typeof(ThumbnailPresenter),
        new PropertyMetadata(null, (d, e) => ((ThumbnailPresenter)d).OnItemChanged((FileItemViewModel?)e.OldValue)));

    /// <summary>一辺の大きさ（DIP）。一覧（ListView）に設定すると中のセルへ受け継がれる。</summary>
    public static readonly DependencyProperty ImageSizeProperty = DependencyProperty.RegisterAttached(
        "ImageSize", typeof(double), typeof(ThumbnailPresenter),
        new FrameworkPropertyMetadata(48.0, FrameworkPropertyMetadataOptions.Inherits, (d, _) =>
        {
            if (d is ThumbnailPresenter p) p.OnImageSizeChanged();
        }));

    public static double GetImageSize(DependencyObject d) => (double)d.GetValue(ImageSizeProperty);

    public static void SetImageSize(DependencyObject d, double value) => d.SetValue(ImageSizeProperty, value);

    private void OnImageSizeChanged()
    {
        Width = ImageSize;
        Height = ImageSize;
        Reload();
    }

    private CancellationTokenSource? _cts;
    private FileItemViewModel? _subscribed;

    public ThumbnailPresenter()
    {
        Stretch = Stretch.Uniform;
        StretchDirection = StretchDirection.DownOnly;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Width = ImageSize;
        Height = ImageSize;
        Loaded += (_, _) =>
        {
            Width = ImageSize;
            Height = ImageSize;
            Reload();
        };
        Unloaded += (_, _) =>
        {
            Cancel();
            Unsubscribe();
        };
    }

    public FileItemViewModel? Item
    {
        get => (FileItemViewModel?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    /// <summary>一辺の大きさ（DIP）。</summary>
    public double ImageSize
    {
        get => (double)GetValue(ImageSizeProperty);
        set => SetValue(ImageSizeProperty, value);
    }

    private void OnItemChanged(FileItemViewModel? old)
    {
        if (old is not null && ReferenceEquals(old, _subscribed)) Unsubscribe();
        Reload();
    }

    private void Unsubscribe()
    {
        if (_subscribed is null) return;
        _subscribed.PropertyChanged -= OnItemPropertyChanged;
        _subscribed = null;
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 自動更新で中身（更新日時）・名前が変わった。小さいアイコンの到着は代わりの画像だけ差し替える
        if (e.PropertyName is nameof(FileItemViewModel.Entry)) Reload();
        else if (e.PropertyName is nameof(FileItemViewModel.Icon) && _showingFallback && sender is FileItemViewModel item && !_hasLargeIcon)
            Source = item.Icon;
    }

    private bool _showingFallback;
    private bool _hasLargeIcon;

    private void Cancel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>DPI の違うモニターへ移ったら、その DPI に合う大きさで取り直す（拡大でぼやけないように）。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!oldDpi.DpiScaleX.Equals(newDpi.DpiScaleX) && IsLoaded) Reload();
    }

    private async void Reload()
    {
        Cancel();
        var item = Item;
        if (item is null || !IsLoaded)
        {
            if (item is null) Source = null;
            return;
        }
        if (!ReferenceEquals(_subscribed, item))
        {
            Unsubscribe();
            _subscribed = item;
            item.PropertyChanged += OnItemPropertyChanged;
        }

        var services = App.Services;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var px = Math.Max(16, (int)Math.Ceiling(ImageSize * dpi));
        var path = item.FullPath;
        var lastWrite = item.LastWriteTime;
        var cache = ThumbnailCache.For(services);

        if (!item.IsMissing && cache.TryGet(ThumbnailCache.Key(path, lastWrite, px)) is { } hit)
        {
            _showingFallback = false;
            Source = hit;
            return;
        }

        // 取れるまではアイコン（大きいアイコンがキャッシュにあればそれ、無ければ一覧の小さいアイコン）
        var large = services.Icons.TryGetCached(path, item.IsDirectory, IconSize.Large);
        _hasLargeIcon = large is not null;
        _showingFallback = true;
        Source = large ?? item.Icon;
        if (item.IsMissing) return;

        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var thumbTask = cache.GetAsync(path, lastWrite, px, cts.Token);
            if (large is null)
            {
                var icon = await services.Icons.GetIconAsync(path, item.IsDirectory, IconSize.Large);
                if (cts.IsCancellationRequested) return;
                if (_showingFallback && !(thumbTask.IsCompletedSuccessfully && thumbTask.Result is not null))
                {
                    _hasLargeIcon = true;
                    Source = icon;
                }
            }
            var thumb = await thumbTask;
            if (cts.IsCancellationRequested || thumb is null || !ReferenceEquals(Item, item)) return;
            _showingFallback = false;
            Source = thumb;
        }
        catch (Exception ex)
        {
            AppLog.Error("サムネイルの取得に失敗", ex);
        }
    }
}
