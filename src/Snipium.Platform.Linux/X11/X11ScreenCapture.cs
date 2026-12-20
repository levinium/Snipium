using System.Numerics;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.Native;

namespace Snipium.Platform.Linux.X11;

/// <summary>
/// Captures the X11 desktop with one <c>XGetImage</c> of the root window, which holds every
/// monitor at its XRandR position. The pointer isn't part of the root window's pixels, so when
/// asked we fetch it through XFixes and blend it in ourselves.
/// </summary>
internal sealed unsafe class X11ScreenCapture(X11Session session) : IScreenCapture
{
    public string? UnavailableReason => session.Display is null ? session.Error : null;

    public Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default) =>
        Task.Run(() => session.Use(display => Capture(display, includeCursor)), cancellationToken);

    public (int X, int Y)? GetCursorPosition()
    {
        if (session.Display is null) return null;
        return session.Use<(int, int)?>(d =>
            Xlib.XQueryPointer(d.Handle, d.Root, out _, out _, out var x, out var y, out _, out _, out _) != 0 ? (x, y) : null);
    }

    private static DesktopSnapshot Capture(X11Display display, bool includeCursor)
    {
        var screens = X11Screens.Get(display);
        var bounds = new PixelRect(0, 0, display.RootWidth, display.RootHeight);

        var ximage = Xlib.XGetImage(display.Handle, display.Root, 0, 0, (uint)bounds.Width, (uint)bounds.Height, nuint.MaxValue, Xlib.ZPixmap);
        if (ximage == null) throw new InvalidOperationException("The X server refused to return the screen contents (XGetImage failed).");
        PixelImage image;
        try { image = Convert(ximage); }
        finally { ximage->destroy_image(ximage); }

        MaskOutsideMonitors(image, screens);
        if (includeCursor) DrawCursor(display, image);
        return new DesktopSnapshot(image, bounds, screens);
    }

    /// <summary>
    /// Turns a ZPixmap XImage into packed BGRA. The common case (24/32-bit TrueColor,
    /// little-endian, 0xFF0000/0xFF00/0xFF masks) is already BGRX in memory and is copied row by
    /// row; anything else (16-bit, 30-bit, big-endian servers) goes through the masks.
    /// Alpha is left at 0 here; <see cref="MaskOutsideMonitors"/> sets it.
    /// </summary>
    private static PixelImage Convert(XImage* x)
    {
        int width = x->width, height = x->height, stride = x->bytes_per_line, bpp = x->bits_per_pixel;
        ulong rm = x->red_mask, gm = x->green_mask, bm = x->blue_mask;
        var bigEndian = x->byte_order != 0;
        var image = new PixelImage(width, height);

        fixed (byte* dst = image.Pixels)
        {
            if (bpp == 32 && !bigEndian && rm == 0xFF0000 && gm == 0xFF00 && bm == 0xFF)
            {
                for (var y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(x->data + (long)y * stride, dst + (long)y * width * 4, width * 4L, width * 4L);
                }
                return image;
            }

            if (rm == 0 || gm == 0 || bm == 0 || bpp is not (8 or 16 or 24 or 32))
            {
                throw new NotSupportedException($"Unsupported X visual: {x->depth}-bit depth, {bpp} bits per pixel. Snipium needs a TrueColor display.");
            }

            var bytesPerPixel = bpp / 8;
            var r = new Channel(rm);
            var g = new Channel(gm);
            var b = new Channel(bm);
            for (var y = 0; y < height; y++)
            {
                var row = x->data + (long)y * stride;
                var outRow = dst + (long)y * width * 4;
                for (var col = 0; col < width; col++)
                {
                    var p = row + col * bytesPerPixel;
                    ulong value = 0;
                    for (var k = 0; k < bytesPerPixel; k++)
                    {
                        value = bigEndian ? (value << 8) | p[k] : value | ((ulong)p[k] << (8 * k));
                    }
                    outRow[col * 4] = b.Extract(value);
                    outRow[col * 4 + 1] = g.Extract(value);
                    outRow[col * 4 + 2] = r.Extract(value);
                }
            }
        }
        return image;
    }

    /// <summary>One colour channel of a TrueColor visual: where its bits are and how many.</summary>
    private readonly struct Channel(ulong mask)
    {
        private readonly int _shift = BitOperations.TrailingZeroCount(mask);
        private readonly ulong _max = mask >> BitOperations.TrailingZeroCount(mask);

        public byte Extract(ulong pixel)
        {
            var v = (pixel & mask) >> _shift;
            return _max == 255 ? (byte)v : (byte)((v * 255 + _max / 2) / _max);
        }
    }

    /// <summary>The root window also covers dead space between monitors of different sizes; the
    /// contract wants that transparent black, and every monitor opaque.</summary>
    private static void MaskOutsideMonitors(PixelImage image, IReadOnlyList<ScreenInfo> screens)
    {
        var px = image.Pixels;
        var full = new PixelRect(0, 0, image.Width, image.Height);
        foreach (var s in screens)
        {
            var r = s.Bounds.Intersect(full);
            for (var y = r.Y; y < r.Bottom; y++)
            {
                for (int i = (y * image.Width + r.X) * 4 + 3, end = (y * image.Width + r.Right) * 4; i < end; i += 4) px[i] = 255;
            }
        }
        for (var i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) px[i] = px[i + 1] = px[i + 2] = 0;
        }
    }

    /// <summary>Blends the current pointer image (premultiplied ARGB from XFixes) over the
    /// snapshot at the pointer's hotspot. Silently does nothing without XFixes.</summary>
    private static void DrawCursor(X11Display display, PixelImage image)
    {
        XFixesCursorImage* cursor;
        try
        {
            if (Xlib.XFixesQueryExtension(display.Handle, out _, out _) == 0) return;
            cursor = Xlib.XFixesGetCursorImage(display.Handle);
        }
        catch (DllNotFoundException) { return; }
        catch (EntryPointNotFoundException) { return; }
        if (cursor == null) return;

        try
        {
            int left = cursor->x - cursor->xhot, top = cursor->y - cursor->yhot;
            var px = image.Pixels;
            for (var cy = 0; cy < cursor->height; cy++)
            {
                var y = top + cy;
                if (y < 0 || y >= image.Height) continue;
                for (var cx = 0; cx < cursor->width; cx++)
                {
                    var x = left + cx;
                    if (x < 0 || x >= image.Width) continue;
                    // One pixel per C unsigned long: only the low 32 bits carry ARGB.
                    var argb = (uint)(cursor->pixels[cy * cursor->width + cx] & 0xFFFFFFFF);
                    var sa = argb >> 24;
                    if (sa == 0) continue;
                    var i = (y * image.Width + x) * 4;
                    var inv = 255 - sa;
                    var da = (uint)px[i + 3];
                    // Composite in premultiplied space, then store straight alpha.
                    var outA = sa + da * inv / 255;
                    var b = (argb & 0xFF) + px[i] * da / 255 * inv / 255;
                    var g = ((argb >> 8) & 0xFF) + px[i + 1] * da / 255 * inv / 255;
                    var r = ((argb >> 16) & 0xFF) + px[i + 2] * da / 255 * inv / 255;
                    px[i] = (byte)Math.Min(255, b * 255 / outA);
                    px[i + 1] = (byte)Math.Min(255, g * 255 / outA);
                    px[i + 2] = (byte)Math.Min(255, r * 255 / outA);
                    px[i + 3] = (byte)outA;
                }
            }
        }
        finally { Xlib.XFree(cursor); }
    }
}
