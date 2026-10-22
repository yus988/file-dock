using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FileDock.App.Capture;

/// <summary>
/// 調査用: UI スレッドを数 ms ごとに止めて、スタックに載っているモジュールを数える（右クリックが遅い原因の切り分け。
/// --capture-ui menusample）。止めている間は確保・ロックをしない（スタックの写しだけ取り、解析は再開後）。x64 専用。
/// </summary>
internal sealed class StackSampler : IDisposable
{
    private const int StackCopyBytes = 512 * 1024;
    private const uint ThreadAccess = 0x0002 /* SUSPEND_RESUME */ | 0x0008 /* GET_CONTEXT */ | 0x0040 /* QUERY_INFORMATION */;
    private const uint ContextControl = 0x00100001; // CONTEXT_AMD64 | CONTEXT_CONTROL
    private const int ContextSize = 1232;

    private readonly IntPtr _thread;
    private readonly ulong _stackHigh;
    private readonly Thread _worker;
    private readonly List<ulong[]> _samples = new();
    private volatile bool _stop;

    /// <summary>呼んだスレッド（UI スレッド）を、別のスレッドから intervalMs ごとに調べ始める。</summary>
    public StackSampler(int intervalMs = 4)
    {
        _thread = OpenThread(ThreadAccess, false, GetCurrentThreadId());
        GetCurrentThreadStackLimits(out _, out var high);
        _stackHigh = (ulong)high;
        _worker = new Thread(() => Run(intervalMs)) { IsBackground = true, Priority = ThreadPriority.Highest };
        _worker.Start();
    }

    private void Run(int intervalMs)
    {
        var ctx = Marshal.AllocHGlobal(ContextSize + 16);
        var aligned = (IntPtr)(((long)ctx + 15) & ~15L);
        var copy = new byte[StackCopyBytes];
        try
        {
            while (!_stop)
            {
                Thread.Sleep(intervalMs);
                // 止めている間は写すだけ（確保・ロックをしない）
                Marshal.WriteInt32(aligned, 0x30, unchecked((int)ContextControl));
                if (SuspendThread(_thread) == uint.MaxValue) continue;
                ulong rip = 0, rsp = 0;
                int length = 0;
                try
                {
                    if (GetThreadContext(_thread, aligned))
                    {
                        rsp = (ulong)Marshal.ReadInt64(aligned, 0x98);
                        rip = (ulong)Marshal.ReadInt64(aligned, 0xF8);
                        if (rsp > 0 && rsp < _stackHigh)
                        {
                            length = (int)Math.Min((ulong)StackCopyBytes, _stackHigh - rsp) & ~7;
                            Marshal.Copy((IntPtr)(long)rsp, copy, 0, length);
                        }
                    }
                }
                finally
                {
                    ResumeThread(_thread);
                }
                if (rip == 0) continue;
                var values = new ulong[length / 8 + 1];
                values[0] = rip;
                Buffer.BlockCopy(copy, 0, values, 8, length);
                lock (_samples) _samples.Add(values);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ctx);
        }
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _worker.Join();
        CloseHandle(_thread);
    }

    /// <summary>モジュールごとに、スタックに載っていたサンプルの割合（多い順）と、最上位（実行中）のモジュール。</summary>
    public string Report(int top = 30)
    {
        var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
            .Select(m => (Base: (ulong)(long)m.BaseAddress, End: (ulong)(long)m.BaseAddress + (ulong)m.ModuleMemorySize, Name: Path.GetFileName(m.FileName)))
            .OrderBy(m => m.Base).ToArray();
        string? Find(ulong a)
        {
            int lo = 0, hi = modules.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (a < modules[mid].Base) hi = mid - 1;
                else if (a >= modules[mid].End) lo = mid + 1;
                else return modules[mid].Name;
            }
            return null;
        }
        List<ulong[]> samples;
        lock (_samples) samples = _samples.ToList();
        var inclusive = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var current = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in samples)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ripModule = Find(s[0]) ?? "(不明)";
            current[ripModule] = current.GetValueOrDefault(ripModule) + 1;
            foreach (var v in s)
                if (Find(v) is { } name) seen.Add(name);
            foreach (var name in seen) inclusive[name] = inclusive.GetValueOrDefault(name) + 1;
        }
        var n = Math.Max(1, samples.Count);
        var lines = new List<string> { $"  サンプル {samples.Count} 個。スタックに載っていた割合（写しの中の値で数える。古い値も混じる）:" };
        lines.AddRange(inclusive.OrderByDescending(p => p.Value).Take(top).Select(p => $"    {100.0 * p.Value / n,5:0}% {p.Key}"));
        lines.Add("  実行中（RIP）のモジュール:");
        lines.AddRange(current.OrderByDescending(p => p.Value).Take(12).Select(p => $"    {100.0 * p.Value / n,5:0}% {p.Key}"));
        return string.Join(Environment.NewLine, lines);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll")]
    private static extern void GetCurrentThreadStackLimits(out IntPtr low, out IntPtr high);

    [DllImport("kernel32.dll")]
    private static extern uint SuspendThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadContext(IntPtr thread, IntPtr context);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
