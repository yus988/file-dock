using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using MiruDock.Model3D.IO;

namespace MiruDock.Model3D.Drawing;

/// <summary>
/// DXF（ASCII・バイナリ、R12〜）を読んで 2 次元の図形にする。モデル空間を真上から見た形で、ブロックは展開する。
/// 読むのは LINE・LWPOLYLINE・POLYLINE・CIRCLE・ARC・ELLIPSE・SPLINE・POINT・TEXT・MTEXT・ATTRIB・INSERT・DIMENSION・LEADER・
/// MULTILEADER・HATCH・SOLID・3DFACE。ほか（3DSOLID など）は描かずに種類と数を残す。
/// </summary>
public static class DxfReader
{
    /// <summary>これを超える大きさのファイルは読まない。</summary>
    public const long MaxFileSize = 600L * 1024 * 1024;

    public static DrawingModel Read(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        if (stream.Length > MaxFileSize) throw new ModelLoadException($"大きすぎるため表示しません（{stream.Length / 1024 / 1024:N0} MB）");
        return Read(stream, cancellationToken);
    }

    public static DrawingModel Read(Stream stream, CancellationToken cancellationToken = default)
    {
        using var reader = DxfTagReader.Open(stream);
        return new DxfParser(reader, cancellationToken).Parse();
    }
}

/// <summary>図形 1 つの組。</summary>
internal sealed class DxfEntity(string type, IReadOnlyList<DxfTag> tags)
{
    public string Type { get; } = type;
    public IReadOnlyList<DxfTag> Tags { get; } = tags;

    /// <summary>後に続く部品（POLYLINE の頂点 VERTEX、INSERT の文字 ATTRIB）。</summary>
    public List<DxfEntity> Children { get; } = [];

    public double Num(int code, double fallback = 0)
    {
        foreach (var t in Tags)
        {
            if (t.Code == code) return t.Number;
        }
        return fallback;
    }

    public int Int(int code, int fallback = 0) => (int)Math.Clamp(Num(code, fallback), int.MinValue, int.MaxValue);

    public string? Str(int code)
    {
        foreach (var t in Tags)
        {
            if (t.Code == code) return t.Text;
        }
        return null;
    }

    public bool Has(int code)
    {
        foreach (var t in Tags)
        {
            if (t.Code == code) return true;
        }
        return false;
    }

    /// <summary>点（10・20・30 のように 10 ずつ離れた 3 つ）。</summary>
    public Point3 Point(int code) => new(Num(code), Num(code + 10), Num(code + 20));

    public Point3 Extrusion => Has(230) || Has(210) || Has(220) ? new Point3(Num(210), Num(220), Num(230)) : new Point3(0, 0, 1);

    /// <summary>くり返す点（code が出るたびに 1 点。続く code + 10 と code + 20 が Y と Z）。</summary>
    public List<Point3> Points(int code)
    {
        var result = new List<Point3>();
        foreach (var t in Tags)
        {
            if (t.Code == code) result.Add(new Point3(t.Number, 0, 0));
            else if (result.Count > 0 && t.Code == code + 10) result[^1] = result[^1] with { Y = t.Number };
            else if (result.Count > 0 && t.Code == code + 20) result[^1] = result[^1] with { Z = t.Number };
        }
        return result;
    }
}

internal sealed class DxfParser(DxfTagReader reader, CancellationToken cancellationToken)
{
    private sealed record Layer(DrawingColor Color, string Linetype, bool Hidden, bool Frozen);

    private sealed record Block(Point3 Base, List<DxfEntity> Entities);

    /// <summary>置いた側（INSERT）から受け継ぐもの。</summary>
    private sealed record Context(Transform3 Transform, string? Layer, DrawingColor Color, IReadOnlyList<double> Linetype, int Depth)
    {
        public static Context Root { get; } = new(Transform3.Identity, null, DrawingColor.Foreground, [], 0);
    }

    // 展開した後の点の数の上限（これを超えたら途中までを表示する）
    private const int MaxPoints = 6_000_000;
    private const int MaxTexts = 50_000;
    // ブロックを展開しながら見る図形の延べ数の上限（何も描かないブロックの入れ子でも終わるように）
    private const int MaxVisits = 3_000_000;
    private const int MaxDepth = 32;
    private const int PathPointLimit = 3_000;

    private static readonly string?[] Units =
    [
        null, "in", "ft", "mi", "mm", "cm", "m", "km", "µin", "mil", "yd", "Å", "nm", "µm", "dm", "dam", "hm", "Gm", "au", "光年", "pc",
        "ft", "in", "yd", "mi",
    ];

    // 描くものが無いのが普通の種類（「表示していない」に数えない）
    private static readonly HashSet<string> Silent = new(StringComparer.OrdinalIgnoreCase) { "VIEWPORT", "SEQEND", "ATTDEF", "VERTEX", "LIGHT", "SUN", "OLEFRAME" };

    private readonly Dictionary<string, Layer> _layers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<double>> _linetypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Block> _blocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<StrokeStyle, List<DrawingPath>> _strokes = [];
    private readonly List<DrawingFill> _fills = [];
    private readonly List<DrawingText> _texts = [];
    private readonly List<DrawingPoint> _points = [];
    private readonly SortedDictionary<string, int> _skipped = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DxfEntity> _paperSpace = [];
    private DrawingBounds _textBounds = DrawingBounds.Empty;
    private double _linetypeScale = 1;
    private int _units;
    private int _entityCount;
    private int _pointCount;
    private bool _truncated;
    private bool _damaged;
    private int _visits;

    private bool _hasTag;
    private DxfTag _tag;

    public DrawingModel Parse()
    {
        if (!Next() || !_tag.Is(0, "SECTION")) throw new ModelLoadException("DXF として読めません");
        while (_hasTag && !_tag.Is(0, "EOF"))
        {
            if (!_tag.Is(0, "SECTION"))
            {
                Next();
                continue;
            }
            Next();
            var name = _tag.Code == 2 ? _tag.Text : null;
            Next();
            switch (name?.ToUpperInvariant())
            {
                case "HEADER":
                    ReadHeader();
                    break;
                case "TABLES":
                    ReadTables();
                    break;
                case "BLOCKS":
                    ReadBlocks();
                    break;
                case "ENTITIES":
                    foreach (var entity in ReadEntities()) AddTopLevel(entity);
                    // 図形の節の終わりの印が無いまま終わった = 途中で切れたファイル
                    if (!_hasTag) _damaged = true;
                    break;
            }
            // 残り（読まない節も）は次の節まで飛ばす
            while (_hasTag && !_tag.Is(0, "ENDSEC") && !_tag.Is(0, "EOF") && !_tag.Is(0, "SECTION")) Next();
            if (_tag.Is(0, "ENDSEC")) Next();
        }
        // モデル空間に何も無い図面は、用紙（ペーパー空間）を出す
        if (_entityCount == 0)
        {
            foreach (var entity in _paperSpace) Add(entity, Context.Root);
        }
        return Build();
    }

    private bool Next()
    {
        if ((++_reads & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _hasTag = reader.Read(out _tag);
        }
        catch (Exception ex) when (ex is ModelLoadException or EndOfStreamException && _entityCount > 0)
        {
            // 途中で切れた・壊れたファイルは、そこまでを表示する
            _hasTag = false;
            _damaged = true;
        }
        if (!_hasTag) _tag = default;
        return _hasTag;
    }

    private int _reads;

    private DrawingModel Build()
    {
        var bounds = DrawingBounds.Empty;
        foreach (var path in _strokes.Values.SelectMany(p => p)) bounds = bounds.Union(path.Bounds);
        foreach (var fill in _fills) bounds = bounds.Union(fill.Path.Bounds);
        foreach (var point in _points) bounds = bounds.Include(point.Position);
        return new DrawingModel
        {
            Strokes = _strokes.Select(p => (p.Key, (IReadOnlyList<DrawingPath>)p.Value)).ToList(),
            Fills = _fills,
            Texts = _texts,
            Points = _points,
            Bounds = bounds.Union(_textBounds),
            ShapeBounds = bounds,
            EntityCount = _entityCount,
            Unit = _units > 0 && _units < Units.Length ? Units[_units] : null,
            Skipped = _skipped,
            Truncated = _truncated,
            Damaged = _damaged,
        };
    }

    // ---- 節 ----

    private void ReadHeader()
    {
        string? version = null, codePage = null, variable = null;
        while (_hasTag && _tag.Code != 0)
        {
            if (_tag.Code == 9) variable = _tag.Text?.ToUpperInvariant();
            else if (variable == "$ACADVER" && _tag.Code == 1) version = _tag.Text?.Trim();
            else if (variable == "$DWGCODEPAGE" && _tag.Code == 3) codePage = _tag.Text;
            else if (variable == "$INSUNITS" && _tag.Code == 70) _units = (int)_tag.Number;
            else if (variable == "$LTSCALE" && _tag.Code == 40 && _tag.Number > 0) _linetypeScale = _tag.Number;
            Next();
        }
        if (version is not null) reader.SetEncoding(version, codePage);
    }

    private void ReadTables()
    {
        while (_hasTag && !_tag.Is(0, "ENDSEC"))
        {
            if (_tag.Code != 0)
            {
                Next();
                continue;
            }
            var entry = ReadEntity();
            var name = entry.Str(2);
            if (name is null) continue;
            switch (entry.Type)
            {
                case "LTYPE":
                    _linetypes[name] = entry.Tags.Where(t => t.Code == 49).Select(t => t.Number).ToArray();
                    break;
                case "LAYER":
                    var color = entry.Int(62, 7);
                    var frozen = (entry.Int(70) & 1) != 0;
                    _layers[name] = new Layer(TrueColor(entry) ?? AciPalette.Get(Math.Abs(color)), entry.Str(6) ?? "CONTINUOUS", color < 0 || frozen, frozen);
                    break;
            }
        }
    }

    private void ReadBlocks()
    {
        while (_hasTag && !_tag.Is(0, "ENDSEC"))
        {
            if (!_tag.Is(0, "BLOCK"))
            {
                Next();
                continue;
            }
            var head = ReadEntity();
            var entities = ReadEntities().ToList();
            if (head.Str(2) is { } name) _blocks[name] = new Block(head.Point(10), entities);
        }
    }

    /// <summary>ENDSEC・ENDBLK までの図形。POLYLINE は頂点、INSERT は文字（ATTRIB）をまとめる。</summary>
    private IEnumerable<DxfEntity> ReadEntities()
    {
        DxfEntity? parent = null;
        while (_hasTag)
        {
            if (_tag.Code != 0)
            {
                Next();
                continue;
            }
            if (_tag.Text is "ENDSEC" or "ENDBLK" or "EOF" or "SECTION") break;
            var entity = ReadEntity();
            if (parent is not null)
            {
                if (entity.Type == (parent.Type == "POLYLINE" ? "VERTEX" : "ATTRIB"))
                {
                    parent.Children.Add(entity);
                    continue;
                }
                yield return parent;
                parent = null;
            }
            if (entity.Type is "POLYLINE" or "INSERT") parent = entity;
            else if (entity.Type != "SEQEND")
            {
                yield return entity;
            }
        }
        if (parent is not null) yield return parent;
    }

    /// <summary>今の「0 / 種類」から、次の 0 の手前まで。</summary>
    private DxfEntity ReadEntity()
    {
        var type = _tag.Text?.ToUpperInvariant() ?? string.Empty;
        var tags = new List<DxfTag>();
        var embedded = false;
        while (Next() && _tag.Code != 0)
        {
            // 101 = 埋め込みの情報（AutoCAD 2018 以降の MTEXT など。同じ番号を別の意味で使う）、1000 以上 = アプリごとの付け足し
            if (_tag.Code == 101) embedded = true;
            if (!embedded && _tag.Code < 1000) tags.Add(_tag);
        }
        tags.TrimExcess();
        return new DxfEntity(type, tags);
    }

    // ---- 図形 ----

    private void AddTopLevel(DxfEntity entity)
    {
        if (entity.Int(67) == 1)
        {
            if (_entityCount == 0 && _paperSpace.Count < 100_000) _paperSpace.Add(entity);
            return;
        }
        Add(entity, Context.Root);
    }

    private void Add(DxfEntity e, Context context)
    {
        if (!Visit() || e.Int(60) == 1) return;
        var layerName = e.Str(8) ?? "0";
        if (layerName == "0" && context.Layer is not null) layerName = context.Layer;
        // DEFPOINTS は寸法の基準点を置く画層で、CAD でも印刷されない
        if (layerName.Equals("DEFPOINTS", StringComparison.OrdinalIgnoreCase)) return;
        _layers.TryGetValue(layerName, out var layer);
        var isInsert = e.Type is "INSERT" or "ACAD_TABLE";
        // 非表示の画層。置いたブロックは、中身がそれぞれの画層に従う（フリーズなら丸ごと出ない）
        if (layer is not null && (isInsert ? layer.Frozen : layer.Hidden)) return;
        var color = ColorOf(e, layer, context);
        var linetype = LinetypeOf(e, layer, context);
        if (isInsert || e.Type.EndsWith("DIMENSION", StringComparison.Ordinal))
        {
            var inner = context with { Layer = layerName, Color = color, Linetype = linetype };
            AddBlock(e, inner);
            // 置いたブロックの文字（ATTRIB）は、もう置いた先の座標になっている
            foreach (var attribute in e.Children) Add(attribute, inner);
            return;
        }
        var drawn = false;
        try
        {
            drawn = e.Type switch
            {
                "LINE" => AddLine(e, context.Transform, Stroke()),
                "LWPOLYLINE" => AddLwPolyline(e, context.Transform, width => Stroke(width)),
                "POLYLINE" => AddPolyline(e, context.Transform, width => Stroke(width)),
                "CIRCLE" => AddCircle(e, context.Transform, Stroke(), 0, 360),
                "ARC" => AddCircle(e, context.Transform, Stroke(), e.Num(50), e.Num(51, 360)),
                "ELLIPSE" => AddEllipse(e, context.Transform, Stroke()),
                "SPLINE" or "HELIX" => AddSpline(e, context.Transform, Stroke()),
                "LEADER" => AddCurve(Polygon(e.Points(10), context.Transform), Stroke()),
                "MULTILEADER" or "MLEADER" => AddMultiLeader(e, context.Transform, Stroke(), color),
                "3DFACE" => AddFace(e, context.Transform, Stroke()),
                "SOLID" or "TRACE" => AddSolid(e, context.Transform, color),
                "HATCH" => AddHatch(e, context.Transform, color),
                "POINT" => AddPoint(e, context.Transform, color),
                "TEXT" or "ATTRIB" => AddText(e, context.Transform, color),
                "ATTDEF" when context.Depth == 0 => AddText(e, context.Transform, color),
                "MTEXT" => AddMText(e, context.Transform, color),
                _ => Skip(e.Type),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            // 壊れた図形は 1 つだけ飛ばす
            Skip(e.Type);
        }
        if (drawn) _entityCount++;
        return;

        StrokeStyle Stroke(double width = 0) => new(color, string.Join(',', linetype.Select(d => d.ToString("R", CultureInfo.InvariantCulture))), width) { Dash = linetype };
    }

    private bool Skip(string type)
    {
        if (!Silent.Contains(type)) _skipped[type] = _skipped.GetValueOrDefault(type) + 1;
        return false;
    }

    private static DrawingColor? TrueColor(DxfEntity e) => e.Has(420) ? new DrawingColor((int)e.Num(420) & 0xFFFFFF) : null;

    private static DrawingColor ColorOf(DxfEntity e, Layer? layer, Context context)
    {
        if (TrueColor(e) is { } rgb) return rgb;
        return e.Int(62, 256) switch
        {
            0 => context.Color,
            256 => layer?.Color ?? DrawingColor.Foreground,
            var index => AciPalette.Get(Math.Abs(index)),
        };
    }

    private IReadOnlyList<double> LinetypeOf(DxfEntity e, Layer? layer, Context context)
    {
        var name = e.Str(6) ?? "BYLAYER";
        if (name.Equals("BYBLOCK", StringComparison.OrdinalIgnoreCase)) return context.Linetype;
        if (name.Equals("BYLAYER", StringComparison.OrdinalIgnoreCase)) name = layer?.Linetype ?? "CONTINUOUS";
        if (!_linetypes.TryGetValue(name, out var pattern) || pattern.Count < 2) return [];
        var scale = _linetypeScale * (e.Num(48, 1) is > 0 and var s ? s : 1);
        return pattern.Select(d => d * scale).ToArray();
    }

    private void AddBlock(DxfEntity e, Context context)
    {
        var name = e.Str(2);
        var isInsert = e.Type is "INSERT" or "ACAD_TABLE";
        if (name is null || !_blocks.TryGetValue(name, out var block) || context.Depth >= MaxDepth)
        {
            // 寸法は絵の入ったブロックを持つのが普通だが、持たないファイルもある
            Skip(e.Type);
            return;
        }
        if (block.Entities.Count == 0) return;
        if (!isInsert)
        {
            foreach (var child in block.Entities) Add(child, context with { Depth = context.Depth + 1 });
            return;
        }
        var place = context.Transform.Compose(Transform3.FromExtrusion(e.Extrusion)).Compose(Transform3.Translate(e.Point(10)));
        place = place.Compose(Transform3.RotateZ(e.Num(50)));
        var scale = Transform3.Scale(NonZero(e.Num(41, 1)), NonZero(e.Num(42, 1)), NonZero(e.Num(43, 1)));
        var inner = scale.Compose(Transform3.Translate(block.Base * -1));
        var columns = Math.Clamp(e.Int(70, 1), 1, 10_000);
        var rows = Math.Clamp(e.Int(71, 1), 1, 10_000);
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                if (!Visit()) return;
                var t = place.Compose(Transform3.Translate(new Point3(column * e.Num(44), row * e.Num(45), 0))).Compose(inner);
                foreach (var child in block.Entities) Add(child, context with { Transform = t, Depth = context.Depth + 1 });
            }
        }

        static double NonZero(double v) => v == 0 ? 1 : v;
    }

    // ---- 線 ----

    /// <summary>線の束。小分けにして、見えている所だけ描けるようにする。</summary>
    private DrawingPath PathFor(StrokeStyle style)
    {
        if (!_strokes.TryGetValue(style, out var paths)) _strokes[style] = paths = [];
        if (paths.Count == 0 || paths[^1].Points.Count >= PathPointLimit) paths.Add(new DrawingPath());
        return paths[^1];
    }

    /// <summary>図形・置いた所を 1 つ見る。もう見ないなら false。</summary>
    private bool Visit()
    {
        if ((++_visits & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
        if (_visits > MaxVisits) _truncated = true;
        return !_truncated;
    }

    private bool Room(int points)
    {
        _pointCount += points;
        if (_pointCount > MaxPoints) _truncated = true;
        return !_truncated;
    }

    private bool AddCurve(Curve? curve, StrokeStyle style, bool closed = false) => AddCurve(curve, Affine2.Identity, style, closed);

    private bool AddCurve(Curve? curve, Affine2 t, StrokeStyle style, bool closed = false)
    {
        if (curve is null || curve.Count == 0 || !curve.IsFinite || !Room(curve.Count * 3)) return false;
        var path = PathFor(style);
        curve.AddTo(path, t);
        if (closed) path.Close();
        return true;
    }

    /// <summary>世界の座標の点を、変換して真上から見た折れ線にする。</summary>
    private static Curve? Polygon(IReadOnlyList<Point3> points, Transform3 t)
    {
        if (points.Count < 2) return null;
        var curve = new Curve(t.Apply(points[0]).Flat);
        for (var i = 1; i < points.Count; i++) curve.Line(t.Apply(points[i]).Flat);
        return curve;
    }

    private bool AddLine(DxfEntity e, Transform3 t, StrokeStyle style) => AddCurve(Polygon([e.Point(10), e.Point(11)], t), style);

    private bool AddLwPolyline(DxfEntity e, Transform3 t, Func<double, StrokeStyle> style)
    {
        var vertices = new List<(Point2 P, double Bulge, double Width)>();
        foreach (var tag in e.Tags)
        {
            if (tag.Code == 10) vertices.Add((new Point2(tag.Number, 0), 0, 0));
            else if (vertices.Count == 0) continue;
            else if (tag.Code == 20) vertices[^1] = vertices[^1] with { P = new Point2(vertices[^1].P.X, tag.Number) };
            else if (tag.Code == 42) vertices[^1] = vertices[^1] with { Bulge = tag.Number };
            else if (tag.Code == 40) vertices[^1] = vertices[^1] with { Width = tag.Number };
        }
        return AddPlanar(e, vertices, e.Num(43), (e.Int(70) & 1) != 0, e.Num(38), t, style);
    }

    private bool AddPlanar(DxfEntity e, List<(Point2 P, double Bulge, double Width)> vertices, double width, bool closed, double elevation, Transform3 t,
        Func<double, StrokeStyle> style)
    {
        if (vertices.Count < 2) return false;
        var curve = new Curve(vertices[0].P);
        for (var i = 1; i < vertices.Count; i++) curve.Bulge(vertices[i].P, vertices[i - 1].Bulge);
        if (closed && vertices[^1].Bulge != 0) curve.Bulge(vertices[0].P, vertices[^1].Bulge);
        var plane = t.Compose(Transform3.FromExtrusion(e.Extrusion)).Plane(elevation);
        if (width <= 0) width = vertices.Max(v => v.Width);
        return AddCurve(curve, plane, style(double.IsFinite(width) ? Math.Max(0, width) * plane.Scale : 0), closed);
    }

    private bool AddPolyline(DxfEntity e, Transform3 t, Func<double, StrokeStyle> style)
    {
        var flags = e.Int(70);
        var closed = (flags & 1) != 0;
        var all = e.Children;
        if ((flags & 64) != 0) return AddPolyface(all, t, style(0));
        if ((flags & 16) != 0) return AddMesh(e, all, flags, t, style(0));
        // 16 = スプラインの枠の点（線は通らない）
        var vertices = all.Where(v => (v.Int(70) & 16) == 0).ToList();
        if ((flags & 8) != 0) return AddCurve(Polygon(vertices.ConvertAll(v => v.Point(10)), t), style(0), closed);
        return AddPlanar(e, vertices.ConvertAll(v => (v.Point(10).Flat, v.Num(42), v.Num(40, e.Num(40)))), 0, closed, e.Num(30), t, style);
    }

    private bool AddPolyface(List<DxfEntity> all, Transform3 t, StrokeStyle style)
    {
        // 点（128 と 64）と面（128 だけ。71〜74 が点の番号、負なら続く辺は見えない）
        var points = all.Where(v => (v.Int(70) & 64) != 0).Select(v => v.Point(10)).ToList();
        var drawn = false;
        foreach (var face in all.Where(v => (v.Int(70) & 192) == 128))
        {
            var corners = new[] { 71, 72, 73, 74 }.Select(c => face.Int(c)).Where(i => i != 0 && Math.Abs(i) <= points.Count).ToList();
            for (var i = 0; i < corners.Count; i++)
            {
                if (corners[i] < 0) continue;
                drawn |= AddCurve(Polygon([points[corners[i] - 1], points[Math.Abs(corners[(i + 1) % corners.Count]) - 1]], t), style);
            }
        }
        return drawn;
    }

    private bool AddMesh(DxfEntity e, List<DxfEntity> all, int flags, Transform3 t, StrokeStyle style)
    {
        var points = all.Select(v => v.Point(10)).ToList();
        var (m, n) = (e.Int(71), e.Int(72));
        if (m < 2 || n < 2 || (long)m * n > points.Count) return false;
        var drawn = false;
        for (var i = 0; i < m; i++) drawn |= AddCurve(Polygon(points.GetRange(i * n, n), t), style, (flags & 32) != 0);
        for (var j = 0; j < n; j++) drawn |= AddCurve(Polygon(Enumerable.Range(0, m).Select(i => points[i * n + j]).ToList(), t), style, (flags & 1) != 0);
        return drawn;
    }

    private bool AddCircle(DxfEntity e, Transform3 t, StrokeStyle style, double from, double to)
    {
        var radius = e.Num(40);
        if (!(radius > 0)) return false;
        var center = e.Point(10);
        var sweep = (to - from) % 360;
        if (sweep <= 0) sweep += 360;
        var full = e.Type == "CIRCLE" || sweep >= 360 - 1e-9;
        var curve = Curve.Circle(center.Flat, radius, full ? 0 : from * Math.PI / 180, full ? 2 * Math.PI : sweep * Math.PI / 180);
        return AddCurve(curve, t.Compose(Transform3.FromExtrusion(e.Extrusion)).Plane(center.Z), style, full);
    }

    private bool AddEllipse(DxfEntity e, Transform3 t, StrokeStyle style)
    {
        var center = t.Apply(e.Point(10));
        var major = e.Point(11);
        var minor = Point3.Cross(e.Extrusion.Normalized, major) * e.Num(40, 1);
        var (from, to) = (e.Num(41), e.Num(42, 2 * Math.PI));
        var sweep = (to - from) % (2 * Math.PI);
        if (sweep <= 1e-12) sweep += 2 * Math.PI;
        if (major.Length == 0) return false;
        return AddCurve(Curve.Arc(center.Flat, t.Direction(major).Flat, t.Direction(minor).Flat, from, sweep), style, sweep >= 2 * Math.PI - 1e-9);
    }

    private bool AddSpline(DxfEntity e, Transform3 t, StrokeStyle style)
    {
        var control = e.Points(10).ConvertAll(p => t.Apply(p).Flat);
        var knots = e.Tags.Where(x => x.Code == 40).Select(x => x.Number).ToArray();
        var weights = e.Tags.Where(x => x.Code == 41).Select(x => x.Number).ToArray();
        var curve = Curve.Spline(e.Int(71, 3), knots, control, weights.Length == control.Count ? weights : null);
        if (curve is null)
        {
            var fit = e.Points(11).ConvertAll(p => t.Apply(p).Flat);
            var closed = (e.Int(70) & 1) != 0;
            if (closed && fit.Count > 2 && fit[0].DistanceTo(fit[^1]) < 1e-9) fit.RemoveAt(fit.Count - 1);
            if (fit.Count >= 2) curve = Curve.Through(fit, closed && fit.Count > 2);
        }
        return curve is null ? Skip(e.Type) : AddCurve(curve, style);
    }

    private bool AddFace(DxfEntity e, Transform3 t, StrokeStyle style)
    {
        Point3[] p = [e.Point(10), e.Point(11), e.Point(12), e.Has(13) ? e.Point(13) : e.Point(12)];
        var hidden = e.Int(70);
        var drawn = false;
        for (var i = 0; i < 4; i++)
        {
            var next = p[(i + 1) % 4];
            if ((hidden & (1 << i)) == 0 && (next - p[i]).Length > 0) drawn |= AddCurve(Polygon([p[i], next], t), style);
        }
        return drawn;
    }

    // ---- 塗り ----

    private bool AddSolid(DxfEntity e, Transform3 t, DrawingColor color)
    {
        // 3 点目と 4 点目は入れ替わっている（Z の字の順）
        Point3[] p = [e.Point(10), e.Point(11), e.Has(13) ? e.Point(13) : e.Point(12), e.Point(12)];
        var plane = t.Compose(Transform3.FromExtrusion(e.Extrusion));
        var curve = Polygon(p, plane);
        if (curve is null || !curve.IsFinite || !Room(4)) return false;
        AddFill([curve], Affine2.Identity, color, translucent: false);
        return true;
    }

    private void AddFill(List<Curve> loops, Affine2 plane, DrawingColor color, bool translucent)
    {
        var path = new DrawingPath();
        foreach (var loop in loops)
        {
            loop.AddTo(path, plane);
            path.Close();
        }
        _fills.Add(new DrawingFill(color, translucent, path));
    }

    private bool AddHatch(DxfEntity e, Transform3 t, DrawingColor color)
    {
        var loops = new HatchLoops(e.Tags).Read();
        if (loops.Count == 0 || !Room(loops.Sum(l => l.Count * 3))) return false;
        AddFill(loops, t.Compose(Transform3.FromExtrusion(e.Extrusion)).Plane(e.Num(30)), color, translucent: e.Int(70) == 0);
        return true;
    }

    // ---- 点・文字 ----

    private bool AddPoint(DxfEntity e, Transform3 t, DrawingColor color)
    {
        var p = t.Apply(e.Point(10)).Flat;
        if (!p.IsFinite || !Room(1)) return false;
        _points.Add(new DrawingPoint(p, color));
        return true;
    }

    private bool AddText(DxfEntity e, Transform3 t, DrawingColor color)
    {
        if (e.Type == "ATTRIB" && (e.Int(70) & 1) != 0) return false;
        // 置く前の属性の定義は、CAD と同じく名前（タグ）を出す
        var text = DxfText.Plain(e.Str(e.Type == "ATTDEF" ? 2 : 1) ?? string.Empty).TrimEnd();
        var height = e.Num(40);
        if (text.Length == 0 || !(height > 0)) return false;
        var (h, v) = (e.Int(72), e.Int(e.Type == "TEXT" ? 73 : 74));
        var first = e.Point(10);
        var second = e.Has(11) ? e.Point(11) : first;
        var rotation = e.Num(50);
        double fit = 0;
        // 揃えがあるときの基準点は 2 点目。3（両端揃え）と 5（フィット）は 2 点の間に収める
        var anchor = h == 0 && v == 0 || h is 3 or 5 ? first : second;
        if (h is 3 or 5)
        {
            fit = first.Flat.DistanceTo(second.Flat);
            if (fit > 0) rotation = Math.Atan2(second.Y - first.Y, second.X - first.X) * 180 / Math.PI;
        }
        var mirror = e.Int(71);
        var place = t.Compose(Transform3.FromExtrusion(e.Extrusion)).Compose(Transform3.Translate(anchor)).Compose(Transform3.RotateZ(rotation))
            .Compose(Transform3.Scale((mirror & 2) != 0 ? -1 : 1, (mirror & 4) != 0 ? -1 : 1, 1));
        return PlaceText(new DrawingText(text, place.Plane(0), height, color)
        {
            WidthFactor = e.Num(41, 1) is > 0 and var w ? w : 1,
            Oblique = e.Num(51),
            HAlign = h switch { 1 or 4 => TextHAlign.Center, 2 => TextHAlign.Right, _ => TextHAlign.Left },
            VAlign = h == 4 ? TextVAlign.Middle : v switch { 1 => TextVAlign.Bottom, 2 => TextVAlign.Middle, 3 => TextVAlign.Top, _ => TextVAlign.Baseline },
            FitWidth = fit,
            FitKeepsRatio = h == 3,
        });
    }

    private bool AddMText(DxfEntity e, Transform3 t, DrawingColor color)
    {
        // 250 字を超える分は 3 に分けて書いてあり、最後が 1
        var text = DxfText.Multiline(string.Concat(e.Tags.Where(x => x.Code is 3 or 1).Select(x => x.Text)));
        var height = e.Num(40);
        if (string.IsNullOrWhiteSpace(text) || !(height > 0)) return false;
        var normal = e.Extrusion.Normalized;
        var ocs = Transform3.FromExtrusion(normal);
        // 書字の向きは 11（世界の座標のベクトル）か 50（角度）。どちらも無ければ世界の X（裏向きの文字でも同じ）
        var x = e.Has(11) && e.Point(11).Length > 0 ? e.Point(11).Normalized
            : e.Has(50) ? ocs.Direction(Transform3.RotateZ(e.Num(50)).X)
            : new Point3(1, 0, 0);
        var place = t.Compose(new Transform3(x, Point3.Cross(normal, x), normal, e.Point(10)));
        var attachment = Math.Clamp(e.Int(71, 1), 1, 9) - 1;
        return PlaceText(new DrawingText(text, place.Plane(0), height, color)
        {
            HAlign = (TextHAlign)(attachment % 3),
            VAlign = (attachment / 3) switch { 0 => TextVAlign.Top, 1 => TextVAlign.Middle, _ => TextVAlign.Bottom },
            LineAlign = DxfText.ParagraphAlign(string.Concat(e.Tags.Where(x => x.Code is 3 or 1).Select(x => x.Text))),
            WrapWidth = Math.Max(0, e.Num(41)),
            LineSpacing = e.Num(44, 1) is > 0 and var s ? s : 1,
        });
    }

    /// <summary>
    /// 引出線（MULTILEADER）。線と文字は CONTEXT_DATA の中に入れ子で書いてある（300〜305 が始まりと終わりの印）。
    /// 文字の代わりにブロックを付けたものは、線だけを描く。
    /// </summary>
    private bool AddMultiLeader(DxfEntity e, Transform3 t, StrokeStyle style, DrawingColor color)
    {
        var (depth, arrow, height, rotation, spacing, align, hasText) = (0, 0.0, 0.0, 0.0, 1.0, 1, false);
        Point3 location = default, direction = new(1, 0, 0), end = default, dogleg = default;
        double doglegLength = 0;
        string? text = null;
        var lines = new List<List<Point3>>();
        var drawn = false;
        foreach (var tag in e.Tags)
        {
            if (tag.Is(300, "CONTEXT_DATA{")) depth = 1;
            else if (tag.Is(302, "LEADER{")) (depth, end, dogleg, doglegLength) = (2, default, default, 0);
            else if (depth == 2 && tag.Is(304, "LEADER_LINE{"))
            {
                depth = 3;
                lines.Add([]);
            }
            else if (depth == 3 && tag.Code == 305) depth = 2;
            else if (depth == 2 && tag.Code == 303)
            {
                depth = 1;
                foreach (var line in lines)
                {
                    line.Add(end);
                    if (doglegLength > 0) line.Add(end + dogleg * doglegLength);
                    drawn |= AddCurve(Polygon(line, t), style);
                    drawn |= AddArrow(line[0], line[1 % line.Count], arrow, t, color);
                }
                lines.Clear();
            }
            else if (depth == 1 && tag.Code == 301) depth = 0;
            else if (depth == 3) Set(ref CollectionsMarshal.AsSpan(NewPoint(lines[^1], tag))[^1], tag, 10);
            else if (depth == 2)
            {
                Set(ref end, tag, 10);
                Set(ref dogleg, tag, 11);
                if (tag.Code == 40) doglegLength = tag.Number;
            }
            else if (depth == 1)
            {
                Set(ref location, tag, 12);
                Set(ref direction, tag, 13);
                if (tag.Code == 304) text = tag.Text;
                else if (tag.Code == 41) height = tag.Number;
                else if (tag.Code == 42) rotation = tag.Number;
                else if (tag.Code == 45 && tag.Number > 0) spacing = tag.Number;
                else if (tag.Code == 140) arrow = tag.Number;
                else if (tag.Code == 171) align = (int)tag.Number;
                else if (tag.Code == 290) hasText = tag.Number != 0;
            }
        }
        if (!hasText || string.IsNullOrWhiteSpace(text) || !(height > 0)) return drawn || Skip(e.Type);
        // 向きは 13（ベクトル）。書かれていなければ 42（ラジアン）
        if (direction.Length == 0) direction = new(Math.Cos(rotation), Math.Sin(rotation), 0);
        var x = direction.Normalized;
        var normal = new Point3(0, 0, 1);
        var place = t.Compose(new Transform3(x, Point3.Cross(normal, x), normal, location));
        return PlaceText(new DrawingText(DxfText.Multiline(text), place.Plane(0), height, color)
        {
            HAlign = align switch { 2 => TextHAlign.Center, 3 => TextHAlign.Right, _ => TextHAlign.Left },
            VAlign = TextVAlign.Top,
            LineSpacing = spacing,
        }) || drawn;

        static void Set(ref Point3 p, DxfTag tag, int code)
        {
            if (tag.Code == code) p = p with { X = tag.Number };
            else if (tag.Code == code + 10) p = p with { Y = tag.Number };
            else if (tag.Code == code + 20) p = p with { Z = tag.Number };
        }

        static List<Point3> NewPoint(List<Point3> line, DxfTag tag)
        {
            if (tag.Code == 10 || line.Count == 0) line.Add(default);
            return line;
        }
    }

    /// <summary>引出線の先の、塗った矢印。</summary>
    private bool AddArrow(Point3 tip, Point3 from, double size, Transform3 t, DrawingColor color)
    {
        var along = from - tip;
        if (!(size > 0) || along.Length <= size) return false;
        var back = tip + along.Normalized * size;
        var side = Point3.Cross(new Point3(0, 0, 1), along.Normalized) * (size / 6);
        if (Polygon([tip, back + side, back - side], t) is not { IsFinite: true } curve || !Room(3)) return false;
        AddFill([curve], Affine2.Identity, color, translucent: false);
        return true;
    }

    private bool PlaceText(DrawingText text)
    {
        if (!text.Transform.Apply(default).IsFinite || !double.IsFinite(text.Transform.Scale)) return false;
        if (_texts.Count >= MaxTexts)
        {
            _truncated = true;
            return false;
        }
        _texts.Add(text);
        // 収める範囲のための、おおよその大きさ（書体の実際の幅は描くときに決まる）
        var lines = text.Text.Split('\n');
        var width = lines.Max(l => l.Sum(c => c < 0x2E80 ? 0.85 : 1.4)) * text.Height * text.WidthFactor;
        if (text.FitWidth > 0) width = text.FitWidth;
        else if (text.WrapWidth > 0) width = Math.Min(width, text.WrapWidth);
        var height = text.Height + (lines.Length - 1) * text.Height * 5 / 3 * text.LineSpacing;
        var left = text.HAlign switch { TextHAlign.Center => -width / 2, TextHAlign.Right => -width, _ => 0 };
        var bottom = text.VAlign switch { TextVAlign.Middle => -height / 2, TextVAlign.Top => -height, _ => 0 };
        foreach (var corner in new Point2[] { new(left, bottom), new(left + width, bottom), new(left, bottom + height), new(left + width, bottom + height) })
            _textBounds = _textBounds.Include(text.Transform.Apply(corner));
        return true;
    }
}

/// <summary>HATCH の境界。組の並ぶ順に意味があるので、頭から順に読む。</summary>
internal sealed class HatchLoops(IReadOnlyList<DxfTag> tags)
{
    private int _at;

    public List<Curve> Read()
    {
        var loops = new List<Curve>();
        while (_at < tags.Count && tags[_at].Code != 91) _at++;
        if (_at >= tags.Count) return loops;
        var count = (int)tags[_at++].Number;
        for (var i = 0; i < count && Seek(92); i++)
        {
            var flags = (int)tags[_at++].Number;
            var loop = (flags & 2) != 0 ? ReadPolyline() : ReadEdges();
            if (loop is { Count: > 0, IsFinite: true }) loops.Add(loop);
        }
        return loops;
    }

    /// <summary>境界の中で code まで進む（境界の終わりの 75 以降には進まない）。</summary>
    private bool Seek(int code)
    {
        while (_at < tags.Count && tags[_at].Code != code)
        {
            if (tags[_at].Code == 75) return false;
            _at++;
        }
        return _at < tags.Count;
    }

    private double Take(int code, double fallback = 0) => _at < tags.Count && tags[_at].Code == code ? tags[_at++].Number : fallback;

    private Point2 TakePoint(int code) => new(Take(code), Take(code + 10));

    private Curve? ReadPolyline()
    {
        var hasBulge = Take(72) != 0;
        Take(73);
        var n = (int)Take(93);
        var points = new List<(Point2 P, double Bulge)>();
        for (var i = 0; i < n && _at < tags.Count && tags[_at].Code == 10; i++) points.Add((TakePoint(10), hasBulge ? Take(42) : 0));
        if (points.Count < 2) return null;
        var curve = new Curve(points[0].P);
        for (var i = 0; i < points.Count; i++) curve.Bulge(points[(i + 1) % points.Count].P, points[i].Bulge);
        return curve;
    }

    private Curve? ReadEdges()
    {
        var n = (int)Take(93);
        var edges = new List<Curve>();
        for (var i = 0; i < n && _at < tags.Count && tags[_at].Code == 72; i++)
        {
            var edge = (int)tags[_at++].Number switch
            {
                1 => ReadLine(),
                2 => ReadArc(),
                3 => ReadEllipse(),
                4 => ReadSpline(),
                _ => null,
            };
            if (edge is { Count: > 0 }) edges.Add(edge);
        }
        if (edges.Count == 0) return null;
        // 1 つ目の辺の向きは、2 つ目の辺につながる方
        var first = edges[0];
        if (edges.Count > 1 && Near(first.Start, edges[1]) < Near(first.End, edges[1])) first = first.Reversed();
        var loop = new Curve(first.Start);
        loop.Append(first);
        foreach (var edge in edges.Skip(1))
        {
            var next = loop.End.DistanceTo(edge.End) < loop.End.DistanceTo(edge.Start) ? edge.Reversed() : edge;
            if (loop.End.DistanceTo(next.Start) > 0) loop.Line(next.Start);
            loop.Append(next);
        }
        return loop;

        static double Near(Point2 p, Curve c) => Math.Min(p.DistanceTo(c.Start), p.DistanceTo(c.End));
    }

    private Curve ReadLine()
    {
        var curve = new Curve(TakePoint(10));
        curve.Line(TakePoint(11));
        return curve;
    }

    private Curve ReadArc()
    {
        var center = TakePoint(10);
        var radius = Take(40);
        var (start, sweep) = TakeAngles();
        return Curve.Circle(center, radius, start, sweep);
    }

    private Curve ReadEllipse()
    {
        var center = TakePoint(10);
        var major = TakePoint(11);
        var ratio = Take(40, 1);
        var minor = new Point2(-major.Y, major.X) * ratio;
        var (start, sweep) = TakeAngles();
        // 楕円の辺の角度は、中心から見た実際の角度（ELLIPSE の図形はパラメーター）
        var from = Parameter(start, ratio);
        return Curve.Arc(center, major, minor, from, Parameter(start + sweep, ratio) - from);
    }

    private static double Parameter(double angle, double ratio)
    {
        if (!(ratio > 0)) return angle;
        var p = Math.Atan2(Math.Sin(angle) / ratio, Math.Cos(angle));
        return p + 2 * Math.PI * Math.Round((angle - p) / (2 * Math.PI));
    }

    /// <summary>50・51・73。73 が 0（時計回り）のときは、角度の符号が逆に書いてある。</summary>
    private (double Start, double Sweep) TakeAngles()
    {
        var from = Take(50) * Math.PI / 180;
        var to = Take(51) * Math.PI / 180;
        var ccw = Take(73, 1) != 0;
        var sweep = to - from;
        if (sweep <= 0) sweep += 2 * Math.PI;
        return ccw ? (from, sweep) : (-from, -sweep);
    }

    private Curve? ReadSpline()
    {
        var degree = (int)Take(94, 3);
        Take(73);
        Take(74);
        var knotCount = (int)Take(95);
        var controlCount = (int)Take(96);
        var knots = new List<double>();
        for (var i = 0; i < knotCount && _at < tags.Count && tags[_at].Code == 40; i++) knots.Add(Take(40));
        var control = new List<Point2>();
        var weights = new List<double>();
        for (var i = 0; i < controlCount && _at < tags.Count && tags[_at].Code == 10; i++)
        {
            control.Add(TakePoint(10));
            weights.Add(Take(42, 1));
        }
        var fitCount = (int)Take(97);
        for (var i = 0; i < fitCount && _at < tags.Count && tags[_at].Code == 11; i++) TakePoint(11);
        if (_at < tags.Count && tags[_at].Code == 12) TakePoint(12);
        if (_at < tags.Count && tags[_at].Code == 13) TakePoint(13);
        return Curve.Spline(degree, knots, control, weights);
    }
}
