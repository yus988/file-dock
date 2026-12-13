using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace FileDock.App.Services;

/// <summary>単体の 3D ビューアー（FileDock3D.exe。FileDock.exe と同じフォルダに置く）でファイルを開く。</summary>
internal static class ModelViewerLauncher
{
    public const string ExecutableName = "FileDock3D.exe";

    public static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, ExecutableName);

    public static bool TryOpen(string path, out string error)
    {
        var exe = ExecutablePath;
        if (!File.Exists(exe))
        {
            error = $"3D ビューアー（{ExecutableName}）が見つかりません";
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            psi.ArgumentList.Add(path);
            Process.Start(psi)?.Dispose();
            error = string.Empty;
            return true;
        }
        catch (Win32Exception ex)
        {
            AppLog.Info($"3D ビューアーを起動できない: {ex.Message}（{path}）");
            error = "3D ビューアーを起動できませんでした";
            return false;
        }
    }
}
