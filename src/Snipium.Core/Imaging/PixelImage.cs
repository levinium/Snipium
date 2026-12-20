namespace Snipium.Core.Imaging;

/// <summary>
/// An image as 32-bit BGRA bytes, straight (not premultiplied) alpha, rows packed with no
/// padding (stride = width × 4). The one image type the platform and AI projects exchange, so
/// none of them depends on Avalonia or SkiaSharp.
/// </summary>
public sealed class PixelImage
{
    public PixelImage(int width, int height, byte[]? pixels = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height * 4];
        if (Pixels.Length != width * height * 4)
        {
            throw new ArgumentException($"Expected {width * height * 4} bytes, got {Pixels.Length}.", nameof(pixels));
        }
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public byte[] Pixels { get; }

    /// <summary>The pixel at (x, y) as 0xAARRGGBB.</summary>
    public uint GetArgb(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (uint)(Pixels[i + 3] << 24 | Pixels[i + 2] << 16 | Pixels[i + 1] << 8 | Pixels[i]);
    }

    /// <summary>A copy of the given area, clipped to the image.</summary>
    public PixelImage Crop(PixelRect area)
    {
        var r = area.Intersect(new PixelRect(0, 0, Width, Height));
        if (r.IsEmpty) throw new ArgumentException("The area is outside the image.", nameof(area));
        var result = new PixelImage(r.Width, r.Height);
        for (var row = 0; row < r.Height; row++)
        {
            Buffer.BlockCopy(Pixels, ((r.Y + row) * Width + r.X) * 4, result.Pixels, row * r.Width * 4, r.Width * 4);
        }
        return result;
    }

    public PixelImage Clone() => new(Width, Height, (byte[])Pixels.Clone());

    /// <summary>Copies rows with any stride (e.g. from a native bitmap) into a packed image.</summary>
    public static unsafe PixelImage FromBgra(nint source, int width, int height, int stride, bool forceOpaque)
    {
        var image = new PixelImage(width, height);
        fixed (byte* dst = image.Pixels)
        {
            for (var y = 0; y < height; y++)
            {
                Buffer.MemoryCopy((byte*)source + (long)y * stride, dst + (long)y * width * 4, width * 4, width * 4);
            }
            if (forceOpaque)
            {
                for (var i = 3; i < image.Pixels.Length; i += 4) dst[i] = 255;
            }
        }
        return image;
    }
}
