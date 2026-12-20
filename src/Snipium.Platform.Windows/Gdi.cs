using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows;

/// <summary>
/// Makes the current thread per-monitor-DPI-v2 aware for as long as the scope lives, then puts
/// back whatever it was.
/// <para>
/// The app manifest makes the whole process aware, but these calls can come from a thread pool
/// thread, from a test, or before the manifest applies to a thread created by a library. On an
/// unaware thread Windows quietly scales every rectangle and cursor position to 96 DPI, and
/// the overlay would then sit in the wrong place on any scaled monitor. Setting it per call is
/// a few microseconds and removes the doubt.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal readonly struct DpiScope : IDisposable
{
    private readonly nint _previous;

    private DpiScope(nint previous) => _previous = previous;

    public static DpiScope PerMonitorV2() => new(User32.SetThreadDpiAwarenessContext(User32.DpiAwarenessContextPerMonitorV2));

    public void Dispose()
    {
        if (_previous != 0) User32.SetThreadDpiAwarenessContext(_previous);
    }
}

/// <summary>
/// A 32-bit top-down DIB section selected into its own memory DC: something GDI can draw into
/// (BitBlt, PrintWindow, DrawIconEx) whose pixels we can read straight from memory, with no
/// GetDIBits copy. Top-down so its rows are in the same order as <see cref="PixelImage"/>'s.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class DibSection : IDisposable
{
    private readonly nint _bitmap;
    private readonly nint _oldBitmap;

    public DibSection(int width, int height)
    {
        Width = width;
        Height = height;
        var screen = User32.GetDC(0);
        try
        {
            Dc = Gdi32.CreateCompatibleDC(screen);
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height, // negative = top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            _bitmap = Gdi32.CreateDIBSection(screen, header, Gdi32.DIB_RGB_COLORS, out var bits, 0, 0);
            if (Dc == 0 || _bitmap == 0 || bits == 0)
            {
                Dispose();
                throw new InvalidOperationException($"Could not create a {width}×{height} bitmap.");
            }
            Bits = bits;
            _oldBitmap = Gdi32.SelectObject(Dc, _bitmap);
        }
        finally
        {
            User32.ReleaseDC(0, screen);
        }
    }

    public int Width { get; }
    public int Height { get; }
    public nint Dc { get; }
    public nint Bits { get; }

    /// <summary>32-bit rows are always DWORD-aligned, so there is never row padding.</summary>
    public int Stride => Width * 4;

    /// <summary>Copies the pixels into a packed image. GDI leaves alpha undefined (usually 0),
    /// so <paramref name="forceOpaque"/> is what every caller wants.</summary>
    public PixelImage ToImage(bool forceOpaque)
    {
        Gdi32.GdiFlush();
        return PixelImage.FromBgra(Bits, Width, Height, Stride, forceOpaque);
    }

    public void Dispose()
    {
        if (_oldBitmap != 0) Gdi32.SelectObject(Dc, _oldBitmap);
        if (_bitmap != 0) Gdi32.DeleteObject(_bitmap);
        if (Dc != 0) Gdi32.DeleteDC(Dc);
    }
}
