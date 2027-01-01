using Snipium.Core.Hotkeys;

namespace Snipium.App.Services;

/// <summary>
/// What a launch asks for. Lets desktops without global hotkeys (Wayland) bind Print Screen to
/// "snipium --capture region", and lets "Open with Snipium" edit an image.
/// </summary>
internal sealed record CommandLine(CaptureAction? Capture, IReadOnlyList<string> Files, bool Tray, bool Settings, bool ConfirmAdministrator = false)
{
    /// <summary>Snipium restarting itself as administrator from the note that offers it: say whether it worked.</summary>
    public const string ConfirmAdministratorArgument = "--confirm-administrator";

    public const string Help = """
        Snipium: screenshots and markup.

          snipium                        start in the tray (or show it if running)
          snipium --capture region       select an area (also: window, fullscreen, monitor,
                                         last, delayed, text, clipboard)
          snipium <image file>...        open images in the editor
          snipium --settings             open Settings
        """;

    public static CommandLine Parse(IReadOnlyList<string> args)
    {
        CaptureAction? capture = null;
        var files = new List<string>();
        var tray = false;
        var settings = false;
        var confirmAdministrator = false;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "--tray": tray = true; break;
                case "--settings": settings = true; break;
                case ConfirmAdministratorArgument: confirmAdministrator = true; break;
                case "--capture":
                    var kind = i + 1 < args.Count ? args[++i].ToLowerInvariant() : "region";
                    capture = kind switch
                    {
                        "window" => CaptureAction.Window,
                        "fullscreen" or "full" or "screen" => CaptureAction.FullScreen,
                        "monitor" => CaptureAction.ActiveMonitor,
                        "last" => CaptureAction.LastRegion,
                        "delayed" or "delay" => CaptureAction.DelayedRegion,
                        "text" or "ocr" => CaptureAction.TextRegion,
                        "clipboard" => CaptureAction.EditClipboard,
                        _ => CaptureAction.Region,
                    };
                    break;
                default:
                    if (!a.StartsWith('-')) files.Add(Path.GetFullPath(a));
                    break;
            }
        }
        return new CommandLine(capture, files, tray, settings, confirmAdministrator);
    }

    /// <summary>Back to arguments, for sending to the running copy.</summary>
    public IEnumerable<string> ToArgs()
    {
        if (Tray) yield return "--tray";
        if (Settings) yield return "--settings";
        if (ConfirmAdministrator) yield return ConfirmAdministratorArgument;
        if (Capture is { } c)
        {
            yield return "--capture";
            yield return c switch
            {
                CaptureAction.Window => "window",
                CaptureAction.FullScreen => "fullscreen",
                CaptureAction.ActiveMonitor => "monitor",
                CaptureAction.LastRegion => "last",
                CaptureAction.DelayedRegion => "delayed",
                CaptureAction.TextRegion => "text",
                CaptureAction.EditClipboard => "clipboard",
                _ => "region",
            };
        }
        foreach (var f in Files) yield return f;
    }
}
