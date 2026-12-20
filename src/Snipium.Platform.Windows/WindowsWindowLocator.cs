using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows;

/// <summary>
/// Lists top-level windows for window-capture mode, and captures one window's own pixels.
/// <para>
/// The filtering mirrors what a person would call "a window": Windows has many more top-level
/// HWNDs than that (hidden helpers, cloaked UWP frames on other virtual desktops, the desktop
/// itself, the taskbar), and offering any of them in the overlay would just be noise.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsWindowLocator : IWindowLocator
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    public bool IsSupported => true;

    public IReadOnlyList<WindowInfo> GetVisibleWindows()
    {
        using var dpi = DpiScope.PerMonitorV2();

        // EnumWindows walks top-level windows in z-order, front-most first, which is exactly
        // the order hit-testing in the overlay needs.
        var handles = new List<nint>();
        var gc = GCHandle.Alloc(handles);
        try
        {
            User32.EnumWindows(&EnumCallback, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        var ownPid = (uint)Environment.ProcessId;
        var processNames = new Dictionary<uint, string>();
        var result = new List<WindowInfo>();
        foreach (var hwnd in handles)
        {
            var info = Describe(hwnd, ownPid, processNames, applyFilters: true);
            if (info is not null) result.Add(info);
        }
        return result;
    }

    public WindowInfo? GetForegroundWindow()
    {
        using var dpi = DpiScope.PerMonitorV2();
        var hwnd = User32.GetForegroundWindow();
        if (hwnd == 0) return null;
        // No filters: whatever had focus is the answer, even a tool window. Only the desktop
        // itself is useless as a "window", so that one is still left out.
        var className = GetClassName(hwnd);
        if (ShellClasses.Contains(className)) return null;
        return Describe(hwnd, 0, new Dictionary<uint, string>(), applyFilters: false);
    }

    public PixelImage? CaptureWindow(WindowInfo window)
    {
        using var dpi = DpiScope.PerMonitorV2();
        var hwnd = window.Handle;
        if (!User32.IsWindow(hwnd) || !User32.GetWindowRect(hwnd, out var rect)) return null;

        var windowRect = rect.ToPixelRect();
        if (windowRect.IsEmpty) return null;
        var frame = GetFrameBounds(hwnd) ?? windowRect;

        try
        {
            using var dib = new DibSection(windowRect.Width, windowRect.Height);
            // PW_RENDERFULLCONTENT asks DWM for the composed window, so DirectX, Chromium and
            // WinUI windows come out with their content instead of black.
            if (!User32.PrintWindow(hwnd, dib.Dc, User32.PW_RENDERFULLCONTENT)) return null;

            var image = dib.ToImage(forceOpaque: true);

            // PrintWindow draws the whole window rectangle, including the invisible resize
            // border Windows 10/11 keeps around it; crop to what is actually seen on screen.
            var crop = frame.Offset(-windowRect.X, -windowRect.Y).Intersect(new PixelRect(0, 0, image.Width, image.Height));
            if (crop.IsEmpty) return null;
            if (crop != new PixelRect(0, 0, image.Width, image.Height)) image = image.Crop(crop);

            return IsAllBlack(image) ? null : image;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Some windows (protected video, a few games) let PrintWindow "succeed" with an
    /// all-black result; the caller is better off cropping the desktop snapshot then.</summary>
    private static bool IsAllBlack(PixelImage image)
    {
        fixed (byte* bytes = image.Pixels)
        {
            var pixels = (uint*)bytes;
            var count = (long)image.Width * image.Height;
            for (long i = 0; i < count; i++)
            {
                if ((pixels[i] & 0x00FFFFFF) != 0) return false;
            }
        }
        return true;
    }

    private static WindowInfo? Describe(nint hwnd, uint ownPid, Dictionary<uint, string> processNames, bool applyFilters)
    {
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        var title = GetTitle(hwnd);

        if (applyFilters)
        {
            if (!User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd)) return null;
            if (pid == ownPid) return null;
            if (IsCloaked(hwnd)) return null;

            var exStyle = (long)User32.GetWindowLongPtr(hwnd, User32.GWL_EXSTYLE);
            // Tool windows are mostly invisible helpers, but some real floating palettes are tool
            // windows too; a title is a decent sign that it's meant to be seen.
            if ((exStyle & User32.WS_EX_TOOLWINDOW) != 0 && title.Length == 0) return null;

            if (ShellClasses.Contains(GetClassName(hwnd))) return null;
        }

        var bounds = GetFrameBounds(hwnd);
        if (bounds is null)
        {
            if (!User32.GetWindowRect(hwnd, out var r)) return null;
            bounds = r.ToPixelRect();
        }
        if (bounds.Value.IsEmpty) return null;

        if (!processNames.TryGetValue(pid, out var processName))
        {
            processName = GetProcessName(pid);
            processNames[pid] = processName;
        }

        return new WindowInfo(hwnd, title, processName, bounds.Value);
    }

    /// <summary>The window's visible rectangle without the invisible resize border. DWM always
    /// reports this in physical pixels, whatever the caller's DPI awareness.</summary>
    private static PixelRect? GetFrameBounds(nint hwnd)
    {
        RECT rect;
        return Dwm.DwmGetWindowAttribute(hwnd, Dwm.DWMWA_EXTENDED_FRAME_BOUNDS, &rect, (uint)sizeof(RECT)) == 0
            ? rect.ToPixelRect()
            : null;
    }

    /// <summary>Cloaked windows are "visible" to IsWindowVisible but not drawn: UWP apps that are
    /// suspended, windows on other virtual desktops, and so on.</summary>
    private static bool IsCloaked(nint hwnd)
    {
        int cloaked;
        return Dwm.DwmGetWindowAttribute(hwnd, Dwm.DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    private static string GetTitle(nint hwnd)
    {
        var length = User32.GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = length < 512 ? stackalloc char[length + 1] : new char[length + 1];
        fixed (char* p = buffer)
        {
            var copied = User32.GetWindowText(hwnd, p, buffer.Length);
            return copied > 0 ? new string(p, 0, copied) : "";
        }
    }

    private static string GetClassName(nint hwnd)
    {
        var buffer = stackalloc char[256];
        var length = User32.GetClassName(hwnd, buffer, 256);
        return length > 0 ? new string(buffer, 0, length) : "";
    }

    private static string GetProcessName(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process exited between enumeration and here, or it's protected.
            return "";
        }
    }

    [UnmanagedCallersOnly]
    private static int EnumCallback(nint hwnd, nint data)
    {
        try
        {
            ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(hwnd);
        }
        catch
        {
            // An exception must never unwind through native code.
        }
        return 1;
    }
}
