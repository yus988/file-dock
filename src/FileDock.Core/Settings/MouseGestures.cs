namespace FileDock.Core.Settings;

/// <summary>右ボタンのジェスチャーで行う操作（DESIGN 4.16）。</summary>
public enum MouseGestureAction { None, Back, Forward, Up, NewTab, CloseTab, ReopenClosedTab, Refresh }

/// <summary>
/// ジェスチャーと操作の割り当て。Gesture は L R U D（左右上下）の並び（例 "UD" = 上→下）。矢印 ←→↑↓ でも書ける。
/// Action は MouseGestureAction の名前（文字列で持つ。手で書き間違えても設定全体の読み込みを失敗させないため）。
/// </summary>
public sealed record MouseGestureBinding(string Gesture, string Action);

public static class MouseGestures
{
    /// <summary>既定の割り当て（2026-10-18 ユーザー指示。↓↑ = 閉じたタブを開き直す も同日追加）。</summary>
    public static IReadOnlyList<MouseGestureBinding> Defaults { get; } =
    [
        new("L", nameof(MouseGestureAction.Back)),
        new("R", nameof(MouseGestureAction.Forward)),
        new("U", nameof(MouseGestureAction.NewTab)),
        new("D", nameof(MouseGestureAction.CloseTab)),
        new("UD", nameof(MouseGestureAction.Refresh)),
        new("DU", nameof(MouseGestureAction.ReopenClosedTab)),
    ];

    /// <summary>L R U D の並びに直す（矢印・小文字を受け付け、同じ向きの連続は 1 つにまとめる）。解釈できなければ空。</summary>
    public static string Normalize(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return string.Empty;
        var result = new System.Text.StringBuilder();
        foreach (var c in gesture)
        {
            var d = char.ToUpperInvariant(c) switch
            {
                'L' or '←' => 'L',
                'R' or '→' => 'R',
                'U' or '↑' => 'U',
                'D' or '↓' => 'D',
                ' ' or ',' or '-' => '\0',
                _ => '?',
            };
            if (d == '?') return string.Empty;
            if (d == '\0') continue;
            if (result.Length == 0 || result[^1] != d) result.Append(d);
        }
        return result.ToString();
    }

    /// <summary>表示用の矢印（"UD" → "↑↓"）。</summary>
    public static string ToArrows(string gesture) => string.Concat(Normalize(gesture).Select(c => c switch
    {
        'L' => '←',
        'R' => '→',
        'U' => '↑',
        _ => '↓',
    }));

    /// <summary>ジェスチャーに割り当てた操作。割り当てが無い・解釈できなければ None。後に書いた割り当てを優先する。</summary>
    public static MouseGestureAction Resolve(IEnumerable<MouseGestureBinding>? bindings, string gesture)
    {
        var key = Normalize(gesture);
        if (key.Length == 0) return MouseGestureAction.None;
        var action = MouseGestureAction.None;
        foreach (var b in bindings ?? Defaults)
        {
            if (Normalize(b.Gesture) == key && Enum.TryParse<MouseGestureAction>(b.Action, ignoreCase: true, out var a)) action = a;
        }
        return action;
    }

    /// <summary>操作の表示名。</summary>
    public static string Label(MouseGestureAction action) => action switch
    {
        MouseGestureAction.Back => "戻る",
        MouseGestureAction.Forward => "進む",
        MouseGestureAction.Up => "上の階層へ",
        MouseGestureAction.NewTab => "新しいタブ",
        MouseGestureAction.CloseTab => "タブを閉じる",
        MouseGestureAction.ReopenClosedTab => "閉じたタブを開き直す",
        MouseGestureAction.Refresh => "最新の情報に更新",
        _ => "なし",
    };
}

/// <summary>
/// 右ボタンを押したままの動きを L R U D の並びにする。前の区切りから縦横どちらかに Threshold 以上動いたら、
/// 大きい方の向きを 1 画として足す（同じ向きが続くときは足さない）。座標は DIP（下が +Y）。
/// </summary>
public sealed class MouseGestureRecognizer(double threshold = 24)
{
    private double _x;
    private double _y;
    private readonly System.Text.StringBuilder _strokes = new();

    public double Threshold { get; } = threshold;

    /// <summary>これまでの画（例 "UD"）。</summary>
    public string Strokes => _strokes.ToString();

    public bool HasStrokes => _strokes.Length > 0;

    public void Start(double x, double y)
    {
        _x = x;
        _y = y;
        _strokes.Clear();
    }

    /// <summary>動きを足す。画が増えたら true。</summary>
    public bool Move(double x, double y)
    {
        var dx = x - _x;
        var dy = y - _y;
        if (Math.Abs(dx) < Threshold && Math.Abs(dy) < Threshold) return false;
        var d = Math.Abs(dx) >= Math.Abs(dy) ? (dx < 0 ? 'L' : 'R') : (dy < 0 ? 'U' : 'D');
        _x = x;
        _y = y;
        if (_strokes.Length > 0 && _strokes[^1] == d) return false;
        _strokes.Append(d);
        return true;
    }
}
