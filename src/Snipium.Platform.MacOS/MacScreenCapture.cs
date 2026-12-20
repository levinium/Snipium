using System.Runtime.Versioning;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.MacOS.Native;

namespace Snipium.Platform.MacOS;

/// <summary>
/// Whole-desktop capture through Apple's own /usr/sbin/screencapture.
/// <para>
/// Why not an API: CGDisplayCreateImage and CGWindowListCreateImage are marked obsoleted in the
/// macOS 15 SDK ("Please use ScreenCaptureKit instead"). The symbols still exist and reportedly
/// still run, but Apple has started changing their behaviour release by release (macOS 27 betas
/// return grey images for some windows), and ScreenCaptureKit is an async Objective-C/Swift API
/// with blocks that is impractical to drive from P/Invoke. screencapture is maintained by Apple
/// on top of whatever the current capture stack is, captures at each display's backing
/// resolution, and runs under Snipium's Screen Recording permission (macOS attributes a child
/// process to the app that launched it).
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacScreenCapture : IScreenCapture
{
    private const string ScreenCaptureTool = "/usr/sbin/screencapture";
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(15);
    private static int _accessRequested;

    /// <inheritdoc />
    /// <remarks>Asks macOS for Screen Recording permission the first time it finds it missing,
    /// which shows the system prompt and adds Snipium to the list in System Settings. macOS only
    /// applies a new grant after the app restarts, hence the wording.</remarks>
    public string? UnavailableReason
    {
        get
        {
            if (CoreGraphics.CGPreflightScreenCaptureAccess()) return null;
            if (Interlocked.Exchange(ref _accessRequested, 1) == 0)
            {
                CoreGraphics.CGRequestScreenCaptureAccess();
            }
            return "Snipium needs permission to record the screen. Open System Settings › Privacy & Security › " +
                   "Screen Recording, turn on Snipium, then quit and restart Snipium.";
        }
    }

    public async Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default)
    {
        var layout = DisplayLayout.Read();
        if (layout.Displays.Count == 0) throw new InvalidOperationException("macOS reports no active display.");
        var screens = layout.ToScreenInfos();

        var stem = Path.Combine(Path.GetTempPath(), $"snipium-{Environment.ProcessId}-{Guid.NewGuid():N}");
        var files = layout.Displays.Select((_, i) => $"{stem}-{i}.png").ToList();
        try
        {
            var images = await CaptureAllAsync(layout, files, includeCursor, cancellationToken).ConfigureAwait(false);
            var bounds = layout.PixelBounds;
            var canvas = new PixelImage(bounds.Width, bounds.Height); // zeroed = transparent gaps
            for (var i = 0; i < layout.Displays.Count; i++)
            {
                if (images[i] is { } image) Blit(image, canvas, layout.Displays[i].Pixels.Offset(-bounds.X, -bounds.Y));
            }
            return new DesktopSnapshot(canvas, bounds, screens);
        }
        finally
        {
            foreach (var file in files) TryDelete(file);
        }
    }

    /// <summary>
    /// One screencapture run with one file per display captures every display at the same moment
    /// ("files: where to save the screen capture, 1 file per screen", man screencapture). The
    /// files come out in the tool's display order, which is documented only as "1 is main, 2
    /// secondary"; to stay correct even if that order ever differs from CGGetActiveDisplayList,
    /// each file is matched to a display by its pixel size, and any display left unmatched is
    /// captured again on its own with -D.
    /// </summary>
    private static async Task<PixelImage?[]> CaptureAllAsync(
        DisplayLayout layout, List<string> files, bool includeCursor, CancellationToken cancellationToken)
    {
        var displays = layout.Displays;
        var args = BaseArguments(includeCursor);
        args.AddRange(files);
        var (exitCode, error) = await ProcessRunner.RunAsync(ScreenCaptureTool, args, CaptureTimeout, cancellationToken)
            .ConfigureAwait(false);

        var decoded = files.Select(PngDecoder.Decode).ToList();
        var result = new PixelImage?[displays.Count];
        var used = new bool[decoded.Count];

        // Pass 1: files whose size matches the display at the same position.
        for (var i = 0; i < displays.Count; i++)
        {
            if (decoded[i] is { } img && Fits(img, displays[i])) { result[i] = img; used[i] = true; }
        }
        // Pass 2: remaining files to any remaining display of exactly their size.
        for (var j = 0; j < decoded.Count; j++)
        {
            if (used[j] || decoded[j] is not { } img) continue;
            var target = Enumerable.Range(0, displays.Count).FirstOrDefault(i => result[i] is null && Fits(img, displays[i]), -1);
            if (target >= 0) { result[target] = img; used[j] = true; }
        }
        // Pass 3: displays still empty get their own -D capture, in parallel.
        var missing = Enumerable.Range(0, displays.Count).Where(i => result[i] is null).ToList();
        if (missing.Count > 0)
        {
            var retries = missing.Select(i => CaptureOneAsync(displays[i], includeCursor, cancellationToken)).ToList();
            var images = await Task.WhenAll(retries).ConfigureAwait(false);
            for (var k = 0; k < missing.Count; k++)
            {
                var i = missing[k];
                // Last resort: the same-position file even if its size is off (placed clipped).
                result[i] = images[k] ?? (i < decoded.Count && !used[i] ? decoded[i] : null);
            }
        }

        if (result.All(r => r is null))
        {
            throw new InvalidOperationException(
                $"screencapture produced no image (exit code {exitCode}{(error.Length > 0 ? ": " + error : "")}).");
        }
        return result;
    }

    private static async Task<PixelImage?> CaptureOneAsync(MacDisplay display, bool includeCursor, CancellationToken cancellationToken)
    {
        var file = Path.Combine(Path.GetTempPath(), $"snipium-{Environment.ProcessId}-{Guid.NewGuid():N}-d.png");
        try
        {
            var args = BaseArguments(includeCursor);
            args.Add("-D");
            args.Add((display.ListIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            args.Add(file);
            await ProcessRunner.RunAsync(ScreenCaptureTool, args, CaptureTimeout, cancellationToken).ConfigureAwait(false);
            return PngDecoder.Decode(file);
        }
        finally
        {
            TryDelete(file);
        }
    }

    /// <summary>-x: no shutter sound (Snipium plays its own); -t png: lossless.</summary>
    private static List<string> BaseArguments(bool includeCursor)
    {
        var args = new List<string> { "-x" };
        if (includeCursor) args.Add("-C");
        args.Add("-t");
        args.Add("png");
        return args;
    }

    private static bool Fits(PixelImage image, MacDisplay display) =>
        image.Width == display.Pixels.Width && image.Height == display.Pixels.Height;

    /// <summary>Copies an image into the canvas at the given rectangle, clipped to both.</summary>
    private static void Blit(PixelImage source, PixelImage canvas, PixelRect at)
    {
        var target = new PixelRect(at.X, at.Y, Math.Min(at.Width, source.Width), Math.Min(at.Height, source.Height))
            .Intersect(new PixelRect(0, 0, canvas.Width, canvas.Height));
        if (target.IsEmpty) return;
        var srcX = target.X - at.X;
        var srcY = target.Y - at.Y;
        for (var row = 0; row < target.Height; row++)
        {
            Buffer.BlockCopy(
                source.Pixels, ((srcY + row) * source.Width + srcX) * 4,
                canvas.Pixels, ((target.Y + row) * canvas.Width + target.X) * 4,
                target.Width * 4);
        }
    }

    /// <summary>The pointer position from a fresh, empty CGEvent (documented to carry the current
    /// location), mapped from points to desktop pixels.</summary>
    public (int X, int Y)? GetCursorPosition()
    {
        var e = CoreGraphics.CGEventCreate(0);
        if (e == 0) return null;
        try
        {
            return DisplayLayout.Read().ToPixels(CoreGraphics.CGEventGetLocation(e));
        }
        finally
        {
            CoreFoundation.CFRelease(e);
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temp folder; the OS cleans it eventually.
        }
    }
}
