using System.Numerics;

namespace FileDock.Model3D.Geometry;

/// <summary>読み込んだファイルの形式。</summary>
public enum ModelFormat
{
    Stl,
    Obj,
    ThreeMf,
    /// <summary>STEP・IGES を変換プログラム（fd-step2mesh.exe）で三角形にしたもの。</summary>
    Step,
    /// <summary>変換プログラムの出力（.fdmesh）を直接開いたもの。</summary>
    FdMesh,
}

/// <summary>上の軸。STL・3MF・STEP は Z、OBJ は Y が多い。</summary>
public enum UpAxis
{
    Z,
    Y,
}

/// <summary>部品の色（0〜1）。</summary>
public readonly record struct ModelColor(float R, float G, float B, float A = 1f)
{
    /// <summary>色の無い部品の色（落ち着いた灰青）。</summary>
    public static readonly ModelColor Default = new(0.56f, 0.62f, 0.70f);

    public static ModelColor FromBytes(byte r, byte g, byte b, byte a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);

    /// <summary>"#RRGGBB" か "#RRGGBBAA"。読めなければ null。</summary>
    public static ModelColor? ParseHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().TrimStart('#');
        if (s.Length is not (6 or 8)) return null;
        if (!uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var v)) return null;
        if (s.Length == 6) v = (v << 8) | 0xFF;
        return FromBytes((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}

/// <summary>
/// 読み込んだままの部品: 頂点の位置と三角形の番号。法線は持たない（RenderMeshBuilder が溶接して折れ角で作り直す）。
/// </summary>
public sealed class ModelPart
{
    public ModelPart(string name, float[] positions, int[] indices, ModelColor? color)
    {
        if (positions.Length % 3 != 0) throw new ArgumentException("positions は x,y,z の並び", nameof(positions));
        if (indices.Length % 3 != 0) throw new ArgumentException("indices は 3 つずつ", nameof(indices));
        Name = name;
        Positions = positions;
        Indices = indices;
        Color = color;
    }

    public string Name { get; }

    /// <summary>x,y,z の並び（mm。STL のように単位の無いものは mm とみなす）。</summary>
    public float[] Positions { get; }

    /// <summary>三角形ごとに 3 つの頂点番号。</summary>
    public int[] Indices { get; }

    public ModelColor? Color { get; }

    public int VertexCount => Positions.Length / 3;

    public int TriangleCount => Indices.Length / 3;
}

/// <summary>軸に沿った外形の箱。</summary>
public readonly record struct BoundingBox(Vector3 Min, Vector3 Max)
{
    public static readonly BoundingBox Empty = new(new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X;

    public Vector3 Size => IsEmpty ? Vector3.Zero : Max - Min;

    public Vector3 Center => IsEmpty ? Vector3.Zero : (Min + Max) * 0.5f;

    public float Radius => IsEmpty ? 1f : MathF.Max(Size.Length() * 0.5f, 1e-6f);

    public BoundingBox Include(Vector3 p) => new(Vector3.Min(Min, p), Vector3.Max(Max, p));

    public BoundingBox Union(BoundingBox other) => other.IsEmpty ? this : IsEmpty ? other : new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));
}

/// <summary>読み込んだモデル（部品の集まり）。</summary>
public sealed class RawModel
{
    public RawModel(IReadOnlyList<ModelPart> parts, ModelFormat format, UpAxis defaultUp, bool unitsAssumed)
    {
        Parts = parts;
        Format = format;
        DefaultUp = defaultUp;
        UnitsAssumed = unitsAssumed;
    }

    public IReadOnlyList<ModelPart> Parts { get; }

    public ModelFormat Format { get; }

    public UpAxis DefaultUp { get; }

    /// <summary>単位をファイルが持たず mm とみなした（STL・OBJ）。</summary>
    public bool UnitsAssumed { get; }

    public long TriangleCount => Parts.Sum(p => (long)p.TriangleCount);
}
