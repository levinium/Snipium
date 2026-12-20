namespace Snipium.Core.Storage;

/// <summary>Where Snipium keeps its own files. Settings and history are per user and roam
/// with nothing; captures go to the folder the user chose.</summary>
public static class AppPaths
{
    /// <summary>Overridden by tests and the UI check so they never touch the real settings.</summary>
    public static string? RootOverride { get; set; }

    public static string Root => RootOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "Snipium");

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string HistoryFolder => Path.Combine(Root, "history");
    public static string HistoryIndex => Path.Combine(HistoryFolder, "index.json");
    public static string Logs => Path.Combine(Root, "logs");

    /// <summary>The user's Downloads folder: the default place captures are saved.</summary>
    public static string Downloads
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsLinux())
            {
                // XDG: ~/.config/user-dirs.dirs may rename Downloads (e.g. a localised name).
                var dirs = Path.Combine(home, ".config", "user-dirs.dirs");
                if (File.Exists(dirs))
                {
                    foreach (var line in File.ReadLines(dirs))
                    {
                        if (line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal))
                        {
                            var value = line["XDG_DOWNLOAD_DIR=".Length..].Trim('"').Replace("$HOME", home, StringComparison.Ordinal);
                            if (value.Length > 0) return value;
                        }
                    }
                }
            }
            return Path.Combine(home, "Downloads");
        }
    }
}
