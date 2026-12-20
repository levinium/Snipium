using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Snipium.Core.Imaging;
using Snipium.Core.Settings;

namespace Snipium.App.Services;

/// <summary>Converts between Snipium's PixelImage, Avalonia bitmaps and files.</summary>
internal static class ImageIO
{
    /// <summary>A bitmap Avalonia can draw, 96 DPI so one DIP = one image pixel.</summary>
    public static WriteableBitmap ToBitmap(PixelImage image)
    {
        var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var fb = bitmap.Lock();
        unsafe
        {
            fixed (byte* src = image.Pixels)
            {
                for (var y = 0; y < image.Height; y++)
                {
                    Buffer.MemoryCopy(src + (long)y * image.Stride, (byte*)fb.Address + (long)y * fb.RowBytes, fb.RowBytes, image.Stride);
                }
            }
        }
        return bitmap;
    }

    /// <summary>Any Avalonia bitmap (clipboard, render target) to straight-alpha BGRA.</summary>
    public static PixelImage FromBitmap(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var image = new PixelImage(size.Width, size.Height);
        unsafe
        {
            fixed (byte* dst = image.Pixels)
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(0, 0, size.Width, size.Height), (nint)dst, image.Pixels.Length, image.Stride);
            }
        }
        // CopyPixels gives the bitmap's own format; render targets are premultiplied BGRA.
        if (bitmap.AlphaFormat == AlphaFormat.Premul) Unpremultiply(image);
        if (bitmap.Format is { } f && f == PixelFormat.Rgba8888) SwapRedBlue(image);
        return image;
    }

    public static SKBitmap ToSkia(PixelImage image)
    {
        var bmp = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(image.Pixels, 0, bmp.GetPixels(), image.Pixels.Length);
        return bmp;
    }

    public static PixelImage FromSkia(SKBitmap bitmap)
    {
        using var converted = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(converted))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(bitmap, 0, 0);
        }
        var image = new PixelImage(bitmap.Width, bitmap.Height);
        System.Runtime.InteropServices.Marshal.Copy(converted.GetPixels(), image.Pixels, 0, image.Pixels.Length);
        return image;
    }

    public static PixelImage Load(string path)
    {
        using var bmp = SKBitmap.Decode(path) ?? throw new InvalidDataException($"{Path.GetFileName(path)} isn't an image Snipium can read.");
        return FromSkia(bmp);
    }

    public static PixelImage Decode(byte[] data)
    {
        using var bmp = SKBitmap.Decode(data) ?? throw new InvalidDataException("That isn't an image Snipium can read.");
        return FromSkia(bmp);
    }

    public static byte[] Encode(PixelImage image, ImageFormat format, int quality = 90)
    {
        if (format == ImageFormat.Bmp) return EncodeBmp(image);
        using var bmp = ToSkia(image);
        using var skImage = SKImage.FromBitmap(bmp);
        var skFormat = format switch
        {
            ImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageFormat.WebP => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png,
        };
        // JPEG has no transparency: flatten onto white first.
        if (format == ImageFormat.Jpeg && HasTransparency(image))
        {
            using var surface = SKSurface.Create(new SKImageInfo(image.Width, image.Height));
            surface.Canvas.Clear(SKColors.White);
            surface.Canvas.DrawImage(skImage, 0, 0);
            using var flat = surface.Snapshot();
            return flat.Encode(skFormat, quality).ToArray();
        }
        return skImage.Encode(skFormat, format == ImageFormat.Png ? 100 : quality).ToArray();
    }

    public static ImageFormat FormatFromPath(string path, ImageFormat fallback) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => ImageFormat.Png,
        ".jpg" or ".jpeg" => ImageFormat.Jpeg,
        ".webp" => ImageFormat.WebP,
        ".bmp" => ImageFormat.Bmp,
        _ => fallback,
    };

    public static bool HasTransparency(PixelImage image)
    {
        for (var i = 3; i < image.Pixels.Length; i += 4)
        {
            if (image.Pixels[i] != 255) return true;
        }
        return false;
    }

    private static byte[] EncodeBmp(PixelImage image)
    {
        // 32-bit BI_BITFIELDS bottom-up, which every viewer reads (Skia has no BMP encoder).
        var dataSize = image.Pixels.Length;
        using var ms = new MemoryStream(14 + 108 + dataSize);
        using var w = new BinaryWriter(ms);
        w.Write((byte)'B'); w.Write((byte)'M'); w.Write(14 + 108 + dataSize); w.Write(0); w.Write(14 + 108);
        w.Write(108); w.Write(image.Width); w.Write(image.Height); w.Write((short)1); w.Write((short)32); w.Write(3);
        w.Write(dataSize); w.Write(3780); w.Write(3780); w.Write(0); w.Write(0);
        w.Write(0x00FF0000); w.Write(0x0000FF00); w.Write(0x000000FF); w.Write(unchecked((int)0xFF000000));
        w.Write(0x57696E20); // 'Win ' colour space
        for (var i = 0; i < 12; i++) w.Write(0);
        for (var y = image.Height - 1; y >= 0; y--) w.Write(image.Pixels, y * image.Stride, image.Stride);
        return ms.ToArray();
    }

    private static void Unpremultiply(PixelImage image)
    {
        var p = image.Pixels;
        for (var i = 0; i < p.Length; i += 4)
        {
            var a = p[i + 3];
            if (a is 0 or 255) continue;
            p[i] = (byte)Math.Min(255, p[i] * 255 / a);
            p[i + 1] = (byte)Math.Min(255, p[i + 1] * 255 / a);
            p[i + 2] = (byte)Math.Min(255, p[i + 2] * 255 / a);
        }
    }

    private static void SwapRedBlue(PixelImage image)
    {
        var p = image.Pixels;
        for (var i = 0; i < p.Length; i += 4) (p[i], p[i + 2]) = (p[i + 2], p[i]);
    }
}
