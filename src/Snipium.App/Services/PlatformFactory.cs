using Snipium.Core.Platform;

namespace Snipium.App.Services;

internal static class PlatformFactory
{
    /// <summary>The back-end for this OS; a do-nothing one (with a reason) if it fails to start,
    /// so the editor and the tray still work.</summary>
    public static IPlatform Create()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return new Snipium.Platform.Windows.WindowsPlatform();
            if (OperatingSystem.IsMacOS()) return new Snipium.Platform.MacOS.MacPlatform();
            if (OperatingSystem.IsLinux()) return new Snipium.Platform.Linux.LinuxPlatform();
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
        }
        return new NullPlatform();
    }
}
