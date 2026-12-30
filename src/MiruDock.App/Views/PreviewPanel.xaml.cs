using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MiruDock.App.Services;
using MiruDock.App.ViewModels;
using MiruDock.App.Workspace;
using MiruDock.Core.Paths;
using MiruDock.Core.Preview;
using MiruDock.Office;

namespace MiruDock.App.Views;

/// <summary>
/// プレビュー パネル（DESIGN 4.14）。アクティブなフォルダ・タグのタブで選んだ項目の中身だけを表示する
/// （画像・動画・音声の波形・PDF・テキスト・シェルの大きなサムネイル。フォルダ・複数選択・サムネイルの無いファイルは何も出さない）。
/// 選択の変化は 120ms まとめてから反映。読み込みはすべて UI スレッド外で行い、ファイルはロックしない
/// （動画・音声の再生中だけ開いている。移動・名前変更・削除の前には AppServices.FileLocksReleaseRequested で閉じる）。
/// 部分クラス: PreviewPanel.Media.cs（動画・音声の再生と操作部）、.Waveform.cs（音声の波形）、.Pages.cs（PDF などのページ）、
/// .Documents.cs（Office などの文書を変換して出す・HTML・SVG）、.Modes.cs（「プレビュー | ソース」などの切り替え）、.Text.cs、.Thumbnail.cs、.PlayRequest.cs（一覧の ▶）、
/// .QuickLook.cs（クイックルック用のインスタンスと、その間の一時停止。DESIGN 4.15）、.Model3D.cs（3D モデルを回して見る）、
/// .Drawing.cs（DXF の図面を見る）、.Sheets.cs（Excel・CSV の表）、
/// .Viewers.cs（圧縮ファイル・メール・フォント・動く GIF・PSD など）。
/// </summary>
public partial class PreviewPanel : UserControl
{
    private const string NoPreviewText = "プレビューなし";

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
    // ウィンドウの枠のドラッグ中に控えた画像の読み直し（終わってから 1 回だけ。OnInteractiveResizeEnded）
    private bool _imageReloadPending;

    /// <summary>同じ項目を読み直さないための目印（パス・更新日時・サイズが同じなら同じ中身）。</summary>
    private sealed record PreviewKey(string Path, DateTime LastWrite, long Size);

    /// <param name="quickLook">
    /// true ならクイックルック（DESIGN 4.15）用: アクティブなタブの選択を追わず、ShowQuickLookItem で渡された項目を出す。
    /// 中身を出さない種類は大きなアイコンと名前。キーはクイックルック側が受ける。
    /// </param>
    public PreviewPanel(AppServices services, ITabManager tabs, bool quickLook = false)
    {
        _services = services;
        _tabs = tabs;
        _quickLook = quickLook;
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
            if (InteractiveResize.IsActive) _imageReloadPending = true;
            else ReloadImageIfTooSmall();
        };

        if (!_quickLook)
        {
            _tabs.ActiveFolderViewChanged += (_, _) => OnActiveTabChanged();
            _tabs.TabClosed += (_, _) => OnActiveTabChanged();
        }
        _services.FileLocksReleaseRequested += OnFileLocksReleaseRequested;
        _services.FileOperationFinished += (_, _) =>
        {
            if (!_releasedForOperation) return;
            _releasedForOperation = false;
            _forceReload = true;
            ScheduleUpdate();
        };
        IsVisibleChanged += OnIsVisibleChanged;
        // プレビュー パネル（メイン・クイックルック）はアプリが終わるまで使い回すので外さない
        InteractiveResize.Ended += OnInteractiveResizeEnded;
        ContentHost.SizeChanged += (_, _) =>
        {
            if (_shownKind == PreviewKind.Image || _thumbnailSize > 0) _resizeTimer.Start();
        };
        MessageButton.Click += (_, _) => _messageAction?.Invoke();
        PreviewKeyDown += OnPanelPreviewKeyDown;
        PreviewMouseDown += OnPanelPreviewMouseDown;

        InitializeMedia();
        InitializeWaveform();
        InitializePages();
        InitializeModes();
        InitializeOffice();
        InitializeText();
        if (!_quickLook) OnActiveTabChanged();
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
        // クイックルックを開いている間は、一覧の選択が動いても読み込まない（閉じたら読み直す）
        if (!IsVisible || _suspended)
        {
            _dirty = true;
            return;
        }
        _dirty = false;
        IReadOnlyList<FileItemViewModel> selected = _quickLook
            ? _quickLookItem is { } shown ? [shown] : []
            : _observed?.SelectedItems ?? [];
        var force = _forceReload;
        _forceReload = false;
        if (selected.Count == 1)
        {
            var item = selected[0];
            var key = KeyOf(item);
            if (!force && ReferenceEquals(item, _item) && key == _shownKey)
            {
                // 同じ項目のまま: 一覧の ▶ で再生を頼まれていれば再生だけする
                ConsumePlayRequest();
                return;
            }
            ShowItem(item, key);
        }
        else
        {
            // 複数選択・未選択は何も出さない
            Clear();
            _playRequestPath = null;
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
        ClearWaveform();
        ClearModes();
        ClearPages();
        ClearDocument();
        ClearViewer();
        ClearText();
        ClearThumbnail();
        ClearIcon();
        ClearModel();
        ClearDrawing();
        WatchItem(null);
        _shownKey = null;
        _shownKind = null;
        _decodedImageSize = 0;
        _imageLongSide = 0;
        PictureImage.Source = null;
        _resizeTimer.Stop();
        HideMessage();
        PlaceholderText.Visibility = Visibility.Collapsed;
    }

    private (int Generation, CancellationToken Token) Begin()
    {
        _cts = new CancellationTokenSource();
        return (_generation, _cts.Token);
    }

    private bool IsCurrent(int generation) => generation == _generation;

    private void ShowItem(FileItemViewModel item, PreviewKey key)
    {
        // ▶ の頼みは、その項目を表示するときだけ有効（別の項目に移ったら捨てる。後で選び直したときに勝手に再生しない）
        if (_playRequestPath is { } requested && !string.Equals(requested, item.FullPath, StringComparison.OrdinalIgnoreCase)) _playRequestPath = null;
        ExpirePlayRequest();
        Clear();
        WatchItem(item);
        _shownKey = key;
        var (gen, ct) = Begin();

        if (item.IsMissing)
        {
            ShowPlaceholder(NoPreviewText);
            return;
        }
        if (item.IsDirectory)
        {
            // フォルダはパネルでは何も出さない（合計サイズはステータスバー）。クイックルックは大きなアイコンと名前
            if (_quickLook) _ = ShowIconAsync(item, gen, ct);
            return;
        }
        _ = ShowFileGuardedAsync(item, gen, ct);
    }

    /// <summary>種類ごとの表示の思わぬ失敗で、読み込み中のまま止まらないようにする（理由は記録に残す）。</summary>
    private async Task ShowFileGuardedAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        try
        {
            await ShowFileAsync(item, gen, ct);
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
        catch (Exception ex)
        {
            AppLog.Error($"プレビューに失敗: {item.FullPath}", ex);
            if (!IsCurrent(gen)) return;
            Clear();
            WatchItem(item);
            _shownKey = KeyOf(item);
            ShowPlaceholder("プレビューを表示できません");
        }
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
                await ShowImageAsync(item, gen, ct);
                break;
            case PreviewKind.Video:
            case PreviewKind.Audio:
                ShowMedia(path, kind, gen, ct);
                break;
            case PreviewKind.Pdf:
                await ShowPdfAsync(item, gen, ct);
                break;
            case PreviewKind.Document when OfficeDocument.Supports(path):
                await ShowOfficeAsync(item, gen, ct);
                break;
            case PreviewKind.Document:
                await ShowDocumentAsync(item, gen, ct);
                break;
            case PreviewKind.Html:
            case PreviewKind.Svg:
                await ShowWebPageAsync(item, gen, ct);
                break;
            case PreviewKind.Sheet:
                await ShowSheetAsync(item, gen, ct);
                break;
            case PreviewKind.Archive:
                await ShowArchiveAsync(item, gen, ct);
                break;
            case PreviewKind.Mail:
                await ShowMailAsync(item, gen, ct);
                break;
            case PreviewKind.Font:
                await ShowFontAsync(item, gen, ct);
                break;
            case PreviewKind.Other when HasExtension(path, ".psd", ".psb"):
                await ShowPsdAsync(item, gen, ct);
                break;
            case PreviewKind.Text:
                await ShowTextAsync(item, gen, ct);
                break;
            case PreviewKind.Model3D:
                await ShowModelAsync(item, gen, ct);
                break;
            case PreviewKind.Drawing:
                await ShowDrawingAsync(item, gen, ct);
                break;
            default:
                // Office・PSD・STL など: シェルのサムネイルを大きく（無ければ何も出さない。クイックルックは大きなアイコンと名前）
                await ShowThumbnailAsync(item, gen, ct);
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

    private async Task ShowImageAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var size = DecodeSize();
        PreviewImage? image;
        try
        {
            if (await TryShowTiffPagesAsync(path, gen, ct) || !IsCurrent(gen)) return;
            image = await Task.Run(() => PreviewImageLoader.Load(path, size, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!IsCurrent(gen)) return;
        if (image is null)
        {
            // WIC で読めない（コーデックが無いなど）: シェルにサムネイルがあればそれを出す
            await ShowThumbnailAsync(item, gen, ct);
            return;
        }
        PictureImage.Source = image.Image;
        _decodedImageSize = image.DecodedSize;
        _imageLongSide = Math.Max(image.PixelWidth, image.PixelHeight);
        await TryPlayGifAsync(path, gen, ct);
    }

    /// <summary>ウィンドウの枠のドラッグが終わった: 控えていた画像の読み直しを、最後の大きさで 1 回だけ行う（ページの並べ直しは PageSurface）。</summary>
    private void OnInteractiveResizeEnded(object? sender, EventArgs e)
    {
        if (_imageReloadPending)
        {
            _imageReloadPending = false;
            ReloadImageIfTooSmall();
        }
    }

    /// <summary>パネルが広がって、縮小デコードした画像・取ったサムネイルでは粗くなるなら読み直す。</summary>
    private void ReloadImageIfTooSmall()
    {
        if (_thumbnailSize > 0)
        {
            ReloadThumbnailIfTooSmall();
            return;
        }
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

    // ---- メッセージ ----

    /// <summary>中央に薄く出す（「プレビューなし」など）。</summary>
    private void ShowPlaceholder(string text)
    {
        PlaceholderText.Text = text;
        PlaceholderText.Visibility = Visibility.Visible;
    }

    /// <summary>中身の上端に重ねて出す（下の表示は動かさない）。</summary>
    private void ShowMessage(string text, string? button = null, Action? action = null)
    {
        MessageText.Text = text;
        MessageButton.Content = button;
        MessageButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        _messageAction = action;
        MessageBorder.Visibility = Visibility.Visible;
    }

    private Action? _messageAction;

    private void HideMessage()
    {
        _messageAction = null;
        MessageBorder.Visibility = Visibility.Collapsed;
    }

    // ---- ファイルを手放す ----

    private bool _releasedForOperation;

    private void OnFileLocksReleaseRequested(object? sender, FileLockReleaseEventArgs e)
    {
        // 開いているのは再生中のメディアと、計算中の波形・3D モデルの変換・読み込み中の図面や圧縮ファイル（取り消せばすぐ閉じる）
        var open = _mediaPath ?? WaveformBusyPath ?? ModelBusyPath ?? _drawingView?.LoadingPath ?? _viewerBusyPath;
        if (open is not { } path) return;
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
        // クイックルックでは Space・矢印キーはクイックルック側（閉じる・前後の項目）
        if (_quickLook) return;
        if (FolderView.RealKey(e) == Key.Space && Keyboard.Modifiers == ModifierKeys.None && _mediaPath is not null)
        {
            TogglePlayPause();
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is not TextBox && HandleDocumentKey(FolderView.RealKey(e), Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        // 左・上で前、右・下で次の項目へ（アクティブなタブの一覧の選択を動かす。プレビューはそれに追従する）
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is TextBox) return;
        var delta = e.Key switch
        {
            Key.Left or Key.Up => -1,
            Key.Right or Key.Down => 1,
            _ => 0,
        };
        if (delta == 0 || _tabs.ActiveFolderView is not { } view) return;
        view.SelectAdjacent(delta);
        e.Handled = true;
    }

    private void OnPanelPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // パネル上の Space を受けるため、クリックでパネルにフォーカスを移す（テキストの選択・スライダーは邪魔しない）
        if (e.OriginalSource is DependencyObject d && FolderView.FindAncestor<TextBox>(d) is null && !IsKeyboardFocusWithin) Focus();
    }
}
