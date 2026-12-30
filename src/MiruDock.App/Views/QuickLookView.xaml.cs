using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MiruDock.App.Services;
using MiruDock.App.ViewModels;
using MiruDock.App.Workspace;

namespace MiruDock.App.Views;

/// <summary>
/// クイックルック（DESIGN 4.15）: 一覧で選んだ項目を、ウィンドウに重ねて大きく出す（QuickLookAdorner に載せる）。
/// 中身の表示はプレビュー パネルのクイックルック用インスタンス（PreviewPanel(quickLook: true)）。
/// ← / ↑ で前、→ / ↓ で次の項目（一覧の選択も動かす）、Space・Esc・暗い所のクリックで閉じる。
/// タブを切り替えた・閉じた・一覧が別の場所へ移ったときも閉じる。
/// </summary>
public partial class QuickLookView : UserControl
{
    private readonly ITabManager _tabs;
    private readonly PreviewPanel _panel;
    private FolderView? _view;
    private FileItemViewModel? _item;

    public QuickLookView(AppServices services, ITabManager tabs)
    {
        _tabs = tabs;
        InitializeComponent();
        _panel = new PreviewPanel(services, tabs, quickLook: true);
        PanelHost.Content = _panel;

        PreviewKeyDown += OnPreviewKeyDown;
        Dim.MouseLeftButtonDown += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, Dim)) return;
            Close();
            e.Handled = true;
        };
        _tabs.ActiveFolderViewChanged += (_, _) =>
        {
            if (_view is not null && !ReferenceEquals(_tabs.ActiveFolderView, _view)) Close();
        };
        _tabs.TabClosed += (_, closed) =>
        {
            if (ReferenceEquals(closed, _view)) Close();
        };
    }

    /// <summary>閉じた（引数は開いていた一覧）。呼び出し側が重ねた表示を外し、一覧へフォーカスを戻す。</summary>
    public event EventHandler<FolderView>? Closed;

    public bool IsOpen => _view is not null;

    /// <summary>出している項目（キャプチャ・確認用）。</summary>
    internal FileItemViewModel? Item => _item;

    /// <summary>中身の表示（キャプチャ・確認用）。</summary>
    internal PreviewPanel Panel => _panel;

    /// <summary>ウィンドウいっぱい（枠・角丸・周りの暗い所なし）か、周りを暗くした約 90% の枠か。</summary>
    internal void SetFillWindow(bool fill)
    {
        var edge = new GridLength(fill ? 0 : 5, GridUnitType.Star);
        Dim.ColumnDefinitions[0].Width = Dim.ColumnDefinitions[2].Width = edge;
        Dim.RowDefinitions[0].Height = Dim.RowDefinitions[2].Height = edge;
        // ウィンドウいっぱいのときはタイトル バーとの境目だけ線を引く
        Frame.BorderThickness = fill ? new Thickness(0, 1, 0, 0) : new Thickness(1);
        Frame.CornerRadius = new CornerRadius(fill ? 0 : 6);
    }

    /// <summary>view の item を出す。重ねる表示に載せてから呼ぶ。</summary>
    internal void Open(FolderView view, FileItemViewModel item)
    {
        if (!ReferenceEquals(_view, view))
        {
            if (_view is not null) _view.ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _view = view;
            _view.ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        ShowItem(item, immediate: true);
        // 載せた直後はまだ配置されていないので、配置が済んでからフォーカスを移す（キーを一覧に渡さない）
        Dispatcher.InvokeAsync(() =>
        {
            if (IsOpen) Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void Close()
    {
        if (_view is not { } view) return;
        view.ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _view = null;
        _item = null;
        // すぐに再生を止めてファイルを手放す
        _panel.ShowQuickLookItem(null, immediate: true);
        Closed?.Invoke(this, view);
    }

    /// <summary>ウィンドウの最小化などで再生を一時停止する。</summary>
    internal void PausePlayback() => _panel.PausePlayback();

    /// <summary>一覧の前（delta &lt; 0）・後（delta &gt; 0）の項目へ。一覧の選択も 1 件動かす。端では止まる。</summary>
    internal void Move(int delta)
    {
        if (_view is null) return;
        _view.SelectAdjacent(delta);
        if (_view.CurrentItem is { } item && !ReferenceEquals(item, _item)) ShowItem(item, immediate: false);
    }

    private void ShowItem(FileItemViewModel item, bool immediate)
    {
        _item = item;
        NameText.Text = item.Name;
        var items = _view!.ViewModel.Items;
        PositionText.Text = FormatPosition(items.IndexOf(item), items.Count);
        _panel.ShowQuickLookItem(item, immediate);
    }

    /// <summary>「3 / 120」。一覧に無ければ空。</summary>
    internal static string FormatPosition(int index, int count)
        => index < 0 || index >= count ? string.Empty : $"{index + 1:N0} / {count:N0}";

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 別の場所へ移った（項目が入れ替わった）
        if (e.PropertyName == nameof(FolderViewModel.CurrentPath)) Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsOpen) return;
        // ページ送り・拡大（PageUp / PageDown・Home / End・Ctrl と +・-・0）
        if (e.OriginalSource is not TextBox && _panel.HandleDocumentKey(FolderView.RealKey(e), Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (FolderView.RealKey(e))
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Space:
                // 開いた Space を押し続けた繰り返しでは閉じない
                if (!e.IsRepeat) Close();
                e.Handled = true;
                break;
            case Key.Left:
            case Key.Up:
                Move(-1);
                e.Handled = true;
                break;
            case Key.Right:
            case Key.Down:
                Move(1);
                e.Handled = true;
                break;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
