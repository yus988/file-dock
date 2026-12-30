using MiruDock.App.Services;

namespace MiruDock.App.Tests;

/// <summary>メモリ上の HKCU（テストでは実際のレジストリに書かない）。</summary>
internal sealed class FakeUserRegistry : IUserRegistry
{
    // キー（大文字小文字無視）→ 値の名前 → 値。キーだけあって値が無い状態も持てる
    public readonly Dictionary<string, Dictionary<string, string>> Keys = new(StringComparer.OrdinalIgnoreCase);

    public string? GetValue(string keyPath, string name) =>
        Keys.TryGetValue(keyPath, out var values) && values.TryGetValue(name, out var v) ? v : null;

    public void SetValue(string keyPath, string name, string value)
    {
        if (!Keys.TryGetValue(keyPath, out var values)) Keys[keyPath] = values = new(StringComparer.OrdinalIgnoreCase);
        values[name] = value;
    }

    public void DeleteValue(string keyPath, string name)
    {
        if (Keys.TryGetValue(keyPath, out var values)) values.Remove(name);
    }

    public void DeleteTree(string keyPath)
    {
        foreach (var key in Keys.Keys.Where(k => k.Equals(keyPath, StringComparison.OrdinalIgnoreCase)
                     || k.StartsWith(keyPath + @"\", StringComparison.OrdinalIgnoreCase)).ToList())
            Keys.Remove(key);
    }

    public Dictionary<string, Dictionary<string, string>> Snapshot() =>
        Keys.ToDictionary(k => k.Key, k => new Dictionary<string, string>(k.Value), StringComparer.OrdinalIgnoreCase);
}
