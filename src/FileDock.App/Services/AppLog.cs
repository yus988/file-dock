using System.IO;
using System.Text;

namespace FileDock.App.Services;

/// <summary>DataDirectory\logs\FileDock-yyyyMMdd.log への簡易ログ。失敗しても例外を投げない。</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static void Initialize(string dataDirectory)
    {
        _directory = Path.Combine(dataDirectory, "logs");
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var dir = _directory;
            if (dir is null) return;
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').AppendLine(message);
            if (ex is not null) sb.AppendLine(ex.ToString());
            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, $"FileDock-{DateTime.Now:yyyyMMdd}.log"), sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // ログの失敗でアプリを止めない
        }
    }
}
