namespace FileDock.Model3D.IO;

/// <summary>読み込めなかった理由（Message は利用者に見せる一行の日本語）。</summary>
public sealed class ModelLoadException : Exception
{
    public ModelLoadException(string message) : base(message)
    {
    }

    public ModelLoadException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>読み込みの進み具合。Fraction は 0〜1（分からなければ null）。</summary>
public readonly record struct ModelLoadProgress(string Stage, double? Fraction = null);

/// <summary>読み込みの上限。</summary>
public static class ModelLimits
{
    /// <summary>これを超える三角形のモデルは読まない（メモリと時間がかかりすぎる）。</summary>
    public const long MaxTriangles = 20_000_000;

    public static ModelLoadException TooLarge(long triangles)
        => new($"三角形が多すぎるため表示しません（{triangles:N0} 個。上限 {MaxTriangles:N0} 個）");

    public static void Check(long triangles)
    {
        if (triangles > MaxTriangles) throw TooLarge(triangles);
    }
}
