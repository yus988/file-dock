using System.Text;

namespace FileDock.Documents.Tests;

/// <summary>試験の見本を置く一時フォルダ。</summary>
public abstract class TempDirTest : IDisposable
{
    protected static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
    protected static readonly Encoding Jis = CodePagesEncodingProvider.Instance.GetEncoding(50220)!;

    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    protected TempDirTest() => Directory.CreateDirectory(Dir);

    protected string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(Dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }
}
