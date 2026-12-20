using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Finds faces with YuNet (OpenCV Zoo, 2023mar). The model is tiny (230 KB) and good down to
/// faces about 10 px tall, but its ONNX export takes a fixed 640×640 input. Screenshots are
/// usually much bigger and their faces small (a video-call grid, a photo on a web page), so
/// shrinking the whole screenshot to 640 would lose them. Instead the image is looked at as a
/// pyramid: at full size in overlapping 640 px tiles, then at half size, and so on until it fits
/// in one tile. Small faces are found at full size, big ones at the smaller levels.
/// </summary>
internal sealed class FaceDetector(OnnxModel model)
{
    private const int Size = 640;

    /// <summary>Tiles overlap by this much so any face up to this size lies whole in one tile;
    /// bigger faces are whole at the next level down, where they're half the size.</summary>
    private const int Overlap = 192;

    /// <summary>
    /// YuNet's score is √(class × objectness). OpenCV's demo uses 0.9 for photos; a face that
    /// escapes blurring is worse than blurring something face-like, so much lower. Small faces
    /// (in a crowd, a thumbnail) are soft and score 0.5–0.8; at 0.5 they're found while photos
    /// of cats, cups and text-heavy screenshots still give no false faces in testing.
    /// </summary>
    internal const float ScoreThreshold = 0.5f;

    /// <summary>
    /// Big faces are sharp and score above 0.9; a big box scoring low is something else
    /// (in testing, a space-suit collar seen at a small pyramid level, at 0.5–0.63). So boxes at
    /// least <see cref="LargeFace"/> px (as the model saw them) need this higher score.
    /// </summary>
    internal const float LargeScoreThreshold = 0.75f;

    private const float LargeFace = 64;

    private const float NmsIou = 0.3f;

    private static readonly int[] Strides = [8, 16, 32];

    /// <summary>Images up to this size (longest side) are also searched at double size.
    /// Above it the extra pass costs more (it grows with the square) and screenshots that big
    /// usually show people large enough anyway.</summary>
    private const int UpscaleBelow = 1600;

    public IReadOnlyList<FaceBox> Detect(PixelImage image, CancellationToken cancellationToken)
    {
        var candidates = new List<Candidate>();
        if (Math.Max(image.Width, image.Height) <= UpscaleBelow)
        {
            // YuNet misses faces under about 12 px; in a small image (a cropped screenshot, a
            // thumbnail-sized photo) those are common, so also look at it twice the size.
            var doubled = ImageOps.Resize(image, image.Width * 2, image.Height * 2);
            DetectLevel(doubled, 0.5, 0.5, candidates, cancellationToken);
        }

        var level = image;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DetectLevel(level, (double)image.Width / level.Width, (double)image.Height / level.Height, candidates, cancellationToken);
            if (level.Width <= Size && level.Height <= Size)
            {
                break;
            }

            level = ImageOps.Resize(level, Math.Max(1, level.Width / 2), Math.Max(1, level.Height / 2));
        }

        return Suppress(candidates)
            .Select(c => new FaceBox(Pad(c, image.Width, image.Height), c.Score))
            .ToList();
    }

    private void DetectLevel(PixelImage level, double scaleX, double scaleY, List<Candidate> candidates, CancellationToken cancellationToken)
    {
        foreach (var tileY in TileStarts(level.Height))
        {
            foreach (var tileX in TileStarts(level.Width))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var input = new DenseTensor<float>([1, 3, Size, Size]);
                FillTile(level, tileX, tileY, input.Buffer.Span);

                // A box touching a tile edge that has more image beyond it is a face cut in two;
                // the neighbouring tile (or the next level) sees it whole.
                var innerLeft = tileX > 0;
                var innerTop = tileY > 0;
                var innerRight = tileX + Size < level.Width;
                var innerBottom = tileY + Size < level.Height;

                using var results = model.Session.Run([NamedOnnxValue.CreateFromTensor("input", input)]);
                var outputs = results.ToDictionary(r => r.Name, r => r.AsTensor<float>());
                foreach (var stride in Strides)
                {
                    var cls = outputs[$"cls_{stride}"];
                    var obj = outputs[$"obj_{stride}"];
                    var bbox = outputs[$"bbox_{stride}"];
                    var columns = Size / stride;
                    var rows = Size / stride;
                    for (var r = 0; r < rows; r++)
                    {
                        for (var c = 0; c < columns; c++)
                        {
                            var i = r * columns + c;
                            var score = MathF.Sqrt(Math.Clamp(cls[0, i, 0], 0, 1) * Math.Clamp(obj[0, i, 0], 0, 1));
                            if (score < ScoreThreshold)
                            {
                                continue;
                            }

                            // YuNet is anchor-free: offsets from the cell, log size in strides.
                            var cx = (c + bbox[0, i, 0]) * stride;
                            var cy = (r + bbox[0, i, 1]) * stride;
                            var w = MathF.Exp(bbox[0, i, 2]) * stride;
                            var h = MathF.Exp(bbox[0, i, 3]) * stride;
                            if (score < LargeScoreThreshold && Math.Max(w, h) >= LargeFace)
                            {
                                continue;
                            }

                            var left = cx - w / 2;
                            var top = cy - h / 2;
                            var right = cx + w / 2;
                            var bottom = cy + h / 2;
                            if ((innerLeft && left < 1) || (innerTop && top < 1) || (innerRight && right > Size - 1) || (innerBottom && bottom > Size - 1))
                            {
                                continue;
                            }

                            candidates.Add(new Candidate(
                                (float)((left + tileX) * scaleX),
                                (float)((top + tileY) * scaleY),
                                (float)((right + tileX) * scaleX),
                                (float)((bottom + tileY) * scaleY),
                                score));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Tile origins along one side: one tile if it fits, else overlapping tiles with
    /// the last one flush with the far edge.</summary>
    internal static List<int> TileStarts(int length)
    {
        var starts = new List<int> { 0 };
        if (length <= Size)
        {
            return starts;
        }

        const int step = Size - Overlap;
        for (var s = step; s + Size < length; s += step)
        {
            starts.Add(s);
        }

        starts.Add(length - Size);
        return starts;
    }

    /// <summary>YuNet reads BGR bytes as floats 0–255, no normalisation; outside the image is black.</summary>
    private static void FillTile(PixelImage level, int tileX, int tileY, Span<float> tensor)
    {
        const int plane = Size * Size;
        var px = level.Pixels;
        var width = Math.Min(Size, level.Width - tileX);
        var height = Math.Min(Size, level.Height - tileY);
        for (var y = 0; y < height; y++)
        {
            var source = ((tileY + y) * level.Width + tileX) * 4;
            var target = y * Size;
            for (var x = 0; x < width; x++, source += 4, target++)
            {
                tensor[target] = px[source];
                tensor[plane + target] = px[source + 1];
                tensor[2 * plane + target] = px[source + 2];
            }
        }
    }

    /// <summary>
    /// Non-maximum suppression across tiles and levels. Besides the usual overlap test, a box
    /// mostly inside a stronger one goes too: the same face seen at two levels can come out a
    /// little tighter at one of them, which plain IoU wouldn't merge.
    /// </summary>
    internal static List<Candidate> Suppress(List<Candidate> candidates)
    {
        var kept = new List<Candidate>();
        foreach (var c in candidates.OrderByDescending(c => c.Score))
        {
            var duplicate = false;
            foreach (var k in kept)
            {
                var iw = Math.Min(c.Right, k.Right) - Math.Max(c.Left, k.Left);
                var ih = Math.Min(c.Bottom, k.Bottom) - Math.Max(c.Top, k.Top);
                if (iw <= 0 || ih <= 0)
                {
                    continue;
                }

                var inter = iw * ih;
                var union = c.Area + k.Area - inter;
                if (inter / union > NmsIou || inter / Math.Min(c.Area, k.Area) > 0.7f)
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                kept.Add(c);
            }
        }

        return kept;
    }

    /// <summary>
    /// YuNet's box runs from the eyebrows to the chin and between the cheeks. A blur that
    /// exact leaves hair, ears and the face's outline recognisable, so widen it: more above
    /// for hair and forehead, a little at the sides and below.
    /// </summary>
    internal static PixelRect Pad(Candidate c, int imageWidth, int imageHeight)
    {
        var w = c.Right - c.Left;
        var h = c.Bottom - c.Top;
        var left = (int)MathF.Floor(c.Left - w * 0.15f);
        var top = (int)MathF.Floor(c.Top - h * 0.25f);
        var right = (int)MathF.Ceiling(c.Right + w * 0.15f);
        var bottom = (int)MathF.Ceiling(c.Bottom + h * 0.1f);
        left = Math.Clamp(left, 0, imageWidth);
        top = Math.Clamp(top, 0, imageHeight);
        right = Math.Clamp(right, 0, imageWidth);
        bottom = Math.Clamp(bottom, 0, imageHeight);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    internal readonly record struct Candidate(float Left, float Top, float Right, float Bottom, float Score)
    {
        public float Area => (Right - Left) * (Bottom - Top);
    }
}
