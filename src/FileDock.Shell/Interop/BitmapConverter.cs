using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileDock.Shell.Interop;

/// <summary>HICON / HBITMAP をアルファを保ったまま BitmapSource へ変換する。</summary>
internal static class BitmapConverter
{
    /// <summary>32bpp トップダウンの BGRA 画素を読む。失敗は null。</summary>
    public static byte[]? ReadBits(IntPtr hbitmap, out int width, out int height)
    {
        width = height = 0;
        if (hbitmap == IntPtr.Zero) return null;
        if (NativeMethods.GetObject(hbitmap, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        width = bm.bmWidth;
        height = Math.Abs(bm.bmHeight);
        if (width <= 0 || height <= 0) return null;

        var bi = BITMAPINFO.Create32(width, height);
        var bits = new byte[width * height * 4];
        var hdc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            if (NativeMethods.GetDIBits(hdc, hbitmap, 0, (uint)height, bits, ref bi, NativeMethods.DIB_RGB_COLORS) == 0) return null;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }
        return bits;
    }

    /// <summary>
    /// HICON → 乗算済み BGRA の画素。色ビットマップにアルファが無い（全 0）アイコンはマスクから透明度を作る。
    /// HICON は破棄しない（呼び出し側で DestroyIcon）。
    /// </summary>
    public static byte[]? IconToPbgra(IntPtr hicon, out int width, out int height)
    {
        width = height = 0;
        if (!NativeMethods.GetIconInfo(hicon, out var info)) return null;
        try
        {
            var mask = ReadBits(info.hbmMask, out var mw, out var mh);
            if (info.hbmColor == IntPtr.Zero)
            {
                // モノクロアイコン: マスクの上半分が AND、下半分が XOR
                if (mask == null) return null;
                width = mw;
                height = mh / 2;
                var mono = new byte[width * height * 4];
                for (int i = 0; i < width * height; i++)
                {
                    bool transparent = mask[i * 4] != 0;
                    bool white = mask[(i + width * height) * 4] != 0;
                    byte v = white ? (byte)255 : (byte)0;
                    if (!transparent)
                    {
                        mono[i * 4] = v; mono[i * 4 + 1] = v; mono[i * 4 + 2] = v; mono[i * 4 + 3] = 255;
                    }
                }
                return mono;
            }

            var color = ReadBits(info.hbmColor, out width, out height);
            if (color == null) return null;

            bool hasAlpha = false;
            for (int i = 3; i < color.Length; i += 4)
            {
                if (color[i] != 0) { hasAlpha = true; break; }
            }

            for (int i = 0; i < width * height; i++)
            {
                int o = i * 4;
                byte a;
                if (hasAlpha) a = color[o + 3];
                else a = mask != null && mw == width && o < mask.Length && mask[o] != 0 ? (byte)0 : (byte)255;
                // アイコンの色ビットは非乗算。Pbgra32 へ揃える
                color[o] = (byte)(color[o] * a / 255);
                color[o + 1] = (byte)(color[o + 1] * a / 255);
                color[o + 2] = (byte)(color[o + 2] * a / 255);
                color[o + 3] = a;
            }
            return color;
        }
        finally
        {
            if (info.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmMask);
        }
    }

    /// <summary>乗算済み BGRA を面積平均で縮小する（拡大はしない）。</summary>
    public static byte[] Downscale(byte[] src, int sw, int sh, int dw, int dh)
    {
        if (dw >= sw && dh >= sh) return src;
        var dst = new byte[dw * dh * 4];
        double sx = (double)sw / dw, sy = (double)sh / dh;
        var acc = new double[4];
        for (int y = 0; y < dh; y++)
        {
            double y0 = y * sy, y1 = y0 + sy;
            for (int x = 0; x < dw; x++)
            {
                double x0 = x * sx, x1 = x0 + sx;
                Array.Clear(acc);
                double total = 0;
                for (int yy = (int)y0; yy < Math.Min(sh, (int)Math.Ceiling(y1)); yy++)
                {
                    double wy = Math.Min(y1, yy + 1) - Math.Max(y0, yy);
                    if (wy <= 0) continue;
                    for (int xx = (int)x0; xx < Math.Min(sw, (int)Math.Ceiling(x1)); xx++)
                    {
                        double wx = Math.Min(x1, xx + 1) - Math.Max(x0, xx);
                        if (wx <= 0) continue;
                        double w = wx * wy;
                        int o = (yy * sw + xx) * 4;
                        acc[0] += src[o] * w; acc[1] += src[o + 1] * w; acc[2] += src[o + 2] * w; acc[3] += src[o + 3] * w;
                        total += w;
                    }
                }
                int d = (y * dw + x) * 4;
                for (int c = 0; c < 4; c++) dst[d + c] = (byte)Math.Clamp(Math.Round(acc[c] / total), 0, 255);
            }
        }
        return dst;
    }

    /// <summary>Freeze 済み BitmapSource。dpi を指定すると DIP 上の大きさが px / (dpi/96) になる。</summary>
    public static BitmapSource Create(byte[] pbgra, int width, int height, double dpi = 96, bool premultiplied = true)
    {
        var bmp = BitmapSource.Create(width, height, dpi, dpi,
            premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, pbgra, width * 4);
        bmp.Freeze();
        return bmp;
    }
}
