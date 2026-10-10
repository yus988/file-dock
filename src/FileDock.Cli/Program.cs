using System.Text;

namespace FileDock.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        // パイプ越しでも日本語が化けないように、入出力とも UTF-8（BOM なし）
        var utf8 = new UTF8Encoding(false);
        Console.OutputEncoding = utf8;
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        using var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
        using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
        return TagCli.Run(args, stdout, stderr, stdin, Environment.CurrentDirectory);
    }
}
