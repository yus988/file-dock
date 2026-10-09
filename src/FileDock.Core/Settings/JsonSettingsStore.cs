using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileDock.Core.Settings;

/// <summary>settings.json の読み書き。スレッドセーフ。</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public const string DataDirectoryEnvironmentVariable = "FILEDOCK_DATA_DIR";
    private const string FileName = "settings.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();

    /// <param name="dataDirectoryOverride">優先順位: この引数 &gt; 環境変数 FILEDOCK_DATA_DIR &gt; %APPDATA%\FileDock。</param>
    public JsonSettingsStore(string? dataDirectoryOverride = null)
    {
        var dir = dataDirectoryOverride;
        if (string.IsNullOrWhiteSpace(dir)) dir = Environment.GetEnvironmentVariable(DataDirectoryEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileDock");
        DataDirectory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir.Trim()));
    }

    public string DataDirectory { get; }

    public string SettingsFilePath => Path.Combine(DataDirectory, FileName);

    public AppSettings Load()
    {
        lock (_gate)
        {
            var path = SettingsFilePath;
            string json;
            try
            {
                if (!File.Exists(path)) return new AppSettings();
                json = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AppSettings();
            }

            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                settings.Favorites ??= [];
                settings.Favorites.RemoveAll(f => f is null || string.IsNullOrEmpty(f.Path));
                return settings;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                BackupCorrupt(path);
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            Directory.CreateDirectory(DataDirectory);
            var path = SettingsFilePath;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, path, overwrite: true);
        }
    }

    private static void BackupCorrupt(string path)
    {
        try
        {
            File.Move(path, path + ".bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 退避できなくても既定値で起動できればよい
        }
    }
}
