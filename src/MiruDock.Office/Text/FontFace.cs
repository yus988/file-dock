using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace MiruDock.Office.Text;

/// <summary>
/// 書体 1 つ（太字・斜体まで決めた後）。値はすべて文字の大きさに対する割合。
/// 行の高さは Office と同じく OS/2 の表の usWin… から決めるので、WPF の値ではなくフォントの表を読む。
/// </summary>
internal sealed class FontFace
{
    private readonly IDictionary<int, ushort> _map;
    private readonly IDictionary<ushort, double> _advances;

    private FontFace(GlyphTypeface glyphs, string name)
    {
        Glyphs = glyphs;
        Name = name;
        _map = glyphs.CharacterToGlyphMap;
        _advances = glyphs.AdvanceWidths;
        // 太字の無い書体を太らせるとき、WPF は字の幅も広げるが、Office は広げない（PowerPoint の行の幅を測って確認）
        if (glyphs.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation)) _advances = new GlyphTypeface(glyphs.FontUri, glyphs.StyleSimulations & ~StyleSimulations.BoldSimulation).AdvanceWidths;
    }

    public GlyphTypeface Glyphs { get; }

    /// <summary>WPF での書体の名前（組めない文字を FormattedText に任せるときに使う）。</summary>
    public string Name { get; }

    /// <summary>usWinAscent・usWinDescent。</summary>
    public double Ascent { get; private set; }

    public double Descent { get; private set; }

    /// <summary>GDI の tmExternalLeading（hhea の行間のうち、win の高さに含まれていない分）。</summary>
    public double ExternalLeading { get; private set; }

    /// <summary>平均の字幅（xAvgCharWidth）。</summary>
    public double AverageWidth { get; private set; } = 0.5;

    /// <summary>日本語・中国語・韓国語の書体（OS/2 の ulCodePageRange）。</summary>
    public bool IsEastAsian { get; private set; }

    /// <summary>Wingdings などの記号の書体（文字の番号が U+F000 からにある）。</summary>
    public bool IsSymbol { get; private set; }

    /// <summary>
    /// 小さい字用の点の絵（EBDT）を持つ書体（MS ゴシックなど）。WPF はそれを使い、縮小した表示で字がつぶれるので、輪郭で描く。
    /// </summary>
    public bool HasBitmaps { get; private set; }

    public bool Bold => Glyphs.Weight.ToOpenTypeWeight() >= 600 || Glyphs.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation);

    public static FontFace? Create(FontFamily family, string name, bool bold, bool italic, FontWeight? weight = null, FontStretch? stretch = null)
    {
        var typeface = new Typeface(family, italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : weight ?? FontWeights.Normal, stretch ?? FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out var glyphs)) return null;
        var face = new FontFace(glyphs, name);
        face.ReadMetrics();
        return face;
    }

    /// <summary>文字の字形。無ければ false。</summary>
    public bool TryGetGlyph(int codePoint, out ushort glyph)
    {
        if (_map.TryGetValue(codePoint, out glyph) && glyph != 0) return true;
        if (IsSymbol && codePoint is > 0x20 and < 0x100 && _map.TryGetValue(0xF000 + codePoint, out glyph) && glyph != 0) return true;
        return codePoint is >= 0xF020 and < 0xF100 && _map.TryGetValue(codePoint - 0xF000, out glyph) && glyph != 0 && IsSymbol;
    }

    public double Advance(ushort glyph) => _advances[glyph];

    private void ReadMetrics()
    {
        Ascent = Glyphs.Baseline;
        Descent = Math.Max(0, Glyphs.Height - Glyphs.Baseline);
        IsSymbol = Glyphs.Symbol;
        try
        {
            ReadTables();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // WPF の値で代える
        }
        if (Ascent + Descent < 0.1) (Ascent, Descent) = (0.9, 0.3);
    }

    private void ReadTables()
    {
        var uri = Glyphs.FontUri;
        if (!uri.IsFile) return;
        using var file = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        Span<byte> buffer = stackalloc byte[96];
        var offset = 0L;
        Read(file, 0, buffer[..16]);
        if (BinaryPrimitives.ReadUInt32BigEndian(buffer) == 0x74746366) // ttcf
        {
            var index = int.TryParse(uri.Fragment.TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0;
            Read(file, 12 + 4L * index, buffer[..4]);
            offset = BinaryPrimitives.ReadUInt32BigEndian(buffer);
            Read(file, offset, buffer[..16]);
        }
        var tables = BinaryPrimitives.ReadUInt16BigEndian(buffer[4..]);
        long head = 0, hhea = 0, os2 = 0;
        for (var i = 0; i < tables && i < 200; i++)
        {
            Read(file, offset + 12 + 16L * i, buffer[..16]);
            var position = BinaryPrimitives.ReadUInt32BigEndian(buffer[8..]);
            switch (BinaryPrimitives.ReadUInt32BigEndian(buffer))
            {
                case 0x68656164: head = position; break;
                case 0x68686561: hhea = position; break;
                case 0x4F532F32: os2 = position; break;
                case 0x45424454: HasBitmaps = true; break; // EBDT
            }
        }
        if (head == 0 || hhea == 0 || os2 == 0) return;
        Read(file, head + 18, buffer[..2]);
        double em = BinaryPrimitives.ReadUInt16BigEndian(buffer);
        if (em < 16) return;
        Read(file, hhea + 4, buffer[..6]);
        var hheaAscent = BinaryPrimitives.ReadInt16BigEndian(buffer) / em;
        var hheaDescent = -BinaryPrimitives.ReadInt16BigEndian(buffer[2..]) / em;
        var hheaGap = BinaryPrimitives.ReadInt16BigEndian(buffer[4..]) / em;
        Read(file, os2, buffer[..86]);
        var version = BinaryPrimitives.ReadUInt16BigEndian(buffer);
        AverageWidth = Math.Clamp(BinaryPrimitives.ReadInt16BigEndian(buffer[2..]) / em, 0.1, 1);
        var useTypo = version >= 4 && (BinaryPrimitives.ReadUInt16BigEndian(buffer[62..]) & 0x80) != 0;
        if (useTypo)
        {
            Ascent = BinaryPrimitives.ReadInt16BigEndian(buffer[68..]) / em;
            Descent = -BinaryPrimitives.ReadInt16BigEndian(buffer[70..]) / em;
            ExternalLeading = Math.Max(0, BinaryPrimitives.ReadInt16BigEndian(buffer[72..]) / em);
        }
        else
        {
            Ascent = BinaryPrimitives.ReadUInt16BigEndian(buffer[74..]) / em;
            Descent = BinaryPrimitives.ReadUInt16BigEndian(buffer[76..]) / em;
            ExternalLeading = Math.Max(0, hheaGap - (Ascent + Descent - (hheaAscent + hheaDescent)));
        }
        if (version < 1) return;
        var pages = BinaryPrimitives.ReadUInt32BigEndian(buffer[78..]);
        IsEastAsian = (pages & (0x1Fu << 17)) != 0; // JIS・簡体・ハングル・繁体・Johab
        IsSymbol |= (pages & (1u << 31)) != 0;
    }

    private static void Read(FileStream file, long position, Span<byte> buffer)
    {
        file.Position = position;
        file.ReadExactly(buffer);
    }
}
