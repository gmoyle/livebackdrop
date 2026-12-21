using System.Text.Json;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Config;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON, atomically.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ILogger _log;
    public string FilePath { get; }

    public SettingsStore(string filePath, ILogger? log = null)
    {
        FilePath = filePath;
        _log = log ?? NullLogger.Instance;
    }

    /// <summary>%AppData%\LiveBackdrop (or the XDG equivalent elsewhere).</summary>
    public static string DefaultDirectory => AppPaths.Roaming;

    public AppSettings Load()
    {
        if (!File.Exists(FilePath)) return new AppSettings();
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings();
            s.Normalize();
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Keep the broken file for the user rather than silently overwriting it.
            var backup = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try { File.Copy(FilePath, backup, overwrite: true); } catch (IOException) { }
            _log.Error($"Settings file could not be read ({ex.Message}); starting with defaults. A copy was kept at {backup}.");
            return new AppSettings();
        }
    }

    /// <summary>The settings as they'd be saved (passwords are already encrypted; still redact before sharing).</summary>
    public static string ToJson(AppSettings settings) => JsonSerializer.Serialize(settings, Options);

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
