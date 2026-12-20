using System.Runtime.Versioning;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.Wayland;
using Snipium.Platform.Linux.X11;

namespace Snipium.Platform.Linux;

/// <summary>
/// Snipium's Linux back-end. X11 and Wayland differ completely in what an app may do:
/// <list type="bullet">
/// <item>X11: any client can read the screen (XGetImage), grab keys (XGrabKey) and list windows
/// (EWMH), so everything is done directly with libX11/libXrandr/libXfixes.</item>
/// <item>Wayland: none of that is allowed. Screenshots and global shortcuts go through
/// xdg-desktop-portal over D-Bus, and windows can't be listed or the pointer located.</item>
/// </list>
/// The constructor never throws: a missing library or server shows up as UnavailableReason on
/// the affected part.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxPlatform : IPlatform
{
    private readonly PortalBus _bus = new();
    private readonly X11Session? _x11;

    public LinuxPlatform()
    {
        IsWayland = DetectWayland();
        Name = IsWayland ? "Linux (Wayland)" : "Linux (X11)";
        Integration = new LinuxOsIntegration(_bus);

        if (IsWayland)
        {
            // XWayland (if running) is only used to learn the monitor layout Avalonia sees.
            _x11 = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ? null : new X11Session();
            Capture = new PortalScreenCapture(_bus, _x11);
            Hotkeys = new PortalGlobalShortcuts(_bus);
            Windows = new UnsupportedWindowLocator();
        }
        else
        {
            _x11 = new X11Session();
            Capture = new X11ScreenCapture(_x11);
            Hotkeys = new X11Hotkeys();
            Windows = new X11WindowLocator(_x11);
        }
    }

    /// <summary>True when running in a Wayland session (even though Avalonia itself may be on
    /// XWayland: screen reading and key grabs through XWayland only see X11 windows).</summary>
    public bool IsWayland { get; }

    public string Name { get; }
    public IScreenCapture Capture { get; }
    public IGlobalHotkeys Hotkeys { get; }
    public IWindowLocator Windows { get; }
    public IOsIntegration Integration { get; }

    private static bool DetectWayland() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        Hotkeys.Dispose();
        _x11?.Dispose();
        _bus.Dispose();
    }
}

/// <summary>Wayland gives apps no list of other apps' windows.</summary>
internal sealed class UnsupportedWindowLocator : IWindowLocator
{
    public bool IsSupported => false;
    public IReadOnlyList<WindowInfo> GetVisibleWindows() => [];
    public WindowInfo? GetForegroundWindow() => null;
}
