using Avalonia.Media.Imaging;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;

namespace Snipium.App.Capture;

public enum OverlayPurpose { Image, Text }

/// <summary>How an overlay ended.</summary>
internal sealed record OverlayResult(PixelRect Area, WindowInfo? Window, string? PickedColor);

/// <summary>
/// The state every monitor's overlay window shares: the frozen desktop, where the pointer is and
/// what is selected, all in desktop pixels. One window per monitor keeps each monitor sharp at
/// its own scale; the shared state lets a selection run across monitors.
/// </summary>
internal sealed class OverlaySession : IDisposable
{
    private readonly TaskCompletionSource<OverlayResult?> _done = new();

    public OverlaySession(DesktopSnapshot snapshot, IReadOnlyList<WindowInfo> windows, OverlayPurpose purpose)
    {
        Snapshot = snapshot;
        Windows = windows;
        Purpose = purpose;
        Bitmap = Services.ImageIO.ToBitmap(snapshot.Image);
    }

    public DesktopSnapshot Snapshot { get; }
    public IReadOnlyList<WindowInfo> Windows { get; }
    public OverlayPurpose Purpose { get; }
    public WriteableBitmap Bitmap { get; }

    public event EventHandler? Changed;

    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool HasCursor { get; private set; }
    public (int X, int Y)? DragStart { get; private set; }
    public PixelRect? Selection { get; private set; }
    public WindowInfo? HoverWindow { get; private set; }

    /// <summary>Which overlay should draw the magnifier and hints: the one the pointer is on.</summary>
    public ScreenInfo? CursorScreen { get; private set; }

    public Task<OverlayResult?> Result => _done.Task;
    public bool IsFinished => _done.Task.IsCompleted;

    public void MoveCursor(int x, int y)
    {
        var b = Snapshot.Bounds;
        x = Math.Clamp(x, b.X, b.Right - 1);
        y = Math.Clamp(y, b.Y, b.Bottom - 1);
        IsNudged = false;
        if (HasCursor && x == CursorX && y == CursorY) return;
        if (MovesSelection && DragStart is { } from) DragStart = (from.X + x - CursorX, from.Y + y - CursorY);
        CursorX = x;
        CursorY = y;
        HasCursor = true;
        CursorScreen = Snapshot.ScreenAt(x, y);
        if (DragStart is { } s)
        {
            Selection = PixelRect.FromCorners(s.X, s.Y, x, y);
            HoverWindow = null;
        }
        else
        {
            HoverWindow = Windows.FirstOrDefault(w => w.Bounds.Contains(x, y));
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves the crosshair with the keyboard, away from the real pointer.</summary>
    public void Nudge(int dx, int dy)
    {
        MoveCursor(CursorX + dx, CursorY + dy);
        IsNudged = true;
    }

    /// <summary>The crosshair is where the arrow keys put it, not where the pointer is.</summary>
    public bool IsNudged { get; private set; }

    /// <summary>Holding Space while dragging moves the whole selection instead of resizing it.</summary>
    public bool MovesSelection { get; set; }

    public void BeginDrag()
    {
        DragStart = (CursorX, CursorY);
        Selection = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void CancelDrag()
    {
        DragStart = null;
        Selection = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Mouse released: a real drag selects its area; a click takes the window (or the
    /// monitor) under the pointer.</summary>
    public void EndDrag()
    {
        var selection = Selection;
        DragStart = null;
        if (selection is { } sel && sel.Width >= 4 && sel.Height >= 4)
        {
            Finish(new OverlayResult(Clip(sel), null, null));
            return;
        }
        ClickAtCursor();
    }

    public void ClickAtCursor()
    {
        if (HoverWindow is { } w)
        {
            Finish(new OverlayResult(Clip(w.Bounds), w, null));
        }
        else
        {
            FinishScreen();
        }
    }

    public void FinishScreen()
    {
        var screen = CursorScreen ?? Snapshot.ScreenAt(CursorX, CursorY);
        Finish(new OverlayResult(screen.Bounds, null, null));
    }

    public void FinishAllScreens() => Finish(new OverlayResult(Snapshot.Bounds, null, null));

    public void PickColor() => Finish(new OverlayResult(default, null, ColorHexAt(CursorX, CursorY)));

    public void Cancel() => _done.TrySetResult(null);

    public uint ArgbAt(int x, int y)
    {
        var b = Snapshot.Bounds;
        return b.Contains(x, y) ? Snapshot.Image.GetArgb(x - b.X, y - b.Y) : 0;
    }

    public string ColorHexAt(int x, int y) => "#" + (ArgbAt(x, y) & 0xFFFFFF).ToString("X6", System.Globalization.CultureInfo.InvariantCulture);

    private PixelRect Clip(PixelRect r) => r.Intersect(Snapshot.Bounds);

    private void Finish(OverlayResult result)
    {
        if (result.PickedColor is null && result.Area.IsEmpty)
        {
            return;
        }
        _done.TrySetResult(result);
    }

    public void Dispose() => Bitmap.Dispose();
}
