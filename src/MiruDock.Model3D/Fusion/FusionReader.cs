using System.Globalization;
using System.IO;
using System.IO.Compression;
using MiruDock.Model3D.Acis;
using MiruDock.Model3D.Geometry;
using MiruDock.Model3D.IO;

namespace MiruDock.Model3D.Fusion;

/// <summary>
/// Fusion のファイル（.f3d）。zip の中に、部品（コンポーネント）ごとの形のデータ（ASM の .smbh）と、階層・置き場所・外観を書いた設計データがある。
/// 形は STEP に直して変換プログラムに渡し（WriteStep）、戻ってきた三角形を部品の置き場所へ並べて色を付ける（Assemble）。
/// </summary>
internal sealed class FusionReader
{
    // 設計データのクラス（Fusion の版が変わっても同じ GUID）
    private const string ComponentClass = "E03784ED";
    private const string OccurrenceClass = "CE2913AA";
    private const string ChildrenClass = "904F885E";
    private const string BodyClass = "D3937028";
    private const string BodyGroupClass = "CD57BC48";
    private const string ShapeClass = "74CA4562";

    private const long MaxEntrySize = 1L << 30;
    private const int MaxInstances = 200_000;

    /// <summary>並べるボディ: 形の名前（STEP の部品の名前と同じ）・置き場所・色・表示する名前。</summary>
    private sealed record Instance(string Shape, Placement Placement, ModelColor? Color, string Name);

    private readonly List<AcisStepBody> _bodies = [];
    private readonly List<Instance> _instances = [];
    private readonly HashSet<string> _notes = [];

    private FusionReader()
    {
    }

    public static bool IsSupported(string path) => Path.GetExtension(path).Equals(".f3d", StringComparison.OrdinalIgnoreCase);

    public static FusionReader Open(string path, CancellationToken ct = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw new ModelLoadException("Fusion のファイル（zip）を開けません", ex);
        }
        using (zip)
        {
            var reader = new FusionReader();
            reader.Load(zip, ct);
            if (reader._bodies.Count == 0) throw new ModelLoadException("Fusion のファイルに立体がありません");
            return reader;
        }
    }

    private void Load(ZipArchive zip, CancellationToken ct)
    {
        // 今の設計のフォルダ（FusionAssetName[Active]/）。アニメーション・展開図などは別のフォルダにある
        var designs = zip.Entries.Where(e => e.FullName.EndsWith("/Design1/BulkStream.dat", StringComparison.OrdinalIgnoreCase)).ToList();
        var main = designs.FirstOrDefault(e => e.FullName.Contains("[Active]", StringComparison.OrdinalIgnoreCase)) ?? designs.FirstOrDefault();
        var root = main is null ? string.Empty : main.FullName[..^"Design1/BulkStream.dat".Length];
        var shapes = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var colors = new Dictionary<string, ModelColor>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (ext is ".smb" or ".smbh") shapes[entry.Name] = entry;
            else if (ext == ".protein") ProteinColors.AddTo(colors, ReadEntry(entry));
        }
        FusionStreams? design = null;
        if (main is not null && zip.GetEntry(root + "Design1/MetaStream.dat") is { } meta)
        {
            try
            {
                design = FusionStreams.Parse(ReadEntry(meta), ReadEntry(main));
            }
            catch (ModelLoadException)
            {
                design = null;
            }
        }
        if (design is null || !LoadDesign(design, shapes, colors, ct))
        {
            // 設計データの形が知らないものなら、形だけを全部出す
            _instances.Clear();
            _bodies.Clear();
            _notes.Add("設計データを読めないため、部品の置き場所と色は反映していません");
            foreach (var (name, entry) in shapes)
            {
                if (name.EndsWith(".smbh", StringComparison.OrdinalIgnoreCase)) AddShape(entry, null);
            }
        }
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxEntrySize) throw new ModelLoadException("Fusion のファイルの中身が大きすぎます");
        var data = new byte[entry.Length];
        try
        {
            using var stream = entry.Open();
            stream.ReadExactly(data);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            throw new ModelLoadException("Fusion のファイルが壊れています", ex);
        }
        return data;
    }

    private sealed class Component
    {
        public string Name = string.Empty;
        public readonly List<(string Shape, long Key, ModelColor? Color, bool Visible)> Bodies = [];
        public readonly List<(long Occurrence, long Component)> Children = [];
    }

    private bool LoadDesign(FusionStreams design, Dictionary<string, ZipArchiveEntry> shapes, Dictionary<string, ModelColor> colors, CancellationToken ct)
    {
        string Full(string prefix) => design.FindClass(prefix) ?? prefix;
        string component = Full(ComponentClass), occurrence = Full(OccurrenceClass), children = Full(ChildrenClass),
            body = Full(BodyClass), group = Full(BodyGroupClass), shape = Full(ShapeClass);

        var components = new Dictionary<long, Component>();
        foreach (var id in design.EntitiesOf(component))
        {
            // 名前は、最後の文字列（その前は識別子）
            var strings = FusionStreams.WideStrings(design.DataOf(id));
            components[id] = new Component { Name = strings.Count > 0 ? strings[^1].Text : string.Empty };
        }
        // 部品 → 形のファイルと、その中のボディの目印 → ボディの実体
        foreach (var id in design.EntitiesOf(shape))
        {
            ct.ThrowIfCancellationRequested();
            var data = design.DataOf(id);
            var file = FusionStreams.WideStrings(data).Select(s => s.Text).LastOrDefault(s => s.StartsWith("BREP.", StringComparison.Ordinal));
            if (file is null || !shapes.TryGetValue(file, out var entry)) continue;
            var owner = design.References(id, group).SelectMany(g => design.References(g, component)).FirstOrDefault(-1);
            if (!components.TryGetValue(owner, out var target)) continue;
            var keys = AddShape(entry, null, instances: false);
            var map = design.KeyPairs(id, body);
            foreach (var (name, key) in keys)
            {
                var known = map.TryGetValue(key, out var bodyId);
                target.Bodies.Add((name, key, known ? ColorOf(design, bodyId, colors) : null, true));
            }
        }
        // 部品の中に置いた部品
        foreach (var id in design.EntitiesOf(children))
        {
            var owner = design.References(id, component).FirstOrDefault(-1);
            if (!components.TryGetValue(owner, out var target)) continue;
            foreach (var o in design.References(id, occurrence))
            {
                var part = design.References(o, component).FirstOrDefault(-1);
                if (components.ContainsKey(part)) target.Children.Add((o, part));
            }
        }
        // 一番上は、「rootInstance」と書いてある配置が指す部品。無ければ、どこにも置かれていない部品
        var placed = components.Values.SelectMany(c => c.Children).Select(c => c.Component).ToHashSet();
        var root = design.EntitiesOf(occurrence).Where(o => design.DataOf(o).IndexOf("rootInstance"u8) >= 0)
            .SelectMany(o => design.References(o, component)).FirstOrDefault(-1);
        var roots = root >= 0 ? [root] : components.Keys.Where(c => !placed.Contains(c)).ToList();
        foreach (var r in roots) Place(design, components, r, Placement.Identity, [], ct);
        return _instances.Count > 0;
    }

    private void Place(FusionStreams design, Dictionary<long, Component> components, long id, Placement placement, HashSet<long> path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!components.TryGetValue(id, out var component) || path.Count > 64 || !path.Add(id)) return;
        foreach (var body in component.Bodies)
        {
            if (!body.Visible) continue;
            if (_instances.Count >= MaxInstances) throw new ModelLoadException("部品の数が多すぎるため表示しません");
            _instances.Add(new Instance(body.Shape, placement, body.Color, component.Name));
        }
        foreach (var (occurrence, child) in component.Children)
            Place(design, components, child, placement.After(OccurrencePlacement(design, occurrence)), path, ct);
        path.Remove(id);
    }

    private static Placement OccurrencePlacement(FusionStreams design, long occurrence) => Placement.Identity;

    private static ModelColor? ColorOf(FusionStreams design, long body, Dictionary<string, ModelColor> colors)
    {
        // 後ろに書いてあるものほど優先（材質 → 外観の上書き）
        ModelColor? color = null;
        foreach (var (_, text) in FusionStreams.WideStrings(design.DataOf(body)))
        {
            if (colors.TryGetValue(text, out var found)) color = found;
        }
        return color;
    }

    /// <summary>形のファイルのボディを足す。戻り値は、形の名前とボディの目印。</summary>
    private List<(string Name, long Key)> AddShape(ZipArchiveEntry entry, ModelColor? color, bool instances = true)
    {
        var list = new List<(string, long)>();
        var file = AcisFile.Parse(ReadEntry(entry), millimeters: 10);
        var prefix = "s" + _bodies.Count.ToString(CultureInfo.InvariantCulture) + "_";
        foreach (var body in AcisStepWriter.Bodies(file))
        {
            var name = prefix + body.ToString(CultureInfo.InvariantCulture);
            _bodies.Add(new AcisStepBody(file, body, name));
            list.Add((name, AcisStepWriter.KeyOf(file, body)));
            if (instances) _instances.Add(new Instance(name, Placement.Identity, color, string.Empty));
        }
        return list;
    }

    /// <summary>形を STEP に書く（同じ部品を何度置いても 1 回だけ）。</summary>
    public void WriteStep(Stream stream, CancellationToken ct)
    {
        var result = AcisStepDocument.Write(stream, _bodies, ct);
        if (result.Faces == 0) throw new ModelLoadException("Fusion のファイルに面がありません");
        if (result.SkippedFaces > 0) _notes.Add($"読めない面が {result.SkippedFaces} 枚あります（形の一部が欠けています）");
    }

    /// <summary>変換した三角形を、部品の置き場所へ並べる。</summary>
    public RawModel Assemble(RawModel shapes, CancellationToken ct)
    {
        var byName = shapes.Parts.GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var bodyPlacements = _bodies.ToDictionary(b => b.Name, b => new AcisStepWriter(b.File, null!, ct).PlacementOf(b.Body), StringComparer.Ordinal);
        var parts = new List<ModelPart>();
        long triangles = 0;
        foreach (var instance in _instances)
        {
            ct.ThrowIfCancellationRequested();
            if (!byName.TryGetValue(instance.Shape, out var sources)) continue;
            var placement = instance.Placement.After(bodyPlacements[instance.Shape]);
            foreach (var source in sources)
            {
                triangles += source.TriangleCount;
                ModelLimits.Check(triangles);
                var positions = placement.IsIdentity ? source.Positions : Transform(source.Positions, placement);
                parts.Add(new ModelPart(instance.Name.Length > 0 ? instance.Name : source.Name, positions, source.Indices, source.Color ?? instance.Color));
            }
        }
        return new RawModel(parts, ModelFormat.Fusion, UpAxis.Z, unitsAssumed: false) { Notes = [.. _notes] };
    }

    private static float[] Transform(float[] source, Placement placement)
    {
        var result = new float[source.Length];
        for (var i = 0; i + 2 < source.Length; i += 3)
        {
            var p = placement.Apply(new Vec3(source[i], source[i + 1], source[i + 2]));
            result[i] = (float)p.X;
            result[i + 1] = (float)p.Y;
            result[i + 2] = (float)p.Z;
        }
        return result;
    }
}
