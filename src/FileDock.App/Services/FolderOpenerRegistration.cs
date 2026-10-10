using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileDock.App.Services;

/// <summary>HKCU の読み書き（DESIGN 4.11「フォルダを開くときに FileDock を使う」。テストでは偽物に差し替える）。パスは HKCU からの相対。</summary>
public interface IUserRegistry
{
    /// <summary>キーの値。キーか値が無ければ null。name が空文字なら (既定)。</summary>
    string? GetValue(string keyPath, string name);

    /// <summary>キーが無ければ作って値を書く。name が空文字なら (既定)。</summary>
    void SetValue(string keyPath, string name, string value);

    /// <summary>値を消す（キー・値が無ければ何もしない）。</summary>
    void DeleteValue(string keyPath, string name);

    /// <summary>キーを配下ごと消す（無ければ何もしない）。</summary>
    void DeleteTree(string keyPath);
}

/// <summary>
/// フォルダ・ドライブを開く既定の動作を FileDock にする（DESIGN 4.11）。HKCU の Directory\shell と Drive\shell の (既定) を
/// "filedock" にし、その動詞のコマンドに FileDock.exe を書く。Folder\shell は触らない（PC・ごみ箱などの特殊フォルダーが開けなくなる）。
/// 元の (既定) は Software\FileDock\ShellBackup に控え、オフで正確に戻す。状態の正はレジストリ（settings.json には持たない）。
/// </summary>
public sealed class FolderOpenerRegistration
{
    public const string VerbName = "filedock";
    public const string VerbLabel = "FileDock で開く";
    internal const string BackupKey = @"Software\FileDock\ShellBackup";
    internal static readonly string[] Classes = ["Directory", "Drive"];

    private readonly IUserRegistry _registry;
    private readonly Action _notifyAssociationChanged;

    public FolderOpenerRegistration(IUserRegistry registry, Action notifyAssociationChanged)
    {
        _registry = registry;
        _notifyAssociationChanged = notifyAssociationChanged;
    }

    internal static string ShellKey(string cls) => $@"Software\Classes\{cls}\shell";

    internal static string VerbKey(string cls) => $@"{ShellKey(cls)}\{VerbName}";

    /// <summary>
    /// 動詞のコマンド。ドライブは %1 が "C:\" になり、"%1" と囲むと \" が引用符のエスケープとして読まれて引数が C:" に壊れるため、
    /// 囲まない（ドライブのパスに空白は無い）。フォルダは空白を含みうるので囲む。
    /// </summary>
    public static string Command(string exePath, string cls = "Directory")
        => string.Equals(cls, "Drive", StringComparison.OrdinalIgnoreCase) ? $"\"{exePath}\" %1" : $"\"{exePath}\" \"%1\"";

    /// <summary>
    /// 登録する FileDock.exe: インストール先（%LOCALAPPDATA%\Programs\FileDock\FileDock.exe）があればそれ、無ければ実行中の exe。
    /// </summary>
    public static string? ResolveExePath(string localAppData, string? processPath, Func<string, bool> fileExists)
    {
        var installed = Path.Combine(localAppData, "Programs", "FileDock", "FileDock.exe");
        return fileExists(installed) ? installed : processPath;
    }

    /// <summary>オンか（Directory・Drive の両方の (既定) が FileDock の動詞で、コマンドがある）。</summary>
    public bool IsEnabled => Classes.All(cls =>
        string.Equals(_registry.GetValue(ShellKey(cls), string.Empty), VerbName, StringComparison.OrdinalIgnoreCase)
        && _registry.GetValue($@"{VerbKey(cls)}\command", string.Empty) is { Length: > 0 });

    public void Enable(string exePath)
    {
        foreach (var cls in Classes)
        {
            var shell = ShellKey(cls);
            var previous = _registry.GetValue(shell, string.Empty);
            // すでに FileDock の動詞なら控えを上書きしない（元の値を失わないように）
            if (!string.Equals(previous, VerbName, StringComparison.OrdinalIgnoreCase))
            {
                if (previous is null) _registry.DeleteValue(BackupKey, cls);
                else _registry.SetValue(BackupKey, cls, previous);
            }
            _registry.SetValue(VerbKey(cls), string.Empty, VerbLabel);
            _registry.SetValue($@"{VerbKey(cls)}\command", string.Empty, Command(exePath, cls));
            _registry.SetValue(shell, string.Empty, VerbName);
        }
        _notifyAssociationChanged();
    }

    public void Disable()
    {
        foreach (var cls in Classes)
        {
            var shell = ShellKey(cls);
            var backup = _registry.GetValue(BackupKey, cls);
            // 他のアプリが後から (既定) を書き換えていたら、それは戻さない
            if (string.Equals(_registry.GetValue(shell, string.Empty), VerbName, StringComparison.OrdinalIgnoreCase))
            {
                if (backup is null) _registry.DeleteValue(shell, string.Empty);
                else _registry.SetValue(shell, string.Empty, backup);
            }
            _registry.DeleteTree(VerbKey(cls));
        }
        _registry.DeleteTree(BackupKey);
        _notifyAssociationChanged();
    }

    /// <summary>実際の HKCU と SHChangeNotify を使うもの。</summary>
    public static FolderOpenerRegistration CreateForCurrentUser() => new(new Win32UserRegistry(), NotifyAssociationChanged);

    private static void NotifyAssociationChanged() => SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}

/// <summary>HKEY_CURRENT_USER への実装。</summary>
internal sealed class Win32UserRegistry : IUserRegistry
{
    public string? GetValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(name) as string;
    }

    public void SetValue(string keyPath, string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void DeleteTree(string keyPath) => Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
}
