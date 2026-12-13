using System.Globalization;
using System.IO;
using System.Text;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// Wavefront OBJ: v（位置）と f（面。v/vt/vn の形、負の番号）。多角形は扇で三角形に分ける。法線（vn）は使わない。
/// usemtl ごとに部品を分け、mtllib の .mtl に Kd（拡散色）があればその色にする（テクスチャ map_Kd のある材質は既定の色。
/// テクスチャは描かず、その時の Kd は黒などテクスチャに掛ける値のことが多いため）。単位は持たないので mm とみなす。上の軸は Y。
/// </summary>
public static class ObjReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
    {
        var data = ModelFile.ReadAllBytes(path, cancellationToken);
        var folder = Path.GetDirectoryName(path);
        return Read(data, Path.GetFileNameWithoutExtension(path), name => folder is null ? null : TryReadSibling(folder, name), cancellationToken);
    }

    private static byte[]? TryReadSibling(string folder, string name)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, name));
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <param name="readMaterialFile">mtllib のファイル名から中身を返す（無ければ null）。</param>
    public static RawModel Read(byte[] data, string name, Func<string, byte[]?>? readMaterialFile, CancellationToken cancellationToken = default)
    {
        if (data.AsSpan(0, Math.Min(data.Length, 4096)).Contains((byte)0))
            throw new ModelLoadException("OBJ（3D モデル）の形式ではありません");

        var positions = new List<float>();
        var materials = new Dictionary<string, ModelColor>(StringComparer.Ordinal);
        // 部品（材質ごと）: 三角形の位置の番号
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var order = new List<string>();
        var current = string.Empty;
        var face = new List<int>(8);
        long triangles = 0;
        var lineNo = 0;

        var span = data.AsSpan();
        var pos = 0;
        while (pos < span.Length)
        {
            var end = span[pos..].IndexOf((byte)'\n');
            var line = end < 0 ? span[pos..] : span.Slice(pos, end);
            pos = end < 0 ? span.Length : pos + end + 1;
            if ((++lineNo & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var t = new AsciiTokenizer(line);
            if (!t.Next(out var kw)) continue;
            if (kw.SequenceEqual("v"u8))
            {
                for (var k = 0; k < 3; k++)
                {
                    if (!t.Next(out var num) || !float.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                        throw new ModelLoadException($"OBJ の頂点を読めません（{lineNo} 行目）");
                    positions.Add(v);
                }
            }
            else if (kw.SequenceEqual("f"u8))
            {
                face.Clear();
                var vertexCount = positions.Count / 3;
                while (t.Next(out var tok))
                {
                    var slash = tok.IndexOf((byte)'/');
                    var vtok = slash < 0 ? tok : tok[..slash];
                    if (!int.TryParse(vtok, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vi) || vi == 0)
                        throw new ModelLoadException($"OBJ の面を読めません（{lineNo} 行目）");
                    // 1 始まり。負は後ろから
                    var index = vi > 0 ? vi - 1 : vertexCount + vi;
                    if (index < 0 || index >= vertexCount) throw new ModelLoadException($"OBJ の面が無い頂点を指しています（{lineNo} 行目）");
                    face.Add(index);
                }
                if (face.Count < 3) continue;
                if (!groups.TryGetValue(current, out var list))
                {
                    list = [];
                    groups[current] = list;
                    order.Add(current);
                }
                for (var k = 1; k + 1 < face.Count; k++)
                {
                    list.Add(face[0]);
                    list.Add(face[k]);
                    list.Add(face[k + 1]);
                    triangles++;
                }
                if (triangles > ModelLimits.MaxTriangles) throw ModelLimits.TooLarge(triangles);
            }
            else if (kw.SequenceEqual("usemtl"u8))
            {
                current = Encoding.UTF8.GetString(t.RestOfLine()).Trim();
            }
            else if (kw.SequenceEqual("mtllib"u8) && readMaterialFile is not null)
            {
                var file = Encoding.UTF8.GetString(t.RestOfLine()).Trim();
                if (file.Length > 0 && readMaterialFile(file) is { } mtl) ReadMaterials(mtl, materials);
            }
        }
        ModelLimits.Check(triangles);
        if (triangles == 0) throw new ModelLoadException("OBJ に面がありません");

        var all = positions.ToArray();
        var parts = new List<ModelPart>();
        foreach (var key in order)
        {
            var list = groups[key];
            ModelColor? color = materials.TryGetValue(key, out var c) ? c : null;
            // 部品ごとに使う頂点だけを持つ（溶接は RenderMeshBuilder）
            parts.Add(Compact(key.Length == 0 ? name : key, all, list, color));
        }
        return new RawModel(parts, ModelFormat.Obj, UpAxis.Y, unitsAssumed: true);
    }

    private static ModelPart Compact(string name, float[] all, List<int> tri, ModelColor? color)
    {
        var remap = new Dictionary<int, int>();
        var pos = new List<float>();
        var idx = new int[tri.Count];
        for (var i = 0; i < tri.Count; i++)
        {
            var v = tri[i];
            if (!remap.TryGetValue(v, out var n))
            {
                n = remap.Count;
                remap[v] = n;
                pos.Add(all[v * 3]);
                pos.Add(all[v * 3 + 1]);
                pos.Add(all[v * 3 + 2]);
            }
            idx[i] = n;
        }
        return new ModelPart(name, pos.ToArray(), idx, color);
    }

    private static void ReadMaterials(byte[] data, Dictionary<string, ModelColor> materials)
    {
        var text = Encoding.UTF8.GetString(data);
        string? current = null;
        var textured = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("newmtl", StringComparison.Ordinal))
            {
                current = line.Length > 6 ? line[6..].Trim() : string.Empty;
            }
            else if (current is not null && line.StartsWith("Kd ", StringComparison.Ordinal))
            {
                var p = line[3..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3
                    && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
                    && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
                    && float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                    materials[current] = new ModelColor(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
            }
            else if (current is not null && line.StartsWith("map_Kd", StringComparison.Ordinal))
            {
                textured.Add(current);
            }
        }
        foreach (var name in textured) materials.Remove(name);
    }
}
