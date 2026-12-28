using System.Globalization;
using System.IO;
using System.Text;

namespace FileDock.Model3D.Acis;

/// <summary>STEP（ISO 10303-21、AP214）の文字のファイルを、実体を 1 つずつ足しながら書く。</summary>
internal sealed class StepText : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly StringBuilder _line = new();
    private int _last;

    public StepText(Stream stream)
    {
        _writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" };
        _writer.WriteLine("ISO-10303-21;");
        _writer.WriteLine("HEADER;");
        _writer.WriteLine("FILE_DESCRIPTION((''),'2;1');");
        _writer.WriteLine("FILE_NAME('','',(''),(''),'','FileDock','');");
        _writer.WriteLine("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));");
        _writer.WriteLine("ENDSEC;");
        _writer.WriteLine("DATA;");
    }

    /// <summary>実体を 1 つ足して番号を返す。</summary>
    public int Add(string entity)
    {
        _writer.Write('#');
        _writer.Write(++_last);
        _writer.Write('=');
        _writer.Write(entity);
        _writer.WriteLine(';');
        return _last;
    }

    public int Point(Vec3 p) => Triple("CARTESIAN_POINT", p);

    public int Direction(Vec3 d) => Triple("DIRECTION", d.Unit());

    /// <summary>原点・軸（z）・基準の向き（x）。x は z に直交するように直す。</summary>
    public int Axis(Vec3 origin, Vec3 z, Vec3 x)
    {
        z = z.Unit();
        var fixedX = x - z * x.Dot(z);
        fixedX = fixedX.Length > 1e-9 * Math.Max(1e-300, x.Length) ? fixedX.Unit() : z.AnyPerpendicular();
        return Add($"AXIS2_PLACEMENT_3D('',#{Point(origin)},#{Direction(z)},#{Direction(fixedX)})");
    }

    private int Triple(string type, Vec3 v)
    {
        _line.Clear();
        _line.Append(type).Append("('',(");
        Number(_line, v.X);
        _line.Append(',');
        Number(_line, v.Y);
        _line.Append(',');
        Number(_line, v.Z);
        _line.Append("))");
        return Add(_line.ToString());
    }

    /// <summary>STEP の実数は小数点が必ず要る（1. や 2.5E-05）。</summary>
    public static void Number(StringBuilder sb, double value)
    {
        if (!double.IsFinite(value)) value = 0;
        var s = value.ToString("R", CultureInfo.InvariantCulture);
        if (s.Contains('.'))
        {
            sb.Append(s);
            return;
        }
        var e = s.IndexOf('E');
        if (e < 0) sb.Append(s).Append('.');
        else sb.Append(s, 0, e).Append('.').Append(s, e, s.Length - e);
    }

    public static string Number(double value)
    {
        var sb = new StringBuilder();
        Number(sb, value);
        return sb.ToString();
    }

    public static string List(IEnumerable<int> ids)
    {
        var sb = new StringBuilder("(");
        foreach (var id in ids)
        {
            if (sb.Length > 1) sb.Append(',');
            sb.Append('#').Append(id);
        }
        return sb.Append(')').ToString();
    }

    /// <summary>文字列。英数字のほかは \X2\（UTF-16 の 16 進）\X0\ で書く。</summary>
    public static string Text(string? value)
    {
        var sb = new StringBuilder("'");
        var wide = false;
        foreach (var c in value ?? string.Empty)
        {
            var plain = c is >= ' ' and <= '~';
            if (plain == wide)
            {
                sb.Append(plain ? "\\X0\\" : "\\X2\\");
                wide = !plain;
            }
            if (!plain) sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            else if (c == '\'') sb.Append("''");
            else if (c == '\\') sb.Append("\\\\");
            else sb.Append(c);
        }
        if (wide) sb.Append("\\X0\\");
        return sb.Append('\'').ToString();
    }

    public void Dispose()
    {
        _writer.WriteLine("ENDSEC;");
        _writer.WriteLine("END-ISO-10303-21;");
        _writer.Dispose();
    }
}
