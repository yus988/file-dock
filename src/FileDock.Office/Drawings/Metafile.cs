using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileDock.Office.Drawings;

/// <summary>EMF・WMF（Office の古い図・貼り付けた図に多い）を、Windows の GDI で画像にする。</summary>
internal static class Metafile
{
    private const int MaxSide = 2000;

    public static bool IsMetafile(byte[] bytes) => IsEnhanced(bytes) || IsPlaceable(bytes) || IsPlainWindows(bytes);

    private static bool IsEnhanced(byte[] b) => b.Length > 88 && BinaryPrimitives.ReadUInt32LittleEndian(b) == 1 && BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(40)) == 0x464D4520;

    private static bool IsPlaceable(byte[] b) => b.Length > 40 && BinaryPrimitives.ReadUInt32LittleEndian(b) == 0x9AC6CDD7;

    private static bool IsPlainWindows(byte[] b) => b.Length > 18 && b[0] is 1 or 2 && b[1] == 0 && b[2] == 9 && b[3] == 0 && b[4] == 0 && b[5] is 1 or 3;

    /// <summary>width・height（DIP）の 2 倍の細かさで描く。背景は透明。</summary>
    public static BitmapSource? Render(byte[] bytes, double width, double height)
    {
        var handle = IntPtr.Zero;
        try
        {
            if (IsEnhanced(bytes)) handle = SetEnhMetaFileBits((uint)bytes.Length, bytes);
            else
            {
                var body = IsPlaceable(bytes) ? bytes[22..] : bytes;
                var frame = new MetafilePict { Mode = 8, Width = (int)Math.Clamp(width * 26.458, 1, 1_000_000), Height = (int)Math.Clamp(height * 26.458, 1, 1_000_000) };
                handle = SetWinMetaFileBits((uint)body.Length, body, IntPtr.Zero, ref frame);
            }
            if (handle == IntPtr.Zero) return null;
            var scale = Math.Min(2, MaxSide / Math.Max(1, Math.Max(width, height)));
            return Play(handle, (int)Math.Clamp(width * scale, 1, MaxSide), (int)Math.Clamp(height * scale, 1, MaxSide));
        }
        finally
        {
            if (handle != IntPtr.Zero) DeleteEnhMetaFile(handle);
        }
    }

    private static unsafe BitmapSource? Play(IntPtr metafile, int width, int height)
    {
        // 白の地と黒の地に 2 回描き、差から透明度を求める（GDI は透明度を書かないため）
        var white = Draw(metafile, width, height, 0xFF);
        var black = Draw(metafile, width, height, 0);
        if (white is null || black is null) return null;
        for (var i = 0; i < white.Length; i += 4)
        {
            var alpha = 255 - Math.Clamp(white[i + 1] - black[i + 1], 0, 255);
            for (var c = 0; c < 3; c++) black[i + c] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, black[i + c] * 255 / alpha);
            black[i + 3] = (byte)alpha;
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, black, width * 4);
        result.Freeze();
        return result;
    }

    private static unsafe byte[]? Draw(IntPtr metafile, int width, int height, byte background)
    {
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            var info = new BitmapInfoHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return null;
            previous = SelectObject(dc, bitmap);
            new Span<byte>((void*)bits, width * height * 4).Fill(background);
            var bounds = new GdiRect { Right = width, Bottom = height };
            if (!PlayEnhMetaFile(dc, metafile, ref bounds)) return null;
            GdiFlush();
            return new ReadOnlySpan<byte>((void*)bits, width * height * 4).ToArray();
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MetafilePict
    {
        public int Mode, Width, Height;
        public IntPtr Metafile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr SetEnhMetaFileBits(uint size, byte[] data);
    [DllImport("gdi32.dll")] private static extern IntPtr SetWinMetaFileBits(uint size, byte[] data, IntPtr dc, ref MetafilePict frame);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteEnhMetaFile(IntPtr metafile);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PlayEnhMetaFile(IntPtr dc, IntPtr metafile, ref GdiRect bounds);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
}
