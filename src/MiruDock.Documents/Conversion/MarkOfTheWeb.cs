namespace MiruDock.Documents.Conversion;

/// <summary>
/// 「インターネットから入手した」の印（ブラウザ・メールソフトが付ける Zone.Identifier）。
/// Office は、この印のある文書を保護ビュー（隔離した表示）で開く。変換ではその隔離が無いので、印のある文書は自動では変換しない。
/// </summary>
public static class MarkOfTheWeb
{
    public static bool IsFromInternet(string path)
    {
        try
        {
            using var stream = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var buffer = new char[4096];
            return HasInternetZone(new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // 印が無い・NTFS ではない
            return false;
        }
    }

    /// <summary>ZoneId が 3（インターネット）か 4（制限付きサイト）。</summary>
    internal static bool HasInternetZone(string content)
    {
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(trimmed["ZoneId=".Length..].Trim(), out var zone)) return zone >= 3;
        }
        return false;
    }
}
