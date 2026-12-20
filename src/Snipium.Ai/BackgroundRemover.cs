using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Cuts out the main subject with BiRefNet_lite (salient-object / dichotomous segmentation).
/// The model sees the image squeezed to 1024×1024 and returns how likely each pixel is to
/// belong to the subject; that map, resized back smoothly, becomes the alpha channel, so hair
/// and soft edges keep partial transparency instead of a hard cut.
/// </summary>
internal sealed class BackgroundRemover(OnnxModel model)
{
    internal const int Size = 1024;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    public PixelImage RemoveBackground(PixelImage image, CancellationToken cancellationToken)
    {
        var input = new DenseTensor<float>([1, 3, Size, Size]);
        ImageOps.FillRgbTensor(ImageOps.Resize(image, Size, Size), input.Buffer.Span, 1f / 255, Mean, Std);

        cancellationToken.ThrowIfCancellationRequested();
        float[] map;
        using (var results = model.Session.Run([NamedOnnxValue.CreateFromTensor("input_image", input)]))
        {
            map = results[0].AsTensor<float>().ToArray();
        }

        // The export ends before BiRefNet's final sigmoid: these are logits.
        for (var i = 0; i < map.Length; i++) map[i] = 1f / (1f + MathF.Exp(-map[i]));

        var alpha = ImageOps.ResizePlane(map, Size, Size, image.Width, image.Height);
        var result = image.Clone();
        var px = result.Pixels;
        for (var i = 0; i < alpha.Length; i++)
        {
            var a = Math.Clamp(alpha[i], 0, 1);
            px[i * 4 + 3] = (byte)Math.Round(px[i * 4 + 3] * a);
        }

        return result;
    }
}
