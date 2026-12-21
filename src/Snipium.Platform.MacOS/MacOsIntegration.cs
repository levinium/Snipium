using System.Runtime.Versioning;
using System.Security;
using System.Text;
using Snipium.Core.Platform;

namespace Snipium.Platform.MacOS;

/// <summary>
/// Start-at-login through a per-user LaunchAgent, Finder reveal through `open`, and the shutter
/// sound through `afplay`.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsIntegration : IOsIntegration
{
    private const string Label = "com.levinium.snipium";
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The system's own screenshot sounds, used only if Snipium's recording can't be
    /// written out; the first that exists is used. "Screen Capture.aif" is the current name,
    /// "Grab.aif" the older one.</summary>
    private static readonly string[] CaptureSounds =
    [
        "/System/Library/Components/CoreAudio.component/Contents/SharedSupport/SystemSounds/system/Screen Capture.aif",
        "/System/Library/Components/CoreAudio.component/Contents/SharedSupport/SystemSounds/system/Grab.aif",
    ];

    private static string AgentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");

    public bool StartsWithOs => File.Exists(AgentPath);

    /// <summary>
    /// Writes or removes ~/Library/LaunchAgents/com.levinium.snipium.plist. launchd reads the
    /// folder at each login, so no launchctl call is needed (and loading it now would start a
    /// second copy of Snipium). Inside an .app bundle the agent goes through `open -a` so macOS
    /// launches the app the normal way (Dock/menu-bar registration, single instance); a bare
    /// executable is started directly. Either way Snipium starts with --tray.
    /// </summary>
    public void SetStartWithOs(bool enabled, string executable)
    {
        var path = AgentPath;
        if (!enabled)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        var arguments = BundleOf(executable) is { } bundle
            ? new[] { "/usr/bin/open", "-a", bundle, "--args", "--tray" }
            : [Path.GetFullPath(executable), "--tray"];

        var plist = new StringBuilder();
        plist.Append("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>com.levinium.snipium</string>
              <key>ProgramArguments</key>
              <array>

            """);
        foreach (var argument in arguments)
        {
            plist.Append("    <string>").Append(SecurityElement.Escape(argument)).Append("</string>\n");
        }
        plist.Append("""
              </array>
              <key>RunAtLoad</key>
              <true/>
              <key>ProcessType</key>
              <string>Interactive</string>
              <key>LimitLoadToSessionType</key>
              <string>Aqua</string>
            </dict>
            </plist>

            """);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, plist.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>The enclosing .app bundle of an executable (…/Snipium.app/Contents/MacOS/Snipium),
    /// or the path itself if it is a bundle; null for a bare executable.</summary>
    internal static string? BundleOf(string executable)
    {
        var full = Path.GetFullPath(executable).TrimEnd('/');
        if (full.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(full)) return full;
        const string marker = ".app/Contents/MacOS/";
        var at = full.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : full[..(at + 4)];
    }

    /// <summary>Not applicable: macOS has no Print Screen key handler to take over. Its own
    /// screenshot shortcuts (Cmd+Shift+3/4/5) don't clash with F13, which is where Print Screen
    /// arrives.</summary>
    public bool? OsPrintScreenDisabled => null;

    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message)
    {
        message = null;
        return true;
    }

    /// <summary>`open -R` selects the file in a Finder window; a folder is simply opened.</summary>
    public void RevealInFileManager(string path)
    {
        if (File.Exists(path))
        {
            ProcessRunner.FireAndForget("/usr/bin/open", ["-R", path], ToolTimeout);
        }
        else if (Directory.Exists(path))
        {
            ProcessRunner.FireAndForget("/usr/bin/open", [path], ToolTimeout);
        }
        else if (Path.GetDirectoryName(path) is { Length: > 0 } parent && Directory.Exists(parent))
        {
            ProcessRunner.FireAndForget("/usr/bin/open", [parent], ToolTimeout);
        }
    }

    /// <summary>Plays Snipium's shutter recording with afplay (no window, returns at once).</summary>
    public void PlayCaptureSound()
    {
        var sound = ShutterSound.FilePath() ?? CaptureSounds.FirstOrDefault(File.Exists);
        if (sound is not null) ProcessRunner.FireAndForget("/usr/bin/afplay", [sound], ToolTimeout);
    }
}
