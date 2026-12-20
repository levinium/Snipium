using RapidOcrNet;
using Snipium.Core.Ai;
using TextLine = Snipium.Core.Ai.TextLine;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Reads text with PaddleOCR's PP-OCRv5 models (Latin recognizer) through RapidOcrNet, the
/// same engine the sibling app PDFinium uses. Loaded on first use and kept.
/// </summary>
internal sealed class TextRecognizer(string modelsFolder) : IDisposable
{
    /// <summary>
    /// The longest side the text finder works at; lines are still read from the full image.
    /// Screen text is small, so this is higher than RapidOcrNet's default of 1024: a 2560 px
    /// screenshot is looked at nearly full size. Above it, ONNX Runtime's memory grows fast for
    /// little gain (a 4K screenshot is usually scaled 150% or more, so its text is bigger).
    /// </summary>
    private const int DetectSide = 2560;

    private readonly Lock _gate = new();
    private RapidOcr? _ocr;
    private bool _disposed;

    public string? Problem { get; private set; }

    /// <summary>One image at a time: RapidOcr reuses buffers between calls.</summary>
    public SemaphoreSlim RunGate { get; } = new(1, 1);

    public async Task<IReadOnlyList<TextLine>> RecognizeAsync(PixelImage image, CancellationToken cancellationToken)
    {
        var ocr = Load();
        using var bitmap = ImageOps.ToBitmap(FlattenOnWhite(image));
        var side = Math.Min(DetectSide, Math.Max(image.Width, image.Height));
        var options = RapidOcrOptions.Default with { ImgResize = side, MaxSideLen = side + 200 };
        var result = await ocr.DetectAsync(bitmap, options, null, cancellationToken).ConfigureAwait(false);

        var lines = new List<TextLine>();
        foreach (var block in result.TextBlocks)
        {
            var text = block.Text?.Trim();
            var points = block.BoxPoints;
            if (string.IsNullOrEmpty(text) || points == null || points.Length == 0)
            {
                continue;
            }

            var left = Math.Clamp((int)Math.Floor(points.Min(p => (double)p.X)), 0, image.Width);
            var top = Math.Clamp((int)Math.Floor(points.Min(p => (double)p.Y)), 0, image.Height);
            var right = Math.Clamp((int)Math.Ceiling(points.Max(p => (double)p.X)), 0, image.Width);
            var bottom = Math.Clamp((int)Math.Ceiling(points.Max(p => (double)p.Y)), 0, image.Height);
            if (right <= left || bottom <= top)
            {
                continue;
            }

            var scores = block.CharScores;
            var confidence = scores is { Length: > 0 } ? scores.Average() : block.BoxScore;
            lines.Add(new TextLine(text, new PixelRect(left, top, right - left, bottom - top), confidence));
        }

        return lines;
    }

    /// <summary>
    /// Transparent pixels hold arbitrary colours (often black) that the recognizer would read
    /// as ink; put the image on white the way it looks in a viewer.
    /// </summary>
    private static PixelImage FlattenOnWhite(PixelImage image)
    {
        var px = image.Pixels;
        var opaque = true;
        for (var i = 3; i < px.Length; i += 4)
        {
            if (px[i] != 255)
            {
                opaque = false;
                break;
            }
        }

        if (opaque)
        {
            return image;
        }

        var flat = image.Clone();
        var f = flat.Pixels;
        for (var i = 0; i < f.Length; i += 4)
        {
            var a = f[i + 3];
            for (var c = 0; c < 3; c++) f[i + c] = (byte)((f[i + c] * a + 255 * (255 - a) + 127) / 255);
            f[i + 3] = 255;
        }

        return flat;
    }

    private RapidOcr Load()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_ocr != null)
            {
                return _ocr;
            }

            if (Problem != null)
            {
                throw new InvalidOperationException(Problem);
            }

            var paths = ModelFiles.Ocr.Select(p => Path.Combine(modelsFolder, p)).ToArray();
            var ocr = new RapidOcr();
            try
            {
                ocr.InitModels(paths[0], paths[1], paths[2], paths[3]);
                return _ocr = ocr;
            }
            catch (Exception e) when (AiServices.IsRuntimeFailure(e) || e is IOException or UnauthorizedAccessException)
            {
                (ocr as IDisposable)?.Dispose();
                Problem = "Text recognition couldn't start on this computer: " + e.Message;
                throw new InvalidOperationException(Problem, e);
            }
        }
    }

    public void Dispose()
    {
        RunGate.Wait();
        try
        {
            lock (_gate)
            {
                _disposed = true;
                (_ocr as IDisposable)?.Dispose();
                _ocr = null;
            }
        }
        finally
        {
            RunGate.Release();
        }
    }
}
