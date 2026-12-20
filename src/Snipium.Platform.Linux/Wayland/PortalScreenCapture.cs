using SkiaSharp;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.X11;
using Tmds.DBus.Protocol;

namespace Snipium.Platform.Linux.Wayland;

/// <summary>
/// Captures the Wayland desktop through xdg-desktop-portal's Screenshot portal, the only
/// sanctioned way for an ordinary app: the compositor writes a PNG of all outputs and hands back
/// its file:// URI. GNOME asks the user for permission the first time.
/// See https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.Screenshot.html
/// <para>
/// Monitor layout: the portal says nothing about outputs. Avalonia 12 runs on XWayland, so its
/// Screen.Bounds come from XRandR on the XWayland server; when XWayland is there and its root
/// window is exactly the portal image's size (no fractional scaling in play), we report those
/// same XRandR monitors so the app can match screens as on X11. Otherwise we report one screen
/// spanning the whole image, and the app has to fall back to a single overlay.
/// </para>
/// </summary>
internal sealed class PortalScreenCapture(PortalBus bus, X11Session? xwayland) : IScreenCapture
{
    public string? UnavailableReason =>
        DBusAddress.Session is null ? "Screen capture on Wayland needs the D-Bus session bus, which isn't available." : null;

    public async Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default)
    {
        // The Screenshot portal has no "include pointer" option; compositors decide.
        var token = PortalBus.NewToken();
        var started = DateTime.UtcNow;
        var picturesBefore = ScreenshotFilesIn(PortalFiles.PicturesDirectory());

        (uint Code, Dictionary<string, VariantValue> Results) response;
        try
        {
            response = await bus.RequestAsync(token, c => BuildCall(c, token), cancellationToken).ConfigureAwait(false);
        }
        catch (DBusErrorReplyException ex)
        {
            throw new InvalidOperationException(
                $"The desktop's screenshot portal isn't available ({ex.ErrorName}). Install xdg-desktop-portal and the backend for your desktop (xdg-desktop-portal-gnome, -kde or -wlr).", ex);
        }

        switch (response.Code)
        {
            case 0: break;
            case 1: throw new OperationCanceledException("The screenshot was cancelled, or permission to take screenshots was refused. On GNOME you can allow it in Settings → Apps → Snipium.");
            default: throw new InvalidOperationException("The desktop's screenshot portal couldn't take the screenshot (it may have refused permission).");
        }

        if (!response.Results.TryGetValue("uri", out var uriValue) || PortalBus.Unwrap(uriValue) is not { Type: VariantValueType.String } uriString ||
            !Uri.TryCreate(uriString.GetString(), UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            throw new InvalidOperationException("The screenshot portal didn't return a file.");
        }

        var path = uri.LocalPath;
        PixelImage image;
        try { image = DecodePng(path); }
        finally { PortalFiles.DeleteIfOurs(path, started, picturesBefore); }

        var bounds = new PixelRect(0, 0, image.Width, image.Height);
        return new DesktopSnapshot(image, bounds, Screens(bounds));
    }

    public (int X, int Y)? GetCursorPosition() => null;

    private static MessageBuffer BuildCall(DBusConnection connection, string token)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(PortalBus.PortalService, PortalBus.PortalPath, "org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}");
        writer.WriteString(""); // parent window: none
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(token);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("interactive");
        writer.WriteVariantBool(false);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("modal");
        writer.WriteVariantBool(false);
        writer.WriteDictionaryEnd(options);
        return writer.CreateMessage();
    }

    private IReadOnlyList<ScreenInfo> Screens(PixelRect imageBounds)
    {
        if (xwayland?.Display is not null)
        {
            try
            {
                var screens = xwayland.Use<IReadOnlyList<ScreenInfo>?>(d =>
                    d.RootWidth == imageBounds.Width && d.RootHeight == imageBounds.Height ? X11Screens.Get(d) : null);
                if (screens is { Count: > 0 }) return screens;
            }
            catch (InvalidOperationException) { }
        }
        return [new ScreenInfo("Desktop", imageBounds, imageBounds, 1.0, true)];
    }

    private static HashSet<string> ScreenshotFilesIn(string? directory)
    {
        try
        {
            return directory is not null && Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "Screenshot*.png").Select(Path.GetFullPath).ToHashSet(StringComparer.Ordinal)
                : [];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    /// <summary>Decodes to straight-alpha BGRA, the layout <see cref="PixelImage"/> uses.</summary>
    private static unsafe PixelImage DecodePng(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidOperationException($"Couldn't read the screenshot file {path}.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var image = new PixelImage(info.Width, info.Height);
        fixed (byte* p = image.Pixels)
        {
            var result = codec.GetPixels(info, (nint)p);
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                throw new InvalidOperationException($"Couldn't decode the screenshot ({result}).");
            }
        }
        return image;
    }
}

/// <summary>
/// Decides whether the PNG the portal wrote is a by-product of our call (delete it) or could be
/// the user's (keep it). Researched backends: xdg-desktop-portal-gnome asks GNOME Shell to save
/// "Screenshot" with no folder, which Shell resolves into the Pictures folder;
/// xdg-desktop-portal-kde writes Pictures/Screenshot_yyyyMMdd_hhmmss.png; wlroots' backend uses
/// a temporary file. So we delete files in temporary/cache folders, and files in Pictures whose
/// name starts with "Screenshot" that didn't exist before the call and were written during it.
/// Anything else, and anything under the document portal (/run/user/N/doc, which maps to real
/// user files), is left alone.
/// </summary>
internal static class PortalFiles
{
    public static void DeleteIfOurs(string path, DateTime startedUtc, HashSet<string> picturesBefore)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) || !full.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return;
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (runtime is not null && IsUnder(full, Path.Combine(runtime, "doc"))) return;

            var fresh = File.GetLastWriteTimeUtc(full) >= startedUtc.AddSeconds(-2);
            var inTemp = TempDirectories().Any(d => IsUnder(full, d));
            var pictures = PicturesDirectory();
            var portalPicture = pictures is not null
                && string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(pictures), StringComparison.Ordinal)
                && Path.GetFileName(full).StartsWith("Screenshot", StringComparison.Ordinal)
                && !picturesBefore.Contains(full);

            if (fresh && (inTemp || portalPicture)) File.Delete(full);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static IEnumerable<string> TempDirectories()
    {
        yield return Path.GetTempPath();
        yield return "/tmp";
        yield return "/var/tmp";
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        yield return string.IsNullOrEmpty(cache) ? Path.Combine(Home(), ".cache") : cache;
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime) yield return runtime;
    }

    private static bool IsUnder(string path, string directory)
    {
        var dir = Path.GetFullPath(directory).TrimEnd('/') + "/";
        return path.StartsWith(dir, StringComparison.Ordinal);
    }

    private static string Home() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>XDG_PICTURES_DIR from ~/.config/user-dirs.dirs (what GLib and Qt use), else ~/Pictures.</summary>
    public static string? PicturesDirectory()
    {
        try
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var file = Path.Combine(string.IsNullOrEmpty(config) ? Path.Combine(Home(), ".config") : config, "user-dirs.dirs");
            if (File.Exists(file))
            {
                foreach (var line in File.ReadLines(file))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("XDG_PICTURES_DIR=", StringComparison.Ordinal)) continue;
                    var value = t["XDG_PICTURES_DIR=".Length..].Trim('"').Replace("$HOME", Home());
                    if (value.Length > 0) return value;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Path.Combine(Home(), "Pictures");
    }
}
