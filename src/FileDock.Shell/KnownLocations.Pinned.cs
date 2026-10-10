using System.IO;
using System.Runtime.InteropServices;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

/// <summary>エクスプローラーのクイックアクセスでピン留めされたフォルダ（DESIGN 4.8）。</summary>
public sealed partial class KnownLocations
{
    // シェルの名前空間の列挙は STA で行う。プロセスで 1 本（バックグラウンド スレッドなので破棄は不要）
    private static readonly Lazy<StaWorker> PinnedWorker = new(() => new StaWorker("FileDock.KnownLocations.Pinned"));

    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(15);

    public IReadOnlyList<LocationEntry> GetExplorerPinned()
    {
        try
        {
            var task = GetExplorerPinnedAsync();
            if (task.Wait(SyncTimeout)) return task.Result;
        }
        catch
        {
            // 下の既知フォルダへ
        }
        return GetQuickAccess();
    }

    public async Task<IReadOnlyList<LocationEntry>> GetExplorerPinnedAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LocationEntry>? pinned = null;
        try
        {
            pinned = await PinnedWorker.Value.InvokeAsync(EnumeratePinnedFolders, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            pinned = null;
        }
        // 取得できない（ピン留めの印が無い環境・シェルの失敗）ときは既知フォルダ。
        // 0 件は「ピン留めを全部外した」こともありうるので、そのまま返す
        return pinned ?? await Task.Run(GetQuickAccess, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>STA スレッドで呼ぶ。列挙できなければ null。</summary>
    private static IReadOnlyList<LocationEntry>? EnumeratePinnedFolders()
    {
        // Windows 11 のホームが各項目に付ける「ピン留め」の印。Windows 10 には無い
        if (QuickAccessInterop.PSGetPropertyKeyFromName("System.Home.IsPinned", out var isPinnedKey) < 0) return null;

        var root = CreateItem2(QuickAccessInterop.QuickAccessParsingName);
        if (root is null) return null;

        IEnumShellItems? enumerator = null;
        try
        {
            var bhid = QuickAccessInterop.BHID_EnumItems;
            var iid = QuickAccessInterop.IID_IEnumShellItems;
            if (root.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var ppEnum) < 0 || ppEnum == IntPtr.Zero) return null;
            try
            {
                enumerator = (IEnumShellItems)Marshal.GetObjectForIUnknown(ppEnum);
            }
            finally
            {
                Marshal.Release(ppEnum);
            }

            var result = new List<LocationEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (enumerator.Next(1, out var pItem, out var fetched) == 0 && fetched == 1 && pItem != IntPtr.Zero)
            {
                IShellItem2? item = null;
                try
                {
                    item = (IShellItem2)Marshal.GetObjectForIUnknown(pItem);
                    if (ToPinnedFolder(item, ref isPinnedKey) is { } entry && seen.Add(entry.Path)) result.Add(entry);
                }
                catch
                {
                    // 読めない項目は飛ばす
                }
                finally
                {
                    Marshal.Release(pItem);
                    NativeMethods.ReleaseCom(item);
                }
            }
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.ReleaseCom(enumerator);
            NativeMethods.ReleaseCom(root);
        }
    }

    private static LocationEntry? ToPinnedFolder(IShellItem2 item, ref PROPERTYKEY isPinnedKey)
    {
        if (item.GetBool(ref isPinnedKey, out var pinned) < 0 || pinned == 0) return null;

        // フォルダだけ（ピン留めしたファイル・zip などのストリームは除く）。ライブラリ等のファイルシステム外も除く
        const uint mask = QuickAccessInterop.SFGAO_FOLDER | QuickAccessInterop.SFGAO_FILESYSTEM | QuickAccessInterop.SFGAO_STREAM;
        if (item.GetAttributes(mask, out var attrs) < 0) return null;
        if ((attrs & QuickAccessInterop.SFGAO_FOLDER) == 0
            || (attrs & QuickAccessInterop.SFGAO_FILESYSTEM) == 0
            || (attrs & QuickAccessInterop.SFGAO_STREAM) != 0) return null;

        var path = GetDisplayName(item, NativeMethods.SIGDN_FILESYSPATH);
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            path = Path.TrimEndingDirectorySeparator(path);
            if (path.EndsWith(':')) path += Path.DirectorySeparatorChar; // "C:" → "C:\"
        }
        catch
        {
            return null;
        }
        var name = GetDisplayName(item, QuickAccessInterop.SIGDN_NORMALDISPLAY);
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) name = path;
        return new LocationEntry(name, path, LocationKind.Pinned);
    }

    private static string? GetDisplayName(IShellItem2 item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var p) < 0 || p == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    private static IShellItem2? CreateItem2(string parsingName)
    {
        var pidl = NativeMethods.ParsePidl(parsingName);
        if (pidl == IntPtr.Zero) return null;
        try
        {
            var iid = QuickAccessInterop.IID_IShellItem2;
            if (QuickAccessInterop.SHCreateItemFromIDList(pidl, ref iid, out var ppv) < 0 || ppv == IntPtr.Zero) return null;
            try
            {
                return (IShellItem2)Marshal.GetObjectForIUnknown(ppv);
            }
            finally
            {
                Marshal.Release(ppv);
            }
        }
        finally
        {
            NativeMethods.ILFree(pidl);
        }
    }
}
