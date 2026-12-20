using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows;

/// <summary>
/// Desktop capture with plain GDI: one BitBlt of the whole virtual screen from the screen DC.
/// <para>
/// GDI rather than Windows.Graphics.Capture or DXGI duplication because it needs no WinRT, no
/// D3D device and no per-monitor stitching, and on a 4K desktop it still finishes in tens of
/// milliseconds, which is what matters: this runs on PrintScreen, before the overlay can show.
/// What it gives up (capturing protected/HDR content faithfully) the alternatives mostly
/// can't do either.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsScreenCapture : IScreenCapture
{
    public string? UnavailableReason => null;

    public Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default) =>
        // A thread pool thread rather than the caller's, so the UI thread stays free; the work
        // is all synchronous GDI, so there is nothing to await inside.
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CaptureDesktop(includeCursor);
        }, cancellationToken);

    /// <summary>The synchronous capture, also used directly by the probe for timing.</summary>
    internal static DesktopSnapshot CaptureDesktop(bool includeCursor)
    {
        using var dpi = DpiScope.PerMonitorV2();

        var screens = GetScreens();
        if (screens.Count == 0) throw new InvalidOperationException("Windows reported no monitors.");

        // The union of the monitors rather than SM_*VIRTUALSCREEN: the same rectangle in
        // practice, but computed from the very list the snapshot carries, so they can't disagree
        // if a monitor is plugged in between two calls.
        var bounds = default(PixelRect);
        foreach (var s in screens) bounds = bounds.Union(s.Bounds);

        using var dib = new DibSection(bounds.Width, bounds.Height);
        var screenDc = User32.GetDC(0);
        try
        {
            if (!Gdi32.BitBlt(dib.Dc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, Gdi32.SRCCOPY | Gdi32.CAPTUREBLT))
            {
                throw new InvalidOperationException("Screen capture failed: BitBlt from the screen was refused.");
            }
        }
        finally
        {
            User32.ReleaseDC(0, screenDc);
        }

        if (includeCursor) DrawCursor(dib.Dc, bounds);

        var image = dib.ToImage(forceOpaque: false);
        FixAlpha(image, bounds, screens);
        return new DesktopSnapshot(image, bounds, screens);
    }

    /// <summary>
    /// Makes every pixel on a monitor opaque and every pixel between monitors transparent
    /// black, as <see cref="DesktopSnapshot"/> promises. GDI leaves alpha as garbage, so it has
    /// to be set either way; doing it per row with the monitors' spans keeps it one pass.
    /// </summary>
    private static void FixAlpha(PixelImage image, PixelRect bounds, IReadOnlyList<ScreenInfo> screens)
    {
        long covered = 0;
        foreach (var s in screens) covered += (long)s.Bounds.Width * s.Bounds.Height;
        var allCovered = covered == (long)bounds.Width * bounds.Height;

        fixed (byte* bytes = image.Pixels)
        {
            var pixels = (uint*)bytes;
            var width = image.Width;
            if (allCovered)
            {
                // The usual case (one monitor, or monitors of equal size in a row).
                var count = (long)width * image.Height;
                for (long i = 0; i < count; i++) pixels[i] |= 0xFF000000;
                return;
            }

            // Monitors of different sizes or offsets: walk each row left to right, clearing the
            // gaps and marking the monitors' spans opaque.
            var spans = new (int Start, int End)[screens.Count];
            for (var y = 0; y < image.Height; y++)
            {
                var row = pixels + (long)y * width;
                var desktopY = bounds.Y + y;
                var n = 0;
                foreach (var s in screens)
                {
                    if (desktopY >= s.Bounds.Y && desktopY < s.Bounds.Bottom)
                    {
                        spans[n++] = (s.Bounds.X - bounds.X, s.Bounds.Right - bounds.X);
                    }
                }
                Array.Sort(spans, 0, n);

                var x = 0;
                for (var i = 0; i < n; i++)
                {
                    var (start, end) = spans[i];
                    if (start > x) new Span<uint>(row + x, start - x).Clear();
                    for (var p = Math.Max(start, x); p < end; p++) row[p] |= 0xFF000000;
                    x = Math.Max(x, end);
                }
                if (x < width) new Span<uint>(row + x, width - x).Clear();
            }
        }
    }

    /// <summary>
    /// Draws the mouse pointer into the capture at its hotspot-adjusted position, the way it
    /// looked on screen. BitBlt never includes the pointer: Windows draws it as a hardware
    /// overlay.
    /// </summary>
    private static void DrawCursor(nint dc, PixelRect bounds)
    {
        var info = new CURSORINFO { cbSize = (uint)sizeof(CURSORINFO) };
        if (!User32.GetCursorInfo(ref info) || (info.flags & User32.CURSOR_SHOWING) == 0 || info.hCursor == 0) return;

        var hotX = 0;
        var hotY = 0;
        if (User32.GetIconInfo(info.hCursor, out var icon))
        {
            hotX = (int)icon.xHotspot;
            hotY = (int)icon.yHotspot;
            // GetIconInfo hands us copies of the cursor's bitmaps; they are ours to free.
            if (icon.hbmMask != 0) Gdi32.DeleteObject(icon.hbmMask);
            if (icon.hbmColor != 0) Gdi32.DeleteObject(icon.hbmColor);
        }

        User32.DrawIconEx(dc, info.ptScreenPos.X - hotX - bounds.X, info.ptScreenPos.Y - hotY - bounds.Y,
            info.hCursor, 0, 0, 0, 0, User32.DI_NORMAL);
    }

    public (int X, int Y)? GetCursorPosition()
    {
        // GetPhysicalCursorPos gives physical pixels whatever the calling thread's DPI awareness.
        return User32.GetPhysicalCursorPos(out var p) ? (p.X, p.Y) : null;
    }

    // ---- Monitors ----

    /// <summary>Every monitor in physical pixels, matching what Avalonia's Screens reports under
    /// per-monitor-v2 awareness so the app can pair them by bounds.</summary>
    internal static List<ScreenInfo> GetScreens()
    {
        using var dpi = DpiScope.PerMonitorV2();
        var list = new List<ScreenInfo>();
        var handle = GCHandle.Alloc(list);
        try
        {
            User32.EnumDisplayMonitors(0, 0, &MonitorCallback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return list;
    }

    [UnmanagedCallersOnly]
    private static int MonitorCallback(nint monitor, nint hdc, RECT* clip, nint data)
    {
        try
        {
            var list = (List<ScreenInfo>)GCHandle.FromIntPtr(data).Target!;
            var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
            if (!User32.GetMonitorInfo(monitor, ref info)) return 1;

            var scale = Shcore.GetDpiForMonitor(monitor, Shcore.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0
                ? dpiX / 96.0
                : 1.0;
            var name = new string(info.szDevice);
            var nul = name.IndexOf('\0');
            if (nul >= 0) name = name[..nul];

            list.Add(new ScreenInfo(name, info.rcMonitor.ToPixelRect(), info.rcWork.ToPixelRect(), scale,
                (info.dwFlags & User32.MONITORINFOF_PRIMARY) != 0));
        }
        catch
        {
            // An exception must never unwind through native code.
        }
        return 1;
    }
}
