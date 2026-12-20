using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.MacOS.Native;

namespace Snipium.Platform.MacOS;

/// <summary>One active display: where it sits in macOS's own coordinates (points) and where it
/// sits in Snipium's desktop pixel space.</summary>
/// <param name="Id">CGDirectDisplayID (also what Avalonia's Screen.TryGetPlatformHandle returns
/// on macOS, descriptor "CGDirectDisplayID").</param>
/// <param name="ListIndex">0-based position in CGGetActiveDisplayList; screencapture's -D
/// numbers displays in that order starting at 1 ("1 is main, 2 secondary").</param>
/// <param name="Points">Global display coordinates in points, top-left of the main display at
/// 0,0. This is exactly what Avalonia reports as Screen.Bounds on macOS.</param>
/// <param name="Scale">Backing pixels per point (2 on Retina, 1 on most external monitors).</param>
/// <param name="Pixels">The display's rectangle in Snipium's desktop pixel space, sized at the
/// display's native (backing) resolution.</param>
internal sealed record MacDisplay(uint Id, int ListIndex, CGRect Points, double Scale, PixelRect Pixels, bool IsPrimary)
{
    /// <summary>Maps a point in global display coordinates onto this display's pixels.</summary>
    public (int X, int Y) ToPixels(double x, double y) =>
        (Pixels.X + (int)Math.Floor((x - Points.X) * Scale), Pixels.Y + (int)Math.Floor((y - Points.Y) * Scale));

    public PixelRect ToPixels(CGRect r)
    {
        var (x1, y1) = ToPixels(r.X, r.Y);
        var x2 = Pixels.X + (int)Math.Round((r.Right - Points.X) * Scale);
        var y2 = Pixels.Y + (int)Math.Round((r.Bottom - Points.Y) * Scale);
        return new PixelRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }
}

/// <summary>
/// The monitor layout and the mapping from macOS points to Snipium's desktop pixels.
/// <para>
/// macOS positions displays in points, and each display can have its own backing scale. Avalonia
/// passes those points straight through: its native Screens.mm sets Screen.Bounds to
/// [NSScreen frame] with the y axis flipped against the first screen, and hard-codes Scaling to
/// 1 (https://github.com/AvaloniaUI/Avalonia/blob/release/12.1.4/native/Avalonia.Native/src/OSX/Screens.mm,
/// ConvertPointY in main.mm). That is the same space as CGDisplayBounds.
/// </para>
/// <para>
/// A single stitched image can't be both "in points" and "at native resolution" when a Retina
/// screen is involved, so Snipium's macOS desktop pixel space is: every point multiplied by the
/// largest scale of any connected display (S). A display's pixel rectangle starts at its point
/// origin × S and is its point size × its own scale. On the usual set-ups (all Retina, or all
/// 1×) that is a uniform scale of the point layout. With mixed scales a lower-scale display
/// doesn't fill its S-sized slot; the rest of the slot is a transparent gap, and no two
/// displays can overlap because each one's pixels lie inside its own slot.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class DisplayLayout
{
    private DisplayLayout(IReadOnlyList<MacDisplay> displays, double maxScale)
    {
        Displays = displays;
        MaxScale = maxScale;
    }

    /// <summary>Active, non-mirroring displays in CGGetActiveDisplayList order (main first).</summary>
    public IReadOnlyList<MacDisplay> Displays { get; }

    /// <summary>S: the largest backing scale; desktop pixel = point × S at display origins.</summary>
    public double MaxScale { get; }

    public PixelRect PixelBounds => Displays.Aggregate(default(PixelRect), (u, d) => u.Union(d.Pixels));

    /// <summary>Reads the current layout. Cheap (a few CoreGraphics calls), so callers read it
    /// fresh each time rather than caching across display changes.</summary>
    public static unsafe DisplayLayout Read()
    {
        CoreGraphics.CGGetActiveDisplayList(0, null, out var count);
        var ids = new uint[Math.Max(count, 1)];
        fixed (uint* p = ids)
        {
            if (CoreGraphics.CGGetActiveDisplayList((uint)ids.Length, p, out count) != 0) count = 0;
        }
        var main = CoreGraphics.CGMainDisplayID();

        var raw = new List<(uint Id, int Index, CGRect Points, double Scale)>();
        for (var i = 0; i < count; i++)
        {
            var id = ids[i];
            if (CoreGraphics.CGDisplayMirrorsDisplay(id) != 0) continue;
            var points = CoreGraphics.CGDisplayBounds(id);
            if (points.Width <= 0 || points.Height <= 0) continue;
            raw.Add((id, i, points, BackingScale(id, points)));
        }

        var maxScale = raw.Count == 0 ? 1 : raw.Max(d => d.Scale);
        var displays = raw.Select(d => new MacDisplay(
            d.Id,
            d.Index,
            d.Points,
            d.Scale,
            new PixelRect(
                (int)Math.Round(d.Points.X * maxScale),
                (int)Math.Round(d.Points.Y * maxScale),
                (int)Math.Round(d.Points.Width * d.Scale),
                (int)Math.Round(d.Points.Height * d.Scale)),
            d.Id == main)).ToList();
        return new DisplayLayout(displays, maxScale);
    }

    /// <summary>Backing pixels per point, from the current display mode. Compares the longer
    /// sides so a rotated display (bounds rotated, mode not) still gives the right ratio.</summary>
    private static double BackingScale(uint id, CGRect points)
    {
        var mode = CoreGraphics.CGDisplayCopyDisplayMode(id);
        if (mode == 0) return 1;
        try
        {
            var pw = (double)CoreGraphics.CGDisplayModeGetPixelWidth(mode);
            var ph = (double)CoreGraphics.CGDisplayModeGetPixelHeight(mode);
            var scale = Math.Max(pw, ph) / Math.Max(points.Width, points.Height);
            // Snap to the scales macOS actually uses so rounding noise can't misplace a pixel.
            var snapped = Math.Round(scale * 4) / 4;
            return snapped >= 1 ? snapped : 1;
        }
        finally
        {
            CoreGraphics.CGDisplayModeRelease(mode);
        }
    }

    /// <summary>The display containing the point, else the one nearest to it, else the main.</summary>
    public MacDisplay? DisplayAt(double x, double y) =>
        Displays.FirstOrDefault(d => d.Points.Contains(x, y))
        ?? Displays.OrderBy(d => DistanceSquared(d.Points, x, y)).FirstOrDefault();

    /// <summary>The display a rectangle mostly lies on (by shared area), else the one at its centre.</summary>
    public MacDisplay? DisplayFor(CGRect r) =>
        Displays.Where(d => d.Points.OverlapArea(r) > 0).OrderByDescending(d => d.Points.OverlapArea(r)).FirstOrDefault()
        ?? DisplayAt(r.X + r.Width / 2, r.Y + r.Height / 2);

    public (int X, int Y) ToPixels(CGPoint p)
    {
        var d = DisplayAt(p.X, p.Y);
        return d is null ? ((int)Math.Floor(p.X), (int)Math.Floor(p.Y)) : d.ToPixels(p.X, p.Y);
    }

    /// <summary>Maps a rectangle in points by the display it mostly lies on. A window spanning
    /// two displays of different scales has no single exact pixel rectangle; this keeps the
    /// part on its main display exact.</summary>
    public PixelRect ToPixels(CGRect r)
    {
        var d = DisplayFor(r);
        return d is null
            ? new PixelRect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height)
            : d.ToPixels(r);
    }

    /// <summary>ScreenInfo for every display, with work areas from NSScreen where available.</summary>
    public IReadOnlyList<ScreenInfo> ToScreenInfos()
    {
        var appKit = AppKitScreens.Read();
        return Displays.Select(d =>
        {
            appKit.TryGetValue(d.Id, out var extra);
            var workArea = extra.VisibleFrame is { } vf ? d.ToPixels(vf).Intersect(d.Pixels) : d.Pixels;
            if (workArea.IsEmpty) workArea = d.Pixels;
            return new ScreenInfo(extra.Name ?? $"Display {d.ListIndex + 1}", d.Pixels, workArea, d.Scale, d.IsPrimary);
        }).ToList();
    }

    private static double DistanceSquared(CGRect r, double x, double y)
    {
        var dx = Math.Max(Math.Max(r.X - x, 0), x - r.Right);
        var dy = Math.Max(Math.Max(r.Y - y, 0), y - r.Bottom);
        return dx * dx + dy * dy;
    }
}

/// <summary>
/// What only AppKit knows about each display: its localized name and its visible frame (the
/// screen minus menu bar and Dock). Read through the Objective-C runtime.
/// <para>
/// AppKit is formally main-thread-only, but NSScreen's read-only properties are routinely read
/// from other threads; if anything fails, the work area falls back to the full display.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
internal static class AppKitScreens
{
    public static Dictionary<uint, (string? Name, CGRect? VisibleFrame)> Read()
    {
        var result = new Dictionary<uint, (string?, CGRect?)>();
        nint key = 0;
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            var nsScreen = ObjC.Class("NSScreen");
            if (nsScreen == 0) return result;
            var screens = ObjC.SendPtr(nsScreen, ObjC.Sel("screens"));
            if (screens == 0) return result;
            var count = ObjC.SendUInt(screens, ObjC.Sel("count"));
            if (count == 0) return result;

            // Cocoa's y axis grows upwards from the bottom of the first screen (the one with the
            // menu bar); flip against its top edge, exactly as Avalonia's ConvertPointY does.
            var first = ObjC.SendRect(ObjC.SendPtrIndex(screens, ObjC.Sel("objectAtIndex:"), 0), ObjC.Sel("frame"));
            var primaryTop = first.Y + first.Height;

            key = CoreFoundation.CFStringCreateWithCString(0, "NSScreenNumber", CoreFoundation.kCFStringEncodingUTF8);
            var localizedName = ObjC.Sel("localizedName");
            for (nuint i = 0; i < count; i++)
            {
                var screen = ObjC.SendPtrIndex(screens, ObjC.Sel("objectAtIndex:"), i);
                var description = ObjC.SendPtr(screen, ObjC.Sel("deviceDescription"));
                var number = ObjC.SendPtr(description, ObjC.Sel("objectForKey:"), key);
                if (number == 0) continue;
                var id = ObjC.SendUInt32(number, ObjC.Sel("unsignedIntValue"));

                var vf = ObjC.SendRect(screen, ObjC.Sel("visibleFrame"));
                var flipped = new CGRect
                {
                    Origin = new CGPoint { X = vf.X, Y = primaryTop - (vf.Y + vf.Height) },
                    Size = vf.Size,
                };
                string? name = null;
                if (ObjC.SendBool(screen, ObjC.Sel("respondsToSelector:"), localizedName))
                {
                    name = ObjC.ToManagedString(ObjC.SendPtr(screen, localizedName));
                }
                result[id] = (string.IsNullOrWhiteSpace(name) ? null : name, flipped.Width > 0 ? flipped : null);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // AppKit unavailable (e.g. a headless test host): names and work areas fall back.
        }
        finally
        {
            if (key != 0) CoreFoundation.CFRelease(key);
            ObjC.objc_autoreleasePoolPop(pool);
        }
        return result;
    }
}
