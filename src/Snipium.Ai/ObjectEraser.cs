using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Fills in brushed-over areas with LaMa (big-lama, Carve's ONNX export). LaMa works on a
/// fixed 512×512 square, so only the part of the image around the mask goes through it: a
/// crop two to three times the mask's size (at least 512 px where the image allows), which
/// gives LaMa enough surroundings to continue textures and lines while keeping the
/// resolution it works at close to the image's own. The result is pasted back only inside
/// the mask (grown a little and feathered), so everything else stays untouched.
/// </summary>
internal sealed class ObjectEraser(OnnxModel model)
{
    internal const int Size = 512;

    /// <summary>How much bigger than the mask the crop is.</summary>
    private const double ContextFactor = 2.5;

    /// <summary>
    /// The mask is grown by this many pixels (at LaMa's 512 scale) before inpainting: brush
    /// strokes rarely cover an object's anti-aliased edge or shadow, and LaMa copies whatever
    /// sits at the mask's border inwards.
    /// </summary>
    private const double GrowAt512 = 6;

    /// <summary>Then this many more pixels (at 512 scale) blend LaMa's fill into the original.</summary>
    private const double FeatherAt512 = 3;

    public PixelImage Erase(PixelImage image, byte[] mask, CancellationToken cancellationToken)
    {
        if (mask.Length != image.Width * image.Height)
        {
            throw new ArgumentException($"The mask must have one byte per pixel ({image.Width * image.Height}), not {mask.Length}.", nameof(mask));
        }

        var bounds = MaskBounds(mask, image.Width, image.Height);
        if (bounds.IsEmpty)
        {
            return image.Clone();
        }

        var crop = ContextCrop(bounds, image.Width, image.Height);
        var scale = Math.Max((double)crop.Width / Size, (double)crop.Height / Size);
        var grow = Math.Max(2, GrowAt512 * scale);
        var feather = Math.Max(1.5, FeatherAt512 * scale);

        // Distance from every crop pixel to the nearest masked pixel decides both what LaMa
        // fills (within grow + feather) and how strongly its fill replaces the original.
        var distance = DistanceToMask(mask, image.Width, crop);
        cancellationToken.ThrowIfCancellationRequested();

        var region = image.Crop(crop);
        var small = ImageOps.Resize(region, Size, Size);
        var hole = new float[crop.Width * crop.Height];
        for (var i = 0; i < hole.Length; i++) hole[i] = distance[i] <= grow + feather ? 1 : 0;
        var smallHole = ImageOps.ResizePlane(hole, crop.Width, crop.Height, Size, Size);

        var imageTensor = new DenseTensor<float>([1, 3, Size, Size]);
        ImageOps.FillRgbTensor(small, imageTensor.Buffer.Span, 1f / 255, [0, 0, 0], [1, 1, 1]);
        var maskTensor = new DenseTensor<float>([1, 1, Size, Size]);
        var maskSpan = maskTensor.Buffer.Span;
        for (var i = 0; i < smallHole.Length; i++) maskSpan[i] = smallHole[i] > 0.01f ? 1 : 0;

        cancellationToken.ThrowIfCancellationRequested();
        float[] output;
        using (var results = model.Session.Run(
        [
            NamedOnnxValue.CreateFromTensor("image", imageTensor),
            NamedOnnxValue.CreateFromTensor("mask", maskTensor),
        ]))
        {
            output = results[0].AsTensor<float>().ToArray();
        }

        // Carve's export returns 0–255 (the original multiplies by 255 after the model).
        var filled = new PixelImage(Size, Size);
        const int plane = Size * Size;
        for (var i = 0; i < plane; i++)
        {
            filled.Pixels[i * 4 + 2] = ToByte(output[i]);
            filled.Pixels[i * 4 + 1] = ToByte(output[plane + i]);
            filled.Pixels[i * 4] = ToByte(output[2 * plane + i]);
            filled.Pixels[i * 4 + 3] = 255;
        }

        var back = ImageOps.Resize(filled, crop.Width, crop.Height);
        var result = image.Clone();
        for (var y = 0; y < crop.Height; y++)
        {
            for (var x = 0; x < crop.Width; x++)
            {
                var d = distance[y * crop.Width + x];
                if (d > grow + feather)
                {
                    continue;
                }

                var a = d <= grow ? 1f : (float)(1 - (d - grow) / feather);
                var s = (y * crop.Width + x) * 4;
                var t = ((crop.Y + y) * image.Width + crop.X + x) * 4;
                for (var ch = 0; ch < 3; ch++)
                {
                    result.Pixels[t + ch] = (byte)Math.Round(back.Pixels[s + ch] * a + result.Pixels[t + ch] * (1 - a));
                }

                // An erased area becomes opaque: there's now something there to see.
                if (d <= grow)
                {
                    result.Pixels[t + 3] = 255;
                }
            }
        }

        return result;
    }

    private static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);

    internal static PixelRect MaskBounds(byte[] mask, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (mask[row + x] == 0) continue;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                bottom = y;
            }
        }

        return right < 0 ? default : new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// A square around the mask, <see cref="ContextFactor"/> times its larger side and at least
    /// 512, moved (not shrunk) to stay inside the image, and only cut down where the image
    /// itself is smaller. Square, so LaMa's square input doesn't stretch it.
    /// </summary>
    internal static PixelRect ContextCrop(PixelRect bounds, int imageWidth, int imageHeight)
    {
        var side = (int)Math.Ceiling(Math.Max(bounds.Width, bounds.Height) * ContextFactor);
        side = Math.Max(side, Size);
        var width = Math.Min(side, imageWidth);
        var height = Math.Min(side, imageHeight);
        var x = bounds.X + bounds.Width / 2 - width / 2;
        var y = bounds.Y + bounds.Height / 2 - height / 2;
        x = Math.Clamp(x, 0, imageWidth - width);
        y = Math.Clamp(y, 0, imageHeight - height);
        return new PixelRect(x, y, width, height);
    }

    /// <summary>
    /// Approximate Euclidean distance (chamfer 3-4, in pixels) from each pixel of the crop to the
    /// nearest masked pixel. Two passes over the crop, so growing the mask costs the same
    /// whatever the radius.
    /// </summary>
    internal static float[] DistanceToMask(byte[] mask, int imageWidth, PixelRect crop)
    {
        const int infinity = int.MaxValue / 2;
        int w = crop.Width, h = crop.Height;
        var d = new int[w * h];
        for (var y = 0; y < h; y++)
        {
            var source = (crop.Y + y) * imageWidth + crop.X;
            for (var x = 0; x < w; x++)
            {
                d[y * w + x] = mask[source + x] != 0 ? 0 : infinity;
            }
        }

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var v = d[i];
                if (x > 0) v = Math.Min(v, d[i - 1] + 3);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - w] + 3);
                    if (x > 0) v = Math.Min(v, d[i - w - 1] + 4);
                    if (x < w - 1) v = Math.Min(v, d[i - w + 1] + 4);
                }

                d[i] = v;
            }
        }

        for (var y = h - 1; y >= 0; y--)
        {
            for (var x = w - 1; x >= 0; x--)
            {
                var i = y * w + x;
                var v = d[i];
                if (x < w - 1) v = Math.Min(v, d[i + 1] + 3);
                if (y < h - 1)
                {
                    v = Math.Min(v, d[i + w] + 3);
                    if (x < w - 1) v = Math.Min(v, d[i + w + 1] + 4);
                    if (x > 0) v = Math.Min(v, d[i + w - 1] + 4);
                }

                d[i] = v;
            }
        }

        var result = new float[w * h];
        for (var i = 0; i < result.Length; i++) result[i] = d[i] / 3f;
        return result;
    }
}
