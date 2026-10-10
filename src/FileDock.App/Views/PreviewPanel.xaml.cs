using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Workspace;
using FileDock.Core.Paths;
using FileDock.Core.Preview;
using FileDock.Shell;

namespace FileDock.App.Views;

/// <summary>
/// プレビュー パネル（DESIGN 4.14）。アクティブなフォルダ・タグのタブで選んだ項目の中身を表示する。
/// 選択の変化は 120ms まとめてから反映。読み込みはすべて UI スレッド外で行い、ファイルはロックしない
/// （動画・音声の再生中だけ開いている。移動・名前変更・削除の前には AppServices.FileLocksReleaseRequested で閉じる）。
/// 部分クラス: PreviewPanel.Media.cs（動画・音声の再生と操作部）。
/// </summary>
public partial class PreviewPanel : UserControl
{
    private const int FolderCountLimit = 10_000;
    private const int MinThumbnailSize = 256;
    private const int MaxThumbnailSize = 1024;
    private const double IconPreviewMaxSize = 256;

    private readonly AppServices _services;
    private readonly ITabManager _tabs;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _resizeTimer;

    private FolderViewModel? _observed;
    private FileItemViewModel? _item;
    private PreviewKey? _shownKey;
    private PreviewKind? _shownKind;
    private int _generation;
    private CancellationTokenSource? _cts;
    private bool _dirty = true;
    private bool _forceReload;
    private int _decodedImageSize;
    private int _imageLongSide;

    // 情報欄の後から埋まる行（画像の大きさ・長さ・フォルダの中身）
    private TextBlock? _lateValue;

    /// <summary>同じ項目を読み直さないための目印（パス・更新日時・サイズが同じなら同じ中身）。</summary>
    private sealed record PreviewKey(string Path, DateTime LastWrite, long Size);

    public PreviewPanel(AppServices services, ITabManager tabs)
    {
        _services = services;
        _tabs = tabs;
        InitializeComponent();

        _debounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            UpdatePreview();
        };
        _resizeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            ReloadImageIfTooSmall();
        };

        _tabs.ActiveFolderViewChanged += (_, _) => OnActiveTabChanged();
        _tabs.TabClosed += (_, _) => OnActiveTabChanged();
        _services.FileLocksReleaseRequested += OnFileLocksReleaseRequested;
        _services.FileOperationFinished += (_, _) =>
        {
            if (!_releasedForOperation) return;
            _releasedForOperation = false;
            _forceReload = true;
            ScheduleUpdate();
        };
        _services.Tags.Changed += (_, _) =>
        {
            if (_item is not null && _shownKey is not null) Dispatcher.InvokeAsync(RefreshTags, DispatcherPriority.Background);
        };
        IsVisibleChanged += OnIsVisibleChanged;
        ContentHost.SizeChanged += (_, _) =>
        {
            if (_shownKind == PreviewKind.Image) _resizeTimer.Start();
        };
        PreviewKeyDown += OnPanelPreviewKeyDown;
        PreviewMouseDown += OnPanelPreviewMouseDown;

        InitializeMedia();
        ShowPlaceholder("", "項目を選ぶと、ここに中身を表示します");
        OnActiveTabChanged();
    }

    // ---- 追う対象 ----

    private void OnActiveTabChanged()
    {
        var vm = _tabs.ActiveFolderView?.ViewModel;
        if (ReferenceEquals(vm, _observed)) return;
        if (_observed is not null) _observed.SelectionChanged -= OnSelectionChanged;
        _observed = vm;
        if (_observed is not null) _observed.SelectionChanged += OnSelectionChanged;
        // タブを切り替えたら再生は止める（次の項目の表示はまとめてから）。
        // 止めた表示は作り直す（すぐ元のタブに戻ると同じ項目のままなので、読み直させないと再生部が消えたままになる）
        StopMedia();
        _forceReload = true;
        ScheduleUpdate();
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => ScheduleUpdate();

    private void ScheduleUpdate()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (_dirty) ScheduleUpdate();
            return;
        }
        // 隠れたら再生を止めてファイルを手放す。表示されたら読み直す。
        // ドックの組み直し（タブの追加・削除、パネルの切替）では一度外されてすぐ戻されるので、
        // その場では片付けず、配置が済んでもまだ隠れているときだけ片付ける（再生が先頭に戻らないように）
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible) return;
            _debounce.Stop();
            Clear();
            _dirty = true;
        }, DispatcherPriority.Loaded);
    }

    private void UpdatePreview()
    {
        if (!IsVisible)
        {
            _dirty = true;
            return;
        }
        _dirty = false;
        var selected = _observed?.SelectedItems ?? [];
        var force = _forceReload;
        _forceReload = false;
        if (selected.Count == 1)
        {
            var item = selected[0];
            var key = KeyOf(item);
            if (!force && ReferenceEquals(item, _item) && key == _shownKey) return;
            ShowItem(item, key);
        }
        else if (selected.Count > 1)
        {
            ShowMultiple(selected);
        }
        else
        {
            Clear();
            ShowPlaceholder("", "項目を選ぶと、ここに中身を表示します");
        }
    }

    private static PreviewKey KeyOf(FileItemViewModel item) => new(item.FullPath, item.LastWriteTime, item.Size);

    private void WatchItem(FileItemViewModel? item)
    {
        if (ReferenceEquals(item, _item)) return;
        if (_item is not null) _item.PropertyChanged -= OnItemPropertyChanged;
        _item = item;
        if (_item is not null) _item.PropertyChanged += OnItemPropertyChanged;
    }

    /// <summary>監視で名前・内容が変わった（選択は同じ項目のまま）: 手放してから読み直す。</summary>
    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(FileItemViewModel.Entry) or nameof(FileItemViewModel.IsMissing))) return;
        if (sender is FileItemViewModel item && _shownKey is not null && KeyOf(item) == _shownKey && !item.IsMissing) return;
        StopMedia();
        _forceReload = true;
        ScheduleUpdate();
    }

    // ---- 表示の切り替え ----

    /// <summary>今の表示をすべて片付ける（再生を止め、ファイルを手放し、読み込みを取り消す）。</summary>
    private void Clear()
    {
        _cts?.Cancel();
        _cts = null;
        _generation++;
        StopMedia();
        WatchItem(null);
        _shownKey = null;
        _shownKind = null;
        _lateValue = null;
        _decodedImageSize = 0;
        _imageLongSide = 0;
        NameText.Text = string.Empty;
        InfoGrid.Children.Clear();
        InfoGrid.RowDefinitions.Clear();
        HeaderBorder.Visibility = Visibility.Collapsed;
        PictureImage.Source = null;
        PictureImage.StretchDirection = StretchDirection.DownOnly;
        PictureImage.MaxWidth = double.PositiveInfinity;
        PictureImage.MaxHeight = double.PositiveInfinity;
        _resizeTimer.Stop();
        TextView.Text = string.Empty;
        TextView.Visibility = Visibility.Collapsed;
        MessageBorder.Visibility = Visibility.Collapsed;
        PlaceholderPanel.Visibility = Visibility.Collapsed;
    }

    private (int Generation, CancellationToken Token) Begin()
    {
        _cts = new CancellationTokenSource();
        return (_generation, _cts.Token);
    }

    private bool IsCurrent(int generation) => generation == _generation;

    private void ShowItem(FileItemViewModel item, PreviewKey key)
    {
        Clear();
        WatchItem(item);
        _shownKey = key;
        var (gen, ct) = Begin();
        BuildHeader(item);

        if (item.IsMissing)
        {
            ShowPlaceholder("", "項目が見つかりません");
            return;
        }
        if (item.IsDirectory)
        {
            _ = ShowFolderAsync(item, gen, ct);
            return;
        }
        _ = ShowFileAsync(item, gen, ct);
    }

    private async Task ShowFileAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        PreviewKind kind;
        try
        {
            kind = PreviewClassifier.FromExtension(path) ?? await Task.Run(() => Classify(path), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!IsCurrent(gen)) return;
        _shownKind = kind;
        switch (kind)
        {
            case PreviewKind.Image:
                await ShowImageAsync(path, gen, ct);
                break;
            case PreviewKind.Video:
            case PreviewKind.Audio:
                ShowMedia(path, kind, gen, ct);
                break;
            case PreviewKind.Text:
                await ShowTextAsync(path, gen, ct);
                break;
            default:
                await ShowThumbnailAsync(path, item.IsDirectory, gen, ct);
                break;
        }
    }

    private static PreviewKind Classify(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[4096];
            var n = stream.Read(head, 0, head.Length);
            return PreviewClassifier.Classify(path, head.AsSpan(0, n));
        }
        catch (Exception)
        {
            return PreviewKind.Other;
        }
    }

    // ---- 画像 ----

    private async Task ShowImageAsync(string path, int gen, CancellationToken ct)
    {
        var size = DecodeSize();
        PreviewImage? image;
        try
        {
            image = await Task.Run(() => PreviewImageLoader.Load(path, size, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!IsCurrent(gen)) return;
        if (image is null)
        {
            // WIC で読めない（コーデックが無いなど）: シェルのサムネイル
            await ShowThumbnailAsync(path, false, gen, ct);
            return;
        }
        PictureImage.Source = image.Image;
        _decodedImageSize = image.DecodedSize;
        _imageLongSide = Math.Max(image.PixelWidth, image.PixelHeight);
        AddInfoRow("大きさ", PreviewFormat.Pixels(image.PixelWidth, image.PixelHeight));
    }

    /// <summary>パネルが広がって、縮小デコードした画像では粗くなるなら読み直す。</summary>
    private void ReloadImageIfTooSmall()
    {
        if (_shownKind != PreviewKind.Image || _item is not { } item || _decodedImageSize == 0) return;
        var want = DecodeSize();
        if (_decodedImageSize >= _imageLongSide || want <= _decodedImageSize * 1.25) return;
        var gen = _generation;
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = ReloadImageAsync(item.FullPath, want, gen, ct);
    }

    private async Task ReloadImageAsync(string path, int size, int gen, CancellationToken ct)
    {
        try
        {
            var image = await Task.Run(() => PreviewImageLoader.Load(path, size, ct), ct);
            if (!IsCurrent(gen) || image is null) return;
            PictureImage.Source = image.Image;
            _decodedImageSize = image.DecodedSize;
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
    }

    /// <summary>中身の表示域の長辺（物理ピクセル）。最大 2048。</summary>
    private int DecodeSize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = ContentHost.ActualWidth * dpi.DpiScaleX;
        var h = ContentHost.ActualHeight * dpi.DpiScaleY;
        var size = (int)Math.Ceiling(Math.Max(w, h));
        return Math.Clamp(size <= 0 ? 512 : size, 64, PreviewImageLoader.MaxDecodeSize);
    }

    // ---- テキスト ----

    private async Task ShowTextAsync(string path, int gen, CancellationToken ct)
    {
        TextPreview text;
        try
        {
            text = await Task.Run(() => TextPreviewDecoder.ReadFile(path), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!IsCurrent(gen)) return;
            ShowMessage($"読み込めませんでした: {ex.Message}");
            return;
        }
        if (!IsCurrent(gen)) return;
        TextView.Text = text.Text;
        TextView.ScrollToHome();
        TextView.Visibility = Visibility.Visible;
        AddInfoRow("文字コード", text.Truncated ? $"{text.EncodingName}（先頭 {TextPreviewDecoder.DefaultMaxBytes / 1024} KB を表示）" : text.EncodingName);
    }

    // ---- フォルダ ----

    private async Task ShowFolderAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        _lateValue = AddInfoRow("内容", "数えています…");
        var includeHidden = _services.Settings.ShowHiddenFiles;
        var thumb = ShowThumbnailAsync(path, true, gen, ct);
        try
        {
            var counts = await Task.Run(() => PreviewFormat.CountFolder(path, FolderCountLimit, includeHidden, ct), ct);
            if (IsCurrent(gen) && _lateValue is { } value) value.Text = PreviewFormat.Counts(counts);
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
        await thumb;
    }

    // ---- サムネイル（その他の種類・フォールバック） ----

    private async Task ShowThumbnailAsync(string path, bool isDirectory, int gen, CancellationToken ct)
    {
        var size = Math.Clamp(DecodeSize(), MinThumbnailSize, MaxThumbnailSize);
        ImageSource? image = null;
        try
        {
            // ネットワーク上のパスは別のワーカーで取る（止まったサーバーでアイコン表示のサムネイルを待たせない。ThumbnailCache と同じ振り分け）
            image = await ThumbnailCache.For(_services).GetUncachedAsync(path, size, ct);
            if (image is null) image = await _services.Icons.GetIconAsync(path, isDirectory, IconSize.Large);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("プレビューのサムネイルの取得に失敗", ex);
        }
        if (!IsCurrent(gen)) return;
        if (image is null)
        {
            ShowPlaceholder("", string.Empty);
            return;
        }
        PictureImage.Source = image;
        // サムネイルの無い種類はシェルが拡大したアイコン（正方形）を返すので、大きくなりすぎないよう 256 までにする。
        // 小さなアイコン（取得に失敗した 32px など）は 128 まで広げる
        if (image is BitmapSource { PixelWidth: < 128 })
        {
            PictureImage.StretchDirection = StretchDirection.Both;
            PictureImage.MaxWidth = PictureImage.MaxHeight = 128;
        }
        else if (image is BitmapSource b && b.PixelWidth == b.PixelHeight)
        {
            PictureImage.MaxWidth = PictureImage.MaxHeight = IconPreviewMaxSize;
        }
    }

    // ---- 複数選択 ----

    private void ShowMultiple(IReadOnlyList<FileItemViewModel> items)
    {
        Clear();
        Begin();
        var folders = items.Count(i => i.IsDirectory);
        var files = items.Count - folders;
        long size = 0;
        foreach (var i in items)
        {
            if (!i.IsDirectory && !i.IsMissing) size += i.Size;
        }
        NameText.Text = $"{items.Count:N0} 個の項目を選択";
        HeaderBorder.Visibility = Visibility.Visible;
        var parts = new List<string>();
        if (folders > 0) parts.Add($"フォルダー {folders:N0} 個");
        if (files > 0) parts.Add($"ファイル {files:N0} 個");
        AddInfoRow("内訳", string.Join("、", parts));
        if (files > 0) AddInfoRow(folders > 0 ? "ファイルの合計" : "合計サイズ", PreviewFormat.Size(size));
        ShowPlaceholder("", $"{items.Count:N0} 個の項目");
    }

    // ---- 情報欄 ----

    private void BuildHeader(FileItemViewModel item)
    {
        HeaderBorder.Visibility = Visibility.Visible;
        NameText.Text = item.Name;
        NameText.ToolTip = item.FullPath;
        AddInfoRow("種類", item.TypeName);
        if (!item.IsDirectory && !item.IsMissing) AddInfoRow("サイズ", PreviewFormat.Size(item.Size));
        if (!item.IsMissing) AddInfoRow("更新日時", item.LastWriteTime.ToString("yyyy/MM/dd HH:mm"));
        AddTagsRow(item);
    }

    private void RefreshTags()
    {
        if (_item is null) return;
        // タグの行だけ作り直す（再生を止めない）
        foreach (var row in InfoGrid.Children.OfType<FrameworkElement>().Where(e => Equals(e.Tag, TagsRowMarker)).ToList())
            InfoGrid.Children.Remove(row);
        AddTagsRow(_item);
    }

    private static readonly object TagsRowMarker = new();

    private void AddTagsRow(FileItemViewModel item)
    {
        if (item.Tags.Count == 0) return;
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var tag in item.Tags)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
            chip.Children.Add(new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = tag.Color == Core.Tags.TagColor.None ? Brushes.White : tag.Brush,
                Stroke = tag.Color == Core.Tags.TagColor.None ? Brushes.Gray : null,
                StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 4, 0),
            });
            chip.Children.Add(new TextBlock { Text = tag.Name, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(chip);
        }
        AddInfoRow("タグ", panel, TagsRowMarker);
    }

    private TextBlock AddInfoRow(string label, string value)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        AddInfoRow(label, text, null);
        return text;
    }

    private void AddInfoRow(string label, FrameworkElement value, object? marker)
    {
        var row = InfoGrid.RowDefinitions.Count;
        InfoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var labelText = new TextBlock
        {
            Text = label,
            Foreground = (Brush)FindResource("SubtleTextBrush"),
            Margin = new Thickness(0, 2, 12, 2),
            Tag = marker,
        };
        Grid.SetRow(labelText, row);
        value.Margin = new Thickness(0, 2, 0, 2);
        value.Tag = marker;
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        InfoGrid.Children.Add(labelText);
        InfoGrid.Children.Add(value);
    }

    // ---- メッセージ ----

    private void ShowPlaceholder(string glyph, string text)
    {
        PlaceholderGlyph.Text = glyph;
        PlaceholderText.Text = text;
        PlaceholderText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlaceholderPanel.Visibility = Visibility.Visible;
    }

    /// <summary>中身の上端に重ねて出す（下のサムネイルなどは動かさない）。</summary>
    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessageBorder.Visibility = Visibility.Visible;
    }

    // ---- ファイルを手放す ----

    private bool _releasedForOperation;

    private void OnFileLocksReleaseRequested(object? sender, FileLockReleaseEventArgs e)
    {
        if (_mediaPath is not { } path) return;
        if (!e.Paths.Any(p => PathUtil.IsSameOrDescendant(p, path))) return;
        // 操作の後に開き直す（FileOperationFinished）。表示は空にして、何が起きたかだけ出す
        Clear();
        _releasedForOperation = true;
        e.Released = true;
        ShowMessage("ファイル操作のため、プレビューを閉じました");
    }

    // ---- キー・マウス ----

    private void OnPanelPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && _mediaPath is not null)
        {
            TogglePlayPause();
            e.Handled = true;
        }
    }

    private void OnPanelPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // パネル上の Space を受けるため、クリックでパネルにフォーカスを移す（テキストの選択・スライダーは邪魔しない）
        if (e.OriginalSource is DependencyObject d && FolderView.FindAncestor<TextBox>(d) is null && !IsKeyboardFocusWithin) Focus();
    }
}
