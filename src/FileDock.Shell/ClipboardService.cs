using System.IO;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

/// <summary>クリップボード。UI（STA）スレッドから呼ぶ。</summary>
public sealed class ClipboardService : IClipboardService, IDisposable
{
    private const string PreferredDropEffect = "Preferred DropEffect";
    private const int DROPEFFECT_COPY = 1;
    private const int DROPEFFECT_MOVE = 2;
    private const int DROPEFFECT_LINK = 4;
    private static readonly TimeSpan RetryBudget = TimeSpan.FromSeconds(1);

    private HwndSource? _window;

    public bool SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (TrySetTextOnce(text) && GetText() == text) return true;
        }
        return false;
    }

    public string? GetText()
    {
        if (!OpenWithRetry()) return null;
        try
        {
            var h = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
            if (h == IntPtr.Zero) return null;
            var p = NativeMethods.GlobalLock(h);
            if (p == IntPtr.Zero) return null;
            try
            {
                // 終端が無いデータでも GlobalSize を超えて読まない
                int maxChars = (int)Math.Min(int.MaxValue / 2, (ulong)NativeMethods.GlobalSize(h) / 2);
                var s = Marshal.PtrToStringUni(p, maxChars);
                int nul = s.IndexOf('\0');
                return nul >= 0 ? s[..nul] : s;
            }
            finally
            {
                NativeMethods.GlobalUnlock(h);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private bool TrySetTextOnce(string text)
    {
        if (!OpenWithRetry()) return false;
        try
        {
            if (!NativeMethods.EmptyClipboard()) return false;
            var bytes = (text.Length + 1) * 2;
            var h = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (UIntPtr)bytes);
            if (h == IntPtr.Zero) return false;
            var p = NativeMethods.GlobalLock(h);
            if (p == IntPtr.Zero)
            {
                NativeMethods.GlobalFree(h);
                return false;
            }
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                Marshal.WriteInt16(p, text.Length * 2, 0);
            }
            finally
            {
                NativeMethods.GlobalUnlock(h);
            }
            if (NativeMethods.SetClipboardData(NativeMethods.CF_UNICODETEXT, h) == IntPtr.Zero)
            {
                // 所有権がシステムへ移らなかったときだけ自分で解放する
                NativeMethods.GlobalFree(h);
                return false;
            }
            return true;
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    /// <summary>他アプリが開いている間は 10〜50ms 間隔で合計約 1 秒再試行する。</summary>
    private bool OpenWithRetry()
    {
        var hwnd = EnsureWindow();
        var sw = Stopwatch.StartNew();
        int delay = 10;
        while (true)
        {
            if (NativeMethods.OpenClipboard(hwnd)) return true;
            if (sw.Elapsed >= RetryBudget) return false;
            Thread.Sleep(delay);
            delay = Math.Min(50, delay + 10);
        }
    }

    /// <summary>
    /// クリップボードの所有者にするメッセージ専用ウィンドウ。NULL 所有者で EmptyClipboard すると
    /// SetClipboardData が失敗するため、最初に呼ばれたスレッドで遅延作成する。
    /// </summary>
    private IntPtr EnsureWindow()
    {
        if (_window == null || _window.IsDisposed)
        {
            var p = new HwndSourceParameters("FileDock.Clipboard")
            {
                ParentWindow = NativeMethods.HWND_MESSAGE,
                WindowStyle = 0,
                Width = 0,
                Height = 0,
            };
            _window = new HwndSource(p);
        }
        return _window.Handle;
    }

    public bool SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return false;
        var list = new StringCollection();
        foreach (var p in paths) list.Add(p);
        var data = new DataObject();
        data.SetFileDropList(list);
        int effect = cut ? DROPEFFECT_MOVE : DROPEFFECT_COPY | DROPEFFECT_LINK;
        data.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes(effect)));
        return Retry(() =>
        {
            Clipboard.SetDataObject(data, true);
            return true;
        }, false);
    }

    public ClipboardFiles? GetFiles()
    {
        return Retry<ClipboardFiles?>(() =>
        {
            var obj = Clipboard.GetDataObject();
            if (obj == null || !obj.GetDataPresent(DataFormats.FileDrop)) return null;
            if (obj.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return null;
            bool isCut = false;
            if (obj.GetDataPresent(PreferredDropEffect) && obj.GetData(PreferredDropEffect) is MemoryStream ms)
            {
                var buf = new byte[4];
                ms.Position = 0;
                if (ms.Read(buf, 0, 4) == 4)
                {
                    int effect = BitConverter.ToInt32(buf, 0);
                    isCut = (effect & DROPEFFECT_MOVE) != 0 && (effect & DROPEFFECT_COPY) == 0;
                }
            }
            return new ClipboardFiles(files, isCut);
        }, null);
    }

    public bool ClearIfCurrent(ClipboardFiles pasted)
    {
        var current = GetFiles();
        if (current is null || current.IsCut != pasted.IsCut
            || !current.Paths.SequenceEqual(pasted.Paths, StringComparer.OrdinalIgnoreCase))
            return false;
        return Retry(() =>
        {
            Clipboard.Clear();
            return true;
        }, false);
    }

    public bool ContainsShellPasteData()
    {
        try
        {
            return NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP)
                   || IsRegisteredFormatAvailable("FileGroupDescriptorW")
                   || IsRegisteredFormatAvailable("Shell IDList Array");
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRegisteredFormatAvailable(string name)
    {
        var format = NativeMethods.RegisterClipboardFormat(name);
        return format != 0 && NativeMethods.IsClipboardFormatAvailable(format);
    }

    public bool ContainsFiles()
    {
        try
        {
            return NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP);
        }
        catch
        {
            return false;
        }
    }

    private static T Retry<T>(Func<T> func, T failed)
    {
        var sw = Stopwatch.StartNew();
        int delay = 10;
        while (true)
        {
            try
            {
                return func();
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                if (sw.Elapsed >= RetryBudget) return failed;
                Thread.Sleep(delay);
                delay = Math.Min(50, delay + 10);
            }
        }
    }

    public void Dispose()
    {
        _window?.Dispose();
        _window = null;
    }
}
