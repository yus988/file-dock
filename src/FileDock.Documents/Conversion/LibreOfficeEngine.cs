using Microsoft.Win32;

namespace FileDock.Documents.Conversion;

/// <summary>
/// LibreOffice（画面なし）で変換する。ユーザーの LibreOffice とは別のプロファイルで動かすので、開いている文書・設定に影響しない。
/// このプロファイルでは、マクロ・外部へのリンクの更新・通信を止める。
/// </summary>
internal sealed class LibreOfficeEngine(string profileDirectory) : IDocumentEngine
{
    private static readonly HashSet<string> PdfExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm", ".dot", ".dotx", ".dotm", ".rtf", ".odt", ".ott", ".fodt", ".wps", ".wpd",
        ".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".ppsm", ".pot", ".potx", ".potm", ".odp", ".otp", ".fodp",
        ".odg", ".vsd", ".vsdx", ".pub", ".emf", ".wmf",
        ".xls", ".xlsx", ".xlsm", ".xlsb", ".xlt", ".xltx", ".xltm", ".ods", ".ots", ".fods",
    };

    private static readonly HashSet<string> SheetExtensions = new(StringComparer.OrdinalIgnoreCase) { ".xls", ".xlsb", ".xlt", ".ods", ".ots", ".fods" };

    private readonly Lazy<string?> _program = new(FindProgram);

    public string Id => "lo";
    public string Name => "LibreOffice";
    public bool CanRun => _program.Value is not null;
    public bool RunsToCompletion => false;

    public bool Supports(string extension, ConversionTarget target) =>
        target == ConversionTarget.Pdf ? PdfExtensions.Contains(extension) : SheetExtensions.Contains(extension);

    public async Task ConvertAsync(string input, string output, ConversionTarget target, CancellationToken cancellationToken)
    {
        PrepareProfile();
        var folder = Path.GetDirectoryName(output)!;
        var type = target == ConversionTarget.Pdf ? "pdf" : "xlsx";
        // 初回はプロファイルを作るので十数秒かかる
        await ExternalProcess.RunAsync(_program.Value!,
        [
            "-env:UserInstallation=" + new Uri(profileDirectory).AbsoluteUri,
            "--headless", "--norestore", "--nodefault", "--nofirststartwizard", "--nolockcheck",
            "--convert-to", type, "--outdir", folder, input,
        ], folder, TimeSpan.FromSeconds(90), cancellationToken);
        // 失敗しても終了コードは 0 なので、出来た物で判断する
        var made = Path.Combine(folder, Path.GetFileNameWithoutExtension(input) + "." + type);
        if (!File.Exists(made)) throw new EngineException("LibreOffice で変換できません");
        if (!string.Equals(made, output, StringComparison.OrdinalIgnoreCase)) File.Move(made, output, overwrite: true);
    }

    private static string? FindProgram()
    {
        var folders = new List<string?>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\LibreOffice\UNO\InstallPath");
            folders.Add(key?.GetValue(null) as string);
        }
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program"));
        // soffice.com は終わるまで待つ（soffice.exe は画面用）
        return folders.Where(f => !string.IsNullOrEmpty(f)).Select(f => Path.Combine(f!, "soffice.com")).FirstOrDefault(File.Exists);
    }

    private void PrepareProfile()
    {
        var user = Path.Combine(profileDirectory, "user");
        var settings = Path.Combine(user, "registrymodifications.xcu");
        if (File.Exists(settings)) return;
        Directory.CreateDirectory(user);
        File.WriteAllText(settings, ProfileSettings);
    }

    // マクロは最も厳しく・実行しない、外部のリンクは更新しない、埋め込みの部品は動かさない、
    // 通信は存在しない代理サーバーへ向けて止める（リンクした画像などを取りに行かないように）
    internal const string ProfileSettings = """
        <?xml version="1.0" encoding="UTF-8"?>
        <oor:items xmlns:oor="http://openoffice.org/2001/registry" xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
        <item oor:path="/org.openoffice.Office.Common/Misc"><prop oor:name="FirstRun" oor:op="fuse"><value>false</value></prop></item>
        <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop></item>
        <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="DisableMacrosExecution" oor:op="fuse"><value>true</value></prop></item>
        <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="DisableActiveContent" oor:op="fuse"><value>true</value></prop></item>
        <item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="BlockUntrustedRefererLinks" oor:op="fuse"><value>true</value></prop></item>
        <item oor:path="/org.openoffice.Office.Calc/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>2</value></prop></item>
        <item oor:path="/org.openoffice.Office.Writer/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>0</value></prop></item>
        <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetProxyType" oor:op="fuse"><value>2</value></prop></item>
        <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetHTTPProxyName" oor:op="fuse"><value>127.0.0.1</value></prop></item>
        <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetHTTPProxyPort" oor:op="fuse"><value>9</value></prop></item>
        <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetHTTPSProxyName" oor:op="fuse"><value>127.0.0.1</value></prop></item>
        <item oor:path="/org.openoffice.Inet/Settings"><prop oor:name="ooInetHTTPSProxyPort" oor:op="fuse"><value>9</value></prop></item>
        </oor:items>
        """;
}
