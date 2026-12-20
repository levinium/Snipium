using Microsoft.ML.OnnxRuntime;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Snipium's on-device AI: face detection (YuNet), text recognition (PaddleOCR via
/// RapidOcrNet), object eraser (LaMa) and background removal (BiRefNet_lite), all run locally
/// by ONNX Runtime from model files bundled with the app. Nothing leaves the computer.
/// </summary>
/// <remarks>
/// Each model loads the first time its feature is used and then stays loaded, so the first
/// use takes a moment longer. Work runs on the thread pool, never on the caller's thread, and
/// one image at a time per model, because each run already uses every core.
/// </remarks>
public sealed class AiServices : IAiServices
{
    private static readonly Lazy<string?> RuntimeProblem = new(CheckRuntime, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly string _modelsFolder;
    private readonly OnnxModel _faceModel;
    private readonly OnnxModel _eraserModel;
    private readonly OnnxModel _backgroundModel;
    private readonly TextRecognizer _text;
    private readonly FaceDetector _faces;
    private readonly ObjectEraser _eraser;
    private readonly BackgroundRemover _background;
    private bool _disposed;

    /// <param name="modelsFolder">The folder holding the model files: normally
    /// <see cref="DefaultModelsFolder"/>.</param>
    public AiServices(string modelsFolder)
    {
        _modelsFolder = modelsFolder;
        _faceModel = new OnnxModel(Path.Combine(modelsFolder, ModelFiles.Face), ModelFiles.Describe(AiFeature.FaceDetection));
        _eraserModel = new OnnxModel(Path.Combine(modelsFolder, ModelFiles.Eraser), ModelFiles.Describe(AiFeature.ObjectEraser));
        _backgroundModel = new OnnxModel(Path.Combine(modelsFolder, ModelFiles.Background), ModelFiles.Describe(AiFeature.BackgroundRemoval));
        _text = new TextRecognizer(modelsFolder);
        _faces = new FaceDetector(_faceModel);
        _eraser = new ObjectEraser(_eraserModel);
        _background = new BackgroundRemover(_backgroundModel);
    }

    /// <summary>Where the build puts the models: a "models" folder beside the program.</summary>
    public static string DefaultModelsFolder => Path.Combine(AppContext.BaseDirectory, "models");

    public string? UnavailableReason(AiFeature feature)
    {
        var name = ModelFiles.Describe(feature);
        var missing = ModelFiles.For(feature).FirstOrDefault(f => !File.Exists(Path.Combine(_modelsFolder, f)));
        if (missing != null)
        {
            return $"{name} isn't available: its model file ({Path.GetFileName(missing)}) is missing from Snipium's models folder. Reinstalling Snipium should bring it back.";
        }

        if (RuntimeProblem.Value is { } runtime)
        {
            return $"{name} isn't available: {runtime}";
        }

        return feature switch
        {
            AiFeature.FaceDetection => _faceModel.Problem,
            AiFeature.TextRecognition => _text.Problem,
            AiFeature.ObjectEraser => _eraserModel.Problem,
            AiFeature.BackgroundRemoval => _backgroundModel.Problem,
            _ => null,
        };
    }

    public Task<IReadOnlyList<FaceBox>> DetectFacesAsync(PixelImage image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunAsync(AiFeature.FaceDetection, _faceModel.RunGate, () => _faces.Detect(image, cancellationToken), cancellationToken);
    }

    public Task<IReadOnlyList<TextLine>> RecognizeTextAsync(PixelImage image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ThrowIfUnavailable(AiFeature.TextRecognition);
        return Task.Run(async () =>
        {
            await _text.RunGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await _text.RecognizeAsync(image, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _text.RunGate.Release();
            }
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<SensitiveMatch>> FindSensitiveTextAsync(PixelImage image, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        if (kinds.Count == 0)
        {
            return [];
        }

        var lines = await RecognizeTextAsync(image, cancellationToken).ConfigureAwait(false);
        return MatchSensitive(lines, kinds);
    }

    public Task<PixelImage> EraseAsync(PixelImage image, byte[] mask, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(mask);
        return RunAsync(AiFeature.ObjectEraser, _eraserModel.RunGate, () => _eraser.Erase(image, mask, cancellationToken), cancellationToken);
    }

    public Task<PixelImage> RemoveBackgroundAsync(PixelImage image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return RunAsync(AiFeature.BackgroundRemoval, _backgroundModel.RunGate, () => _background.RemoveBackground(image, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// The parts of OCR'd lines that look like the given kinds of sensitive text (see
    /// <see cref="SensitiveKinds"/>), each with a box estimated from its place in the line.
    /// Pure: no models involved. Kinds it doesn't know (such as Name) find nothing.
    /// </summary>
    public static IReadOnlyList<SensitiveMatch> MatchSensitive(IReadOnlyList<TextLine> lines, IReadOnlyCollection<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(kinds);
        return SensitiveText.Match(lines, kinds);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _faceModel.Dispose();
        _eraserModel.Dispose();
        _backgroundModel.Dispose();
        _text.Dispose();
    }

    private Task<T> RunAsync<T>(AiFeature feature, SemaphoreSlim gate, Func<T> work, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable(feature);
        return Task.Run(async () =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return work();
            }
            finally
            {
                gate.Release();
            }
        }, cancellationToken);
    }

    private void ThrowIfUnavailable(AiFeature feature)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (UnavailableReason(feature) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }
    }

    /// <summary>Failures that mean ONNX Runtime itself can't run here (no native build for
    /// this CPU or OS, a broken install), as opposed to a bug in the image handling.</summary>
    internal static bool IsRuntimeFailure(Exception e) =>
        e is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException
            or BadImageFormatException or OnnxRuntimeException;

    /// <summary>Loads ONNX Runtime's native library once, to tell the user up front if it
    /// can't run here (for example on an Intel Mac, which it has no build for).</summary>
    private static string? CheckRuntime()
    {
        try
        {
            _ = OrtEnv.Instance();
            return null;
        }
        catch (Exception e) when (IsRuntimeFailure(e))
        {
            return "the AI engine (ONNX Runtime) doesn't run on this computer: " + (e.InnerException ?? e).Message;
        }
    }
}
