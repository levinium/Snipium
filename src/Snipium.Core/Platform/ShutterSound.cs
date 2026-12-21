using Snipium.Core.Storage;

namespace Snipium.Core.Platform;

/// <summary>
/// The capture sound: a real recording of one Nikon F4 shutter press (CC0, see
/// assets/sounds/README.md), built into the app so every platform plays the same click and
/// it works even if the desktop's sound theme has none or is muted.
/// </summary>
public static class ShutterSound
{
    private const string ResourceName = "Snipium.Core.shutter.wav";

    private static readonly Lazy<byte[]> Bytes = new(Load);

    /// <summary>The whole WAV file (16-bit mono 44.1 kHz PCM).</summary>
    public static byte[] Wav => Bytes.Value;

    /// <summary>The sound as a file, for players that need a path (afplay, paplay). Written to
    /// Snipium's own folder once and rewritten only if it's missing or a different size, so a
    /// shared temp folder never comes into it. Null if it can't be written.</summary>
    public static string? FilePath()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            var path = Path.Combine(AppPaths.Root, "shutter.wav");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length != Wav.Length) File.WriteAllBytes(path, Wav);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[] Load()
    {
        using var stream = typeof(ShutterSound).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The {ResourceName} resource is missing from the build.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
