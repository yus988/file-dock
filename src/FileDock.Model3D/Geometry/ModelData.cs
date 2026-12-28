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
    Fbx,
    Blend,
    /// <summary>Fusion（.f3d .f3z）と、その形のデータ（Autodesk ShapeManager・ACIS）。</summary>
    Fusion,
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
/// 材質に貼る画像。中身（PNG・JPEG・TGA など、ファイルそのままのバイト列）か、見つけたファイルのパスのどちらかを持つ。
/// 画素にするのは TextureDecoder（読めない画像は無いものとして材質の色で描く）。同じ画像は 1 つのインスタンスを使い回す。
/// </summary>
public sealed class ModelTexture
{
    public ModelTexture(string name, byte[]? data, string? filePath)
    {
        if (data is null && filePath is null) throw new ArgumentException("中身かパスのどちらかが要る");
        Name = name;
        Data = data;
        FilePath = filePath;
    }

    public string Name { get; }

    public byte[]? Data { get; }

    public string? FilePath { get; }
}

/// <summary>材質。画像があれば画像の色 × Color で描く（画像だけの材質は Color を白にする）。色は sRGB。</summary>
public sealed record ModelMaterial(string Name, ModelColor Color, ModelTexture? Texture = null);

/// <summary>
/// 読み込んだままの部品: 頂点の位置と三角形の番号。法線は無くてよい（RenderMeshBuilder が溶接して折れ角で作り直す）。
/// ゲーム・映像用の形式（FBX・Blender）は、角ごとの法線・貼る画像の位置と、三角形ごとの材質も持つ。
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

    /// <summary>角ごとの法線（x,y,z。長さは Indices の 3 倍）。無ければ折れ角で作る。長さ 0 の法線は面の向きで補う。</summary>
    public float[]? CornerNormals { get; init; }

    /// <summary>角ごとの画像の位置（u,v。長さは Indices の 2 倍）。左下が (0,0)、右上が (1,1)。外へ出たら繰り返す。</summary>
    public float[]? CornerTexCoords { get; init; }

    /// <summary>三角形ごとの Materials の番号（-1 は材質なし = Color）。null なら全部 Color。</summary>
    public int[]? TriangleMaterials { get; init; }

    public IReadOnlyList<ModelMaterial>? Materials { get; init; }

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

    /// <summary>表示していないもの・元と違って見えるところ（利用者に見せる一行ずつの日本語。無ければ空）。</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public long TriangleCount => Parts.Sum(p => (long)p.TriangleCount);
}
