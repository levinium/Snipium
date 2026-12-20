using SkiaSharp;
using Snipium.App.Services;
using Snipium.Core.Imaging;

namespace Snipium.App.Editor;

/// <summary>Pixel effects for blur, pixelate and the like, computed from the picture underneath.
/// Pixelate is the default for hiding things: a Gaussian blur of text can sometimes be reversed,
/// big pixel blocks can't.</summary>
internal static class ImageEffects
{
    /// <summary>The area pixelated into blocks of <paramref name="block"/> pixels.</summary>
    public static PixelImage Pixelate(PixelImage source, PixelRect area, int block)
    {
        var r = area.Intersect(new PixelRect(0, 0, source.Width, source.Height));
        if (r.IsEmpty) return new PixelImage(1, 1);
        block = Math.Max(2, block);
        var result = new PixelImage(r.Width, r.Height);
        var src = source.Pixels;
        var dst = result.Pixels;
        for (var by = 0; by < r.Height; by += block)
        {
            for (var bx = 0; bx < r.Width; bx += block)
            {
                long b = 0, g = 0, rr = 0, a = 0, n = 0;
                var h = Math.Min(block, r.Height - by);
                var w = Math.Min(block, r.Width - bx);
                for (var y = 0; y < h; y++)
                {
                    var row = ((r.Y + by + y) * source.Width + r.X + bx) * 4;
                    for (var x = 0; x < w; x++)
                    {
                        var i = row + x * 4;
                        b += src[i]; g += src[i + 1]; rr += src[i + 2]; a += src[i + 3]; n++;
                    }
                }
                var cb = (byte)(b / n); var cg = (byte)(g / n); var cr = (byte)(rr / n); var ca = (byte)(a / n);
                for (var y = 0; y < h; y++)
                {
                    var row = ((by + y) * r.Width + bx) * 4;
                    for (var x = 0; x < w; x++)
                    {
                        var i = row + x * 4;
                        dst[i] = cb; dst[i + 1] = cg; dst[i + 2] = cr; dst[i + 3] = ca;
                    }
                }
            }
        }
        return result;
    }

    /// <summary>The area blurred, sampling beyond its edges so the border doesn't go dark.</summary>
    public static PixelImage Blur(PixelImage source, PixelRect area, float sigma)
    {
        var full = new PixelRect(0, 0, source.Width, source.Height);
        var r = area.Intersect(full);
        if (r.IsEmpty) return new PixelImage(1, 1);
        var pad = (int)Math.Ceiling(sigma * 3);
        var outer = new PixelRect(r.X - pad, r.Y - pad, r.Width + pad * 2, r.Height + pad * 2).Intersect(full);
        using var input = ImageIO.ToSkia(source.Crop(outer));
        using var surface = SKSurface.Create(new SKImageInfo(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul))
            ?? throw new InvalidOperationException("No drawing surface.");
        using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) };
        surface.Canvas.DrawBitmap(input, outer.X - r.X, outer.Y - r.Y, paint);
        using var snapshot = surface.Snapshot();
        using var bmp = SKBitmap.FromImage(snapshot);
        return ImageIO.FromSkia(bmp);
    }

    /// <summary>A copy of the image with each area pixelated (automatic face blur).</summary>
    public static PixelImage ApplyPixelate(PixelImage image, IEnumerable<PixelRect> areas, int strength)
    {
        var result = image.Clone();
        foreach (var area in areas)
        {
            var r = area.Intersect(new PixelRect(0, 0, image.Width, image.Height));
            if (r.IsEmpty) continue;
            var block = Math.Max(strength, Math.Min(r.Width, r.Height) / 8);
            Paste(result, Pixelate(image, r, block), r.X, r.Y);
        }
        return result;
    }

    public static void Paste(PixelImage target, PixelImage piece, int x, int y)
    {
        for (var row = 0; row < piece.Height; row++)
        {
            var ty = y + row;
            if (ty < 0 || ty >= target.Height) continue;
            var x0 = Math.Max(0, x);
            var x1 = Math.Min(target.Width, x + piece.Width);
            if (x1 <= x0) continue;
            Buffer.BlockCopy(piece.Pixels, (row * piece.Width + (x0 - x)) * 4, target.Pixels, (ty * target.Width + x0) * 4, (x1 - x0) * 4);
        }
    }

    public static PixelImage Resize(PixelImage image, int width, int height)
    {
        using var src = ImageIO.ToSkia(image);
        using var dst = src.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidOperationException("Couldn't resize.");
        return ImageIO.FromSkia(dst);
    }

    public static PixelImage Rotate(PixelImage image, bool clockwise)
    {
        var result = new PixelImage(image.Height, image.Width);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var (nx, ny) = clockwise ? (image.Height - 1 - y, x) : (y, image.Width - 1 - x);
                Buffer.BlockCopy(image.Pixels, (y * image.Width + x) * 4, result.Pixels, (ny * result.Width + nx) * 4, 4);
            }
        }
        return result;
    }

    public static PixelImage Flip(PixelImage image, bool horizontal)
    {
        var result = new PixelImage(image.Width, image.Height);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var (nx, ny) = horizontal ? (image.Width - 1 - x, y) : (x, image.Height - 1 - y);
                Buffer.BlockCopy(image.Pixels, (y * image.Width + x) * 4, result.Pixels, (ny * image.Width + nx) * 4, 4);
            }
        }
        return result;
    }
}
