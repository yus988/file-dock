namespace FileDock.Core.Navigation;

/// <summary>戻る / 進む の履歴（ブラウザと同じ挙動）。上限を超えたら古いものから捨てる。</summary>
/// <remarks>スレッドセーフではない（UI スレッドから使う）。</remarks>
public sealed class NavigationHistory<T>(int capacity = 100) where T : class
{
    private readonly int _capacity = Math.Max(1, capacity);
    private readonly List<T> _items = [];
    private int _index = -1;

    public T? Current => _index >= 0 ? _items[_index] : null;
    public bool CanGoBack => _index > 0;
    public bool CanGoForward => _index >= 0 && _index < _items.Count - 1;

    /// <summary>新しい場所へ。進む履歴は捨てる。Current と等しい（Equals）なら何もしない。</summary>
    public void Navigate(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Current is not null && Current.Equals(item)) return;

        if (_index < _items.Count - 1) _items.RemoveRange(_index + 1, _items.Count - _index - 1);
        _items.Add(item);
        _index = _items.Count - 1;

        if (_items.Count > _capacity)
        {
            _items.RemoveRange(0, _items.Count - _capacity);
            _index = _items.Count - 1;
        }
    }

    /// <exception cref="InvalidOperationException">戻れないとき。</exception>
    public T GoBack()
    {
        if (!CanGoBack) throw new InvalidOperationException("戻る履歴がありません。");
        return _items[--_index];
    }

    /// <exception cref="InvalidOperationException">進めないとき。</exception>
    public T GoForward()
    {
        if (!CanGoForward) throw new InvalidOperationException("進む履歴がありません。");
        return _items[++_index];
    }

    /// <summary>新しい順。戻るボタンのドロップダウン用。</summary>
    public IReadOnlyList<T> BackItems
    {
        get
        {
            var list = new List<T>();
            for (var i = _index - 1; i >= 0; i--) list.Add(_items[i]);
            return list;
        }
    }

    /// <summary>近い順（次に進む先が先頭）。</summary>
    public IReadOnlyList<T> ForwardItems
    {
        get
        {
            var list = new List<T>();
            for (var i = _index + 1; i < _items.Count; i++) list.Add(_items[i]);
            return list;
        }
    }

    /// <summary>Current を置き換える（フォルダ名変更の追従などで、履歴を増やさずに書き換える）。履歴が空なら追加する。</summary>
    public void ReplaceCurrent(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_index < 0)
        {
            _items.Add(item);
            _index = 0;
            return;
        }
        _items[_index] = item;
    }
}
