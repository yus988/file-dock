using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.IO;

/// <summary>
/// 物の設定（Properties70。6.1 は Properties60）。無いものは Definitions の既定値（PropertyTemplate）を見る。
/// </summary>
internal sealed class FbxProperties
{
    public static readonly FbxProperties Empty = new(null, null);

    private readonly Dictionary<string, (FbxNode Node, int First)> _own = new(StringComparer.Ordinal);
    private readonly FbxProperties? _template;

    public FbxProperties(FbxNode? owner, FbxProperties? template)
    {
        _template = template;
        if (owner is null) return;
        foreach (var list in owner.Children)
        {
            // P: 名前, 型, 種類, 印, 値…（6.1 の Property: は種類が無い）
            var first = list.Name switch
            {
                "Properties70" => 4,
                "Properties60" => 3,
                _ => 0,
            };
            if (first == 0) continue;
            foreach (var p in list.Children)
            {
                if (p.Text(0) is { } key) _own[key] = (p, first);
            }
        }
    }

    public IEnumerable<string> OwnNames => _own.Keys;

    public bool HasOwn(string name) => _own.TryGetValue(name, out var p) && p.Node.Values.Length > p.First;

    /// <summary>数の設定。無い・数でない時は null。</summary>
    public double? Number(string name, int index = 0)
    {
        if (!_own.TryGetValue(name, out var p)) return _template?.Number(name, index);
        var values = p.Node.Values;
        return p.First + index < values.Length && double.IsFinite(values[p.First + index].Number) ? values[p.First + index].Number : null;
    }

    public int Int(string name, int fallback) => Number(name) is { } v ? (int)Math.Clamp(v, int.MinValue, int.MaxValue) : fallback;

    public (double X, double Y, double Z) Vector(string name, double fallback = 0)
        => (Number(name, 0) ?? fallback, Number(name, 1) ?? fallback, Number(name, 2) ?? fallback);

    public ModelColor? Color(string name, double factor = 1)
        => Number(name, 0) is { } r && Number(name, 1) is { } g && Number(name, 2) is { } b
            ? new ModelColor(Unit(r * factor), Unit(g * factor), Unit(b * factor))
            : null;

    public static float Unit(double v) => (float)Math.Clamp(v, 0, 1);
}
