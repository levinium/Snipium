using System.Runtime.InteropServices;
using Snipium.Core.Imaging;
using SkiaSharp;

namespace Snipium.Ai;

/// <summary>
/// The small amount of image work the models need around them: converting to and from SkiaSharp,
/// good-quality resizing, and turning pixels into the float tensors the models read.
/// </summary>
internal static class ImageOps
{
    /// <summary>A SkiaSharp copy of the image (BGRA, straight alpha, like <see cref="PixelImage"/>).</summary>
    public static SKBitmap ToBitmap(PixelImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(image.Pixels, 0, bitmap.GetPixels(), image.Pixels.Length);
        return bitmap;
    }

    /// <summary>Copies a BGRA straight-alpha bitmap into a packed <see cref="PixelImage"/>.</summary>
    public static PixelImage FromBitmap(SKBitmap bitmap)
    {
        if (bitmap.ColorType != SKColorType.Bgra8888 || bitmap.AlphaType != SKAlphaType.Unpremul || bitmap.RowBytes != bitmap.Width * 4)
        {
            using var converted = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            if (!bitmap.CopyTo(converted, SKColorType.Bgra8888) && !bitmap.ScalePixels(converted, new SKSamplingOptions(SKFilterMode.Nearest)))
            {
                throw new InvalidOperationException("Couldn't convert the image to BGRA.");
            }

            return FromBitmap(converted);
        }

        var image = new PixelImage(bitmap.Width, bitmap.Height);
        Marshal.Copy(bitmap.GetPixels(), image.Pixels, 0, image.Pixels.Length);
        return image;
    }

    /// <summary>
    /// Resizes with care for big reductions: halves repeatedly first (each halving averages 2×2
    /// pixels), because a single linear or cubic step from, say, 4000 px to 640 px skips most
    /// pixels and turns fine detail such as small faces or text into noise.
    /// </summary>
    public static PixelImage Resize(PixelImage source, int width, int height)
    {
        if (source.Width == width && source.Height == height)
        {
            return source.Clone();
        }

        var current = ToBitmap(source);
        try
        {
            while (current.Width >= width * 2 && current.Height >= height * 2)
            {
                var half = new SKBitmap(new SKImageInfo(current.Width / 2, current.Height / 2, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                current.ScalePixels(half, new SKSamplingOptions(SKFilterMode.Linear));
                current.Dispose();
                current = half;
            }

            using var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            var enlarging = width > current.Width || height > current.Height;
            current.ScalePixels(result, enlarging ? new SKSamplingOptions(SKCubicResampler.Mitchell) : new SKSamplingOptions(SKFilterMode.Linear));
            return FromBitmap(result);
        }
        finally
        {
            current.Dispose();
        }
    }

    /// <summary>
    /// Resizes one float channel (a mask, a probability map) with a tent filter: plain bilinear
    /// when enlarging, a proper average over the covered pixels when shrinking. Keeps soft
    /// edges soft in both directions.
    /// </summary>
    public static float[] ResizePlane(float[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        if (sourceWidth == width && sourceHeight == height)
        {
            return (float[])source.Clone();
        }

        var columns = Weights(sourceWidth, width);
        var rows = Weights(sourceHeight, height);

        // Horizontal pass into sourceHeight × width, then vertical into height × width.
        var temp = new float[sourceHeight * width];
        Parallel.For(0, sourceHeight, y =>
        {
            var row = y * sourceWidth;
            for (var x = 0; x < width; x++)
            {
                var (start, w) = columns[x];
                float sum = 0;
                for (var k = 0; k < w.Length; k++) sum += source[row + start + k] * w[k];
                temp[y * width + x] = sum;
            }
        });

        var result = new float[height * width];
        Parallel.For(0, height, y =>
        {
            var (start, w) = rows[y];
            for (var x = 0; x < width; x++)
            {
                float sum = 0;
                for (var k = 0; k < w.Length; k++) sum += temp[(start + k) * width + x] * w[k];
                result[y * width + x] = sum;
            }
        });

        return result;
    }

    /// <summary>For each output index, the first source index and the normalised tent weights.</summary>
    private static (int Start, float[] Weights)[] Weights(int sourceSize, int size)
    {
        var scale = (double)sourceSize / size;
        var radius = Math.Max(1.0, scale);
        var result = new (int, float[])[size];
        for (var i = 0; i < size; i++)
        {
            var center = (i + 0.5) * scale - 0.5;
            var first = Math.Max(0, (int)Math.Floor(center - radius) + 1);
            var last = Math.Min(sourceSize - 1, (int)Math.Ceiling(center + radius) - 1);
            if (last < first)
            {
                // Only at the very edge with tiny sizes: take the nearest pixel.
                first = last = Math.Clamp((int)Math.Round(center), 0, sourceSize - 1);
            }

            var weights = new float[last - first + 1];
            double total = 0;
            for (var j = first; j <= last; j++)
            {
                var w = Math.Max(0, 1 - Math.Abs(j - center) / radius);
                weights[j - first] = (float)w;
                total += w;
            }

            if (total <= 0)
            {
                Array.Fill(weights, 1f / weights.Length);
            }
            else
            {
                for (var k = 0; k < weights.Length; k++) weights[k] = (float)(weights[k] / total);
            }

            result[i] = (first, weights);
        }

        return result;
    }

    /// <summary>
    /// Writes the image into a planar (NCHW) float tensor in RGB order:
    /// value = (byte × <paramref name="scale"/> − mean[c]) / std[c]. The image must already be
    /// the tensor's width and height.
    /// </summary>
    public static void FillRgbTensor(PixelImage image, Span<float> tensor, float scale, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        var plane = image.Width * image.Height;
        var px = image.Pixels;
        for (var i = 0; i < plane; i++)
        {
            var p = i * 4;
            tensor[i] = (px[p + 2] * scale - mean[0]) / std[0];
            tensor[plane + i] = (px[p + 1] * scale - mean[1]) / std[1];
            tensor[2 * plane + i] = (px[p] * scale - mean[2]) / std[2];
        }
    }
}
