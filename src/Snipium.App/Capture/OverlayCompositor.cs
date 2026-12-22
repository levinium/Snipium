using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Snipium.Core.Settings;
using Snipium.Platform.Windows;
using PixelRect = Snipium.Core.Imaging.PixelRect;

namespace Snipium.App.Capture;

/// <summary>
/// Shows the overlay through the Windows compositor instead of Avalonia. Avalonia hands Windows a
/// whole new picture of a window for any change in it, which on several 4K monitors is far too
/// slow to follow a mouse. Here each monitor's frozen desktop is handed over once; after that the
/// lines, lens and tags are small pictures that are moved, and a selection is the undimmed
/// desktop with a different clip. The Avalonia windows underneath still take all the input.
/// <para>The small pictures are drawn by <see cref="OverlayView"/>, the same code that draws the
/// whole overlay where this isn't available.</para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class OverlayCompositor : IDisposable
{
    private readonly WindowsComposition _composition = new();
    private readonly OverlaySession _session;
    private readonly AppSettings _settings;
    private readonly List<Monitor> _monitors = [];
    private readonly WindowsComposition.Surface _veil;
    private readonly WindowsComposition.Surface _ring;
    private readonly WindowsComposition.Surface _outline;
    private readonly WindowsComposition.Surface _accent;
    private readonly FrameClock _clock = new();
    private readonly TimeSpan _refresh = FrameClock.RefreshPeriod();
    private readonly Func<(int X, int Y)?>? _pointer;
    private (int X, int Y)? _lastPointer;
    /// <summary>What frames take to draw, averaged so that one slow frame doesn't hurry the next ones.</summary>
    private TimeSpan _cost = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan LeastSpare = TimeSpan.FromMilliseconds(5);
    /// <summary>How far ahead of the refresh a frame has to be ready. Grows when frames come too
    /// late for theirs, then slowly shrinks again.</summary>
    private TimeSpan _spare = LeastSpare;
    private long _taken;
    private long _started;
    private Task _following = Task.CompletedTask;
    private Task _waiting = Task.CompletedTask;
    private bool _stale;
    private bool _stopped;

    public OverlayCompositor(OverlaySession session, AppSettings settings, Func<(int X, int Y)?>? pointer = null)
    {
        _session = session;
        _settings = settings;
        _pointer = pointer;
        _lastPointer = pointer?.Invoke();
        try
        {
            var (ring, outline, accent) = OverlayView.LineColours(settings);
            _veil = Solid(OverlayView.VeilColour);
            _ring = Solid(ring);
            _outline = Solid(outline);
            _accent = Solid(accent);
        }
        catch
        {
            _composition.Dispose();
            throw;
        }
    }

    /// <summary>Something went wrong with the graphics card; the overlay has to be drawn the
    /// ordinary way from here on.</summary>
    public event Action<Exception>? Failed;

    /// <summary>For the frame-time check in tools: how old the pointer's position was when
    /// Windows took each frame up.</summary>
    internal event Action<TimeSpan>? Taken;

    /// <summary>Completes when Windows has taken up everything that changed so far.</summary>
    internal Task Shown => _following;

    public void Add(nint hwnd, OverlayView view, PixelRect area) => _monitors.Add(new Monitor(this, hwnd, view, area));

    /// <summary>Sends the first frame and follows the session from then on.</summary>
    public void Start()
    {
        Present();
        _session.Changed += OnChanged;
        _following = FollowAsync(sent: true);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        _stale = true;
        if (!_stopped && _following.IsCompleted) _following = FollowAsync(sent: false);
    }

    /// <summary>
    /// One frame per refresh for as long as things change, each started as late as it can be. A
    /// frame sent straight after the last one waits nearly a whole refresh for Windows to take it
    /// up, and the lines trail the hand by that much; sent just before, they show where the
    /// pointer is now.
    /// </summary>
    private async Task FollowAsync(bool sent)
    {
        try
        {
            while (sent || _stale)
            {
                if (!sent)
                {
                    var start = NextStart();
                    await (_waiting = Task.Run(() => _clock.WaitUntil(start)));
                    if (_stopped) return;
                    Present();
                }
                sent = false;
                await (_waiting = Task.Run(_composition.WaitForCommit));
                if (_stopped) return;
                _taken = Stopwatch.GetTimestamp();
                var age = Stopwatch.GetElapsedTime(_started, _taken);
                var late = age > _cost + _spare + _refresh / 2;
                _spare = late ? _spare + TimeSpan.FromMilliseconds(1) : _spare - TimeSpan.FromMilliseconds(0.01);
                _spare = _spare < LeastSpare ? LeastSpare : _spare > _refresh ? _refresh : _spare;
                Taken?.Invoke(age);
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>When to start the next frame, counting refreshes from the last one Windows took.
    /// Already past, so at once, when drawing takes about as long as a refresh.</summary>
    private long NextStart()
    {
        var now = Stopwatch.GetTimestamp();
        var since = Stopwatch.GetElapsedTime(_taken, now);
        // The count drifts, so after a rest the first frame goes out at once.
        if (since > TimeSpan.FromSeconds(1)) return now;
        var next = (Math.Floor(since / _refresh) + 1) * _refresh;
        return _taken + (long)((next - _cost - _spare).TotalSeconds * Stopwatch.Frequency);
    }

    private void Present()
    {
        _started = Stopwatch.GetTimestamp();
        FollowPointer();
        _stale = false;
        foreach (var m in _monitors) m.Update();
        _composition.Commit();
        var took = Stopwatch.GetElapsedTime(_started);
        _cost += (took - _cost) * 0.1;
    }

    /// <summary>Takes the pointer from Windows itself: the last move Avalonia passed on may have
    /// been waiting its turn for a while.</summary>
    private void FollowPointer()
    {
        if (_pointer?.Invoke() is not { } at) return;
        // The arrow keys' position holds until the pointer really moves.
        if (at == _lastPointer && _session.IsNudged) return;
        _lastPointer = at;
        _session.MoveCursor(at.X, at.Y);
    }

    private void Fail(Exception error)
    {
        if (_stopped) return;
        Dispose();
        Failed?.Invoke(error);
    }

    public void Dispose()
    {
        if (_stopped) return;
        _stopped = true;
        _session.Changed -= OnChanged;
        try
        {
            // At most a frame. If Windows never answers, leaking beats pulling the device away.
            if (!_waiting.Wait(500)) return;
        }
        catch (AggregateException)
        {
            // The device is gone; it can still be released.
        }
        _composition.Dispose();
        _clock.Dispose();
    }

    private WindowsComposition.Surface Solid(Color c)
    {
        var surface = _composition.CreateSurface(1, 1, opaque: false);
        surface.Write([(byte)(c.B * c.A / 255), (byte)(c.G * c.A / 255), (byte)(c.R * c.A / 255), c.A], 4);
        return surface;
    }

    /// <summary>One monitor's sprites, back to front.</summary>
    private sealed class Monitor
    {
        private readonly OverlayCompositor _owner;
        private readonly OverlayView _view;
        private readonly PixelRect _area;
        private readonly WindowsComposition.Surface _desktop;
        private readonly WindowsComposition.Sprite _bright;
        private readonly WindowsComposition.Sprite[] _border;
        private readonly Picture _pill;
        private readonly WindowsComposition.Sprite[] _outlines;
        private readonly WindowsComposition.Sprite[] _lines;
        private readonly Picture _hints;
        private readonly Picture _tagX;
        private readonly Picture _tagY;
        private readonly Picture _lens;
        private object? _shownHighlight;
        private bool? _shownHints;

        public Monitor(OverlayCompositor owner, nint hwnd, OverlayView view, PixelRect area)
        {
            _owner = owner;
            _view = view;
            _area = area;
            var root = owner._composition.AddWindow(hwnd);
            var image = owner._session.Snapshot.Image;
            var snap = owner._session.Snapshot.Bounds;
            _desktop = owner._composition.CreateSurface(area.Width, area.Height, opaque: true);
            _desktop.Write(image.Pixels.AsSpan(((area.Y - snap.Y) * image.Width + (area.X - snap.X)) * 4), image.Stride);

            root.AddChild().Show(_desktop);
            var veil = root.AddChild();
            veil.Show(owner._veil);
            veil.Fill(new PixelRect(0, 0, area.Width, area.Height));
            _bright = root.AddChild();
            _border = Four(root);
            _pill = new Picture(owner, root);
            // The four arms, then the mark in the middle.
            _outlines = [.. Four(root), root.AddChild()];
            _lines = [.. Four(root), root.AddChild()];
            _hints = new Picture(owner, root);
            _tagX = new Picture(owner, root);
            _tagY = new Picture(owner, root);
            _lens = new Picture(owner, root);
        }

        private static WindowsComposition.Sprite[] Four(WindowsComposition.Sprite root) =>
            [root.AddChild(), root.AddChild(), root.AddChild(), root.AddChild()];

        public void Update()
        {
            UpdateHighlight();
            UpdateCrosshair();
            var hints = _view.ShowsHints;
            if (hints != _shownHints)
            {
                _shownHints = hints;
                _hints.Draw(_view, _view.LayOutHints());
            }
            _tagX.Draw(_view, _view.LayOutPositionTag(horizontal: true));
            _tagY.Draw(_view, _view.LayOutPositionTag(horizontal: false));
            _lens.Draw(_view, _view.LayOutMagnifier());
        }

        private void UpdateHighlight()
        {
            var highlight = _view.Highlight();
            if (highlight.Equals(_shownHighlight)) return;
            _shownHighlight = highlight;
            var whole = _owner._session.Selection ?? _owner._session.HoverWindow?.Bounds ?? default;
            var r = whole.Offset(-_area.X, -_area.Y);
            var seen = r.Intersect(new PixelRect(0, 0, _area.Width, _area.Height));
            if (highlight.Area is null || seen.IsEmpty)
            {
                _bright.Show(null);
                foreach (var b in _border) b.Show(null);
            }
            else
            {
                _bright.Show(_desktop);
                _bright.Clip(seen);
                var t = Math.Max(1, (int)Math.Round(1.5 * _view.Scale));
                Put(_border[0], _owner._accent, new PixelRect(r.X, r.Y, r.Width, t));
                Put(_border[1], _owner._accent, new PixelRect(r.X, r.Bottom - t, r.Width, t));
                Put(_border[2], _owner._accent, new PixelRect(r.X, r.Y + t, t, r.Height - 2 * t));
                Put(_border[3], _owner._accent, new PixelRect(r.Right - t, r.Y + t, t, r.Height - 2 * t));
            }
            _pill.Draw(_view, _view.LayOutPill());
        }

        /// <summary>The four arms; they run over every monitor level with the pointer.</summary>
        private void UpdateCrosshair()
        {
            var shown = _owner._session.HasCursor && _owner._settings.Crosshair != CrosshairStyle.Off;
            var (centre, gap, reach) = _view.LayOutCrosshair();
            var scale = _view.Scale;
            // Whole pixels, so the lines are as crisp at 150% as at 100%.
            var line = Math.Max(1, (int)scale);
            var side = Math.Max(1, (int)Math.Round(scale, MidpointRounding.AwayFromZero));
            // Halves always go the same way, or the lines would shake as the pointer moves.
            static int Pixel(double at) => (int)Math.Floor(at + 0.25);
            void Arm(int i, double from, double to, bool horizontal)
            {
                var a = Pixel(from * scale);
                var length = Pixel(to * scale) - a;
                PixelRect Strip(int thickness)
                {
                    var across = Pixel((horizontal ? centre.Y : centre.X) * scale - line / 2.0) - (thickness - line) / 2;
                    return !shown ? default : horizontal ? new PixelRect(a, across, length, thickness) : new PixelRect(across, a, thickness, length);
                }
                Put(_outlines[i], _owner._outline, Strip(line + 2 * side));
                Put(_lines[i], _owner._ring, Strip(line));
            }
            PixelRect Middle(int size)
            {
                int From(double at) => Pixel(at * scale - line / 2.0) - (size - line) / 2;
                return _view.MarksCentre ? new PixelRect(From(centre.X), From(centre.Y), size, size) : default;
            }
            Put(_outlines[4], _owner._outline, Middle(line + 2 * side));
            Put(_lines[4], _owner._ring, Middle(line));
            Arm(0, Math.Max(0, centre.X - reach), centre.X - gap, true);
            Arm(1, centre.X + gap, Math.Min(_area.Width / scale, centre.X + reach), true);
            Arm(2, Math.Max(0, centre.Y - reach), centre.Y - gap, false);
            Arm(3, centre.Y + gap, Math.Min(_area.Height / scale, centre.Y + reach), false);
        }

        private void Put(WindowsComposition.Sprite sprite, WindowsComposition.Surface colour, PixelRect r)
        {
            var seen = r.Width <= 0 || r.Height <= 0 ? default : r.Intersect(new PixelRect(0, 0, _area.Width, _area.Height));
            if (seen.IsEmpty)
            {
                sprite.Show(null);
                return;
            }
            sprite.Show(colour);
            sprite.Fill(seen);
        }
    }

    /// <summary>A small piece OverlayView draws: redrawn when it changes, moved with the pointer.</summary>
    private sealed class Picture(OverlayCompositor owner, WindowsComposition.Sprite root)
    {
        private readonly WindowsComposition.Sprite _sprite = root.AddChild();
        private WindowsComposition.Surface? _surface;
        private RenderTargetBitmap? _bitmap;
        private byte[] _pixels = [];

        public unsafe void Draw(OverlayView view, OverlayView.Piece? piece)
        {
            if (piece is not { } p)
            {
                _sprite.Show(null);
                return;
            }
            var scale = view.Scale;
            var x = (int)Math.Floor(p.Area.X * scale);
            var y = (int)Math.Floor(p.Area.Y * scale);
            // In steps, so a label getting a digit longer doesn't need a new surface each time.
            var width = ((int)Math.Ceiling(p.Area.Right * scale) - x + 31) / 32 * 32;
            var height = ((int)Math.Ceiling(p.Area.Bottom * scale) - y + 31) / 32 * 32;
            if (_surface is null || _surface.Width < width || _surface.Height < height)
            {
                width = Math.Max(width, _surface?.Width ?? 0);
                height = Math.Max(height, _surface?.Height ?? 0);
                _sprite.Show(null);
                _surface?.Dispose();
                _bitmap?.Dispose();
                _surface = owner._composition.CreateSurface(width, height, opaque: false);
                _bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96 * scale, 96 * scale));
                _pixels = new byte[width * height * 4];
            }
            p.DrawInto(_bitmap!, x, y, scale);
            fixed (byte* dst = _pixels)
            {
                _bitmap!.CopyPixels(new Avalonia.PixelRect(0, 0, _surface.Width, _surface.Height), (nint)dst, _pixels.Length, _surface.Width * 4);
            }
            _surface.Write(_pixels, _surface.Width * 4);
            _sprite.Show(_surface);
            _sprite.MoveTo(x, y);
        }
    }
}
