using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class KnownLocations : IKnownLocations
{
    private static readonly (Guid Id, string Fallback)[] QuickAccessFolders =
    {
        (new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "デスクトップ"),
        (new Guid("374DE290-123F-4565-9164-39C4925E467B"), "ダウンロード"),
        (new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), "ドキュメント"),
        (new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"), "ピクチャ"),
        (new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), "ビデオ"),
        (new Guid("4BD8D571-6D19-48D3-BE97-422220080E43"), "ミュージック"),
        (new Guid("5E6C858F-0E22-4760-9AFE-EA3317B67173"), "ユーザー"),
    };

    public IReadOnlyList<LocationEntry> GetQuickAccess()
    {
        var result = new List<LocationEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path, LocationKind kind, string fallbackName)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!Directory.Exists(path) || !seen.Add(path)) return;
            }
            catch
            {
                return;
            }
            var name = NativeMethods.GetShellDisplayName(path) ?? fallbackName;
            result.Add(new LocationEntry(name, path, kind));
        }

        foreach (var (id, fallback) in QuickAccessFolders)
            Add(GetKnownFolderPath(id), LocationKind.KnownFolder, fallback);

        foreach (var (path, name) in GetDropboxFolders())
            Add(path, LocationKind.Cloud, name);

        foreach (var env in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var p = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrWhiteSpace(p)) Add(p, LocationKind.Cloud, Path.GetFileName(Path.TrimEndingDirectorySeparator(p)));
        }

        return result;
    }

    public IReadOnlyList<LocationEntry> GetDrives()
    {
        var result = new List<LocationEntry>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch { return result; }

        foreach (var d in drives)
        {
            try
            {
                if (!d.IsReady) continue;
                var root = d.RootDirectory.FullName;
                var name = NativeMethods.GetShellDisplayName(root) ?? root;
                DriveSpace? space = null;
                try
                {
                    space = new DriveSpace(d.AvailableFreeSpace, d.TotalSize, string.IsNullOrEmpty(d.DriveFormat) ? null : d.DriveFormat);
                }
                catch
                {
                    // 容量が取れないドライブは Space なし
                }
                result.Add(new LocationEntry(name, root, LocationKind.Drive, Space: space));
            }
            catch
            {
                // 読めないドライブは飛ばす
            }
        }
        return result;
    }

    public string? ResolveShellPath(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim();
        if (!s.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;
        var pidl = NativeMethods.ParsePidl(s);
        if (pidl == IntPtr.Zero) return null;
        try
        {
            return NativeMethods.GetPathFromPidl(pidl);
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.ILFree(pidl);
        }
    }

    private static string? GetKnownFolderPath(Guid id)
    {
        try
        {
            if (NativeMethods.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) < 0) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<string>? _dropboxRoots;

    public IReadOnlyList<string> GetDropboxRoots()
        => _dropboxRoots ??= GetDropboxFolders().Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Dropbox の info.json（%LOCALAPPDATA% または %APPDATA%）の personal / business の path。</summary>
    private static IEnumerable<(string Path, string Name)> GetDropboxFolders()
    {
        var results = new List<(string, string)>();
        foreach (var baseDir in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
        {
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(baseDir), "Dropbox", "info.json");
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var account in new[] { "personal", "business" })
                {
                    if (doc.RootElement.TryGetProperty(account, out var obj)
                        && obj.ValueKind == JsonValueKind.Object
                        && obj.TryGetProperty("path", out var path)
                        && path.ValueKind == JsonValueKind.String)
                    {
                        var p = path.GetString();
                        if (!string.IsNullOrWhiteSpace(p))
                        {
                            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(p));
                            results.Add((p, string.IsNullOrEmpty(folderName) ? "Dropbox" : folderName));
                        }
                    }
                }
            }
            catch
            {
                // 壊れた info.json は無視
            }
        }
        return results;
    }
}
