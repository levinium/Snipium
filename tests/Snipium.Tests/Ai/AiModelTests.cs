using Snipium.Ai;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;
using SkiaSharp;
using static Snipium.Tests.Ai.AiTestSupport;

namespace Snipium.Tests.Ai;

/// <summary>
/// End-to-end: real models on real or rendered images. Skipped when a model isn't present.
/// </summary>
[Collection(nameof(AiModelCollection))]
public class AiModelTests(AiFixture fixture)
{
    private readonly AiServices _ai = fixture.Ai;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingModelsFolderGivesAReasonForEveryFeature()
    {
        using var ai = new AiServices(Path.Combine(Path.GetTempPath(), "snipium-no-models-" + Guid.NewGuid().ToString("N")));
        foreach (var feature in Enum.GetValues<AiFeature>())
        {
            var reason = ai.UnavailableReason(feature);
            Assert.NotNull(reason);
            Assert.Contains("missing", reason);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => ai.DetectFacesAsync(new PixelImage(10, 10), Cancel));
    }

    // ---- Text recognition ---------------------------------------------------------------

    private static PixelImage RenderText(params string[] lines) => Render(900, 60 + lines.Length * 50, canvas =>
    {
        canvas.Clear(SKColors.White);
        using var font = new SKFont(SKTypeface.Default, 30);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        for (var i = 0; i < lines.Length; i++)
        {
            canvas.DrawText(lines[i], 30, 60 + i * 50, font, paint);
        }
    });

    private static string Squash(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

    [Fact]
    public async Task OcrReadsRenderedText()
    {
        SkipUnlessAvailable(_ai, AiFeature.TextRecognition);
        var image = RenderText("The quick brown fox jumps over", "Snipium reads 12 lines in 0.3 s");
        var lines = await Timed("OCR 900x160", () => _ai.RecognizeTextAsync(image, Cancel));
        Save("ocr-input", image, lines.Select(l => l.Bounds));

        Assert.Equal(2, lines.Count);
        Assert.Equal(Squash("The quick brown fox jumps over"), Squash(lines[0].Text));
        Assert.Equal(Squash("Snipium reads 12 lines in 0.3 s"), Squash(lines[1].Text));
        Assert.True(lines[0].Bounds.Y < lines[1].Bounds.Y);
        Assert.InRange(lines[0].Bounds.X, 15, 45);
        Assert.All(lines, l => Assert.InRange(l.Confidence, 0.7f, 1f));
    }

    [Fact]
    public async Task FindsSensitiveTextInARenderedScreenshot()
    {
        SkipUnlessAvailable(_ai, AiFeature.TextRecognition);
        var image = RenderText("Contact jane.doe@example.com today", "Server 192.168.10.24 is up", "Nothing to see on this line");
        var matches = await _ai.FindSensitiveTextAsync(image, SensitiveKinds.All, Cancel);
        Save("redact", image, matches.Select(m => m.Bounds));

        var email = Assert.Single(matches, m => m.Kind == SensitiveKinds.Email);
        Assert.Equal("jane.doe@example.com", email.Text);
        var ip = Assert.Single(matches, m => m.Kind == SensitiveKinds.IpAddress);
        Assert.Equal("192.168.10.24", ip.Text);
        Assert.Equal(2, matches.Count);

        // Where the e-mail really is, from the font's own measurements.
        using var font = new SKFont(SKTypeface.Default, 30);
        var start = 30 + font.MeasureText("Contact ");
        var end = start + font.MeasureText("jane.doe@example.com");
        Assert.InRange(email.Bounds.X, start - 25, start + 8);
        Assert.InRange(email.Bounds.Right, end - 8, end + 25);
    }

    // ---- Face detection -----------------------------------------------------------------

    [Fact]
    public async Task FindsTheFaceInAPortrait()
    {
        SkipUnlessAvailable(_ai, AiFeature.FaceDetection);
        var image = Sample("astronaut.png");
        var faces = await Timed("Faces 512x512", () => _ai.DetectFacesAsync(image, Cancel));
        Save("faces-astronaut", image, faces.Select(f => f.Bounds));

        var face = Assert.Single(faces);
        // The face is around (225, 125); the padded box covers it and the hair.
        Assert.True(face.Bounds.Contains(225, 125));
        Assert.InRange(face.Bounds.Width, 80, 200);
        Assert.True(face.Bounds.Y < 70, "The box should reach up over the hair.");
    }

    [Fact]
    public async Task FindsSmallFacesInAVideoCallGrid()
    {
        SkipUnlessAvailable(_ai, AiFeature.FaceDetection);
        using var portrait = ToBitmap(Sample("astronaut.png"));
        // 4 × 3 tiles on a 2560×1440 screen, each a 400 px wide cut of the portrait: faces
        // about 45 px wide, the size they are in a crowded call.
        const int columns = 4, rows = 3, tileW = 560, tileH = 400, gap = 40;
        var expected = new List<(int X, int Y)>();
        var image = Render(2560, 1440, canvas =>
        {
            canvas.Clear(new SKColor(32, 32, 36));
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < columns; c++)
                {
                    var x = 60 + c * (tileW + gap);
                    var y = 40 + r * (tileH + gap);
                    var w = tileW - 160 - r * 60; // shrinking down the rows: 400, 340, 280 px
                    var h = w;
                    var dx = x + (tileW - w) / 2;
                    var dy = y + (tileH - h) / 2;
                    canvas.DrawRect(x, y, tileW, tileH, new SKPaint { Color = new SKColor(60, 60, 66) });
                    canvas.DrawBitmap(portrait, new SKRect(dx, dy, dx + w, dy + h));
                    expected.Add((dx + 225 * w / 512, dy + 125 * h / 512));
                }
            }
        });

        var faces = await Timed("Faces 2560x1440 grid", () => _ai.DetectFacesAsync(image, Cancel));
        Save("faces-grid", image, faces.Select(f => f.Bounds));

        var found = expected.Count(e => faces.Any(f => f.Bounds.Contains(e.X, e.Y)));
        Assert.Equal(expected.Count, found);
        Assert.Equal(expected.Count, faces.Count);
    }

    [Fact]
    public async Task FindsFacesInACrowd()
    {
        SkipUnlessAvailable(_ai, AiFeature.FaceDetection);
        var image = Sample("messi5.jpg");
        var faces = await _ai.DetectFacesAsync(image, Cancel);
        Save("faces-messi5", image, faces.Select(f => f.Bounds));
        TestContext.Current.TestOutputHelper?.WriteLine($"{faces.Count} faces: {string.Join("; ", faces.Select(f => $"{f.Bounds} {f.Confidence:F2}"))}");

        // The player's face (about 235, 85) and several in the stands.
        Assert.Contains(faces, f => f.Bounds.Contains(235, 85));
        Assert.True(faces.Count >= 4, $"Only {faces.Count} faces found.");
    }

    [Fact]
    public async Task FindsNoFacesInTextOrObjects()
    {
        SkipUnlessAvailable(_ai, AiFeature.FaceDetection);
        var text = RenderText("Settings  Profile  Sign out", "@ (o) :-) 8-) O_O ;-)", "Quarterly report 2026: revenue up 12%");
        Assert.Empty(await _ai.DetectFacesAsync(text, Cancel));
        if (SamplesFolder is { } folder && File.Exists(Path.Combine(folder, "coffee.png")))
        {
            Assert.Empty(await _ai.DetectFacesAsync(Sample("coffee.png"), Cancel));
        }
    }

    // ---- Object eraser ------------------------------------------------------------------

    private static bool IsRed((byte R, byte G, byte B, byte A) p) => p.R > 150 && p.G < 90 && p.B < 90;

    [Fact]
    public async Task EraserRemovesARedBlobFromATexturedImage()
    {
        SkipUnlessAvailable(_ai, AiFeature.ObjectEraser);
        const int w = 1200, h = 800, cx = 700, cy = 420, radius = 60;
        var image = Render(w, h, canvas =>
        {
            using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
                [new SKColor(40, 90, 160), new SKColor(220, 200, 120)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = gradient };
            canvas.DrawRect(0, 0, w, h, paint);
            using var stripe = new SKPaint { Color = new SKColor(255, 255, 255, 60), StrokeWidth = 6 };
            for (var x = -h; x < w; x += 30) canvas.DrawLine(x, 0, x + h, h, stripe);
            using var red = new SKPaint { Color = new SKColor(230, 20, 20), IsAntialias = true };
            canvas.DrawCircle(cx, cy, radius, red);
        });

        // A brushed mask, a little bigger than the blob, like a user would paint it.
        var mask = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= (radius + 4) * (radius + 4)) mask[y * w + x] = 255;

        var result = await Timed("Erase 1200x800, 128 px blob", () => _ai.EraseAsync(image, mask, Cancel));
        Save("erase-before", image);
        Save("erase-after", result);

        Assert.Equal(w, result.Width);
        Assert.Equal(h, result.Height);
        var area = new PixelRect(cx - radius, cy - radius, radius * 2, radius * 2);
        int red = 0, total = 0;
        for (var y = area.Y; y < area.Bottom; y++)
            for (var x = area.X; x < area.Right; x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) > radius * radius) continue;
                total++;
                if (IsRed(At(result, x, y))) red++;
            }

        Assert.True(red < total / 100, $"{red} of {total} pixels still red.");
        Assert.True(IsRed(At(image, cx, cy)));

        // Far from the mask nothing changes at all.
        Assert.Equal(At(image, 50, 50), At(result, 50, 50));
        Assert.Equal(At(image, cx + 250, cy), At(result, cx + 250, cy));

        // The fill continues the background: its colour is near the surroundings'.
        var fill = At(result, cx, cy);
        var around = At(image, cx, cy - radius - 25);
        Assert.InRange(Math.Abs(fill.R - around.R) + Math.Abs(fill.G - around.G) + Math.Abs(fill.B - around.B), 0, 120);
    }

    [Fact]
    public async Task EraserWithEmptyMaskReturnsTheImage()
    {
        SkipUnlessAvailable(_ai, AiFeature.ObjectEraser);
        var image = Render(64, 48, c => c.Clear(SKColors.Teal));
        var result = await _ai.EraseAsync(image, new byte[64 * 48], Cancel);
        Assert.Equal(image.Pixels, result.Pixels);
        Assert.NotSame(image, result);
    }

    [Fact]
    public async Task EraserWorksOnImagesSmallerThanTheModel()
    {
        SkipUnlessAvailable(_ai, AiFeature.ObjectEraser);
        var image = Render(300, 120, c =>
        {
            c.Clear(new SKColor(200, 210, 220));
            c.DrawRect(140, 50, 20, 20, new SKPaint { Color = SKColors.Red });
        });
        var mask = new byte[300 * 120];
        for (var y = 46; y < 74; y++)
            for (var x = 136; x < 164; x++)
                mask[y * 300 + x] = 1;
        var result = await _ai.EraseAsync(image, mask, Cancel);
        Save("erase-small", result);
        Assert.False(IsRed(At(result, 150, 60)));
    }

    [Fact]
    public async Task SampleEraseForReview()
    {
        SkipUnlessAvailable(_ai, AiFeature.ObjectEraser);
        var path = SamplesFolder == null ? null : Path.Combine(SamplesFolder, "astronaut.png");
        Assert.SkipWhen(path == null || !File.Exists(path), "astronaut.png not found (set SNIPIUM_AI_SAMPLES).");
        var image = Sample("astronaut.png");

        // Brush over the space shuttle model (a tall, narrow object against the backdrop).
        var mask = new byte[image.Width * image.Height];
        for (var y = 0; y < 290; y++)
            for (var x = 345; x < 475; x++)
                mask[y * image.Width + x] = 1;
        var result = await Timed("Erase 512x512, 130x290 px area", () => _ai.EraseAsync(image, mask, Cancel));
        Save("erase-astronaut", result);
    }

    // ---- Background removal -------------------------------------------------------------

    [Fact]
    public async Task RemovesThePlainBackgroundAroundAnObject()
    {
        SkipUnlessAvailable(_ai, AiFeature.BackgroundRemoval);
        const int w = 900, h = 700;
        var image = Render(w, h, canvas =>
        {
            using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                [new SKColor(235, 240, 248), new SKColor(200, 210, 225)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, w, h, new SKPaint { Shader = sky });
            // A shaded orange ball with a shadow: an obvious single subject.
            canvas.DrawOval(new SKRect(330, 560, 590, 600), new SKPaint { Color = new SKColor(0, 0, 0, 50), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 8) });
            using var shade = SKShader.CreateRadialGradient(new SKPoint(410, 280), 240,
                [new SKColor(255, 200, 120), new SKColor(230, 110, 20), new SKColor(120, 50, 10)], [0, 0.6f, 1], SKShaderTileMode.Clamp);
            canvas.DrawCircle(460, 350, 200, new SKPaint { Shader = shade, IsAntialias = true });
        });

        var result = await Timed("Background removal 900x700", () => _ai.RemoveBackgroundAsync(image, Cancel));
        Save("cutout-ball", result);

        Assert.Equal(w, result.Width);
        Assert.InRange(At(result, 460, 350).A, 230, 255);
        Assert.InRange(MeanAlpha(result, new PixelRect(0, 0, 120, 120)), 0, 20);
        Assert.InRange(MeanAlpha(result, new PixelRect(w - 120, 0, 120, 120)), 0, 20);
        Assert.InRange(MeanAlpha(result, new PixelRect(0, h - 120, 120, 120)), 0, 20);
        Assert.InRange(MeanAlpha(result, new PixelRect(w - 120, h - 120, 120, 120)), 0, 20);

        // Colours are kept; only alpha changes.
        var before = At(image, 460, 350);
        var after = At(result, 460, 350);
        Assert.Equal((before.R, before.G, before.B), (after.R, after.G, after.B));
    }

    [Fact]
    public async Task CutsOutAPerson()
    {
        SkipUnlessAvailable(_ai, AiFeature.BackgroundRemoval);
        var image = Sample("astronaut.png");
        var result = await _ai.RemoveBackgroundAsync(image, Cancel);
        Save("cutout-astronaut", result);

        Assert.InRange(At(result, 225, 125).A, 200, 255); // face
        Assert.InRange(At(result, 200, 400).A, 200, 255); // suit
        Assert.InRange(MeanAlpha(result, new PixelRect(300, 20, 60, 60)), 0, 40); // backdrop
    }

    [Fact]
    public async Task SampleCutoutsForReview()
    {
        SkipUnlessAvailable(_ai, AiFeature.BackgroundRemoval);
        foreach (var name in new[] { "coffee.png", "chelsea.png" })
        {
            var path = SamplesFolder == null ? null : Path.Combine(SamplesFolder, name);
            if (path == null || !File.Exists(path)) continue;
            var result = await _ai.RemoveBackgroundAsync(Sample(name), Cancel);
            Save("cutout-" + Path.GetFileNameWithoutExtension(name), result);
        }
    }
}

[CollectionDefinition(nameof(AiModelCollection))]
public class AiModelCollection : ICollectionFixture<AiFixture>;
