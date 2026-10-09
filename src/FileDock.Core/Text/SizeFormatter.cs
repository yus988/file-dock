namespace FileDock.Core.Text;

public static class SizeFormatter
{
    /// <summary>エクスプローラーの詳細表示と同じ: KB 単位で切り上げ、桁区切り付き（0 → "0 KB"、1 → "1 KB"、1536000 → "1,500 KB"）。</summary>
    public static string FormatKilobytes(long bytes) => throw new NotImplementedException();

    /// <summary>ステータスバー用の短い表記（"812 バイト"、"1.4 KB"、"23.5 MB"、"1.02 GB"）。</summary>
    public static string FormatShort(long bytes) => throw new NotImplementedException();
}
