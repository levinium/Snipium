using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;

namespace Snipium.Core.Platform;

/// <summary>
/// Everything Snipium needs from the operating system that Avalonia doesn't provide. One
/// implementation per OS (Snipium.Platform.Windows / .MacOS / .Linux); the app picks one at
/// start-up with <see cref="OperatingSystem"/> checks. Members may be called from any thread
/// unless noted; implementations must not touch Avalonia.
/// </summary>
public interface IPlatform : IDisposable
{
    /// <summary>"Windows", "macOS", "Linux (X11)", "Linux (Wayland)".</summary>
    string Name { get; }

    IScreenCapture Capture { get; }
    IGlobalHotkeys Hotkeys { get; }
    IWindowLocator Windows { get; }
    IOsIntegration Integration { get; }
}

/// <summary>One monitor, in physical pixels in virtual-desktop space.</summary>
public sealed record ScreenInfo(string Name, PixelRect Bounds, PixelRect WorkArea, double Scale, bool IsPrimary);

/// <summary>A frozen picture of the whole desktop: every monitor, stitched in virtual-desktop
/// space. <see cref="Image"/> pixel (0,0) is desktop point (<see cref="Bounds"/>.X, .Y). Areas
/// between monitors of different sizes are transparent black.</summary>
public sealed record DesktopSnapshot(PixelImage Image, PixelRect Bounds, IReadOnlyList<ScreenInfo> Screens)
{
    /// <summary>The monitor containing the desktop point, or the primary.</summary>
    public ScreenInfo ScreenAt(int x, int y) =>
        Screens.FirstOrDefault(s => s.Bounds.Contains(x, y)) ?? Screens.FirstOrDefault(s => s.IsPrimary) ?? Screens[0];
}

public interface IScreenCapture
{
    /// <summary>Null when capture works; otherwise why not, in words for the user (e.g. macOS
    /// Screen Recording permission missing).</summary>
    string? UnavailableReason { get; }

    /// <summary>Captures every monitor at once. <paramref name="includeCursor"/> draws the mouse
    /// pointer into the picture where the platform allows.</summary>
    Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default);

    /// <summary>Where the mouse pointer is, in desktop pixels; null if unknown (Wayland).</summary>
    (int X, int Y)? GetCursorPosition();
}

/// <summary>A top-level window, its bounds in desktop pixels without the invisible resize
/// border Windows 10/11 adds.</summary>
public sealed record WindowInfo(nint Handle, string Title, string ProcessName, PixelRect Bounds);

public interface IWindowLocator
{
    /// <summary>False where windows can't be listed (Wayland); the overlay then offers region
    /// and full-screen only.</summary>
    bool IsSupported { get; }

    /// <summary>Visible, non-minimised top-level windows, front-most first; excludes Snipium's
    /// own windows (by process id) and desktop/shell windows.</summary>
    IReadOnlyList<WindowInfo> GetVisibleWindows();

    /// <summary>The window that had focus before Snipium was invoked.</summary>
    WindowInfo? GetForegroundWindow();

    /// <summary>The window's own pixels even if partly covered (Windows: PrintWindow); null
    /// where not possible, and the caller crops the desktop snapshot instead.</summary>
    PixelImage? CaptureWindow(WindowInfo window) => null;
}

public interface IGlobalHotkeys : IDisposable
{
    /// <summary>Null when global hotkeys work; otherwise why not (Wayland without the
    /// GlobalShortcuts portal; macOS without Accessibility for PrintScreen) and what to do.</summary>
    string? UnavailableReason { get; }

    /// <summary>Raised on a background thread when a registered hotkey is pressed.</summary>
    event EventHandler<CaptureAction>? Pressed;

    /// <summary>Replaces every registration. Returns the bindings that could not be registered
    /// (taken by another app), so Settings can say so. Bindings with Hotkey.IsNone are skipped.
    /// A binding on PrintScreen must take the key from the OS (swallow it) so the OS's own
    /// screenshot doesn't also run.</summary>
    IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings);

    /// <summary>Temporarily stops all hotkeys (while the Settings hotkey box records a key).</summary>
    bool Suspended { get; set; }
}

public interface IOsIntegration
{
    /// <summary>Start Snipium when the user signs in (Windows Run key, macOS LaunchAgent,
    /// Linux ~/.config/autostart). <paramref name="executable"/> is the installed app path.</summary>
    bool StartsWithOs { get; }
    void SetStartWithOs(bool enabled, string executable);

    /// <summary>Whether the OS's own Print Screen handling is switched off for this user so the
    /// key reaches Snipium (Windows 11: "Use the Print screen key to open screen capture";
    /// macOS/Linux: the desktop's screenshot shortcut). Null when not applicable.</summary>
    bool? OsPrintScreenDisabled { get; }

    /// <summary>Turns the OS's own Print Screen handling off (or back on). Returns false with
    /// a message when it can't be done automatically, saying how to do it by hand.</summary>
    bool TrySetOsPrintScreenDisabled(bool disabled, out string? message);

    /// <summary>Opens a folder in the file manager, selecting the file when given.</summary>
    void RevealInFileManager(string path);

    /// <summary>Whether this copy is running as administrator. Null where the setting to do that
    /// doesn't exist (everywhere but Windows).</summary>
    bool? IsAdministrator => null;

    /// <summary>Opens a web page without passing on administrator rights. False when there are
    /// none to keep back, and the caller opens it the ordinary way.</summary>
    bool TryOpenUrl(string url) => false;

    /// <summary>Plays the built-in shutter recording (<see cref="ShutterSound"/>); silent where no audio player exists.</summary>
    void PlayCaptureSound() { }

    /// <summary>Called as a capture starts, before <see cref="PlayCaptureSound"/>: wakes an audio
    /// device that sleeps when idle (wireless headsets) so the start of the shutter isn't lost.</summary>
    void PrepareCaptureSound() { }
}
