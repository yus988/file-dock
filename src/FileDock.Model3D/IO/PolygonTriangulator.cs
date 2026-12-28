namespace FileDock.Model3D.IO;

/// <summary>
/// 多角形を三角形に分ける。凸なら扇、凹んでいれば耳切り法（耳 = 切り取っても外へはみ出さない角）。
/// 立体の中の平らでない多角形は、平均の向きから見た平面の上で考える。
/// </summary>
/// <param name="vertices">x,y,z の並び。</param>
/// <param name="corners">角ごとの頂点の番号（扱う多角形の分は、範囲の中と確かめてあること）。</param>
internal sealed class PolygonTriangulator(double[] vertices, int[] corners)
{
    /// <summary>
    /// 耳を探す手間の合計の上限。角の多い凹んだ多角形は手間が角の数の 2〜3 乗になるので、わざと遅くしたファイルでは扇に切り替える。
    /// </summary>
    private const long MaxWork = 2_000_000_000;

    private double[] _x = [];
    private double[] _y = [];
    private int[] _next = [];
    private int[] _prev = [];
    private long _work;

    /// <summary>角 start から n 個の多角形を、n - 2 個の三角形（角の番号 3 つずつ、向きは元のまま）にする。</summary>
    public void Triangulate(int start, int n, Span<int> output, CancellationToken ct)
    {
        if (n == 3 || !Project(start, n) || IsConvex(n) || _work > MaxWork)
        {
            for (var k = 0; k < n - 2; k++) Emit(output, k, start, 0, k + 1, k + 2);
            return;
        }
        for (var i = 0; i < n; i++)
        {
            _next[i] = i + 1 == n ? 0 : i + 1;
            _prev[i] = i == 0 ? n - 1 : i - 1;
        }
        var left = n;
        var current = 0;
        var misses = 0;
        var made = 0;
        while (left > 3)
        {
            int p = _prev[current], q = _next[current];
            // 一周しても耳が無い（自分と交わっている多角形）なら、数だけは合わせてそのまま切る
            if (misses < left && _work <= MaxWork && !IsEar(p, current, q, left))
            {
                current = q;
                misses++;
                continue;
            }
            if ((made & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            Emit(output, made++, start, p, current, q);
            _next[p] = q;
            _prev[q] = p;
            left--;
            misses = 0;
            // 1 つ飛ばして進むと、1 か所から細い三角形が扇のように伸びるのを避けられる
            current = _next[q];
        }
        Emit(output, made, start, _prev[current], current, _next[current]);
    }

    private static void Emit(Span<int> output, int triangle, int start, int a, int b, int c)
    {
        output[triangle * 3] = start + a;
        output[triangle * 3 + 1] = start + b;
        output[triangle * 3 + 2] = start + c;
    }

    /// <summary>平均の向き（Newell の式）の、一番大きい軸をつぶして平面に写す。面が反時計回りになる向きにそろえる。</summary>
    private bool Project(int start, int n)
    {
        double nx = 0, ny = 0, nz = 0;
        var a = corners[start + n - 1] * 3;
        for (var i = 0; i < n; i++)
        {
            var b = corners[start + i] * 3;
            nx += (vertices[a + 1] - vertices[b + 1]) * (vertices[a + 2] + vertices[b + 2]);
            ny += (vertices[a + 2] - vertices[b + 2]) * (vertices[a] + vertices[b]);
            nz += (vertices[a] - vertices[b]) * (vertices[a + 1] + vertices[b + 1]);
            a = b;
        }
        double ax = Math.Abs(nx), ay = Math.Abs(ny), az = Math.Abs(nz);
        var max = Math.Max(ax, Math.Max(ay, az));
        if (!(max > 0) || !double.IsFinite(max)) return false;
        if (_x.Length < n)
        {
            var size = Math.Max(n, 16);
            _x = new double[size];
            _y = new double[size];
            _next = new int[size];
            _prev = new int[size];
        }
        var (u, v, sign) = max == az ? (0, 1, nz) : max == ax ? (1, 2, nx) : (2, 0, ny);
        if (sign < 0) (u, v) = (v, u);
        for (var i = 0; i < n; i++)
        {
            var c = corners[start + i] * 3;
            _x[i] = vertices[c + u];
            _y[i] = vertices[c + v];
        }
        return true;
    }

    private double Cross(int a, int b, int c) => (_x[b] - _x[a]) * (_y[c] - _y[a]) - (_y[b] - _y[a]) * (_x[c] - _x[a]);

    private bool IsConvex(int n)
    {
        for (var i = 0; i < n; i++)
        {
            if (Cross(i, (i + 1) % n, (i + 2) % n) < 0) return false;
        }
        return true;
    }

    private bool IsEar(int p, int c, int q, int left)
    {
        if (Cross(p, c, q) <= 0) return false;
        _work += left;
        for (var i = _next[q]; i != p; i = _next[i])
        {
            // 穴を 1 本の切れ目でつないだ多角形は、同じ位置の角を 2 度通る。その角は「中に入っている」と数えない
            if (Same(i, p) || Same(i, c) || Same(i, q)) continue;
            if (Cross(p, c, i) >= 0 && Cross(c, q, i) >= 0 && Cross(q, p, i) >= 0) return false;
        }
        return true;
    }

    private bool Same(int a, int b) => _x[a] == _x[b] && _y[a] == _y[b];
}
