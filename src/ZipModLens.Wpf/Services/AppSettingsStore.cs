using System.IO;
using System.Text.Json;

namespace ZipModLens.Wpf.Services;

/// <summary>
/// Persisted user root selection preferences stored under LocalAppData (never inside game directories).
/// </summary>
public sealed record AppSettings(
    string? GameRoot = null,
    string? ModsRoot = null,
    string? CardsRoot = null,
    bool UseSeparateRoots = false);

/// <summary>
/// Reads and writes <see cref="AppSettings"/> in <c>%LocalAppData%\ZipModLens\settings.json</c>.
/// </summary>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ZipModLens",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsFilePath;
            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var path = SettingsFilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Settings persistence is best-effort and never blocks offline analysis.
        }
    }
}
