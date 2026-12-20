using SkiaSharp;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;
using Snipium.Core.Settings;

namespace Snipium.App.Services;

/// <summary>
/// The release jobs' check of a built package (Snipium --self-check report.txt): the AI models
/// are present and run, image encoding works, the OS back-end loads. No window, no tray.
/// </summary>
internal static class SelfCheck
{
    public static int Run(string reportPath)
    {
        var report = new List<string> { $"Snipium {Updater.RunningVersion()} self-check on {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})" };
        var ok = true;
        // ONNX Runtime has no Intel Mac build: there the AI features are reported unavailable
        // to the user, so the check notes them instead of failing.
        var aiOptional = OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;
        void Step(string name, Func<string> run, bool ai = false)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                report.Add($"OK    {name}: {run()} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception e) when (ai && aiOptional)
            {
                report.Add($"SKIP  {name}: {e.Message}");
            }
            catch (Exception e)
            {
                ok = false;
                report.Add($"FAIL  {name}: {e.GetType().Name}: {e.Message}");
            }
        }

        var image = RenderTestImage();
        Step("encode", () => $"{ImageIO.Encode(image, ImageFormat.Png).Length} bytes PNG, {ImageIO.Encode(image, ImageFormat.Jpeg).Length} bytes JPEG");
        Step("platform", () =>
        {
            using var platform = PlatformFactory.Create();
            return platform.Name;
        });

        using var ai = new Snipium.Ai.AiServices(Snipium.Ai.AiServices.DefaultModelsFolder);
        foreach (var feature in Enum.GetValues<AiFeature>())
        {
            Step($"model {feature}", () => ai.UnavailableReason(feature) is { } why ? throw new InvalidOperationException(why) : "present", ai: true);
        }
        Step("text recognition", () =>
        {
            var lines = ai.RecognizeTextAsync(image).GetAwaiter().GetResult();
            var text = string.Join(" ", lines.Select(l => l.Text));
            return text.Contains("Snipium", StringComparison.OrdinalIgnoreCase) ? $"read \"{text}\"" : throw new InvalidOperationException($"read \"{text}\"");
        }, ai: true);
        Step("face detection", () => $"{ai.DetectFacesAsync(image).GetAwaiter().GetResult().Count} faces (none expected)", ai: true);
        Step("eraser", () =>
        {
            var mask = new byte[image.Width * image.Height];
            for (var y = 20; y < 60; y++) for (var x = 20; x < 60; x++) mask[y * image.Width + x] = 255;
            var result = ai.EraseAsync(image, mask).GetAwaiter().GetResult();
            return $"{result.Width}×{result.Height}";
        }, ai: true);
        Step("background removal", () => $"{ai.RemoveBackgroundAsync(image).GetAwaiter().GetResult().Width} px wide", ai: true);

        report.Add(ok ? "PASSED" : "FAILED");
        File.WriteAllLines(reportPath, report);
        return ok ? 0 : 1;
    }

    private static PixelImage RenderTestImage()
    {
        using var bmp = new SKBitmap(new SKImageInfo(480, 160, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var font = new SKFont(SKTypeface.Default, 48);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText("Snipium 2026", 30, 100, font, paint);
        }
        return ImageIO.FromSkia(bmp);
    }
}
