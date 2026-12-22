using Avalonia.Platform;
using Snipium.Core.Settings;
using PixelRect = Snipium.Core.Imaging.PixelRect;

namespace Snipium.App.Capture;

/// <summary>One overlay window per monitor, shown by the Windows compositor where that works and
/// drawn by Avalonia everywhere else.</summary>
internal sealed class OverlayStage : IDisposable
{
    private readonly IDisposable? _compositor;

    private OverlayStage(IReadOnlyList<OverlayWindow> windows, IDisposable? compositor)
    {
        Windows = windows;
        _compositor = compositor;
    }

    public IReadOnlyList<OverlayWindow> Windows { get; }

    /// <param name="pointer">Reads where the pointer is right now, in desktop pixels.</param>
    public static OverlayStage Create(OverlaySession session, AppSettings settings, IReadOnlyList<Screen> screens, IReadOnlyDictionary<Screen, PixelRect> map,
        Func<(int X, int Y)?>? pointer = null)
    {
        if (OperatingSystem.IsWindows())
        {
            OverlayCompositor? compositor = null;
            var made = new List<OverlayWindow>();
            try
            {
                compositor = new OverlayCompositor(session, settings, pointer);
                foreach (var s in screens) made.Add(new OverlayWindow(session, settings, s, map[s], compositor));
                compositor.Failed += e =>
                {
                    CrashLog.Write(e);
                    foreach (var w in made) w.DrawOrdinarily();
                };
                compositor.Start();
                return new OverlayStage(made, compositor);
            }
            catch (Exception e)
            {
                // No graphics card to speak of, or a remote session without one.
                CrashLog.Write(e);
                compositor?.Dispose();
                foreach (var w in made) w.Close();
            }
        }
        return new OverlayStage(screens.Select(s => new OverlayWindow(session, settings, s, map[s])).ToList(), null);
    }

    /// <summary>For the frame-time check in tools.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal OverlayCompositor? Compositor => _compositor as OverlayCompositor;

    public void Dispose() => _compositor?.Dispose();
}
