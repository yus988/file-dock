using System.Security.Cryptography;

namespace FileDock.Core.Updates;

/// <summary>落としたインストーラーが、リリースの asset と同じ物かを確かめる（DESIGN 8.1）。</summary>
public static class SetupDownloadVerifier
{
    /// <summary>大きさと（GitHub が digest を出していれば）SHA-256 を照合する。合っていれば null、違えば理由。</summary>
    public static string? Verify(string path, ReleaseAsset asset)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return "落としたファイルが見つかりません。";
        if (asset.Size > 0 && info.Length != asset.Size)
            return $"大きさがリリースと違います（{info.Length:N0} バイト、リリースは {asset.Size:N0} バイト）。";
        if (asset.Sha256 is { } expected)
        {
            string actual;
            using (var stream = File.OpenRead(path)) actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!string.Equals(actual, expected, StringComparison.Ordinal)) return "SHA-256 がリリースと違います。";
        }
        return null;
    }
}
