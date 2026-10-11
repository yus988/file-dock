using System.Runtime.InteropServices;
using System.Windows;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellLauncher
{
    private const uint DefaultVerbIdFirst = 1;
    private const uint DefaultVerbIdLast = 0x7FFF;

    public bool TryOpenFromFolderView(Window owner, string path, FolderViewInfo view, out string? failure)
    {
        failure = null;
        var hwnd = Hwnd(owner);
        IShellItem? item = null;
        object? menuObject = null;
        var hmenu = IntPtr.Zero;
        try
        {
            item = NativeMethods.CreateShellItem(path);
            if (item is null)
            {
                failure = "シェルの項目を作れない";
                return false;
            }
            var bhid = ComIids.BHID_SFUIObject;
            var iid = ComIids.IContextMenu;
            int hr = item.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var pMenu);
            if (hr < 0 || pMenu == IntPtr.Zero)
            {
                failure = $"IContextMenu を取れない (0x{hr:X8})";
                return false;
            }
            try { menuObject = Marshal.GetObjectForIUnknown(pMenu); }
            finally { Marshal.Release(pMenu); }
            if (menuObject is not IContextMenu menu)
            {
                failure = "IContextMenu を取れない";
                return false;
            }

            hmenu = NativeMethods.CreatePopupMenu();
            hr = menu.QueryContextMenu(hmenu, 0, DefaultVerbIdFirst, DefaultVerbIdLast, NativeMethods.CMF_DEFAULTONLY);
            if (hr < 0)
            {
                failure = $"QueryContextMenu が失敗 (0x{hr:X8})";
                return false;
            }
            uint id = NativeMethods.GetMenuDefaultItem(hmenu, 0, 0);
            if (id == uint.MaxValue || id < DefaultVerbIdFirst)
            {
                failure = "既定の動詞が無い";
                return false;
            }

            var withSite = menuObject as IObjectWithSite;
            withSite?.SetSite(new FolderViewSite(view));
            try
            {
                var verb = (IntPtr)(id - DefaultVerbIdFirst);
                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    // 失敗はダイアログを出さずに返させ、呼び出し側の ShellExecuteEx に任せる（エラー表示はそちらで 1 回だけ）
                    fMask = NativeMethods.CMIC_MASK_UNICODE | NativeMethods.CMIC_MASK_NOASYNC | NativeMethods.CMIC_MASK_FLAG_NO_UI,
                    hwnd = hwnd,
                    lpVerb = verb,
                    lpVerbW = verb,
                    nShow = NativeMethods.SW_SHOWNORMAL,
                };
                hr = menu.InvokeCommand(ref info);
            }
            finally
            {
                withSite?.SetSite(null);
            }
            if (hr >= 0 || hr == HResultFromWin32(NativeMethods.ERROR_CANCELLED)) return true;
            failure = $"InvokeCommand が失敗 (0x{hr:X8})";
            return false;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return false;
        }
        finally
        {
            if (hmenu != IntPtr.Zero) NativeMethods.DestroyMenu(hmenu);
            NativeMethods.ReleaseCom(menuObject);
            NativeMethods.ReleaseCom(item);
        }
    }

    private static int HResultFromWin32(int error) => unchecked((int)(0x80070000u | (uint)error));
}
