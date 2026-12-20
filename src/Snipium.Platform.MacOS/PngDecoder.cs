using SkiaSharp;
using Snipium.Core.Imaging;

namespace Snipium.Platform.MacOS;

/// <summary>
/// Turns screencapture's PNG files into <see cref="PixelImage"/>s.
/// <para>
/// screencapture tags its PNGs with the display's colour profile (often Display P3). The rest of
/// Snipium treats pixels as sRGB, and macOS colour-manages Snipium's windows from sRGB to the
/// display, so converting to sRGB here makes the frozen overlay look like the live screen and
/// saved files look right elsewhere.
/// </para>
/// </summary>
internal static class PngDecoder
{
    public static unsafe PixelImage? Decode(string path)
    {
        if (!File.Exists(path)) return null;
        using var codec = SKCodec.Create(path);
        if (codec is null) return null;
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width <= 0 || height <= 0) return null;

        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul, srgb);
        var image = new PixelImage(width, height);
        fixed (byte* pixels = image.Pixels)
        {
            var result = codec.GetPixels(info, (nint)pixels);
            return result is SKCodecResult.Success or SKCodecResult.IncompleteInput ? image : null;
        }
    }
}
