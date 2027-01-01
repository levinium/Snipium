using System.Runtime.Versioning;
using Snipium.Core.Platform;
using Snipium.Platform.Windows.Hotkeys;

namespace Snipium.Platform.Windows;

/// <summary>
/// Snipium on Windows 10 1703+ and 11: GDI capture, a low-level keyboard hook for hotkeys,
/// EnumWindows/DWM for window picking, and the registry for the OS settings.
/// <para>
/// Everything works in physical pixels in virtual-desktop space; the app is per-monitor-v2 DPI
/// aware, and each call also makes its own thread aware, so results are right on mixed-DPI
/// setups whichever thread calls.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPlatform : IPlatform
{
    private readonly WindowsGlobalHotkeys _hotkeys;

    public WindowsPlatform() : this(acceptInjectedKeys: false)
    {
    }

    /// <param name="acceptInjectedKeys">Let synthesised key presses trigger hotkeys; only for
    /// tests, which have no other way to press a key.</param>
    internal WindowsPlatform(bool acceptInjectedKeys)
    {
        _hotkeys = new WindowsGlobalHotkeys(acceptInjectedKeys);
    }

    public string Name => "Windows";

    public IScreenCapture Capture { get; } = new WindowsScreenCapture();

    public IGlobalHotkeys Hotkeys => _hotkeys;

    public IWindowLocator Windows { get; } = new WindowsWindowLocator();

    public IOsIntegration Integration { get; } = new WindowsOsIntegration();

    /// <summary>For the uninstaller: takes Snipium out of Windows' start-up list, and removes its
    /// administrator task, without starting the rest of the back-end.</summary>
    public static void RemoveFromStartup()
    {
        new WindowsOsIntegration().SetStartWithOs(false, "");
        ElevatedStart.Remove();
    }

    public void Dispose() => _hotkeys.Dispose();
}
