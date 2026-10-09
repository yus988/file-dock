namespace FileDock.Core.Navigation;

/// <summary>戻る / 進む の履歴（ブラウザと同じ挙動）。上限を超えたら古いものから捨てる。</summary>
public sealed class NavigationHistory<T>(int capacity = 100) where T : class
{
    public T? Current => throw new NotImplementedException();
    public bool CanGoBack => throw new NotImplementedException();
    public bool CanGoForward => throw new NotImplementedException();

    /// <summary>新しい場所へ。進む履歴は捨てる。Current と等しい（Equals）なら何もしない。</summary>
    public void Navigate(T item) => throw new NotImplementedException();

    public T GoBack() => throw new NotImplementedException();
    public T GoForward() => throw new NotImplementedException();

    /// <summary>新しい順。戻るボタンのドロップダウン用。</summary>
    public IReadOnlyList<T> BackItems => throw new NotImplementedException();
    public IReadOnlyList<T> ForwardItems => throw new NotImplementedException();

    /// <summary>Current を置き換える（フォルダ名変更の追従などで、履歴を増やさずに書き換える）。</summary>
    public void ReplaceCurrent(T item) => throw new NotImplementedException();
}
