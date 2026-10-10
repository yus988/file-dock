using System.Runtime.InteropServices;

namespace FileDock.Shell.Interop;

/// <summary>dwTypeData をポインタのまま扱う MENUITEMINFOW（文字列の取得・owner-draw 項目の入れ直し用）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MENUITEMINFO_RAW
{
    public int cbSize;
    public uint fMask;
    public uint fType;
    public uint fState;
    public uint wID;
    public IntPtr hSubMenu;
    public IntPtr hbmpChecked;
    public IntPtr hbmpUnchecked;
    public IntPtr dwItemData;
    public IntPtr dwTypeData;
    public uint cch;
    public IntPtr hbmpItem;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MENUINFO
{
    public int cbSize;
    public uint fMask;
    public uint dwStyle;
    public uint cyMax;
    public IntPtr hbrBack;
    public uint dwContextHelpID;
    public IntPtr dwMenuData;
}

internal static class MenuInterop
{
    public const uint MIIM_STATE = 0x1;
    public const uint MIIM_ID = 0x2;
    public const uint MIIM_SUBMENU = 0x4;
    public const uint MIIM_CHECKMARKS = 0x8;
    public const uint MIIM_TYPE = 0x10;
    public const uint MIIM_DATA = 0x20;
    public const uint MIIM_STRING = 0x40;
    public const uint MIIM_BITMAP = 0x80;
    public const uint MIIM_FTYPE = 0x100;

    public const uint MFT_BITMAP = 0x4;
    public const uint MFT_OWNERDRAW = 0x100;
    public const uint MFT_SEPARATOR = 0x800;
    public const uint MFS_DEFAULT = 0x1000;

    public const uint MF_BYPOSITION = 0x400;

    public const uint MIM_STYLE = 0x10;
    public const uint MNS_CHECKORBMP = 0x04000000;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMenuInfo(IntPtr hMenu, ref MENUINFO lpcmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuInfo(IntPtr hMenu, ref MENUINFO lpcmi);

    /// <summary>メニューのスタイル（MNS_*）。取れなければ 0。</summary>
    public static uint GetMenuStyle(IntPtr menu)
    {
        var mi = new MENUINFO { cbSize = Marshal.SizeOf<MENUINFO>(), fMask = MIM_STYLE };
        return GetMenuInfo(menu, ref mi) ? mi.dwStyle : 0;
    }

    public static void SetMenuStyle(IntPtr menu, uint style)
    {
        var mi = new MENUINFO { cbSize = Marshal.SizeOf<MENUINFO>(), fMask = MIM_STYLE, dwStyle = style };
        SetMenuInfo(menu, ref mi);
    }

    [DllImport("user32.dll", EntryPoint = "GetMenuItemInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMenuItemInfo(IntPtr hMenu, uint item, [MarshalAs(UnmanagedType.Bool)] bool fByPosition, ref MENUITEMINFO_RAW lpmii);

    [DllImport("user32.dll", EntryPoint = "InsertMenuItemW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InsertMenuItem(IntPtr hMenu, uint item, [MarshalAs(UnmanagedType.Bool)] bool fByPosition, ref MENUITEMINFO_RAW lpmii);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RemoveMenu(IntPtr hMenu, uint uPosition, uint uFlags);

    [DllImport("user32.dll")]
    public static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll")]
    public static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsMenu(IntPtr hMenu);
}
