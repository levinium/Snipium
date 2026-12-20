using System.Diagnostics;
using System.Runtime.InteropServices;
using Snipium.Ai;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;
using SkiaSharp;

namespace Snipium.Tests.Ai;

/// <summary>
/// Shared setup for the end-to-end model tests. The models are big and not in git, so each
/// test skips when its model hasn't been fetched (run tools/fetch-models.ps1). Sample photos
/// aren't in git either: set SNIPIUM_AI_SAMPLES to a folder holding them (see docs/models.md);
/// set SNIPIUM_AI_OUTPUT to a folder to get the results as PNGs to look at.
/// </summary>
public sealed class AiFixture : IDisposable
{
    public AiServices Ai { get; } = new(AiServices.DefaultModelsFolder);

    public void Dispose() => Ai.Dispose();
}

internal static class AiTestSupport
{
    public static string? SamplesFolder => Environment.GetEnvironmentVariable("SNIPIUM_AI_SAMPLES");

    public static string? OutputFolder => Environment.GetEnvironmentVariable("SNIPIUM_AI_OUTPUT");

    public static void SkipUnlessAvailable(AiServices ai, AiFeature feature)
    {
        var reason = ai.UnavailableReason(feature);
        Assert.SkipWhen(reason != null, reason ?? "");
    }

    /// <summary>A sample photo from SNIPIUM_AI_SAMPLES; skips the test if it isn't there.</summary>
    public static PixelImage Sample(string fileName)
    {
        var folder = SamplesFolder;
        var path = folder == null ? null : Path.Combine(folder, fileName);
        Assert.SkipWhen(path == null || !File.Exists(path), $"Sample {fileName} not found (set SNIPIUM_AI_SAMPLES).");
        using var bitmap = SKBitmap.Decode(path);
        return FromBitmap(bitmap);
    }

    public static PixelImage FromBitmap(SKBitmap bitmap)
    {
        using var bgra = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(bgra))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(bitmap, 0, 0);
        }

        var image = new PixelImage(bitmap.Width, bitmap.Height);
        Marshal.Copy(bgra.GetPixels(), image.Pixels, 0, image.Pixels.Length);
        return image;
    }

    public static SKBitmap ToBitmap(PixelImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(image.Pixels, 0, bitmap.GetPixels(), image.Pixels.Length);
        return bitmap;
    }

    /// <summary>Draws on an image through SkiaSharp and returns the result.</summary>
    public static PixelImage Render(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            draw(canvas);
        }

        return FromBitmap(bitmap);
    }

    /// <summary>Saves to SNIPIUM_AI_OUTPUT if set, optionally with boxes drawn on.</summary>
    public static void Save(string name, PixelImage image, IEnumerable<PixelRect>? boxes = null)
    {
        if (OutputFolder is not { } folder)
        {
            return;
        }

        Directory.CreateDirectory(folder);
        using var bitmap = ToBitmap(image);
        if (boxes != null)
        {
            using var canvas = new SKCanvas(bitmap);
            using var paint = new SKPaint { Color = SKColors.Lime, IsStroke = true, StrokeWidth = 2 };
            foreach (var b in boxes) canvas.DrawRect(b.X, b.Y, b.Width, b.Height, paint);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), data.ToArray());
    }

    /// <summary>Runs an AI call twice (cold: loads the model; warm: model already loaded) and
    /// writes both timings to the test output.</summary>
    public static async Task<T> Timed<T>(string what, Func<Task<T>> run)
    {
        var watch = Stopwatch.StartNew();
        await run();
        var cold = watch.Elapsed;
        watch.Restart();
        var result = await run();
        var warm = watch.Elapsed;
        TestContext.Current.TestOutputHelper?.WriteLine($"{what}: first {cold.TotalMilliseconds:F0} ms (loads model), then {warm.TotalMilliseconds:F0} ms");
        if (OutputFolder is { } folder)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "timings.txt"), $"{what}: first {cold.TotalMilliseconds:F0} ms, then {warm.TotalMilliseconds:F0} ms{Environment.NewLine}");
        }
        return result;
    }

    public static (byte R, byte G, byte B, byte A) At(PixelImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (image.Pixels[i + 2], image.Pixels[i + 1], image.Pixels[i], image.Pixels[i + 3]);
    }

    public static double MeanAlpha(PixelImage image, PixelRect area)
    {
        double sum = 0;
        for (var y = area.Y; y < area.Bottom; y++)
            for (var x = area.X; x < area.Right; x++)
                sum += At(image, x, y).A;
        return sum / (area.Width * area.Height);
    }
}
