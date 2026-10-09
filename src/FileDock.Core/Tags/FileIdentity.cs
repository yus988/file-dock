using System.Runtime.InteropServices;
using FileDock.Core.Paths;
using Microsoft.Win32.SafeHandles;

namespace FileDock.Core.Tags;

/// <summary>ボリュームシリアル + 128bit ファイル ID。名前変更・同一ボリューム内の移動では変わらない。</summary>
public sealed record FileIdentity(ulong VolumeSerial, byte[] FileId)
{
    private const uint FileReadAttributes = 0x80;
    private const uint ShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int FileIdInfoClass = 18;
    private const int ExtendedFileIdType = 2;

    /// <summary>ID を取得する。FAT・ネットワーク・アクセス不可などで取れなければ null。</summary>
    public static FileIdentity? TryGet(string path)
    {
        try
        {
            if (PathUtil.IsNetworkPath(path)) return null;
            using var handle = Open(path);
            return handle is null ? null : TryGet(handle);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// ID から現在のパスを探す（同じシリアルのローカルボリュームで OpenFileById → GetFinalPathNameByHandle）。
    /// 見つからない・ごみ箱の中にある場合は null。
    /// </summary>
    public static string? TryResolve(ulong volumeSerial, byte[] fileId)
    {
        if (fileId is not { Length: 16 }) return null;
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                using var root = Open(drive.Name);
                if (root is null) continue;
                var rootId = TryGet(root);
                if (rootId is null || rootId.VolumeSerial != volumeSerial) continue;

                var path = OpenById(root, fileId);
                if (path is null) return null;
                if (path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)) return null;
                return path;
            }
        }
        catch (Exception)
        {
            // 列挙中のドライブ取り外し等
        }
        return null;
    }

    /// <summary>このシリアルのローカルボリューム（固定・リムーバブル）が今マウントされているか。</summary>
    public static bool IsVolumeMounted(ulong volumeSerial)
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                using var root = Open(drive.Name);
                if (root is not null && TryGet(root)?.VolumeSerial == volumeSerial) return true;
            }
        }
        catch (Exception)
        {
            // 列挙中のドライブ取り外し等
        }
        return false;
    }

    private static SafeFileHandle? Open(string path)
    {
        var h = CreateFileW(path, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            return null;
        }
        return h;
    }

    private static unsafe FileIdentity? TryGet(SafeFileHandle handle)
    {
        FILE_ID_INFO info;
        if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, &info, (uint)sizeof(FILE_ID_INFO))) return null;
        var id = new byte[16];
        new ReadOnlySpan<byte>(info.FileId, 16).CopyTo(id);
        if (id.All(b => b == 0)) return null;
        return new FileIdentity(info.VolumeSerialNumber, id);
    }

    private static unsafe string? OpenById(SafeFileHandle volumeHint, byte[] fileId)
    {
        var descriptor = new FILE_ID_DESCRIPTOR { dwSize = (uint)sizeof(FILE_ID_DESCRIPTOR), Type = ExtendedFileIdType };
        fileId.AsSpan().CopyTo(new Span<byte>(descriptor.ExtendedFileId, 16));
        using var h = OpenFileById(volumeHint, &descriptor, FileReadAttributes, ShareAll, IntPtr.Zero, FileFlagBackupSemantics);
        if (h.IsInvalid) return null;

        var buffer = new char[1024];
        while (true)
        {
            uint len;
            fixed (char* p = buffer)
            {
                len = GetFinalPathNameByHandleW(h, p, (uint)buffer.Length, 0);
            }
            if (len == 0) return null;
            if (len < buffer.Length)
            {
                var s = new string(buffer, 0, (int)len);
                if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + s[8..];
                if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s[4..];
                return s;
            }
            buffer = new char[len + 1];
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public fixed byte FileId[16];
    }

    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct FILE_ID_DESCRIPTOR
    {
        [FieldOffset(0)] public uint dwSize;
        [FieldOffset(4)] public int Type;
        [FieldOffset(8)] public fixed byte ExtendedFileId[16];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass,
        void* lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe SafeFileHandle OpenFileById(SafeFileHandle hVolumeHint, FILE_ID_DESCRIPTOR* lpFileId,
        uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwFlagsAndAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char* lpszFilePath, uint cchFilePath, uint dwFlags);
}
