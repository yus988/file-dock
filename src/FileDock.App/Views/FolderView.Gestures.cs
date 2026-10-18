using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>
/// 一覧で右ボタンを押したまま動かすジェスチャー（DESIGN 4.16）。動き始めたらマウスを捕まえ、離したときに割り当ての操作を行う。
/// 画が 1 つでもあれば右クリックメニューは出さない。動かさずに離せば、いつもの右クリック。
/// </summary>
public partial class FolderView
{
    private readonly MouseGestureRecognizer _gesture = new();
    private bool _gestureTracking;
    private bool _gestureCaptured;

    private void InitializeGestures()
    {
        // 名前以外の列の押し下げは OnListPreviewOutsideNameRightDown が止めるので、止めた後も受け取る
        List.AddHandler(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler(OnGestureRightDown), handledEventsToo: true);
        List.PreviewMouseMove += OnGestureMove;
        // 右ボタン + ホイールのタブ切り替え（DockGroupControl）が離しを止めたときも、捕まえたマウスを放す
        List.AddHandler(PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnGestureRightUp), handledEventsToo: true);
        List.LostMouseCapture += (_, _) =>
        {
            if (_gestureCaptured) EndGesture();
        };
    }

    private void OnGestureRightDown(object sender, MouseButtonEventArgs e)
    {
        _gestureTracking = false;
        if (!_services.Settings.MouseGesturesEnabled || e.OriginalSource is not DependencyObject d) return;
        if (FindAncestor<ScrollBar>(d) is not null || FindAncestor<TextBoxBase>(d) is not null) return;
        var p = e.GetPosition(List);
        _gesture.Start(p.X, p.Y);
        _gestureTracking = true;
    }

    private void OnGestureMove(object sender, MouseEventArgs e)
    {
        if (!_gestureTracking) return;
        if (e.RightButton != MouseButtonState.Pressed)
        {
            EndGesture();
            return;
        }
        var p = e.GetPosition(List);
        if (!_gesture.Move(p.X, p.Y)) return;
        // 一覧の外へ出ても離しを受け取れるように捕まえる（動かさない右クリックでは捕まえない）
        if (!_gestureCaptured) _gestureCaptured = List.CaptureMouse();
        var action = Resolve(_gesture.Strokes);
        ShowToast($"{MouseGestures.ToArrows(_gesture.Strokes)}  {(action == MouseGestureAction.None ? "（割り当てなし）" : MouseGestures.Label(action))}");
    }

    private void OnGestureRightUp(object sender, MouseButtonEventArgs e)
    {
        if (!_gestureTracking) return;
        var strokes = _gesture.HasStrokes ? _gesture.Strokes : null;
        var cancelled = e.Handled; // ホイールでタブを切り替えた後の離し
        EndGesture();
        if (strokes is null) return;
        e.Handled = true; // 右クリックメニューを出さない
        if (!cancelled) RunGesture(Resolve(strokes));
    }

    private void EndGesture()
    {
        _gestureTracking = false;
        if (_gestureCaptured)
        {
            _gestureCaptured = false;
            if (ReferenceEquals(Mouse.Captured, List)) List.ReleaseMouseCapture();
        }
    }

    private MouseGestureAction Resolve(string strokes) => MouseGestures.Resolve(_services.Settings.MouseGestureBindings, strokes);

    private void RunGesture(MouseGestureAction action)
    {
        switch (action)
        {
            case MouseGestureAction.Back:
                ViewModel.GoBack();
                break;
            case MouseGestureAction.Forward:
                ViewModel.GoForward();
                break;
            case MouseGestureAction.Up:
                ViewModel.GoUp();
                break;
            case MouseGestureAction.NewTab:
                OpenNewTabFromHere();
                break;
            case MouseGestureAction.CloseTab:
                _tabs.RequestCloseTab(this);
                break;
            case MouseGestureAction.ReopenClosedTab:
                _tabs.ReopenClosedTab();
                break;
            case MouseGestureAction.Refresh:
                ViewModel.Refresh();
                ShowToast("最新の情報に更新しました");
                break;
        }
    }

    /// <summary>今のフォルダーを新しいタブで開く（Ctrl+T・ジェスチャー）。</summary>
    private void OpenNewTabFromHere()
    {
        var current = ViewModel.CurrentPath ?? _tabs.ActiveFolderView?.ViewModel.CurrentPath;
        _tabs.OpenFolderTab(current ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }
}
