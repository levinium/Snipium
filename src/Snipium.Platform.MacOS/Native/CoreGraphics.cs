using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Snipium.Platform.MacOS.Native;

/// <summary>A point in Quartz global display coordinates: points (not pixels), origin at the
/// top-left of the main display, y growing downwards. CGFloat is a double on every Mac .NET
/// runs on (64-bit only).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint
{
    public double X;
    public double Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize
{
    public double Width;
    public double Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect
{
    public CGPoint Origin;
    public CGSize Size;

    public readonly double X => Origin.X;
    public readonly double Y => Origin.Y;
    public readonly double Width => Size.Width;
    public readonly double Height => Size.Height;
    public readonly double Right => Origin.X + Size.Width;
    public readonly double Bottom => Origin.Y + Size.Height;

    public readonly bool Contains(double x, double y) => x >= X && y >= Y && x < Right && y < Bottom;

    /// <summary>Area shared with another rectangle (0 when they don't touch).</summary>
    public readonly double OverlapArea(CGRect other)
    {
        var w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        var h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

/// <summary>CoreGraphics (Quartz Display Services, Quartz Window Services, CGEvent). Every call
/// here is documented as safe from any thread.</summary>
[SupportedOSPlatform("macos")]
internal static partial class CoreGraphics
{
    private const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    // CGWindowListOption bits (CGWindow.h).
    public const uint kCGWindowListOptionOnScreenOnly = 1 << 0;
    public const uint kCGWindowListExcludeDesktopElements = 1 << 4;
    public const uint kCGNullWindowID = 0;

    [LibraryImport(Lib)]
    public static unsafe partial int CGGetActiveDisplayList(uint maxDisplays, uint* activeDisplays, out uint displayCount);

    [LibraryImport(Lib)]
    public static partial uint CGMainDisplayID();

    /// <summary>The display's rectangle in global display coordinates (points, top-left of the
    /// main display is 0,0) — the same space NSScreen uses once its y axis is flipped.</summary>
    [LibraryImport(Lib)]
    public static partial CGRect CGDisplayBounds(uint display);

    /// <summary>The display this one mirrors, or 0 when it isn't a mirror. NSScreen (and so
    /// Avalonia) leaves mirrors out, so Snipium does too.</summary>
    [LibraryImport(Lib)]
    public static partial uint CGDisplayMirrorsDisplay(uint display);

    [LibraryImport(Lib)]
    public static partial nint CGDisplayCopyDisplayMode(uint display);

    /// <summary>Width of the mode in backing-store pixels (2880 for a "looks like 1440" Retina
    /// mode), unlike CGDisplayModeGetWidth which is in points.</summary>
    [LibraryImport(Lib)]
    public static partial nuint CGDisplayModeGetPixelWidth(nint mode);

    [LibraryImport(Lib)]
    public static partial nuint CGDisplayModeGetPixelHeight(nint mode);

    [LibraryImport(Lib)]
    public static partial void CGDisplayModeRelease(nint mode);

    /// <summary>macOS 10.15+: whether this process may record the screen, without prompting.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CGPreflightScreenCaptureAccess();

    /// <summary>macOS 10.15+: shows the system's Screen Recording prompt (first time only) and
    /// adds the app to the list in System Settings. The grant only takes effect after a restart
    /// of the app.</summary>
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CGRequestScreenCaptureAccess();

    [LibraryImport(Lib)]
    public static partial nint CGEventCreate(nint source);

    /// <summary>The event's location in global display coordinates (points, top-left origin).</summary>
    [LibraryImport(Lib)]
    public static partial CGPoint CGEventGetLocation(nint cgEvent);

    [LibraryImport(Lib)]
    public static partial nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CGRectMakeWithDictionaryRepresentation(nint dict, out CGRect rect);

    private static readonly Lazy<nint> Handle = new(() => NativeLibrary.Load(Lib));

    /// <summary>Reads an exported CFStringRef constant such as kCGWindowLayer. Using the real
    /// constants (rather than building equal strings) keeps dictionary lookups exact.</summary>
    public static unsafe nint GetStringConstant(string name) =>
        NativeLibrary.TryGetExport(Handle.Value, name, out var address) ? *(nint*)address : 0;
}
