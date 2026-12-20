using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;

namespace Snipium.Core.Platform;

/// <summary>Used for tests and as a fallback: captures nothing, registers nothing.</summary>
public sealed class NullPlatform : IPlatform, IScreenCapture, IGlobalHotkeys, IWindowLocator, IOsIntegration
{
    public string Name => "Unsupported";
    public IScreenCapture Capture => this;
    public IGlobalHotkeys Hotkeys => this;
    public IWindowLocator Windows => this;
    public IOsIntegration Integration => this;

    public string? UnavailableReason => "Screen capture is not supported on this system.";
    public Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException(UnavailableReason);
    public (int X, int Y)? GetCursorPosition() => null;

#pragma warning disable CS0067 // never raised
    public event EventHandler<CaptureAction>? Pressed;
#pragma warning restore CS0067
    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings) => bindings;
    public bool Suspended { get; set; }

    public bool IsSupported => false;
    public IReadOnlyList<WindowInfo> GetVisibleWindows() => [];
    public WindowInfo? GetForegroundWindow() => null;

    public bool StartsWithOs => false;
    public void SetStartWithOs(bool enabled, string executable) { }
    public bool? OsPrintScreenDisabled => null;
    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message) { message = null; return false; }
    public void RevealInFileManager(string path) { }

    public void Dispose() { }
}
