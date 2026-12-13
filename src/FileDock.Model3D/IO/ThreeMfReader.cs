using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Xml;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// 3MF（zip の中の 3D モデルの XML）。build の item から object を、component の変換を重ねてたどる。
/// 別の .model を指す component（production 拡張の p:path。Bambu Studio・PrusaSlicer が使う）も同じ zip の中から読む。
/// 色は basematerials（displaycolor）と colorgroup（color）を読み、色ごとに部品を分ける。単位（unit）は mm に直す。
/// </summary>
public static class ThreeMfReader
{
    private const string DefaultModelPath = "3D/3dmodel.model";

    public static RawModel Read(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(stream, Path.GetFileNameWithoutExtension(path), cancellationToken);
    }

    public static RawModel Read(Stream stream, string name, CancellationToken cancellationToken = default)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw new ModelLoadException("3MF（zip）を開けません", ex);
        }
        using (zip)
        {
            var reader = new Reader(zip, name, cancellationToken);
            return reader.Read();
        }
    }

    private sealed class ObjectDef
    {
        public int Id;
        public int Pid = -1;
        public int PIndex = -1;
        public List<float>? Vertices;
        public List<(int V1, int V2, int V3, int Pid, int P1)>? Triangles;
        public List<(string? Path, int ObjectId, Matrix4x4 Transform)>? Components;
    }

    private sealed class ModelDoc
    {
        public float Scale = 1f;
        public readonly Dictionary<int, ObjectDef> Objects = [];
        public readonly Dictionary<int, List<ModelColor?>> Colors = [];
        public readonly List<(int ObjectId, Matrix4x4 Transform, string? Path)> Items = [];
    }

    private sealed class Reader(ZipArchive zip, string name, CancellationToken ct)
    {
        private readonly Dictionary<string, ModelDoc> _docs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string Path, int Object, ModelColor? Color), PartBuilder> _parts = [];
        private readonly List<PartBuilder> _order = [];
        private long _triangles;

        public RawModel Read()
        {
            var main = FindMainModelPath();
            var doc = Load(main) ?? throw new ModelLoadException("3MF に 3D モデルがありません");
            foreach (var (objectId, transform, path) in doc.Items)
                Instantiate(path ?? main, objectId, transform, depth: 0);
            if (_order.Count == 0) throw new ModelLoadException("3MF に三角形がありません");
            var parts = _order.Select(p => p.Build()).ToList();
            return new RawModel(parts, ModelFormat.ThreeMf, UpAxis.Z, unitsAssumed: false);
        }

        private string FindMainModelPath()
        {
            var rels = zip.GetEntry("_rels/.rels");
            if (rels is not null)
            {
                using var s = rels.Open();
                using var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (x.Read())
                {
                    if (x.NodeType != XmlNodeType.Element || x.LocalName != "Relationship") continue;
                    var type = x.GetAttribute("Type") ?? string.Empty;
                    var target = x.GetAttribute("Target");
                    if (target is not null && type.EndsWith("/3dmodel", StringComparison.OrdinalIgnoreCase)) return Normalize(target);
                }
            }
            return DefaultModelPath;
        }

        private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

        private ModelDoc? Load(string path)
        {
            path = Normalize(path);
            if (_docs.TryGetValue(path, out var cached)) return cached;
            var entry = zip.GetEntry(path) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, path, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;
            var doc = new ModelDoc();
            _docs[path] = doc;
            using var s = entry.Open();
            try
            {
                Parse(s, doc);
            }
            catch (XmlException ex)
            {
                throw new ModelLoadException("3MF の 3D モデルの XML を読めません", ex);
            }
            return doc;
        }

        private void Parse(Stream s, ModelDoc doc)
        {
            using var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true });
            ObjectDef? obj = null;
            List<ModelColor?>? colors = null;
            var inBuild = false;
            var count = 0;
            while (x.Read())
            {
                if (x.NodeType == XmlNodeType.EndElement)
                {
                    switch (x.LocalName)
                    {
                        case "object": obj = null; break;
                        case "basematerials" or "colorgroup": colors = null; break;
                        case "build": inBuild = false; break;
                    }
                    continue;
                }
                if (x.NodeType != XmlNodeType.Element) continue;
                if ((++count & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                switch (x.LocalName)
                {
                    case "model":
                        doc.Scale = UnitScale(x.GetAttribute("unit"));
                        break;
                    case "basematerials" or "colorgroup":
                        colors = [];
                        doc.Colors[Int(x.GetAttribute("id"))] = colors;
                        if (x.IsEmptyElement) colors = null;
                        break;
                    case "base":
                        colors?.Add(ModelColor.ParseHex(x.GetAttribute("displaycolor")));
                        break;
                    case "color":
                        colors?.Add(ModelColor.ParseHex(x.GetAttribute("color")));
                        break;
                    case "object":
                        obj = new ObjectDef
                        {
                            Id = Int(x.GetAttribute("id")),
                            Pid = Int(x.GetAttribute("pid"), -1),
                            PIndex = Int(x.GetAttribute("pindex"), -1),
                        };
                        doc.Objects[obj.Id] = obj;
                        if (x.IsEmptyElement) obj = null;
                        break;
                    case "vertex" when obj is not null:
                        obj.Vertices ??= [];
                        obj.Vertices.Add(Float(x.GetAttribute("x")));
                        obj.Vertices.Add(Float(x.GetAttribute("y")));
                        obj.Vertices.Add(Float(x.GetAttribute("z")));
                        break;
                    case "triangle" when obj is not null:
                        obj.Triangles ??= [];
                        obj.Triangles.Add((Int(x.GetAttribute("v1")), Int(x.GetAttribute("v2")), Int(x.GetAttribute("v3")),
                            Int(x.GetAttribute("pid"), -1), Int(x.GetAttribute("p1"), -1)));
                        if (++_triangles > ModelLimits.MaxTriangles) throw ModelLimits.TooLarge(_triangles);
                        break;
                    case "component" when obj is not null:
                        obj.Components ??= [];
                        obj.Components.Add((PathAttribute(x), Int(x.GetAttribute("objectid")), Transform(x.GetAttribute("transform"))));
                        break;
                    case "build":
                        inBuild = !x.IsEmptyElement;
                        break;
                    case "item" when inBuild:
                        doc.Items.Add((Int(x.GetAttribute("objectid")), Transform(x.GetAttribute("transform")), PathAttribute(x)));
                        break;
                }
            }
        }

        private static string? PathAttribute(XmlReader x)
        {
            // production 拡張の p:path（名前空間の接頭辞は問わない）
            if (!x.HasAttributes) return null;
            for (var i = 0; i < x.AttributeCount; i++)
            {
                x.MoveToAttribute(i);
                if (x.LocalName == "path" && x.NamespaceURI.Length > 0)
                {
                    var v = x.Value;
                    x.MoveToElement();
                    return v;
                }
            }
            x.MoveToElement();
            return null;
        }

        private void Instantiate(string path, int objectId, Matrix4x4 transform, int depth)
        {
            if (depth > 32) return;
            ct.ThrowIfCancellationRequested();
            var doc = Load(path);
            if (doc is null || !doc.Objects.TryGetValue(objectId, out var obj)) return;
            if (obj.Components is { } components)
            {
                foreach (var (cpath, cid, ctransform) in components)
                    Instantiate(cpath is null ? path : Normalize(cpath), cid, ctransform * transform, depth + 1);
            }
            if (obj.Vertices is not { } vertices || obj.Triangles is not { } triangles) return;
            var scale = doc.Scale;
            var vertexCount = vertices.Count / 3;
            // 変換した頂点（この配置の分）
            var transformed = new float[vertices.Count];
            for (var i = 0; i < vertexCount; i++)
            {
                var p = Vector3.Transform(new Vector3(vertices[i * 3], vertices[i * 3 + 1], vertices[i * 3 + 2]), transform) * scale;
                transformed[i * 3] = p.X;
                transformed[i * 3 + 1] = p.Y;
                transformed[i * 3 + 2] = p.Z;
            }
            foreach (var (v1, v2, v3, tpid, tp1) in triangles)
            {
                if ((uint)v1 >= (uint)vertexCount || (uint)v2 >= (uint)vertexCount || (uint)v3 >= (uint)vertexCount) continue;
                var color = ColorOf(doc, tpid >= 0 ? tpid : obj.Pid, tp1 >= 0 ? tp1 : obj.PIndex);
                var key = (path, objectId, color);
                if (!_parts.TryGetValue(key, out var builder))
                {
                    builder = new PartBuilder($"{name} #{objectId}", color);
                    _parts[key] = builder;
                    _order.Add(builder);
                }
                builder.AddInstanceTriangle(transformed, v1, v2, v3);
            }
            foreach (var b in _order) b.EndInstance();
        }

        private static ModelColor? ColorOf(ModelDoc doc, int pid, int index)
            => pid >= 0 && index >= 0 && doc.Colors.TryGetValue(pid, out var list) && index < list.Count ? list[index] : null;

        private static float UnitScale(string? unit) => unit?.ToLowerInvariant() switch
        {
            "micron" => 0.001f,
            "centimeter" => 10f,
            "inch" => 25.4f,
            "foot" => 304.8f,
            "meter" => 1000f,
            _ => 1f,
        };

        private static int Int(string? s, int fallback = 0)
            => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        private static float Float(string? s)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN;

        /// <summary>"m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32"（行ベクトルに右から掛ける形。System.Numerics と同じ）。</summary>
        private static Matrix4x4 Transform(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return Matrix4x4.Identity;
            var p = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length != 12) return Matrix4x4.Identity;
            var m = new float[12];
            for (var i = 0; i < 12; i++)
            {
                if (!float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out m[i])) return Matrix4x4.Identity;
            }
            return new Matrix4x4(m[0], m[1], m[2], 0, m[3], m[4], m[5], 0, m[6], m[7], m[8], 0, m[9], m[10], m[11], 1);
        }
    }

    /// <summary>部品の三角形を集める（配置ごとに使った頂点だけを足す）。</summary>
    private sealed class PartBuilder(string name, ModelColor? color)
    {
        private readonly List<float> _positions = [];
        private readonly List<int> _indices = [];
        private readonly Dictionary<int, int> _instanceMap = [];

        public void AddInstanceTriangle(float[] transformed, int v1, int v2, int v3)
        {
            _indices.Add(Map(transformed, v1));
            _indices.Add(Map(transformed, v2));
            _indices.Add(Map(transformed, v3));
        }

        private int Map(float[] transformed, int v)
        {
            if (_instanceMap.TryGetValue(v, out var n)) return n;
            n = _positions.Count / 3;
            _positions.Add(transformed[v * 3]);
            _positions.Add(transformed[v * 3 + 1]);
            _positions.Add(transformed[v * 3 + 2]);
            _instanceMap[v] = n;
            return n;
        }

        public void EndInstance() => _instanceMap.Clear();

        public ModelPart Build() => new(name, _positions.ToArray(), _indices.ToArray(), color);
    }
}
