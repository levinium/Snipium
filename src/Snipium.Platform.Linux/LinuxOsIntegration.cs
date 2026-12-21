using System.Diagnostics;
using Snipium.Platform.Linux.Wayland;
using Snipium.Core.Platform;
using Tmds.DBus.Protocol;

namespace Snipium.Platform.Linux;

/// <summary>
/// Desktop integration that works the same on X11 and Wayland: XDG autostart, the desktop's
/// own PrintScreen shortcut (GNOME and KDE Plasma), revealing files, and the shutter sound.
/// Everything shells out to standard desktop tools or uses D-Bus; nothing here may throw just
/// because a tool isn't installed.
/// </summary>
internal sealed class LinuxOsIntegration(PortalBus bus) : IOsIntegration
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(5);

    // ---- Start with OS -------------------------------------------------------------------

    /// <summary>XDG autostart: a .desktop file in $XDG_CONFIG_HOME/autostart (default
    /// ~/.config/autostart), honoured by GNOME, KDE, XFCE, Cinnamon, MATE, LXQt and others.
    /// See https://specifications.freedesktop.org/autostart-spec/latest/</summary>
    private static string AutostartFile => Path.Combine(ConfigHome(), "autostart", "snipium.desktop");

    public bool StartsWithOs
    {
        get
        {
            try
            {
                return File.Exists(AutostartFile) &&
                       !File.ReadLines(AutostartFile).Any(l => l.Trim() is "Hidden=true" or "X-GNOME-Autostart-enabled=false");
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    public void SetStartWithOs(bool enabled, string executable)
    {
        if (!enabled)
        {
            if (File.Exists(AutostartFile)) File.Delete(AutostartFile);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
        // Exec quoting per the Desktop Entry spec: double quotes, with \ " ` $ escaped.
        var quoted = "\"" + executable.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$") + "\"";
        File.WriteAllText(AutostartFile,
            $"""
             [Desktop Entry]
             Type=Application
             Name=Snipium
             Comment=Screenshot tool
             Exec={quoted} --tray
             Icon=snipium
             Terminal=false
             X-GNOME-Autostart-enabled=true

             """);
    }

    // ---- The desktop's own PrintScreen handling ---------------------------------------------

    private enum Desktop { Unknown, Gnome, Kde }

    private static Desktop CurrentDesktop()
    {
        var names = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':');
        if (names.Any(n => n.Equals("KDE", StringComparison.OrdinalIgnoreCase))) return Desktop.Kde;
        if (names.Any(n => n.Equals("GNOME", StringComparison.OrdinalIgnoreCase) || n.EndsWith("GNOME", StringComparison.OrdinalIgnoreCase))) return Desktop.Gnome;
        return Desktop.Unknown;
    }

    /// <summary>GNOME Shell (42+) keys that use PrintScreen by default: the screenshot UI
    /// (Print), instant full screen (Shift+Print) and window (Alt+Print).</summary>
    private static readonly string[] GnomeKeys = ["show-screenshot-ui", "screenshot", "screenshot-window"];
    private const string GnomeSchema = "org.gnome.shell.keybindings";

    /// <summary>Spectacle's global shortcuts that use PrintScreen by default in Plasma 6
    /// (kglobalshortcutsrc, group [services][org.kde.spectacle.desktop]).</summary>
    private static readonly string[] SpectacleKeys =
        ["_launch", "FullScreenScreenShot", "ActiveWindowScreenShot", "RectangularRegionScreenShot", "WindowUnderCursorScreenShot"];

    public bool? OsPrintScreenDisabled
    {
        get
        {
            switch (CurrentDesktop())
            {
                case Desktop.Gnome:
                    var value = Run("gsettings", "get", GnomeSchema, "show-screenshot-ui");
                    return value is null ? null : !value.Contains("Print", StringComparison.Ordinal);
                case Desktop.Kde:
                    var launch = Run("kreadconfig6", "--file", "kglobalshortcutsrc", "--group", "services", "--group", "org.kde.spectacle.desktop", "--key", "_launch");
                    // An empty value means the default (Print) is in force.
                    return launch is null ? null : launch.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
                default:
                    return null;
            }
        }
    }

    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message)
    {
        message = null;
        switch (CurrentDesktop())
        {
            case Desktop.Gnome:
                foreach (var key in GnomeKeys)
                {
                    // Turning it back on resets to GNOME's defaults rather than guessing them.
                    var ok = disabled
                        ? Run("gsettings", "set", GnomeSchema, key, "[]") is not null
                        : Run("gsettings", "reset", GnomeSchema, key) is not null;
                    if (!ok)
                    {
                        message = "Couldn't change GNOME's screenshot shortcuts automatically. Open Settings → Keyboard → View and Customize Shortcuts → Screenshots and " +
                                  (disabled ? "disable the shortcuts that use Print." : "restore them.");
                        return false;
                    }
                }
                return true;

            case Desktop.Kde:
                foreach (var key in SpectacleKeys)
                {
                    var args = new List<string> { "--file", "kglobalshortcutsrc", "--group", "services", "--group", "org.kde.spectacle.desktop", "--key", key };
                    if (disabled) args.Add("none");
                    else args.Insert(0, "--delete");
                    if (Run("kwriteconfig6", [.. args]) is null)
                    {
                        message = KdeManualAdvice(disabled);
                        return false;
                    }
                }
                // kglobalaccel reads its config at start-up only.
                message = "Plasma applies this the next time you sign in. To apply it now: " + KdeManualAdvice(disabled);
                return true;

            default:
                message = "Snipium doesn't know how to change this desktop's screenshot shortcut. In your desktop's keyboard settings, " +
                          (disabled ? "remove PrintScreen from the built-in screenshot shortcut." : "restore the built-in screenshot shortcut.");
                return false;
        }
    }

    private static string KdeManualAdvice(bool disabled) =>
        "open System Settings → Keyboard → Shortcuts → Spectacle and " + (disabled ? "set the shortcuts that use Print to None." : "use Defaults.");

    // ---- Reveal in file manager ----------------------------------------------------------

    /// <summary>
    /// Uses the freedesktop FileManager1 D-Bus interface (Nautilus, Dolphin, Nemo, Caja, Thunar
    /// via plugin) which can select the file; falls back to xdg-open on the folder.
    /// See https://www.freedesktop.org/wiki/Specifications/file-manager-interface/
    /// </summary>
    public void RevealInFileManager(string path)
    {
        var full = Path.GetFullPath(path);
        var isFile = File.Exists(full);
        var target = isFile ? full : Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? full;
        _ = Task.Run(async () =>
        {
            try
            {
                var connection = await bus.GetConnectionAsync().ConfigureAwait(false);
                await connection.CallMethodAsync(BuildShowItems(connection, new Uri(target).AbsoluteUri, isFile)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ObjectDisposedException)
            {
                Launch("xdg-open", isFile ? Path.GetDirectoryName(full) ?? full : target);
            }
        });
    }

    private static MessageBuffer BuildShowItems(DBusConnection connection, string uri, bool isFile)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.FileManager1", "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1",
            isFile ? "ShowItems" : "ShowFolders", "ass");
        writer.WriteArray(new[] { uri });
        writer.WriteString(""); // startup id
        return writer.CreateMessage();
    }

    // ---- Shutter sound -------------------------------------------------------------------

    /// <summary>Snipium's shutter recording, through whichever player the system has:
    /// PulseAudio's paplay, PipeWire's pw-play, or ALSA's aplay. Falls back to the desktop sound
    /// theme's "camera-shutter" via libcanberra if the recording can't be written out.</summary>
    public void PlayCaptureSound()
    {
        if (ShutterSound.FilePath() is { } wav)
        {
            if (FindOnPath("paplay") is { } paplay) { Launch(paplay, wav); return; }
            if (FindOnPath("pw-play") is { } pwPlay) { Launch(pwPlay, wav); return; }
            if (FindOnPath("aplay") is { } aplay) { Launch(aplay, "-q", wav); return; }
        }
        if (FindOnPath("canberra-gtk-play") is { } canberra) Launch(canberra, "-i", "camera-shutter", "-d", "Snipium");
    }

    // ---- Helpers -------------------------------------------------------------------------

    private static string ConfigHome()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return string.IsNullOrEmpty(config) || !Path.IsPathRooted(config)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : config;
    }

    private static string? FindOnPath(string tool)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, tool);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Runs a tool and returns its standard output, or null if it's missing, fails or
    /// hangs.</summary>
    private static string? Run(string tool, params string[] args)
    {
        var exe = FindOnPath(tool);
        if (exe is null) return null;
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ToolTimeout))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Fire and forget; the process is reaped when it exits.</summary>
    private static void Launch(string exe, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) info.ArgumentList.Add(a);
            var process = Process.Start(info);
            if (process is not null)
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) => process.Dispose();
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (InvalidOperationException) { }
    }
}
