using System.Globalization;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.Native;

namespace Snipium.Platform.Linux.X11;

/// <summary>
/// Lists monitors the way Avalonia's X11 backend does, so the app can pair each Avalonia
/// <c>Screen</c> with one of ours by <see cref="ScreenInfo.Bounds"/>. Avalonia 12's
/// <c>Randr15ScreensImpl</c> calls <c>XRRGetMonitors</c> and uses each monitor's geometry in
/// root-window pixels as Screen.Bounds (confirmed from the symbol and string tables of
/// Avalonia.X11.dll 12.1: XRRGetMonitors, XRandRMonitorName, Xft.dpi, AVALONIA_*_SCALE_FACTOR).
/// We do the same; the root window's origin is the desktop origin, so X11 bounds are never
/// negative.
/// </summary>
internal static unsafe class X11Screens
{
    public static IReadOnlyList<ScreenInfo> Get(X11Display display)
    {
        var rootBounds = new PixelRect(0, 0, display.RootWidth, display.RootHeight);
        var globalScale = GuessGlobalScale(display);
        var screens = new List<ScreenInfo>();

        try
        {
            if (Xlib.XRRQueryVersion(display.Handle, out var major, out var minor) != 0 && (major > 1 || (major == 1 && minor >= 5)))
            {
                var monitors = Xlib.XRRGetMonitors(display.Handle, display.Root, 1, out var count);
                if (monitors != null)
                {
                    try
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var m = monitors[i];
                            if (m.width <= 0 || m.height <= 0) continue;
                            var name = display.AtomName(m.name) ?? $"Monitor {i + 1}";
                            var bounds = new PixelRect(m.x, m.y, m.width, m.height);
                            screens.Add(new ScreenInfo(name, bounds, bounds, ScaleFor(name, globalScale), m.primary != 0));
                        }
                    }
                    finally { Xlib.XRRFreeMonitors(monitors); }
                }
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }

        if (screens.Count == 0)
        {
            screens.Add(new ScreenInfo("Screen", rootBounds, rootBounds, globalScale, true));
        }
        else if (!screens.Any(s => s.IsPrimary))
        {
            screens[0] = screens[0] with { IsPrimary = true };
        }

        // _NET_WORKAREA is one rectangle per virtual desktop covering the whole root window, not
        // per monitor; intersecting it with each monitor is the usual approximation.
        var workArea = GetWorkArea(display);
        if (workArea is { } wa)
        {
            for (var i = 0; i < screens.Count; i++)
            {
                var clipped = screens[i].Bounds.Intersect(wa);
                if (!clipped.IsEmpty) screens[i] = screens[i] with { WorkArea = clipped };
            }
        }
        return screens;
    }

    private static PixelRect? GetWorkArea(X11Display display)
    {
        var areas = display.GetLongs(display.Root, "_NET_WORKAREA", Xlib.XA_CARDINAL);
        if (areas is null || areas.Length < 4) return null;
        var desktop = display.GetLongs(display.Root, "_NET_CURRENT_DESKTOP", Xlib.XA_CARDINAL) is [var d, ..] ? (int)d : 0;
        if ((desktop + 1) * 4 > areas.Length) desktop = 0;
        var o = desktop * 4;
        return new PixelRect((int)areas[o], (int)areas[o + 1], (int)areas[o + 2], (int)areas[o + 3]);
    }

    /// <summary>
    /// Best effort at the scale Avalonia will pick. Avalonia's own heuristics read
    /// AVALONIA_SCREEN_SCALE_FACTORS / AVALONIA_GLOBAL_SCALE_FACTOR, Qt's variables and the
    /// Xft.dpi X resource; we follow the Avalonia variables and Xft.dpi, then GDK_SCALE, else
    /// 1.0. Scale is informational for the app (it matches screens by Bounds, which are pixels
    /// whatever the scale), so an imperfect guess only affects things like default stroke sizes.
    /// </summary>
    private static double GuessGlobalScale(X11Display display)
    {
        if (TryParsePositive(Environment.GetEnvironmentVariable("AVALONIA_GLOBAL_SCALE_FACTOR"), out var avalonia)) return avalonia;

        var resources = Xlib.PtrToString(Xlib.XResourceManagerString(display.Handle));
        if (resources is not null)
        {
            foreach (var line in resources.Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0 || line[..colon].Trim() != "Xft.dpi") continue;
                if (TryParsePositive(line[(colon + 1)..], out var dpi)) return Math.Round(dpi / 96.0, 2);
            }
        }

        if (TryParsePositive(Environment.GetEnvironmentVariable("GDK_SCALE"), out var gdk)) return gdk;
        return 1.0;
    }

    private static double ScaleFor(string monitorName, double fallback)
    {
        // Format: "HDMI-1=1.5;eDP-1=2".
        var perScreen = Environment.GetEnvironmentVariable("AVALONIA_SCREEN_SCALE_FACTORS");
        if (string.IsNullOrWhiteSpace(perScreen)) return fallback;
        foreach (var pair in perScreen.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0 && pair[..eq].Trim() == monitorName && TryParsePositive(pair[(eq + 1)..], out var s)) return s;
        }
        return fallback;
    }

    private static bool TryParsePositive(string? text, out double value) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0 && value < 16;
}
