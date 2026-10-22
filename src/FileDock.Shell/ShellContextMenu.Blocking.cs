using System.Runtime.InteropServices;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu
{
    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    /// <summary>作らせない拡張のクラス オブジェクト（作成を CLASS_E_CLASSNOTAVAILABLE で断る。シェルはその拡張を飛ばす）。</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class RefusingClassFactory : IClassFactory
    {
        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            return unchecked((int)0x80040111); // CLASS_E_CLASSNOTAVAILABLE
        }

        public int LockServer(bool fLock) => 0;
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object pUnk, uint dwClsContext, uint flags, out uint lpdwRegister);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint dwRegister);

    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint REGCLS_MULTIPLEUSE = 0x1;

    /// <summary>
    /// 戻り値を Dispose するまで、このプロセスの中だけで指定の CLSID の作成を断る（CLSCTX_INPROC_SERVER の登録は
    /// ほかのプロセスに見えない。エクスプローラーなどには影響しない）。
    /// </summary>
    public static IDisposable BlockHandlers(IEnumerable<Guid> clsids)
    {
        var cookies = new List<uint>();
        var factory = new RefusingClassFactory();
        foreach (var clsid in clsids.Distinct())
        {
            var id = clsid;
            if (CoRegisterClassObject(ref id, factory, CLSCTX_INPROC_SERVER, REGCLS_MULTIPLEUSE, out var cookie) >= 0) cookies.Add(cookie);
        }
        return new Revoker(cookies);
    }

    private sealed class Revoker(List<uint> cookies) : IDisposable
    {
        public void Dispose()
        {
            foreach (var c in cookies) CoRevokeClassObject(c);
            cookies.Clear();
        }
    }
}
