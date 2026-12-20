using Snipium.Core.Imaging;

namespace Snipium.Core.Ai;

public enum AiFeature
{
    /// <summary>Find faces (for AI face blur).</summary>
    FaceDetection,
    /// <summary>Read text (copy text, AI redact).</summary>
    TextRecognition,
    /// <summary>Remove what's under a brushed mask and fill it in (LaMa inpainting).</summary>
    ObjectEraser,
    /// <summary>Cut out the main subject, background transparent.</summary>
    BackgroundRemoval,
}

public sealed record FaceBox(PixelRect Bounds, float Confidence);

/// <summary>A line of recognised text; <see cref="Bounds"/> is the axis-aligned box in image
/// pixels.</summary>
public sealed record TextLine(string Text, PixelRect Bounds, float Confidence);

/// <summary>A piece of text AI Redact would hide, with the part of the image it covers.
/// <see cref="Kind"/> is one of <see cref="SensitiveKinds"/>.</summary>
public sealed record SensitiveMatch(string Kind, string Text, PixelRect Bounds);

public static class SensitiveKinds
{
    public const string Email = "Email";
    public const string Phone = "Phone";
    public const string CardNumber = "CardNumber";
    public const string IpAddress = "IpAddress";
    /// <summary>API keys, tokens, passwords after "password:", long hex/base64 secrets.</summary>
    public const string Secret = "Secret";
    public const string Url = "Url";
    public const string Name = "Name";

    public static IReadOnlyList<string> All { get; } = [Email, Phone, CardNumber, IpAddress, Secret, Url];
}

/// <summary>
/// On-device AI. Every model ships inside the app; nothing is sent anywhere. Implemented by
/// Snipium.Ai. All methods are safe to call from any thread and do their work off the caller's
/// thread; models load lazily on first use and stay loaded.
/// </summary>
public interface IAiServices : IDisposable
{
    /// <summary>Null when the feature can run; otherwise why not (model file missing, ONNX
    /// Runtime has no build for this CPU), in words for the user.</summary>
    string? UnavailableReason(AiFeature feature);

    Task<IReadOnlyList<FaceBox>> DetectFacesAsync(PixelImage image, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TextLine>> RecognizeTextAsync(PixelImage image, CancellationToken cancellationToken = default);

    /// <summary>Areas of text matching the given kinds, found by OCR then pattern matching.
    /// Bounds cover only the matching part of a line where that can be estimated.</summary>
    Task<IReadOnlyList<SensitiveMatch>> FindSensitiveTextAsync(PixelImage image, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default);

    /// <summary>Returns a new image the same size with the masked pixels filled in.
    /// <paramref name="mask"/> has one byte per pixel (width × height), non-zero = erase.</summary>
    Task<PixelImage> EraseAsync(PixelImage image, byte[] mask, CancellationToken cancellationToken = default);

    /// <summary>Returns a new image the same size whose alpha keeps only the main subject.</summary>
    Task<PixelImage> RemoveBackgroundAsync(PixelImage image, CancellationToken cancellationToken = default);
}
