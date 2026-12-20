using System.Text.Json;
using Snipium.Core.Storage;

namespace Snipium.Core.Settings;

public static class SettingsStore
{
    /// <summary>Reads settings.json; a missing or unreadable file gives the defaults (the bad
    /// file is kept beside as settings.bad.json so nothing is lost silently).</summary>
    public static AppSettings Load()
    {
        var path = AppPaths.SettingsFile;
        try
        {
            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.AppSettings) ?? new AppSettings();
                // New actions added in later versions get their default hotkey.
                foreach (var (action, key) in AppSettings.DefaultHotkeys())
                {
                    settings.Hotkeys.TryAdd(action, key);
                }
                return settings;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, Path.ChangeExtension(path, ".bad.json"), true); } catch (IOException) { }
        }
        return new AppSettings();
    }

    /// <summary>Writes atomically (temp file then move) so a crash mid-write can't corrupt it.</summary>
    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.Root);
        var temp = AppPaths.SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsJson.Default.AppSettings));
        File.Move(temp, AppPaths.SettingsFile, true);
    }
}
