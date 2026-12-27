namespace FileDock.Documents.Conversion;

/// <summary>変換の結果。Path は変換したファイル（キャッシュの中。消さない・書き換えない）。</summary>
public sealed record ConversionResult(string Path, string EngineName, bool FromCache);

/// <summary>
/// 文書を、見るための形式（PDF・.xlsx）に変換する（DESIGN 4.14.4）。
/// Word・PowerPoint の文書は Office（文字の並びが原本どおり）、無い・使えない・失敗したら LibreOffice。表は LibreOffice、無ければ Excel。
/// HTML・SVG は画面なしの Edge。1 つずつ順に変換し、結果はキャッシュに残す。
/// </summary>
public sealed class DocumentConverter : IDisposable
{
    private readonly ConversionCache _cache;
    private readonly string _workRoot;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<(string Key, string Engine)> _failed = [];
    private readonly WordEngine _word = new();
    private readonly PowerPointEngine _powerPoint = new();
    private readonly ExcelEngine _excel = new();
    private readonly LibreOfficeEngine _libreOffice;
    private readonly BrowserEngine _browser;
    private bool _cleaned;

    /// <param name="directory">キャッシュ・作業用のフォルダ（既定は %LOCALAPPDATA%\FileDock\doc-cache）。</param>
    public DocumentConverter(string? directory = null, Action<string>? log = null)
    {
        directory ??= DefaultDirectory;
        _cache = new ConversionCache(directory);
        _workRoot = Path.Combine(directory, "work");
        _libreOffice = new LibreOfficeEngine(Path.Combine(directory, "lo-profile"));
        _browser = new BrowserEngine(Path.Combine(directory, "web-profile"));
        _log = log ?? (_ => { });
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileDock", "doc-cache");

    /// <summary>起動したままの Office を終わらせる。</summary>
    public void Dispose()
    {
        _word.Dispose();
        _powerPoint.Dispose();
        _excel.Dispose();
    }

    /// <summary>先に使う順の候補。</summary>
    /// <param name="officeOnly">Word・PowerPoint 自身で変換するときだけ（「原本どおり」の表示。LibreOffice は、並びが原本と変わる）。</param>
    internal IReadOnlyList<IDocumentEngine> EnginesFor(string path, ConversionTarget target, bool officeOnly = false)
    {
        var extension = Path.GetExtension(path);
        IDocumentEngine[] order = extension.ToLowerInvariant() is ".odt" or ".ott" or ".odp" or ".otp"
            ? [_libreOffice, _word, _powerPoint]
            : [_word, _powerPoint, _libreOffice, _excel, _browser];
        return order.Where(e => e.Supports(extension, target) && (!officeOnly || e == _word || e == _powerPoint)).ToList();
    }

    /// <summary>
    /// 変換に使うプログラムの名前（「Word」）。使えるものが無ければ null。
    /// officeOnly では、入っていれば、使用中でも名前を返す（変換を頼むと DocumentBusyException になる）。
    /// </summary>
    public string? EngineNameFor(string path, ConversionTarget target, bool officeOnly = false) => EnginesFor(path, target, officeOnly).FirstOrDefault(e => officeOnly ? e.IsInstalled : e.CanRun)?.Name;

    /// <summary>変換済みならそのファイル。</summary>
    public ConversionResult? TryGetCached(string path, ConversionTarget target, bool officeOnly = false)
    {
        try
        {
            return Lookup(ConversionCache.KeyFor(path, target), path, target, officeOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private ConversionResult? Lookup(string key, string path, ConversionTarget target, bool officeOnly)
    {
        foreach (var engine in EnginesFor(path, target, officeOnly))
        {
            if (_cache.TryGet(key, engine.Id, target) is { } cached) return new ConversionResult(cached, engine.Name, true);
            // 先の候補が今は使えるなら、後の候補（代わりに使った LibreOffice）の結果より、そちらで変換し直す
            if (engine.CanRun && !HasFailed(key, engine)) return null;
        }
        return null;
    }

    private bool HasFailed(string key, IDocumentEngine engine)
    {
        lock (_failed) return _failed.Contains((key, engine.Id));
    }

    /// <summary>
    /// 変換する（変換済みならすぐ返す）。progress には「Word で変換中…」が入る。
    /// 表示できない理由は DocumentReadException（Message をそのまま出す）。取り消すと OperationCanceledException。
    /// </summary>
    public async Task<ConversionResult> ConvertAsync(string path, ConversionTarget target, IProgress<string>? progress, CancellationToken cancellationToken, bool officeOnly = false)
    {
        await _gate.WaitAsync(cancellationToken);
        Task<ConversionResult> work;
        try
        {
            work = RunAndReleaseAsync(path, target, officeOnly, progress, cancellationToken);
        }
        catch
        {
            _gate.Release();
            throw;
        }
        // 頼んだ側が待つのをやめても、Office の変換は最後まで行ってキャッシュに残す（その間は次の変換を待たせる）
        _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return await work.WaitAsync(cancellationToken);
    }

    private async Task<ConversionResult> RunAndReleaseAsync(string path, ConversionTarget target, bool officeOnly, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => RunAsync(path, target, officeOnly, progress, cancellationToken), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ConversionResult> RunAsync(string path, ConversionTarget target, bool officeOnly, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        CleanWork();
        string key;
        try
        {
            key = ConversionCache.KeyFor(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを読み込めませんでした", ex);
        }
        if (Lookup(key, path, target, officeOnly) is { } cached) return cached;
        var engines = EnginesFor(path, target, officeOnly).Where(e => e.CanRun && !HasFailed(key, e)).ToList();
        if (officeOnly && engines.Count == 0 && EnginesFor(path, target, officeOnly).FirstOrDefault(e => e.IsInstalled && !e.CanRun) is { } busy)
            throw new DocumentBusyException($"{busy.Name} が使用中か、応答しなかったため、いまは変換できません（{busy.Name} を閉じてから「原本どおり」を押すと、変換します）");
        if (engines.Count == 0) throw new DocumentReadException("この種類の文書を表示できませんでした");

        var folder = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var input = await SafeCopy.CreateAsync(path, folder, cancellationToken);
            foreach (var engine in engines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"{engine.Name} で変換中…");
                var output = Path.Combine(folder, "out" + (target == ConversionTarget.Pdf ? ".pdf" : ".xlsx"));
                if (engine is BrowserEngine browser) browser.SourceFolder = Path.GetDirectoryName(Path.GetFullPath(path));
                var started = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    await engine.ConvertAsync(input, output, target, engine.RunsToCompletion ? CancellationToken.None : cancellationToken);
                    if (new FileInfo(output) is not { Exists: true, Length: > 0 }) throw new EngineException($"{engine.Name} で変換できません");
                    _log($"文書の変換: {engine.Name} {started.ElapsedMilliseconds} ms: {path}");
                    return new ConversionResult(_cache.Put(key, engine.Id, target, output), engine.Name, false);
                }
                catch (EngineException ex)
                {
                    _log($"文書の変換に失敗: {engine.Name} {started.ElapsedMilliseconds} ms: {path}: {ex.Message}");
                    // 同じ文書で同じ失敗を繰り返さない（アプリを開き直すか、文書を保存し直せば、また試す）
                    if (engine.CanRun) lock (_failed) _failed.Add((key, engine.Id));
                }
            }
            throw new DocumentReadException("文書を開けませんでした（壊れているか、パスワードで保護されているか、対応していない形式です）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("文書を変換できませんでした", ex);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>前に途中で終わった作業用のフォルダ（文書の写し）を消す。使い始めに 1 回だけ。</summary>
    private void CleanWork()
    {
        if (_cleaned) return;
        _cleaned = true;
        _cache.Trim();
        if (!Directory.Exists(_workRoot)) return;
        foreach (var folder in Directory.EnumerateDirectories(_workRoot))
        {
            // 別に起動している FileDock の作業中のものは残す
            if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddHours(-1)) DeleteFolder(folder);
        }
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 変換プログラムが閉じるまで少し待つ。残っても次の起動で消す
                Thread.Sleep(200);
            }
        }
    }
}
