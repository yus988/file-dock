using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileDock.Documents.Conversion;

/// <summary>
/// Microsoft Office（Word・PowerPoint・Excel）の自動操作で変換する。画面は出さない。
/// - マクロは強制的に止める（AutomationSecurity）。警告の窓は出さない。
/// - 起動に数秒かかるので、変換の後 30 秒は起動したままにして、続けて見るときに使い回す。
///   その間にユーザーが開いた文書がこのプロセスに入ることがある。入っていたら、閉じずに見えるようにして任せる。
/// - 応答しなくなることがある（ライセンスの確認・壊れた文書など）ので、時間を決めて待ち、超えたら自分が起動したプロセスだけを止める。
/// - 続けて失敗しないよう、時間切れ・起動の失敗の後は 10 分間この道を使わない（LibreOffice に回る）。
/// </summary>
internal abstract class OfficeEngine(string progId, string processName) : IDocumentEngine, IDisposable
{
    private const int ForceDisableMacros = 3; // msoAutomationSecurityForceDisable
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IdleBeforeQuit = TimeSpan.FromSeconds(30);

    private readonly Lazy<bool> _installed = new(() =>
    {
        using var key = Registry.ClassesRoot.OpenSubKey(progId + @"\CLSID");
        return key is not null;
    });
    private readonly Lock _sync = new();
    private Worker? _worker;
    private DateTime _blockedUntil = DateTime.MinValue;
    private bool _disposed;

    public abstract string Id { get; }
    public abstract string Name { get; }
    public bool IsInstalled => _installed.Value;
    public virtual bool CanRun => _installed.Value && !_disposed && DateTime.UtcNow >= _blockedUntil;
    public bool RunsToCompletion => true;

    /// <summary>1 つの文書の変換（起動を含む）の上限。</summary>
    protected virtual TimeSpan Timeout => TimeSpan.FromSeconds(60);

    public abstract bool Supports(string extension, ConversionTarget target);

    /// <summary>文書を開いて output に書く（STA のスレッド）。開いた文書は必ず閉じる。</summary>
    protected abstract void Convert(dynamic app, string input, string output, ConversionTarget target);

    /// <summary>起動した直後の設定。</summary>
    protected virtual void Setup(dynamic app)
    {
    }

    /// <summary>開いている文書の数。変換していないときに 0 でなければ、ユーザーが開いた文書。</summary>
    protected abstract int OpenDocuments(dynamic app);

    protected virtual void Quit(dynamic app) => app.Quit();

    /// <summary>ユーザーが使っている（この変換のために起動したもののほかに、動いている）。</summary>
    protected bool IsRunningForUser
    {
        get
        {
            var ids = ProcessIds();
            lock (_sync)
            {
                if (_worker is { } worker) ids.ExceptWith(worker.Started);
            }
            return ids.Count > 0;
        }
    }

    public async Task ConvertAsync(string input, string output, ConversionTarget target, CancellationToken cancellationToken)
    {
        var job = new Job(input, output, target);
        Worker worker;
        lock (_sync)
        {
            if (_disposed) throw new EngineException($"{Name} は終了しました");
            if (_worker is null || !_worker.TryPost(job)) (_worker = new Worker(this)).TryPost(job);
            worker = _worker;
        }
        if (await Task.WhenAny(job.Completion.Task, Task.Delay(Timeout, CancellationToken.None)) != job.Completion.Task)
        {
            _blockedUntil = DateTime.UtcNow + RetryAfter;
            _ = job.Completion.Task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            lock (_sync)
            {
                if (ReferenceEquals(_worker, worker)) _worker = null;
            }
            worker.Kill();
            throw new EngineException($"{Name} が応答しません（{Timeout.TotalSeconds:0} 秒）");
        }
        try
        {
            await job.Completion.Task;
        }
        catch (Exception ex) when (ex is not EngineException)
        {
            throw new EngineException($"{Name} で変換できません: {ex.Message}", ex);
        }
    }

    /// <summary>起動したままのものを終わらせる（アプリの終了時）。</summary>
    public void Dispose()
    {
        Worker? worker;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _worker;
            _worker = null;
        }
        worker?.Finish(TimeSpan.FromSeconds(3));
    }

    private HashSet<int> ProcessIds()
    {
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process) ids.Add(process.Id);
        }
        return ids;
    }

    private sealed record Job(string Input, string Output, ConversionTarget Target)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Office を 1 つ起動して、頼まれた文書を順に変換し、しばらく頼まれなければ終わるスレッド（STA）。</summary>
    private sealed class Worker
    {
        private readonly OfficeEngine _engine;
        private readonly HashSet<int> _before;
        private readonly System.Collections.Concurrent.BlockingCollection<Job> _jobs = [];
        private readonly Lock _sync = new();
        private readonly Thread _thread;
        private bool _closed;

        public Worker(OfficeEngine engine)
        {
            _engine = engine;
            _before = engine.ProcessIds();
            _thread = new Thread(Run) { IsBackground = true, Name = "FileDock " + engine.Name };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <summary>この変換のために起動したプロセス。</summary>
        public HashSet<int> Started { get; } = [];

        public bool TryPost(Job job)
        {
            lock (_sync)
            {
                if (_closed) return false;
                _jobs.Add(job);
                return true;
            }
        }

        public void Finish(TimeSpan timeout)
        {
            lock (_sync)
            {
                if (!_closed) _jobs.CompleteAdding();
                _closed = true;
            }
            if (!_thread.Join(timeout)) Kill();
        }

        private void Run()
        {
            using var retry = new RetryMessageFilter();
            dynamic? app = null;
            try
            {
                while (Next() is { } job)
                {
                    try
                    {
                        if (app is not null && !IsUsable(app))
                        {
                            Leave(app);
                            app = null;
                        }
                        app ??= Start();
                        _engine.Convert(app, job.Input, job.Output, job.Target);
                        job.Completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        job.Completion.TrySetException(ex);
                    }
                }
            }
            finally
            {
                if (app is not null) Close(app);
            }
        }

        private Job? Next()
        {
            if (_jobs.TryTake(out var job, IdleBeforeQuit)) return job;
            lock (_sync)
            {
                // 待ち終わりと同時に頼まれたものを落とさない
                if (_jobs.TryTake(out job)) return job;
                _closed = true;
                return null;
            }
        }

        private dynamic Start()
        {
            // PowerPoint は 1 つのプロセスを使い回すので、ユーザーが使っていれば、そこにつながってしまう
            if (!_engine.CanStart) throw new EngineException($"{_engine.Name} は使用中です");
            dynamic app;
            try
            {
                app = Activator.CreateInstance(Type.GetTypeFromProgID(_engine.ProgId, throwOnError: true)!)!;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                _engine._blockedUntil = DateTime.UtcNow + RetryAfter;
                Kill();
                throw new EngineException($"{_engine.Name} を起動できません", ex);
            }
            FindStarted();
            app.AutomationSecurity = ForceDisableMacros;
            _engine.Setup(app);
            return app;
        }

        /// <summary>前の変換から残っているものが使えるか（落ちた・ユーザーの文書が入ったなら使わない）。</summary>
        private bool IsUsable(dynamic app)
        {
            try
            {
                return _engine.OpenDocuments(app) == 0;
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                return false;
            }
        }

        private void Close(dynamic app)
        {
            if (!IsUsable(app))
            {
                Leave(app);
                return;
            }
            try
            {
                _engine.Quit(app);
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // 落ちている
            }
            Marshal.FinalReleaseComObject(app);
        }

        /// <summary>終わらせずに手を離す: ユーザーの文書が入っていれば見えるようにする。</summary>
        private void Leave(dynamic app)
        {
            try
            {
                if (_engine.OpenDocuments(app) > 0) app.Visible = true;
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // 落ちている
            }
            Marshal.FinalReleaseComObject(app);
            lock (_engine._sync) Started.Clear();
        }

        /// <summary>始める前には無く、自動操作用の引数（-Embedding）で起動したものが、この変換のためのもの。</summary>
        private List<int> FindStarted()
        {
            var ids = _engine.ProcessIds().Where(id => !_before.Contains(id)
                && ProcessCommandLine.Get(id).Contains("-Embedding", StringComparison.OrdinalIgnoreCase)).ToList();
            lock (_engine._sync) Started.UnionWith(ids);
            return ids;
        }

        public void Kill()
        {
            foreach (var id in FindStarted())
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    process.Kill();
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                {
                    // もう終わっている
                }
            }
        }
    }

    private string ProgId => progId;

    /// <summary>新しく起動してよいか。</summary>
    protected virtual bool CanStart => true;
}

internal sealed class WordEngine() : OfficeEngine("Word.Application", "WINWORD")
{
    // 開くときに渡す、合うはずのないパスワード。付けないと、保護された文書でパスワードを尋ねる窓が（見えないまま）出て止まる
    internal const string WrongPassword = "\u0001filedock\u0001";

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm", ".dot", ".dotx", ".dotm", ".rtf", ".wps", ".wpd", ".odt",
    };

    public override string Id => "word";
    public override string Name => "Word";
    public override bool Supports(string extension, ConversionTarget target) => target == ConversionTarget.Pdf && Extensions.Contains(extension);

    protected override void Setup(dynamic app)
    {
        app.Visible = false;
        app.DisplayAlerts = 0; // wdAlertsNone
    }

    protected override void Convert(dynamic app, string input, string output, ConversionTarget target)
    {
        dynamic document = app.Documents.Open(FileName: input, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
            PasswordDocument: WrongPassword, Visible: false, NoEncodingDialog: true);
        try
        {
            // 17 = PDF、OptimizeFor 0 = 印刷用、Item 0 = 文書の中身だけ（コメント・変更履歴の欄を付けない）
            document.ExportAsFixedFormat(OutputFileName: output, ExportFormat: 17, OpenAfterExport: false, OptimizeFor: 0, Item: 0);
        }
        finally
        {
            document.Close(SaveChanges: 0);
        }
    }

    protected override int OpenDocuments(dynamic app) => (int)app.Documents.Count;

    protected override void Quit(dynamic app) => app.Quit(SaveChanges: 0);
}

/// <summary>
/// PowerPoint は 1 つのプロセスを使い回すので、ユーザーが使っている間は触らない（LibreOffice に回る）。
/// </summary>
internal sealed class PowerPointEngine() : OfficeEngine("PowerPoint.Application", "POWERPNT")
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".ppsm", ".pot", ".potx", ".potm", ".odp",
    };

    public override string Id => "ppt";
    public override string Name => "PowerPoint";
    public override bool CanRun => base.CanRun && !IsRunningForUser;
    protected override bool CanStart => !IsRunningForUser;
    public override bool Supports(string extension, ConversionTarget target) => target == ConversionTarget.Pdf && Extensions.Contains(extension);

    protected override void Setup(dynamic app) => app.DisplayAlerts = 1; // ppAlertsNone

    protected override void Convert(dynamic app, string input, string output, ConversionTarget target)
    {
        // 窓を作らずに開く（ReadOnly = true、Untitled = false、WithWindow = false）
        dynamic presentation = app.Presentations.Open(input, -1, 0, 0);
        try
        {
            presentation.SaveAs(output, 32); // ppSaveAsPDF
        }
        finally
        {
            presentation.Close();
        }
    }

    protected override int OpenDocuments(dynamic app) => (int)app.Presentations.Count;
}

/// <summary>Excel は LibreOffice が無いときだけ使う（表は .xlsx を自前で読むので、ふつうは要らない）。</summary>
internal sealed class ExcelEngine() : OfficeEngine("Excel.Application", "EXCEL")
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xls", ".xlsx", ".xlsm", ".xlsb", ".xlt", ".xltx", ".xltm", ".ods",
    };

    public override string Id => "excel";
    public override string Name => "Excel";
    protected override TimeSpan Timeout => TimeSpan.FromSeconds(40);
    public override bool Supports(string extension, ConversionTarget target) => Extensions.Contains(extension);

    protected override void Setup(dynamic app)
    {
        app.Visible = false;
        app.DisplayAlerts = false;
    }

    protected override void Convert(dynamic app, string input, string output, ConversionTarget target)
    {
        dynamic workbook = app.Workbooks.Open(Filename: input, UpdateLinks: 0, ReadOnly: true, Password: WordEngine.WrongPassword,
            IgnoreReadOnlyRecommended: true, AddToMru: false);
        try
        {
            if (target == ConversionTarget.Pdf) workbook.ExportAsFixedFormat(0, output);
            else workbook.SaveAs(output, 51); // xlOpenXMLWorkbook
        }
        finally
        {
            workbook.Close(false);
        }
    }

    protected override int OpenDocuments(dynamic app) => (int)app.Workbooks.Count;
}

/// <summary>相手が忙しい（起動の途中など）ときの「後でもう一度」に、10 秒まで待って繰り返す。</summary>
internal sealed class RetryMessageFilter : RetryMessageFilter.IOleMessageFilter, IDisposable
{
    private const int RetryLimitMs = 10_000;
    private readonly IOleMessageFilter? _previous;

    public RetryMessageFilter() => _ = CoRegisterMessageFilter(this, out _previous);

    public void Dispose() => _ = CoRegisterMessageFilter(_previous, out _);

    public int HandleInComingCall(int callType, nint taskCaller, int tickCount, nint interfaceInfo) => 0; // SERVERCALL_ISHANDLED

    // rejectType 2 = SERVERCALL_RETRYLATER。0〜99 はすぐ、100 以上はその ms 待って繰り返す。-1 は取り消し
    public int RetryRejectedCall(nint taskCallee, int tickCount, int rejectType) => rejectType == 2 && tickCount < RetryLimitMs ? 150 : -1;

    public int MessagePending(nint taskCallee, int tickCount, int pendingType) => 2; // PENDINGMSG_WAITDEFPROCESS

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);

    [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig] int HandleInComingCall(int callType, nint taskCaller, int tickCount, nint interfaceInfo);
        [PreserveSig] int RetryRejectedCall(nint taskCallee, int tickCount, int rejectType);
        [PreserveSig] int MessagePending(nint taskCallee, int tickCount, int pendingType);
    }
}

/// <summary>ほかのプロセスのコマンドライン（読めなければ空）。</summary>
internal static class ProcessCommandLine
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    public static string Get(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == 0) return string.Empty;
        var buffer = Marshal.AllocHGlobal(65_536 + 64);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, 65_536 + 64, out _) != 0) return string.Empty;
            // UNICODE_STRING（長さのバイト数、確保した長さ、文字の場所）
            var length = Marshal.ReadInt16(buffer) & 0xFFFF;
            var text = Marshal.ReadIntPtr(buffer, nint.Size);
            return text == 0 ? string.Empty : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int informationClass, nint information, int length, out int returnLength);
}
