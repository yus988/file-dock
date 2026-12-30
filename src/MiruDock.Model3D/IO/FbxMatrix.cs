namespace MiruDock.Model3D.IO;

/// <summary>3 行 4 列の行列（倍精度、列ベクトルに左から掛ける）。FBX の仕様の式をそのままの順で書くために使う。</summary>
internal readonly record struct FbxMatrix(
    double M00, double M01, double M02, double X,
    double M10, double M11, double M12, double Y,
    double M20, double M21, double M22, double Z)
{
    public static readonly FbxMatrix Identity = Scale(1, 1, 1);

    public static FbxMatrix Translation(double x, double y, double z) => new(1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z);

    public static FbxMatrix Translation(in (double X, double Y, double Z) v) => Translation(v.X, v.Y, v.Z);

    public static FbxMatrix Scale(double x, double y, double z) => new(x, 0, 0, 0, 0, y, 0, 0, 0, 0, z, 0);

    public static FbxMatrix Scale(in (double X, double Y, double Z) v) => Scale(v.X, v.Y, v.Z);

    /// <summary>角度は度。order は FBX の番号（0 = XYZ: X の回転を最初に掛ける。1 = XZY、2 = YZX、3 = YXZ、4 = ZXY、5 = ZYX、6 = 球面 XYZ）。</summary>
    public static FbxMatrix Rotation(in (double X, double Y, double Z) degrees, int order = 0)
    {
        var (sx, cx) = Math.SinCos(degrees.X * Math.PI / 180);
        var (sy, cy) = Math.SinCos(degrees.Y * Math.PI / 180);
        var (sz, cz) = Math.SinCos(degrees.Z * Math.PI / 180);
        var x = new FbxMatrix(1, 0, 0, 0, 0, cx, -sx, 0, 0, sx, cx, 0);
        var y = new FbxMatrix(cy, 0, sy, 0, 0, 1, 0, 0, -sy, 0, cy, 0);
        var z = new FbxMatrix(cz, -sz, 0, 0, sz, cz, 0, 0, 0, 0, 1, 0);
        return order switch
        {
            1 => y * z * x,
            2 => x * z * y,
            3 => z * x * y,
            4 => y * x * z,
            5 => x * y * z,
            _ => z * y * x,
        };
    }

    public static FbxMatrix operator *(in FbxMatrix a, in FbxMatrix b) => new(
        a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20, a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
        a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22, a.M00 * b.X + a.M01 * b.Y + a.M02 * b.Z + a.X,
        a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20, a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
        a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22, a.M10 * b.X + a.M11 * b.Y + a.M12 * b.Z + a.Y,
        a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20, a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
        a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22, a.M20 * b.X + a.M21 * b.Y + a.M22 * b.Z + a.Z);

    /// <summary>平行移動を除いた部分。</summary>
    public FbxMatrix Linear => this with { X = 0, Y = 0, Z = 0 };

    /// <summary>回転だけの行列の逆（転置）。</summary>
    public FbxMatrix RotationInverse => new(M00, M10, M20, 0, M01, M11, M21, 0, M02, M12, M22, 0);

    public double Determinant
        => M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);

    public (double X, double Y, double Z) Apply(double x, double y, double z) => (
        M00 * x + M01 * y + M02 * z + X,
        M10 * x + M11 * y + M12 * z + Y,
        M20 * x + M21 * y + M22 * z + Z);

    /// <summary>
    /// 法線に掛ける行列（余因子行列 × 行列式の符号）。逆行列の転置と向きが同じで、つぶれた拡大縮小（行列式 0）でも計算できる。
    /// 鏡像の時も、面の外側を向いたままになる。
    /// </summary>
    public FbxMatrix NormalMatrix
    {
        get
        {
            var s = Determinant < 0 ? -1.0 : 1.0;
            return new FbxMatrix(
                s * (M11 * M22 - M12 * M21), s * (M12 * M20 - M10 * M22), s * (M10 * M21 - M11 * M20), 0,
                s * (M02 * M21 - M01 * M22), s * (M00 * M22 - M02 * M20), s * (M01 * M20 - M00 * M21), 0,
                s * (M01 * M12 - M02 * M11), s * (M02 * M10 - M00 * M12), s * (M00 * M11 - M01 * M10), 0);
        }
    }

    public bool IsFinite
        => double.IsFinite(M00 + M01 + M02 + X) && double.IsFinite(M10 + M11 + M12 + Y) && double.IsFinite(M20 + M21 + M22 + Z);
}
