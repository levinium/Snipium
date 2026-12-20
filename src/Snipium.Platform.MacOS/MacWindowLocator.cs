using System.Globalization;
using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.MacOS.Native;

namespace Snipium.Platform.MacOS;

/// <summary>
/// Lists windows with Quartz Window Services (CGWindowListCopyWindowInfo), which needs no
/// permission for positions and owners. Window titles (kCGWindowName) are only filled in when
/// Snipium has Screen Recording permission; without it titles are empty.
/// <see cref="WindowInfo.Handle"/> is the CGWindowID (kCGWindowNumber).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacWindowLocator : IWindowLocator
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(10);

    private static readonly Lazy<Keys> WindowKeys = new(() => new Keys(
        CoreGraphics.GetStringConstant("kCGWindowLayer"),
        CoreGraphics.GetStringConstant("kCGWindowBounds"),
        CoreGraphics.GetStringConstant("kCGWindowOwnerPID"),
        CoreGraphics.GetStringConstant("kCGWindowOwnerName"),
        CoreGraphics.GetStringConstant("kCGWindowName"),
        CoreGraphics.GetStringConstant("kCGWindowNumber"),
        CoreGraphics.GetStringConstant("kCGWindowAlpha")));

    private sealed record Keys(nint Layer, nint Bounds, nint OwnerPid, nint OwnerName, nint Name, nint Number, nint Alpha);

    private sealed record RawWindow(uint Number, int Pid, string Owner, string Title, CGRect Bounds);

    public bool IsSupported => true;

    public IReadOnlyList<WindowInfo> GetVisibleWindows()
    {
        var own = Environment.ProcessId;
        var layout = DisplayLayout.Read();
        return ListWindows().Where(w => w.Pid != own).Select(w => ToInfo(w, layout)).ToList();
    }

    /// <summary>The front-most normal window of the front-most app. Snipium runs as a menu-bar
    /// app, so invoking it by hotkey or menu doesn't normally take that status away from the
    /// app the user was in.</summary>
    public WindowInfo? GetForegroundWindow()
    {
        var pid = FrontmostApplicationPid();
        if (pid is null || pid == Environment.ProcessId) return null;
        var window = ListWindows().FirstOrDefault(w => w.Pid == pid);
        return window is null ? null : ToInfo(window, DisplayLayout.Read());
    }

    /// <summary>The window's own pixels via screencapture -l (works even when it's partly covered;
    /// -o leaves out the drop shadow so the image is the window's frame). Null on failure, and
    /// the caller crops the desktop snapshot instead.</summary>
    public PixelImage? CaptureWindow(WindowInfo window)
    {
        if (window.Handle <= 0) return null;
        var file = Path.Combine(Path.GetTempPath(), $"snipium-{Environment.ProcessId}-{Guid.NewGuid():N}-w.png");
        try
        {
            var (exitCode, _) = ProcessRunner.Run(
                "/usr/sbin/screencapture",
                ["-x", "-o", "-l", ((long)window.Handle).ToString(CultureInfo.InvariantCulture), "-t", "png", file],
                CaptureTimeout);
            return exitCode == 0 ? PngDecoder.Decode(file) : null;
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            MacScreenCapture.TryDelete(file);
        }
    }

    private static WindowInfo ToInfo(RawWindow w, DisplayLayout layout) =>
        new((nint)w.Number, w.Title, w.Owner, layout.ToPixels(w.Bounds));

    /// <summary>On-screen, layer-0 (normal app) windows, front-to-back as Quartz returns them.
    /// Menu bar, Dock, desktop and overlay layers are left out by the layer filter.</summary>
    private static List<RawWindow> ListWindows()
    {
        var result = new List<RawWindow>();
        var keys = WindowKeys.Value;
        var list = CoreGraphics.CGWindowListCopyWindowInfo(
            CoreGraphics.kCGWindowListOptionOnScreenOnly | CoreGraphics.kCGWindowListExcludeDesktopElements,
            CoreGraphics.kCGNullWindowID);
        if (list == 0) return result;
        try
        {
            var count = CoreFoundation.CFArrayGetCount(list);
            for (nint i = 0; i < count; i++)
            {
                var dict = CoreFoundation.CFArrayGetValueAtIndex(list, i);
                if (dict == 0) continue;
                if (CoreFoundation.ToInt64(Get(dict, keys.Layer)) != 0) continue;
                if (CoreFoundation.ToDouble(Get(dict, keys.Alpha)) is { } alpha && alpha <= 0) continue;
                var boundsDict = Get(dict, keys.Bounds);
                if (boundsDict == 0 || !CoreGraphics.CGRectMakeWithDictionaryRepresentation(boundsDict, out var bounds)) continue;
                if (bounds.Width < 2 || bounds.Height < 2) continue;
                var number = CoreFoundation.ToInt64(Get(dict, keys.Number));
                var pid = CoreFoundation.ToInt64(Get(dict, keys.OwnerPid));
                if (number is null || pid is null) continue;
                result.Add(new RawWindow(
                    (uint)number.Value,
                    (int)pid.Value,
                    CoreFoundation.ToManagedString(Get(dict, keys.OwnerName)) ?? "",
                    CoreFoundation.ToManagedString(Get(dict, keys.Name)) ?? "",
                    bounds));
            }
        }
        finally
        {
            CoreFoundation.CFRelease(list);
        }
        return result;
    }

    private static nint Get(nint dict, nint key) => key == 0 ? 0 : CoreFoundation.CFDictionaryGetValue(dict, key);

    /// <summary>NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier.</summary>
    private static int? FrontmostApplicationPid()
    {
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            var workspaceClass = ObjC.Class("NSWorkspace");
            if (workspaceClass == 0) return null;
            var workspace = ObjC.SendPtr(workspaceClass, ObjC.Sel("sharedWorkspace"));
            var app = workspace == 0 ? 0 : ObjC.SendPtr(workspace, ObjC.Sel("frontmostApplication"));
            if (app == 0) return null;
            var pid = ObjC.SendInt32(app, ObjC.Sel("processIdentifier"));
            return pid > 0 ? pid : null;
        }
        finally
        {
            ObjC.objc_autoreleasePoolPop(pool);
        }
    }
}
