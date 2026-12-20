using Microsoft.ML.OnnxRuntime;

namespace Snipium.Ai;

/// <summary>
/// One ONNX model, loaded on first use and kept. Loading takes from a few milliseconds (YuNet)
/// to a couple of seconds (LaMa, BiRefNet), so it waits until the user first asks for the
/// feature, then stays loaded so the next use is quick.
/// </summary>
internal sealed class OnnxModel(string path, string feature) : IDisposable
{
    private readonly Lock _gate = new();
    private InferenceSession? _session;
    private bool _disposed;

    /// <summary>Why loading failed, in words for the user; null if it hasn't failed.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// One run at a time per model. ONNX Runtime would allow more, but each run of the big
    /// models already uses every core and hundreds of MB; two at once only doubles the memory.
    /// </summary>
    public SemaphoreSlim RunGate { get; } = new(1, 1);

    public InferenceSession Session
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_session != null)
                {
                    return _session;
                }

                if (Problem != null)
                {
                    throw new InvalidOperationException(Problem);
                }

                try
                {
                    using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                    return _session = new InferenceSession(path, options);
                }
                catch (Exception e) when (AiServices.IsRuntimeFailure(e) || e is IOException or UnauthorizedAccessException)
                {
                    Problem = $"{feature} couldn't start on this computer: {e.Message}";
                    throw new InvalidOperationException(Problem, e);
                }
            }
        }
    }

    /// <summary>Waits for a run in progress to finish first: freeing a session mid-run crashes
    /// the native side rather than throwing.</summary>
    public void Dispose()
    {
        RunGate.Wait();
        try
        {
            lock (_gate)
            {
                _disposed = true;
                _session?.Dispose();
                _session = null;
            }
        }
        finally
        {
            RunGate.Release();
        }
    }
}
