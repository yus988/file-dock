using System.Text.RegularExpressions;

namespace FileDock.Core.Tests;

/// <summary>
/// 「FileDock が自分で通信するのは更新の確認だけ」を repo の中で強制する（README「通信について」、DESIGN 8.1）。
/// 通信の部品を使ってよいのは <see cref="AllowedFiles"/> だけ。ほかのファイルで使ったら失敗する。
/// 新しく通信が要るときは、ここに足すだけでなく README の一覧も直す。
/// </summary>
public class NetworkAccessTests
{
    /// <summary>通信してよいファイル（repo の root からの相対パス、/ 区切り）。</summary>
    private static readonly string[] AllowedFiles =
    [
        "src/FileDock.App/Services/UpdateService.cs", // GitHub の Release の確認とインストーラーのダウンロード
    ];

    // C#: HTTP・ソケット・WebSocket・名前解決・ブラウザの部品
    private static readonly Regex CSharpNetwork = new(
        @"\b(HttpClient|HttpClientHandler|SocketsHttpHandler|HttpWebRequest|WebRequest|WebClient|TcpClient|TcpListener|UdpClient|ClientWebSocket|NetworkStream|Dns\.|WebView2|CoreWebView2)\b|System\.Net\.(Http|Sockets|WebSockets)",
        RegexOptions.Compiled);

    // C/C++（native/）: Windows の通信の API・ライブラリ
    private static readonly Regex NativeNetwork = new(
        @"\b(winhttp|wininet|winsock2?|ws2_32|WSAStartup|curl|InternetOpen|WinHttpOpen|URLDownloadToFile|urlmon)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact]
    public void OnlyTheUpdateCheckUsesTheNetwork()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        foreach (var file in SourceFiles(root, "src", "*.cs"))
        {
            var rel = Relative(root, file);
            if (AllowedFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) continue;
            Collect(file, rel, CSharpNetwork, offenders);
        }
        foreach (var pattern in new[] { "*.cpp", "*.h", "*.hpp", "CMakeLists.txt", "vcpkg.json" })
        foreach (var file in SourceFiles(root, "native", pattern))
            Collect(file, Relative(root, file), NativeNetwork, offenders);

        Assert.True(offenders.Count == 0,
            "通信の部品は更新の確認（" + string.Join(", ", AllowedFiles) + "）でだけ使う決まりです。README の「通信について」も見てください:\n"
            + string.Join("\n", offenders));
    }

    [Fact]
    public void TheAllowedFilesExist()
    {
        var root = RepoRoot();
        foreach (var rel in AllowedFiles) Assert.True(File.Exists(Path.Combine(root, rel)), rel);
    }

    private static void Collect(string file, string rel, Regex pattern, List<string> offenders)
    {
        var lineNo = 0;
        foreach (var line in File.ReadLines(file))
        {
            lineNo++;
            var code = StripLineComment(line);
            if (pattern.IsMatch(code)) offenders.Add($"{rel}:{lineNo}: {line.Trim()}");
        }
    }

    // 行のコメント（// 以降）は見ない（説明の文で部品の名前を書くことがあるため）
    private static string StripLineComment(string line)
    {
        var i = line.IndexOf("//", StringComparison.Ordinal);
        return i < 0 ? line : line[..i];
    }

    private static IEnumerable<string> SourceFiles(string root, string dir, string pattern)
    {
        var path = Path.Combine(root, dir);
        if (!Directory.Exists(path)) return [];
        return Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(Relative(root, f)));
    }

    private static bool IsBuildOutput(string rel)
        => rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("native/step2mesh/build/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("native/step2mesh/out/", StringComparison.OrdinalIgnoreCase);

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FileDock.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("FileDock.sln が見つかりません。");
    }
}
