using System.IO;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed class IconProvider : IIconProvider, IDisposable
{
    private const string FolderKey = "<folder>";

    private static readonly HashSet<string> PerPathExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".msc", ".appref-ms",
    };

    private static readonly HashSet<string> ShortcutExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms",
    };

    private readonly StaWorker _worker = new("FileDock.IconProvider");
    // ネットワーク上のパスは別のワーカーで（止まった NAS の待ちで、ローカルのアイコンが全タブで出なくなるのを防ぐ）
    private readonly StaWorker _networkWorker = new("FileDock.IconProvider.Network");
    private readonly ConcurrentDictionary<string, bool> _rootIsNetwork = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Key, IconSize Size), ImageSource> _cache = new();
    private readonly ConcurrentDictionary<(string Key, IconSize Size), Task<ImageSource>> _pending = new();
    // フォルダのパス → カスタム化されうる（ReadOnly/System 属性）か
    private readonly ConcurrentDictionary<string, bool> _dirIsCustom = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _typeNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly double _scale;

    // ワーカースレッドごとの状態（イメージリストはそのスレッドで取得したものを使う）
    private readonly ThreadLocal<WorkerState> _workerState = new(() => new WorkerState());

    private sealed class WorkerState
    {
        public readonly Dictionary<int, IImageList> ImageLists = new();
        public readonly Dictionary<int, int> ImageListSizes = new();
        public int LinkOverlayIndex = -2;
    }

    public IconProvider()
    {
        uint dpi = 96;
        try { dpi = NativeMethods.GetDpiForSystem(); } catch { /* 古い OS */ }
        _scale = dpi <= 0 ? 1.0 : dpi / 96.0;
    }

    /// <summary>要求サイズに対応する物理ピクセル数（システム DPI 換算）。</summary>
    public int GetPixelSize(IconSize size) => (int)Math.Round(DipSize(size) * _scale);

    private static int DipSize(IconSize size) => size == IconSize.Small ? 16 : 32;

    public ImageSource? TryGetCached(string path, bool isDirectory, IconSize size)
    {
        if (isDirectory)
        {
            var full = NormalizeKeyPath(path);
            if (_cache.TryGetValue(("path:" + full, size), out var custom)) return custom;
            if (_dirIsCustom.TryGetValue(full, out var isCustom) && !isCustom
                && _cache.TryGetValue((FolderKey, size), out var generic)) return generic;
            return null;
        }
        return _cache.TryGetValue((FileKey(path), size), out var img) ? img : null;
    }

    public Task<ImageSource> GetIconAsync(string path, bool isDirectory, IconSize size)
    {
        var cached = TryGetCached(path, isDirectory, size);
        if (cached != null) return Task.FromResult(cached);

        // 同じキーの要求はまとめる（同じ拡張子のファイルが大量にあってもシェル呼び出しは 1 回）
        var requestKey = isDirectory ? ("dir:" + NormalizeKeyPath(path), size) : (FileKey(path), size);
        return _pending.GetOrAdd(requestKey, _ =>
        {
            var worker = IsNetworkPath(path) ? _networkWorker : _worker;
            var task = worker.InvokeAsync(() => LoadOnWorker(path, isDirectory, size));
            task.ContinueWith(_ => _pending.TryRemove(requestKey, out Task<ImageSource>? _), TaskScheduler.Default);
            return task;
        });
    }

    public string GetTypeName(string path, bool isDirectory)
    {
        var key = isDirectory ? FolderKey : Path.GetExtension(path).ToLowerInvariant();
        return _typeNames.GetOrAdd(key, k =>
        {
            string? name = null;
            try
            {
                var info = new SHFILEINFO();
                var dummy = isDirectory ? "folder" : "x" + k;
                var attr = isDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL;
                if (NativeMethods.SHGetFileInfo(dummy, attr, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                        NativeMethods.SHGFI_TYPENAME | NativeMethods.SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero)
                {
                    name = info.szTypeName;
                }
            }
            catch
            {
                // 下の既定名へ
            }
            if (!string.IsNullOrWhiteSpace(name)) return name;
            if (isDirectory) return "ファイル フォルダー";
            return k.Length > 1 ? k[1..].ToUpperInvariant() + " ファイル" : "ファイル";
        });
    }

    // --- ワーカースレッド ---

    private ImageSource LoadOnWorker(string path, bool isDirectory, IconSize size)
    {
        string key;
        if (isDirectory)
        {
            var full = NormalizeKeyPath(path);
            bool custom = false;
            try
            {
                var attr = File.GetAttributes(path);
                custom = (attr & (FileAttributes.ReadOnly | FileAttributes.System)) != 0;
            }
            catch
            {
                // 読めないフォルダは共通アイコン
            }
            _dirIsCustom[full] = custom;
            key = custom ? "path:" + full : FolderKey;
        }
        else
        {
            key = FileKey(path);
        }

        if (_cache.TryGetValue((key, size), out var hit)) return hit;

        ImageSource? image = null;
        try
        {
            image = key.StartsWith("path:", StringComparison.Ordinal)
                ? Extract(path, 0, false, size, applyLinkOverlay: !isDirectory && ShortcutExtensions.Contains(Path.GetExtension(path)))
                : Extract(isDirectory ? "folder" : "x" + Path.GetExtension(path),
                    isDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL, true, size, false);
        }
        catch
        {
            image = null;
        }

        if (image == null)
        {
            // 失敗時は汎用アイコン（拡張子・フォルダの既定）
            var fallbackKey = isDirectory ? FolderKey : "ext:" + Path.GetExtension(path).ToLowerInvariant();
            if (fallbackKey != key && _cache.TryGetValue((fallbackKey, size), out var fb)) return fb;
            try
            {
                image = Extract(isDirectory ? "folder" : "x" + Path.GetExtension(path),
                    isDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL, true, size, false);
            }
            catch
            {
                image = null;
            }
            image ??= EmptyImage(size);
            // パス単位の失敗はキャッシュしない（後で取れる可能性がある）
            if (fallbackKey == key) _cache[(key, size)] = image;
            return image;
        }

        _cache[(key, size)] = image;
        return image;
    }

    private ImageSource? Extract(string pathOrDummy, uint attributes, bool useAttributes, IconSize size, bool applyLinkOverlay)
    {
        var info = new SHFILEINFO();
        uint flags = NativeMethods.SHGFI_SYSICONINDEX | (useAttributes ? NativeMethods.SHGFI_USEFILEATTRIBUTES : 0);
        if (NativeMethods.SHGetFileInfo(pathOrDummy, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags) == IntPtr.Zero)
            return null;

        int needPx = GetPixelSize(size);
        var list = PickImageList(needPx);
        if (list == null) return null;

        int ildFlags = NativeMethods.ILD_TRANSPARENT;
        if (applyLinkOverlay)
        {
            int overlay = GetLinkOverlayIndex();
            if (overlay > 0) ildFlags |= (overlay & 0xF) << 8; // INDEXTOOVERLAYMASK
        }

        if (list.GetIcon(info.iIcon & 0x00FFFFFF, ildFlags, out var hicon) < 0 || hicon == IntPtr.Zero) return null;
        try
        {
            var pixels = BitmapConverter.IconToPbgra(hicon, out var w, out var h);
            if (pixels == null) return null;
            if (w != needPx || h != needPx)
            {
                pixels = BitmapConverter.Downscale(pixels, w, h, Math.Min(w, needPx), Math.Min(h, needPx));
                w = Math.Min(w, needPx);
                h = Math.Min(h, needPx);
            }
            return BitmapConverter.Create(pixels, w, h, 96.0 * needPx / DipSize(size));
        }
        finally
        {
            NativeMethods.DestroyIcon(hicon);
        }
    }

    private int GetLinkOverlayIndex()
    {
        var state = _workerState.Value!;
        if (state.LinkOverlayIndex == -2)
        {
            try { state.LinkOverlayIndex = NativeMethods.SHGetIconOverlayIndexW(IntPtr.Zero, NativeMethods.IDO_SHGIOI_LINK); }
            catch { state.LinkOverlayIndex = -1; }
        }
        return state.LinkOverlayIndex;
    }

    /// <summary>必要なピクセル数以上で最小のシステムイメージリスト。無ければ最大のもの。</summary>
    private IImageList? PickImageList(int needPx)
    {
        IImageList? best = null, largest = null;
        int bestSize = int.MaxValue, largestSize = 0;
        foreach (var shil in new[] { NativeMethods.SHIL_SMALL, NativeMethods.SHIL_LARGE, NativeMethods.SHIL_EXTRALARGE, NativeMethods.SHIL_JUMBO })
        {
            var list = GetImageList(shil, out var px);
            if (list == null) continue;
            if (px >= needPx && px < bestSize) { best = list; bestSize = px; }
            if (px > largestSize) { largest = list; largestSize = px; }
        }
        return best ?? largest;
    }

    private IImageList? GetImageList(int shil, out int px)
    {
        var state = _workerState.Value!;
        if (state.ImageLists.TryGetValue(shil, out var cached))
        {
            px = state.ImageListSizes[shil];
            return cached;
        }
        px = 0;
        try
        {
            var iid = ComIids.IImageList;
            if (NativeMethods.SHGetImageList(shil, ref iid, out var list) < 0 || list == null) return null;
            if (list.GetIconSize(out var cx, out _) < 0) return null;
            state.ImageLists[shil] = list;
            state.ImageListSizes[shil] = px = cx;
            return list;
        }
        catch
        {
            return null;
        }
    }

    private ImageSource EmptyImage(IconSize size)
    {
        int px = GetPixelSize(size);
        return BitmapConverter.Create(new byte[px * px * 4], px, px, 96.0 * px / DipSize(size));
    }

    private static string FileKey(string path)
    {
        var ext = Path.GetExtension(path);
        return PerPathExtensions.Contains(ext) ? "path:" + NormalizeKeyPath(path) : "ext:" + ext.ToLowerInvariant();
    }

    private static string NormalizeKeyPath(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
        }
        catch
        {
            return path.ToUpperInvariant();
        }
    }

    /// <summary>UNC・ネットワークドライブか（ドライブの種類はルートごとに覚える。GetDriveType はネットワークに出ない）。</summary>
    private bool IsNetworkPath(string path)
    {
        try
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            if (_rootIsNetwork.TryGetValue(root, out var known)) return known;
            var type = new DriveInfo(root).DriveType;
            var isNetwork = type == DriveType.Network;
            if (type != DriveType.NoRootDirectory) _rootIsNetwork[root] = isNetwork; // 未割り当ての文字は後で割り当てられうる
            return isNetwork;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _worker.Dispose();
        _networkWorker.Dispose();
    }
}
