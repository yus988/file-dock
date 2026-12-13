using System.Numerics;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.Rendering;

/// <summary>決まった向き（キー 1 前・3 右・7 上・0 等角）。</summary>
public enum ViewPreset
{
    Front,
    Right,
    Top,
    Isometric,
}

/// <summary>
/// ターンテーブル型のカメラ（上の軸を保つ）。方位角・仰角は度。注視点からの向きは
/// 「水平の向き h = cos(方位) * 右 + sin(方位) * 奥」と上の軸で決める（方位 -90° で手前＝正面、0° で右、仰角 90° で真上）。
/// 平行投影の見える高さは、注視点での透視の高さと同じ（切り替えても大きさが変わらない）。
/// </summary>
public readonly record struct CameraState(
    Vector3 Target,
    float Distance,
    float Azimuth,
    float Elevation,
    UpAxis Up,
    bool Perspective,
    float FieldOfViewDegrees = 30f)
{
    public const float IsoElevation = 35.26439f;

    public static CameraState Default(UpAxis up) => new(Vector3.Zero, 10f, -45f, IsoElevation, up, true);

    /// <summary>上の軸に合わせた右・奥・上の向き（右手系）。Z 上なら X・Y・Z、Y 上なら X・-Z・Y。</summary>
    public (Vector3 Right, Vector3 Forward, Vector3 Upward) WorldBasis => Up == UpAxis.Z
        ? (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ)
        : (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY);

    /// <summary>カメラの右・上・後ろ（注視点からカメラへの向き）。</summary>
    public (Vector3 Right, Vector3 Up, Vector3 Back) Basis
    {
        get
        {
            var (r, f, u) = WorldBasis;
            var az = Azimuth * MathF.PI / 180f;
            var el = Elevation * MathF.PI / 180f;
            var h = MathF.Cos(az) * r + MathF.Sin(az) * f;
            var back = MathF.Cos(el) * h + MathF.Sin(el) * u;
            var right = -MathF.Sin(az) * r + MathF.Cos(az) * f;
            var up = Vector3.Cross(back, right);
            return (right, up, back);
        }
    }

    public Vector3 Eye => Target + Basis.Back * Distance;

    /// <summary>注視点での見える高さの半分。</summary>
    public float HalfHeightAtTarget => Distance * MathF.Tan(FieldOfViewDegrees * MathF.PI / 360f);

    /// <summary>全体が収まるように注視点と距離を決める（向きは保つ）。</summary>
    public CameraState Fit(BoundingBox bounds, double aspect)
    {
        if (bounds.IsEmpty) return this;
        var (right, up, back) = Basis;
        var center = bounds.Center;
        // 箱の 8 つの角を、カメラの向きで見た広がり
        float ex = 0, ey = 0, ez = 0;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? bounds.Min.X : bounds.Max.X, (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z) - center;
            ex = MathF.Max(ex, MathF.Abs(Vector3.Dot(corner, right)));
            ey = MathF.Max(ey, MathF.Abs(Vector3.Dot(corner, up)));
            ez = MathF.Max(ez, MathF.Abs(Vector3.Dot(corner, back)));
        }
        var tanV = MathF.Tan(FieldOfViewDegrees * MathF.PI / 360f);
        var tanH = tanV * (float)Math.Max(aspect, 1e-3);
        // 注視点の面で縦横とも収まる距離。透視は手前に出る分（奥行きの半分）だけ離す
        var distance = MathF.Max(ey / tanV, ex / tanH) * 1.08f;
        if (Perspective) distance = MathF.Max(distance, 1e-6f) + ez;
        distance = MathF.Max(distance, bounds.Radius * 0.05f);
        return this with { Target = center, Distance = distance };
    }

    /// <summary>
    /// 頂点で全体が収まる距離を決める（注視点は外形の箱の中心。向きは保つ）。外形の箱で決めるより、丸い形がちょうどよく収まる。
    /// 透視は、どの頂点も視野の中に入る最小の距離（頂点の奥行きを考える）。
    /// </summary>
    public CameraState Fit(RenderMesh mesh, double aspect)
    {
        if (mesh.VertexCount == 0 || mesh.Bounds.IsEmpty) return Fit(mesh.Bounds, aspect);
        var (right, up, back) = Basis;
        var center = mesh.Bounds.Center;
        var tanV = MathF.Tan(FieldOfViewDegrees * MathF.PI / 360f) / 1.06f;
        var tanH = tanV * (float)Math.Max(aspect, 1e-3);
        var perspective = Perspective;
        var X = mesh.X;
        var Y = mesh.Y;
        var Z = mesh.Z;
        // 頂点が多ければ間引く（収める距離は少し違っても構わない）
        var step = Math.Max(1, mesh.VertexCount / 2_000_000);
        var distance = 0f;
        var nearMargin = mesh.Bounds.Radius * 0.1f;
        for (var i = 0; i < X.Length; i += step)
        {
            var p = new Vector3(X[i], Y[i], Z[i]) - center;
            var need = MathF.Max(MathF.Abs(Vector3.Dot(p, right)) / tanH, MathF.Abs(Vector3.Dot(p, up)) / tanV);
            if (perspective)
            {
                var z = Vector3.Dot(p, back);
                need = MathF.Max(need + z, z + nearMargin);
            }
            distance = MathF.Max(distance, need);
        }
        distance = MathF.Max(distance, mesh.Bounds.Radius * 0.05f);
        return this with { Target = center, Distance = distance };
    }

    public CameraState WithPreset(ViewPreset preset) => preset switch
    {
        ViewPreset.Front => this with { Azimuth = -90f, Elevation = 0f },
        ViewPreset.Right => this with { Azimuth = 0f, Elevation = 0f },
        ViewPreset.Top => this with { Azimuth = -90f, Elevation = 90f },
        _ => this with { Azimuth = -45f, Elevation = IsoElevation },
    };

    /// <summary>ドラッグで回す（画面のピクセル）。左右で方位、上下で仰角（±90° まで）。</summary>
    public CameraState Orbit(double dxPixels, double dyPixels, double degreesPerPixel = 0.4)
    {
        var az = Azimuth - (float)(dxPixels * degreesPerPixel);
        az = ((az + 180f) % 360f + 360f) % 360f - 180f;
        var el = Math.Clamp(Elevation + (float)(dyPixels * degreesPerPixel), -90f, 90f);
        return this with { Azimuth = az, Elevation = el };
    }

    /// <summary>ドラッグで平行に動かす（注視点の面の上で、カーソルに付いてくるように）。</summary>
    public CameraState Pan(double dxPixels, double dyPixels, double viewportHeight)
    {
        if (viewportHeight <= 0) return this;
        var (right, up, _) = Basis;
        var worldPerPixel = 2f * HalfHeightAtTarget / (float)viewportHeight;
        return this with { Target = Target - right * (float)(dxPixels * worldPerPixel) + up * (float)(dyPixels * worldPerPixel) };
    }

    /// <summary>
    /// 画面の点（ピクセル、左上原点）を中心に拡大縮小する。factor &lt; 1 で近づく。
    /// 注視点の面の上でその点が画面の同じ所に残るように、注視点を寄せる。
    /// </summary>
    public CameraState ZoomAt(double factor, double px, double py, double width, double height, float minDistance)
    {
        if (width <= 0 || height <= 0) return this;
        var f = (float)factor;
        var newDistance = MathF.Max(Distance * f, minDistance);
        f = newDistance / Distance;
        var p = PointOnTargetPlane(px, py, width, height);
        return this with { Target = p + (Target - p) * f, Distance = newDistance };
    }

    /// <summary>画面の点から、注視点を通りカメラに向いた面の上の点。</summary>
    public Vector3 PointOnTargetPlane(double px, double py, double width, double height)
    {
        var (right, up, _) = Basis;
        var worldPerPixel = 2f * HalfHeightAtTarget / (float)height;
        var dx = (float)(px - width / 2) * worldPerPixel;
        var dy = (float)(height / 2 - py) * worldPerPixel;
        return Target + right * dx + up * dy;
    }
}
