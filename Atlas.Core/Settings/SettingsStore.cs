using System.Text.Json;
using Atlas.Core.Serialization;

namespace Atlas.Core.Settings;

/// <summary>Loads/saves <see cref="AppSettings"/> as plain local JSON.</summary>
public static class SettingsStore
{
    public const string DefaultFileName = "settings.json";

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path))
            return new AppSettings();

        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
    }

    public static void Save(string path, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings);
        File.WriteAllText(path, json);
    }
}
