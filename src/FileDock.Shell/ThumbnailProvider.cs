using System.Runtime.InteropServices;
using System.Windows.Media;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed class ThumbnailProvider : IThumbnailProvider, IDisposable
{
    private const int SIIGBF_RESIZETOFIT = 0x0;
    private const int SIIGBF_THUMBNAILONLY = 0x8;

    private readonly StaWorker _worker;

    public ThumbnailProvider()
        : this(lowPriority: false)
    {
    }

    /// <param name="lowPriority">ワーカースレッドを低い優先度で動かす（ネットワーク上のパス用の別ワーカー）。</param>
    public ThumbnailProvider(bool lowPriority)
    {
        _worker = new StaWorker(lowPriority ? "FileDock.ThumbnailProvider.Network" : "FileDock.ThumbnailProvider",
            lowPriority ? ThreadPriority.BelowNormal : ThreadPriority.Normal);
    }

    public Task<ImageSource?> GetThumbnailAsync(string path, int sizePx, CancellationToken cancellationToken = default)
    {
        if (sizePx <= 0) return Task.FromResult<ImageSource?>(null);
        return _worker.InvokeAsync(() => Load(path, sizePx, SIIGBF_RESIZETOFIT), cancellationToken);
    }

    public Task<ImageSource?> GetThumbnailOnlyAsync(string path, int sizePx, CancellationToken cancellationToken = default)
    {
        if (sizePx <= 0) return Task.FromResult<ImageSource?>(null);
        // THUMBNAILONLY: サムネイルの無い種類は、アイコンを返さずに失敗する
        return _worker.InvokeAsync(() => Load(path, sizePx, SIIGBF_RESIZETOFIT | SIIGBF_THUMBNAILONLY), cancellationToken);
    }

    private static ImageSource? Load(string path, int sizePx, int flags)
    {
        var iid = ComIids.IShellItemImageFactory;
        IntPtr ppv = IntPtr.Zero;
        IShellItemImageFactory? factory = null;
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            if (NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out ppv) < 0 || ppv == IntPtr.Zero) return null;
            factory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(ppv);
            if (factory.GetImage(new SIZE { cx = sizePx, cy = sizePx }, flags, out hbmp) < 0 || hbmp == IntPtr.Zero) return null;

            var bits = BitmapConverter.ReadBits(hbmp, out var w, out var h);
            if (bits == null) return null;

            bool hasAlpha = false;
            for (int i = 3; i < bits.Length; i += 4)
            {
                if (bits[i] != 0) { hasAlpha = true; break; }
            }
            if (!hasAlpha)
            {
                // JPEG などのサムネイルはアルファが全 0 で来るので不透明として扱う
                for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;
            }
            // GetImage の 32bpp DIB は AlphaBlend 用の乗算済み
            return BitmapConverter.Create(bits, w, h);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbmp != IntPtr.Zero) NativeMethods.DeleteObject(hbmp);
            NativeMethods.ReleaseCom(factory);
            if (ppv != IntPtr.Zero) Marshal.Release(ppv);
        }
    }

    public void Dispose() => _worker.Dispose();
}
