using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MiruDock.Documents.Archives;

/// <summary>Windows に付いている tar.exe（libarchive）の一覧（-tvf）を読む。7z・rar・bz2・xz・zst・lzh・cab・iso とその tar。</summary>
internal static partial class ExternalTar
{
    private static readonly string TarPath = Path.Combine(Environment.SystemDirectory, "tar.exe");

    // 例: "-rw-r--r--  0 user group     1234 12 26 18:00 dir/name"。月は数字か英語の略、年が違えば時刻の代わりに年
    [GeneratedRegex(@"^(?<mode>[-dlbcpsh?])\S{9}\S*\s+\d+\s+.*?\s(?<size>\d+)\s+(?<month>\d{1,2}月?|\p{L}{3,4}\.?)\s+(?<day>\d{1,2})\s+(?<time>\d{1,2}:\d{2}|\d{4})\s(?<name>.+)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex LinePattern();

    public static void Read(string path, ArchiveListing.Collector list, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (!File.Exists(TarPath)) throw new DocumentReadException("この形式の一覧に使う tar.exe がありません");

        // bsdtar の出力は Windows の ANSI の文字コード（日本語の Windows は CP932）
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;
        var info = new ProcessStartInfo(TarPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
            // libarchive は一部の形式で外部の展開プログラムを呼ぶので、作業フォルダを書き込めない場所にする
            WorkingDirectory = Environment.SystemDirectory,
        };
        info.ArgumentList.Add("-tvf");
        info.ArgumentList.Add(Path.GetFullPath(path));

        using var process = Process.Start(info) ?? throw new DocumentReadException("tar.exe を起動できません");
        var timedOut = false;
        using var timer = new Timer(_ =>
        {
            timedOut = true;
            Kill(process);
        }, null, limit, Timeout.InfiniteTimeSpan);
        using var registration = cancellationToken.Register(() => Kill(process));
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (errors)
            {
                if (errors.Length < 8192) errors.AppendLine(e.Data);
            }
        };
        try
        {
            process.StandardInput.Close();
            process.BeginErrorReadLine();
            while (process.StandardOutput.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!AddLine(line, list, encoding)) break;
            }
        }
        finally
        {
            if (list.Truncated) Kill(process);
            // 終わらないまま残さない
            if (!process.WaitForExit(2000)) Kill(process);
        }
        process.WaitForExit();
        cancellationToken.ThrowIfCancellationRequested();

        if (timedOut)
        {
            if (list.Count == 0) throw new DocumentReadException("一覧の読み取りが時間内に終わりません");
            list.Truncated = true;
            return;
        }
        if (list.Truncated || process.ExitCode == 0) return;

        string message;
        lock (errors) message = errors.ToString();
        if (message.Contains("ncrypt", StringComparison.Ordinal) || message.Contains("passphrase", StringComparison.OrdinalIgnoreCase))
            throw new DocumentReadException("暗号化されているため一覧を読めません");
        if (list.Count > 0)
        {
            // この PC の文字コードで表せない名前は、bsdtar が飛ばして失敗で終わる
            if (message.Contains("unreadable filename", StringComparison.Ordinal)) list.SkippedSome = true;
            else list.Truncated = true;
            return;
        }
        // tar でない単独の圧縮（.bz2 .xz .zst）は、中の名前だけを出す
        if (SingleCompressedName(path) is { } inner)
        {
            list.Add(inner, -1, File.GetLastWriteTime(path), false);
            return;
        }
        throw new DocumentReadException("圧縮ファイルを読めません（壊れているか、対応していない形式です）");
    }

    private static string? SingleCompressedName(string path)
    {
        var head = new byte[6];
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length) return null;
        }
        var matches = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".bz2" => head.AsSpan().StartsWith("BZh"u8),
            ".xz" => head.AsSpan().StartsWith(new byte[] { 0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0 }),
            ".zst" => head.AsSpan().StartsWith(new byte[] { 0x28, 0xB5, 0x2F, 0xFD }),
            _ => false,
        };
        var name = Path.GetFileNameWithoutExtension(path);
        return matches && !name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    private static bool AddLine(string line, ArchiveListing.Collector list, Encoding encoding)
    {
        var match = LinePattern().Match(line);
        if (!match.Success) return true;
        var mode = match.Groups["mode"].Value[0];
        var name = match.Groups["name"].Value;
        if (mode == 'l')
        {
            var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow > 0) name = name[..arrow];
        }
        name = Unescape(name, encoding);
        // iso の先頭に出る "." は Collector が捨てる
        if (name == "..") return true;
        var isFolder = mode == 'd';
        long.TryParse(match.Groups["size"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size);
        return list.Add(name, isFolder ? 0 : size, ParseDate(match, DateTime.Now), isFolder);
    }

    /// <summary>bsdtar の名前の "\\" と 8 進の "\ooo"（表示できないバイト）を戻す。</summary>
    internal static string Unescape(string name, Encoding encoding)
    {
        if (!name.Contains('\\')) return name;
        var result = new StringBuilder(name.Length);
        var bytes = new List<byte>();
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '\\' && i + 3 < name.Length && IsOctal(name[i + 1]) && IsOctal(name[i + 2]) && IsOctal(name[i + 3]))
            {
                bytes.Add((byte)((name[i + 1] - '0') * 64 + (name[i + 2] - '0') * 8 + (name[i + 3] - '0')));
                i += 3;
                continue;
            }
            Flush();
            if (name[i] == '\\' && i + 1 < name.Length && name[i + 1] == '\\') i++;
            result.Append(name[i]);
        }
        Flush();
        return result.ToString();

        static bool IsOctal(char c) => c is >= '0' and <= '7';

        void Flush()
        {
            if (bytes.Count == 0) return;
            result.Append(encoding.GetString(bytes.ToArray()));
            bytes.Clear();
        }
    }

    private static DateTime? ParseDate(Match match, DateTime now)
    {
        var text = match.Groups["month"].Value.TrimEnd('.', '月');
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var month))
        {
            month = Array.FindIndex(CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames,
                m => m.Length > 0 && m.Equals(text, StringComparison.OrdinalIgnoreCase)) + 1;
        }
        var day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
        var time = match.Groups["time"].Value;
        var colon = time.IndexOf(':');
        var year = colon < 0 ? int.Parse(time, CultureInfo.InvariantCulture) : now.Year;
        var hour = colon < 0 ? 0 : int.Parse(time[..colon], CultureInfo.InvariantCulture);
        var minute = colon < 0 ? 0 : int.Parse(time[(colon + 1)..], CultureInfo.InvariantCulture);
        if (year is < 1 or > 9999 || month is < 1 or > 12 || hour > 23 || minute > 59) return null;
        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            // 年の無い 2/29 は前の年
            if (colon < 0 || month != 2 || day != 29) return null;
            while (!DateTime.IsLeapYear(year)) year--;
        }
        var date = new DateTime(year, month, day, hour, minute, 0);
        // 年の省かれた日時は直近の半年なので、先の日付になったら前の年
        return colon >= 0 && date > now.AddDays(2) && year > 1 && !(month == 2 && day == 29) ? date.AddYears(-1) : date;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 終わりかけ・破棄済み
        }
    }
}
