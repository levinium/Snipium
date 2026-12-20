using System.Runtime.Versioning;
using Snipium.Core.Platform;

namespace Snipium.Platform.MacOS;

/// <summary>
/// The macOS back-end: screencapture for pixels, CoreGraphics for displays, windows and the
/// pointer, Carbon for global hotkeys, LaunchAgents for start-at-login.
/// <para>
/// Desktop pixel space on macOS: macOS lays displays out in points and Avalonia reports
/// Screen.Bounds in those points (Scaling = 1). Snipium's pixel space is the point layout
/// multiplied by the largest display scale, with each display's rectangle at its native
/// resolution — see <see cref="DisplayLayout"/>. On a set-up where every display has the same
/// scale S, ScreenInfo.Bounds = Avalonia Screen.Bounds × S.
/// </para>
/// <para>
/// <see cref="Hotkeys"/> must be driven from the main (Avalonia UI) thread; see
/// <see cref="MacGlobalHotkeys"/>.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacPlatform : IPlatform
{
    private readonly MacGlobalHotkeys _hotkeys = new();

    public MacPlatform()
    {
    }

    public string Name => "macOS";

    public IScreenCapture Capture { get; } = new MacScreenCapture();

    public IGlobalHotkeys Hotkeys => _hotkeys;

    public IWindowLocator Windows { get; } = new MacWindowLocator();

    public IOsIntegration Integration { get; } = new MacOsIntegration();

    public void Dispose() => _hotkeys.Dispose();
}
