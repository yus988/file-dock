using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FileDock.Model3D.IO;

/// <summary>
/// STEP・IGES を変換プログラム fd-step2mesh.exe（Open CASCADE）で三角形（.fdmesh）にする。結果はキャッシュする。
/// 呼び出し: <c>fd-step2mesh.exe &lt;入力&gt; &lt;出力&gt; [--deflection &lt;相対値&gt;] [--angle &lt;ラジアン&gt;]</c>。
/// 標準エラーの "progress: …" の行を進み具合として返す。終了コード 0 成功・1 引数・2 読めない・3 形が空・4 書けない。
/// 取り消したらプロセスを止める。
/// </summary>
public sealed class StepConverter
{
    public const string ExecutableName = "fd-step2mesh.exe";

    /// <param name="executablePath">変換プログラム。既定は呼び出したアプリの exe と同じフォルダの step2mesh\fd-step2mesh.exe。</param>
    /// <param name="cache">変換結果のキャッシュ（null ならキャッシュしない。一時ファイルに書いて読んだら消す）。</param>
    public StepConverter(string? executablePath = null, ModelCache? cache = null)
    {
        ExecutablePath = executablePath ?? DefaultExecutablePath;
        Cache = cache;
    }

    public static string DefaultExecutablePath => Path.Combine(AppContext.BaseDirectory, "step2mesh", ExecutableName);

    public string ExecutablePath { get; }

    public ModelCache? Cache { get; }

    /// <summary>形の細かさ（相対の弦の高さ。null なら変換プログラムの既定）。</summary>
    public double? Deflection { get; init; }

    /// <summary>角度の細かさ（ラジアン。null なら変換プログラムの既定）。</summary>
    public double? AngularDeflection { get; init; }

    /// <summary>キャッシュに無い変換で、変換プログラムを待つ上限。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    public bool IsAvailable => File.Exists(ExecutablePath);

    /// <summary>
    /// 変換した .fdmesh のパスを返す（キャッシュがあればそれ）。キャッシュが無いときは呼び出し側が読んだ後に消す（OwnsFile = true）。
    /// </summary>
    /// <param name="writeStep">input が STEP・IGES でないとき、STEP に直して書く処理（Fusion など）。キャッシュは input で引く。</param>
    public async Task<(string Path, bool OwnsFile)> ConvertAsync(string input, IProgress<ModelLoadProgress>? progress, CancellationToken cancellationToken,
        Action<Stream>? writeStep = null)
    {
        var info = new FileInfo(input);
        if (!info.Exists) throw new ModelLoadException("ファイルがありません");
        var key = CacheKey(info);
        if (Cache?.TryGet(key) is { } cached) return (cached, false);
        if (!IsAvailable)
            throw new ModelLoadException("STEP の表示には変換プログラムが要ります（step2mesh\\fd-step2mesh.exe）");

        var outputFolder = Cache?.Directory ?? Path.GetTempPath();
        Directory.CreateDirectory(outputFolder);
        var temp = Path.Combine(outputFolder, $"{key}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (writeStep is null)
            {
                await RunAsync(input, temp, progress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var step = temp + ".step";
                try
                {
                    using (var stream = new FileStream(step, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) writeStep(stream);
                    await RunAsync(step, temp, progress, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    TryDelete(step);
                }
            }
            if (Cache is null) return (temp, true);
            var path = Cache.Put(key, temp);
            return (path, false);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private async Task RunAsync(string input, string output, IProgress<ModelLoadProgress>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(input);
        psi.ArgumentList.Add(output);
        if (Deflection is { } d)
        {
            psi.ArgumentList.Add("--deflection");
            psi.ArgumentList.Add(d.ToString("R", CultureInfo.InvariantCulture));
        }
        if (AngularDeflection is { } a)
        {
            psi.ArgumentList.Add("--angle");
            psi.ArgumentList.Add(a.ToString("R", CultureInfo.InvariantCulture));
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var lastError = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not { } line) return;
            var trimmed = line.Trim();
            if (trimmed.StartsWith("progress:", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new ModelLoadProgress(StageText(trimmed["progress:".Length..].Trim())));
                return;
            }
            lock (lastError)
            {
                if (trimmed.Length > 0)
                {
                    if (lastError.Length > 0) lastError.Append(' ');
                    lastError.Append(trimmed);
                    if (lastError.Length > 400) lastError.Remove(0, lastError.Length - 400);
                }
            }
        };
        process.OutputDataReceived += (_, _) => { };
        try
        {
            if (!process.Start()) throw new ModelLoadException("変換プログラムを起動できません");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ModelLoadException($"変換プログラムを起動できません（{ex.Message}）", ex);
        }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (ct.IsCancellationRequested) throw;
            throw new ModelLoadException("変換に時間がかかりすぎたため止めました");
        }
        // 標準エラーの残りを読み終える
        process.WaitForExit();
        var code = process.ExitCode;
        if (code == 0)
        {
            if (!File.Exists(output)) throw new ModelLoadException("変換プログラムが結果を書きませんでした");
            return;
        }
        string detail;
        lock (lastError) detail = lastError.ToString();
        throw new ModelLoadException(ExitCodeMessage(code) + (detail.Length > 0 ? $"（{detail}）" : string.Empty));
    }

    internal static string ExitCodeMessage(int code) => code switch
    {
        1 => "変換プログラムの呼び出しが正しくありません",
        2 => "STEP・IGES として読めません",
        3 => "形が空です（三角形にできる面がありません）",
        4 => "変換結果を書けません",
        _ => $"変換に失敗しました（終了コード {code}）",
    };

    private static string StageText(string stage) => stage.ToLowerInvariant() switch
    {
        "read" or "reading" => "STEP を読み込み中…",
        "transfer" => "形を組み立て中…",
        "mesh" or "meshing" => "三角形に分割中…",
        "write" or "writing" => "書き出し中…",
        _ => $"STEP を変換中…（{stage}）",
    };

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // もう終わっている
        }
    }

    /// <summary>キャッシュの名前: パス（大文字小文字を区別しない）・大きさ・更新日時・変換の設定のハッシュ。</summary>
    internal string CacheKey(FileInfo info)
    {
        var text = string.Join('|',
            info.FullName.ToUpperInvariant(),
            info.Length.ToString(CultureInfo.InvariantCulture),
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            Deflection?.ToString("R", CultureInfo.InvariantCulture) ?? "-",
            AngularDeflection?.ToString("R", CultureInfo.InvariantCulture) ?? "-");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 後で消える（一時フォルダ・キャッシュの整理）
        }
    }
}
