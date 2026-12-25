using System.Globalization;
using System.Text;
using FileDock.Model3D.Drawing;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Tests;

public class DxfReaderTests
{
    static DxfReaderTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>「コード 値」を空白で区切った行の並びを、DXF の 2 行ずつの形にする。</summary>
    private static string Tags(string pairs)
    {
        var sb = new StringBuilder();
        foreach (var line in pairs.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = line.IndexOf(' ');
            sb.Append(space < 0 ? line : line[..space]).Append("\r\n").Append(space < 0 ? string.Empty : line[(space + 1)..]).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Document(string entities, string before = "") =>
        Tags(before + "\n0 SECTION\n2 ENTITIES\n" + entities + "\n0 ENDSEC\n0 EOF");

    private static DrawingModel Read(string text, Encoding? encoding = null) =>
        DxfReader.Read(new MemoryStream((encoding ?? Encoding.UTF8).GetBytes(text)), CancellationToken.None);

    private static void AssertBounds(DrawingBounds b, double minX, double minY, double maxX, double maxY)
    {
        Assert.Equal(minX, b.MinX, 3);
        Assert.Equal(minY, b.MinY, 3);
        Assert.Equal(maxX, b.MaxX, 3);
        Assert.Equal(maxY, b.MaxY, 3);
    }

    [Fact]
    public void Line_and_unit()
    {
        var d = Read(Document("0 LINE\n8 0\n10 1\n20 2\n11 4\n21 6", "0 SECTION\n2 HEADER\n9 $INSUNITS\n70 4\n0 ENDSEC"));
        AssertBounds(d.ShapeBounds, 1, 2, 4, 6);
        Assert.Equal("mm", d.Unit);
        Assert.Equal(1, d.EntityCount);
        Assert.True(Assert.Single(d.Strokes).Style.Color.IsForeground);
    }

    [Fact]
    public void Arc_bounds_follow_the_curve_not_the_control_points()
    {
        AssertBounds(Read(Document("0 CIRCLE\n10 5\n20 5\n40 3")).ShapeBounds, 2, 2, 8, 8);
        // 0〜90° の円弧
        AssertBounds(Read(Document("0 ARC\n10 0\n20 0\n40 10\n50 0\n51 90")).ShapeBounds, 0, 0, 10, 10);
        // 350〜10°（0° をまたぐ）
        var b = Read(Document("0 ARC\n10 0\n20 0\n40 10\n50 350\n51 10")).ShapeBounds;
        Assert.Equal(10, b.MaxX, 3);
        Assert.Equal(10 * Math.Cos(Math.PI / 18), b.MinX, 3);
    }

    [Fact]
    public void Polyline_bulge_is_an_arc()
    {
        // 膨らみ 1 = 半円。(0,0) → (10,0) を左回りなので下へ出る
        AssertBounds(Read(Document("0 LWPOLYLINE\n90 2\n70 0\n10 0\n20 0\n42 1\n10 10\n20 0")).ShapeBounds, 0, -5, 10, 0);
        // 古い形式（POLYLINE・VERTEX・SEQEND）も同じ
        AssertBounds(Read(Document("0 POLYLINE\n66 1\n70 0\n0 VERTEX\n10 0\n20 0\n42 1\n0 VERTEX\n10 10\n20 0\n0 SEQEND")).ShapeBounds, 0, -5, 10, 0);
    }

    [Fact]
    public void Ellipse_and_spline()
    {
        AssertBounds(Read(Document("0 ELLIPSE\n10 0\n20 0\n11 10\n21 0\n40 0.5\n41 0\n42 6.283185307179586")).ShapeBounds, -10, -5, 10, 5);
        // 3 次のベジエ 1 本と同じ B スプライン。t = 0.5 の高さは 0.75 × 10
        var spline = Read(Document("0 SPLINE\n70 8\n71 3\n72 8\n73 4\n40 0\n40 0\n40 0\n40 0\n40 1\n40 1\n40 1\n40 1\n10 0\n20 0\n10 0\n20 10\n10 10\n20 10\n10 10\n20 0"));
        AssertBounds(spline.ShapeBounds, 0, 0, 10, 7.5);
    }

    [Fact]
    public void Downward_extrusion_mirrors_x()
    {
        AssertBounds(Read(Document("0 CIRCLE\n10 5\n20 5\n40 1\n210 0\n220 0\n230 -1")).ShapeBounds, -6, 4, -4, 6);
    }

    private const string Block = "0 SECTION\n2 BLOCKS\n0 BLOCK\n2 B\n10 1\n20 0\n0 LINE\n8 0\n62 0\n10 1\n20 0\n11 3\n21 0\n0 ENDBLK\n0 ENDSEC";

    [Fact]
    public void Block_is_placed_scaled_rotated_and_takes_the_insert_color()
    {
        var d = Read(Document("0 INSERT\n8 0\n62 1\n2 B\n10 100\n20 50\n41 2\n42 2\n50 90", Block));
        // 基準点 (1,0) が (100,50) に来て、長さ 2 の線が 2 倍・上向き
        AssertBounds(d.ShapeBounds, 100, 50, 100, 54);
        Assert.Equal(0xFF0000, Assert.Single(d.Strokes).Style.Color.Rgb);
    }

    [Fact]
    public void Block_that_contains_itself_does_not_loop()
    {
        var self = "0 SECTION\n2 BLOCKS\n0 BLOCK\n2 S\n10 0\n20 0\n0 LINE\n10 0\n20 0\n11 1\n21 0\n0 INSERT\n2 S\n10 1\n20 0\n0 ENDBLK\n0 ENDSEC";
        Assert.False(Read(Document("0 INSERT\n2 S\n10 0\n20 0", self)).ShapeBounds.IsEmpty);
    }

    [Fact]
    public void Attribute_of_an_insert_is_already_in_place_and_hidden_layers_hide_it()
    {
        const string insert = "0 INSERT\n8 L\n66 1\n2 B\n10 100\n20 50\n0 ATTRIB\n8 0\n10 7\n20 8\n40 2\n1 X1\n2 TAG\n70 0\n0 SEQEND";
        var text = Assert.Single(Read(Document(insert, Block)).Texts);
        Assert.Equal("X1", text.Text);
        Assert.Equal(7, text.Transform.E, 3);
        Assert.Equal(8, text.Transform.F, 3);
        // 画層が非表示（色が負）なら、ブロックの中身も文字も出さない
        var off = Read(Document(insert, "0 SECTION\n2 TABLES\n0 TABLE\n2 LAYER\n0 LAYER\n2 L\n70 0\n62 -3\n0 ENDTAB\n0 ENDSEC\n" + Block));
        Assert.Empty(off.Texts);
        Assert.True(off.Bounds.IsEmpty);
    }

    [Fact]
    public void Layer_color_and_linetype_and_true_color()
    {
        var tables = "0 SECTION\n2 TABLES\n0 TABLE\n2 LTYPE\n0 LTYPE\n2 DASHED\n70 0\n73 2\n40 3\n49 2\n49 -1\n0 ENDTAB\n0 TABLE\n2 LAYER\n0 LAYER\n2 L\n70 0\n62 5\n6 DASHED\n0 ENDTAB\n0 ENDSEC";
        var d = Read(Document("0 LINE\n8 L\n10 0\n20 0\n11 1\n21 0\n0 LINE\n8 L\n420 1193046\n6 CONTINUOUS\n10 0\n20 1\n11 1\n21 1", tables));
        Assert.Equal(2, d.Strokes.Count);
        var layer = d.Strokes.Select(s => s.Style).Single(k => k.Dash.Count > 0);
        Assert.Equal(0x0000FF, layer.Color.Rgb);
        Assert.Equal([2, -1], layer.Dash);
        Assert.Equal(0x123456, d.Strokes.Select(s => s.Style).Single(k => k.Dash.Count == 0).Color.Rgb);
    }

    [Fact]
    public void Text_codes_and_shift_jis()
    {
        var header = "0 SECTION\n2 HEADER\n9 $ACADVER\n1 AC1015\n9 $DWGCODEPAGE\n3 ANSI_932\n0 ENDSEC";
        var d = Read(Document("0 TEXT\n10 0\n20 0\n40 2\n1 板 %%c5 45%%d %%p0.1", header), Encoding.GetEncoding(932));
        Assert.Equal("板 Ø5 45° ±0.1", Assert.Single(d.Texts).Text);
        var m = Read(Document("0 MTEXT\n10 0\n20 0\n40 2\n41 50\n71 1\n1 {\\fArial|b0;A}\\P\\pqc;\\C1;\\U+677FB"));
        Assert.Equal("A\n板B", Assert.Single(m.Texts).Text.Replace("\r\n", "\n"));
        Assert.Equal(TextHAlign.Center, m.Texts[0].LineAlign);
    }

    [Fact]
    public void Mirrored_mtext_without_direction_still_runs_along_world_x()
    {
        var t = Assert.Single(Read(Document("0 MTEXT\n10 3\n20 4\n40 2\n71 1\n1 A\n210 0\n220 0\n230 -1")).Texts).Transform;
        Assert.Equal((1, -1, 3, 4), (Math.Round(t.A, 6), Math.Round(t.D, 6), Math.Round(t.E, 6), Math.Round(t.F, 6)));
    }

    [Fact]
    public void Hatch_with_polyline_and_ellipse_edges()
    {
        var solid = Read(Document("0 HATCH\n10 0\n20 0\n30 0\n2 SOLID\n70 1\n71 0\n91 1\n92 3\n72 0\n73 1\n93 4\n10 0\n20 0\n10 10\n20 0\n10 10\n20 5\n10 0\n20 5\n97 0\n75 0\n76 1\n98 0"));
        AssertBounds(solid.ShapeBounds, 0, 0, 10, 5);
        Assert.False(Assert.Single(solid.Fills).Translucent);
        // 楕円の辺の角度は実際の角度: 長径 10・比 0.2 で、45° の点は (x, x)
        var edge = Read(Document("0 HATCH\n10 0\n20 0\n30 0\n2 ANSI31\n70 0\n71 0\n91 1\n92 1\n93 1\n72 3\n10 0\n20 0\n11 10\n21 0\n40 0.2\n50 0\n51 45\n73 1\n97 0\n75 0\n76 1"));
        Assert.True(Assert.Single(edge.Fills).Translucent);
        var end = edge.Fills[0].Path.Points[^1];
        Assert.Equal(end.X, end.Y, 3);
        Assert.Equal(10 / Math.Sqrt(26), end.X, 3);
    }

    [Fact]
    public void Multileader_has_line_arrow_and_text()
    {
        var d = Read(Document("0 MULTILEADER\n8 0\n300 CONTEXT_DATA{\n40 1\n10 20\n20 10\n41 2\n140 1\n304 NOTE\n11 0\n21 0\n31 1\n12 22\n22 11\n13 1\n23 0\n42 0\n171 1\n290 1\n"
                              + "302 LEADER{\n290 1\n291 1\n10 18\n20 10\n11 1\n21 0\n90 0\n40 2\n304 LEADER_LINE{\n10 0\n20 0\n91 0\n305 }\n303 }\n301 }"));
        Assert.Equal("NOTE", Assert.Single(d.Texts).Text);
        Assert.Equal(22, d.Texts[0].Transform.E, 3);
        AssertBounds(d.ShapeBounds, 0, 0, 20, 10);
        Assert.Single(d.Fills);
        Assert.Empty(d.Skipped);
    }

    [Fact]
    public void Unsupported_entities_are_counted_and_dimension_points_are_hidden()
    {
        var d = Read(Document("0 3DSOLID\n8 0\n0 3DSOLID\n8 0\n0 LINE\n8 DEFPOINTS\n10 0\n20 0\n11 1\n21 1"));
        Assert.Equal(2, d.Skipped["3DSOLID"]);
        Assert.True(d.Bounds.IsEmpty);
    }

    [Fact]
    public void Paper_space_is_shown_only_when_the_model_space_is_empty()
    {
        const string paper = "0 LINE\n67 1\n10 0\n20 0\n11 100\n21 100";
        AssertBounds(Read(Document(paper)).ShapeBounds, 0, 0, 100, 100);
        AssertBounds(Read(Document(paper + "\n0 LINE\n10 1\n20 1\n11 2\n21 2")).ShapeBounds, 1, 1, 2, 2);
    }

    [Fact]
    public void Binary_dxf()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("AutoCAD Binary DXF\r\n\u001a\0"u8);
            void Text(short code, string value) { w.Write(code); w.Write(Encoding.ASCII.GetBytes(value)); w.Write((byte)0); }
            void Number(short code, double value) { w.Write(code); w.Write(value); }
            Text(0, "SECTION"); Text(2, "ENTITIES"); Text(0, "CIRCLE"); Text(8, "0");
            Number(10, 5); Number(20, 6); Number(40, 2);
            Text(0, "ENDSEC"); Text(0, "EOF");
        }
        ms.Position = 0;
        AssertBounds(DxfReader.Read(ms, CancellationToken.None).ShapeBounds, 3, 4, 7, 8);
    }

    [Theory]
    [InlineData("hello\nworld\n")]
    [InlineData("PK\u0003\u0004\n\0\0")]
    public void Not_a_dxf_is_an_error(string text) => Assert.Throws<ModelLoadException>(() => Read(text));

    [Fact]
    public void A_file_cut_off_in_the_middle_shows_what_was_read()
    {
        var text = Document("0 CIRCLE\n10 0\n20 0\n40 1\n0 CIRCLE\n10 9\n20 0\n40 1");
        var before = text[..text.LastIndexOf("CIRCLE", StringComparison.Ordinal)] + "CIRCLE\r\n";
        foreach (var d in new[] { Read(before + "xx\r\n1\r\n"), Read(before) })
        {
            Assert.True(d.Damaged);
            AssertBounds(d.ShapeBounds, -1, -1, 1, 1);
        }
        Assert.False(Read(text).Damaged);
    }

    [Fact]
    public void Nested_blocks_that_draw_nothing_still_end()
    {
        // 10 個ずつ 12 段（10^11 個分）。最後の段は描かない図形だけ
        var blocks = new StringBuilder("0 SECTION\n2 BLOCKS\n0 BLOCK\n2 B0\n10 0\n20 0\n0 3DSOLID\n8 0\n0 ENDBLK");
        for (var i = 1; i < 12; i++)
        {
            blocks.Append(CultureInfo.InvariantCulture, $"\n0 BLOCK\n2 B{i}\n10 0\n20 0");
            for (var j = 0; j < 10; j++) blocks.Append(CultureInfo.InvariantCulture, $"\n0 INSERT\n2 B{i - 1}\n10 {j}\n20 0");
            blocks.Append("\n0 ENDBLK");
        }
        Assert.True(Read(Document("0 INSERT\n2 B11\n10 0\n20 0", blocks + "\n0 ENDSEC")).Truncated);
    }

    [Fact]
    public void Broken_numbers_do_not_break_the_rest()
    {
        var d = Read(Document("0 LINE\n10 abc\n20 0\n11 1e400\n21 0\n0 CIRCLE\n10 0\n20 0\n40 1"));
        Assert.True(double.IsFinite(d.ShapeBounds.Width));
        AssertBounds(d.ShapeBounds, -1, -1, 1, 1);
    }
}

public class DrawingSceneTests
{
    [Fact]
    public void Dash_pattern_starts_with_a_line_and_alternates()
    {
        Assert.Equal([4, 2], DrawingScene.Dashes([2, -1], 0.5));
        Assert.Equal([0, 2, 4, 0], DrawingScene.Dashes([-1, 2], 0.5));
        // 点（長さ 0）は線の太さ 1 つ分、続いた線はまとめる
        Assert.Equal([5, 2, 1, 2], DrawingScene.Dashes([1, 1.5, -1, 0, -1], 0.5));
    }

    [Fact]
    public void Zoom_keeps_the_point_under_the_cursor()
    {
        var view = new DrawingView(new Point2(10, 20), 2);
        var zoomed = view.ZoomAt(3, 30, 40, 400, 300);
        static (double, double) At(DrawingView v, double x, double y) => (Math.Round(v.Center.X + (x - 200) / v.Scale, 9), Math.Round(v.Center.Y + (150 - y) / v.Scale, 9));
        Assert.Equal(At(view, 30, 40), At(zoomed, 30, 40));
        Assert.Equal(6, zoomed.Scale);
    }

    [Fact]
    public void Pale_colors_are_darkened_only_on_a_light_background()
    {
        var yellow = new DrawingColor(0xFFFF00);
        Assert.NotEqual(System.Windows.Media.Color.FromRgb(255, 255, 0), DrawingPalette.Light.Resolve(yellow));
        Assert.Equal(System.Windows.Media.Color.FromRgb(255, 255, 0), DrawingPalette.Dark.Resolve(yellow));
        Assert.Equal(DrawingPalette.Dark.Foreground, DrawingPalette.Dark.Resolve(DrawingColor.Foreground));
    }
}
