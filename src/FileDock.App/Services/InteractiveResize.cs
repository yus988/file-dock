namespace FileDock.App.Services;

/// <summary>
/// ウィンドウ（メイン・フローティング）の枠・タイトルバーをドラッグしている間（WM_ENTERSIZEMOVE〜WM_EXITSIZEMOVE。DESIGN 4.1）。
/// 枠のドラッグでは 1 段ごとにレイアウトが走るので、止まってからでよい処理（名前の列の幅合わせ、ツールバーの段階、
/// プレビューの読み直し・PDF の並べ直しと描き直し）はこの間は控え、Ended で最後の大きさに 1 回だけ合わせる。
/// 移動だけのときも同じ通知が来る（控えた処理が無ければ Ended では何もしない）。UI スレッド専用。
/// </summary>
public static class InteractiveResize
{
    /// <summary>枠・タイトルバーのドラッグ中。</summary>
    public static bool IsActive { get; private set; }

    /// <summary>ドラッグが終わった（IsActive は false になっている）。</summary>
    public static event EventHandler? Ended;

    internal static void Begin() => IsActive = true;

    internal static void End()
    {
        if (!IsActive) return;
        IsActive = false;
        Ended?.Invoke(null, EventArgs.Empty);
    }
}
