using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Snipium.App.Services;
using Snipium.Core.Settings;

namespace Snipium.App.Capture;

/// <summary>A borderless, top-most window exactly covering one monitor, showing the frozen
/// desktop. All input goes to the shared <see cref="OverlaySession"/> in desktop pixels.</summary>
internal sealed class OverlayWindow : Window
{
    private readonly OverlaySession _session;
    private readonly OverlayView _view;
    private bool _spaceHeld;
    private (int X, int Y) _last;
    private readonly PixelPoint _position;

    public OverlayWindow(OverlaySession session, AppSettings settings, Screen screen, Snipium.Core.Imaging.PixelRect desktopRect)
    {
        _session = session;
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = _position = screen.Bounds.Position;
        Width = screen.Bounds.Width / screen.Scaling;
        Height = screen.Bounds.Height / screen.Scaling;
        // With the lens on the pointer the system pointer is hidden: it's drawn by the OS a frame
        // or two ahead of the lens, which makes the lens look like it trails behind.
        Cursor = new Cursor(settings.Magnifier == MagnifierStyle.Lens ? StandardCursorType.None : StandardCursorType.Cross);
        Background = Avalonia.Media.Brushes.Black;
        Title = "Snipium capture";

        // Device pixels of the captured image per layout unit of this window: the screen's scale on
        // Windows and Linux; on macOS, where Avalonia measures screens in points, the Retina factor.
        var pixelsPerUnit = desktopRect.Width / Width;
        _view = new OverlayView(session, settings, new PixelPoint(desktopRect.X, desktopRect.Y), pixelsPerUnit) { Focusable = true };
        Content = _view;

        _view.PointerMoved += (_, e) =>
        {
            var p = e.GetPosition(_view);
            _view.NotePointerMove(p);
            Move(p);
        };
        _view.PointerPressed += OnPressed;
        _view.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && _session.DragStart is not null)
            {
                Move(e.GetPosition(_view));
                _session.EndDrag();
            }
        };
        _view.PointerExited += (_, _) => _view.Refresh();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // On Windows a window may open a few pixels off when the target monitor's scale differs
        // from the one it was created on; put it back exactly.
        if (Position != _position) Position = _position;
    }

    /// <summary>This monitor's rectangle in the captured image's desktop pixels.</summary>
    public PixelPoint DesktopOrigin => _view.Origin;

    public void TakeFocus()
    {
        ForegroundHelper.ForceActivate(this);
        _view.Focus();
    }

    private void Move(Point local)
    {
        var (x, y) = _view.ToDesktop(local);
        if (_spaceHeld && _session.DragStart is not null)
        {
            _session.ShiftDragStart(x - _last.X, y - _last.Y);
        }
        _last = (x, y);
        _session.MoveCursor(x, y);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_view);
        Move(point.Position);
        if (point.Properties.IsRightButtonPressed)
        {
            if (_session.DragStart is not null) _session.CancelDrag();
            else _session.Cancel();
            return;
        }
        if (point.Properties.IsLeftButtonPressed)
        {
            // Keeps receiving moves when the drag leaves this monitor for another.
            e.Pointer.Capture(_view);
            _session.BeginDrag();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (_session.DragStart is not null) _session.CancelDrag();
                else _session.Cancel();
                break;
            case Key.Enter:
                if (_session.HoverWindow is not null) _session.ClickAtCursor();
                else _session.FinishScreen();
                break;
            case Key.A when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _session.FinishAllScreens();
                break;
            case Key.C:
                _session.PickColor();
                break;
            case Key.Space:
                _spaceHeld = true;
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                // Nudges the magnifier one pixel (ten with Shift) for exact reading.
                var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
                var dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                var dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                _session.MoveCursor(_session.CursorX + dx, _session.CursorY + dy);
                break;
            default:
                base.OnKeyDown(e);
                return;
        }
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space) _spaceHeld = false;
        base.OnKeyUp(e);
    }
}
