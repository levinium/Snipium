using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Snipium.Platform.Linux.Native;

namespace Snipium.Platform.Linux.X11;

/// <summary>
/// One connection to the X server, owned by Snipium (never Avalonia's). Xlib connections are
/// not safe to share across threads without care, so each user either owns one outright (the
/// hotkey thread) or takes <see cref="Gate"/> around every use (capture and window listing
/// share one through <see cref="X11Session"/>).
/// </summary>
internal sealed unsafe class X11Display : IDisposable
{
    private readonly Dictionary<string, nuint> _atoms = new(StringComparer.Ordinal);

    private X11Display(nint handle)
    {
        Handle = handle;
        Screen = Xlib.XDefaultScreen(handle);
        Root = Xlib.XRootWindow(handle, Screen);
        X11Errors.Register(handle);
    }

    public nint Handle { get; private set; }
    public int Screen { get; }
    public nuint Root { get; }
    public object Gate { get; } = new();

    public int RootWidth => Xlib.XDisplayWidth(Handle, Screen);
    public int RootHeight => Xlib.XDisplayHeight(Handle, Screen);

    /// <summary>Opens a connection to $DISPLAY. Throws <see cref="DllNotFoundException"/> when
    /// libX11 is missing and <see cref="InvalidOperationException"/> when no X server answers.</summary>
    public static X11Display Open()
    {
        X11Errors.EnsureThreads();
        var handle = Xlib.XOpenDisplay(0);
        if (handle == 0)
        {
            throw new InvalidOperationException(
                $"Couldn't connect to the X server (DISPLAY={Environment.GetEnvironmentVariable("DISPLAY") ?? "not set"}).");
        }
        return new X11Display(handle);
    }

    public nuint Atom(string name)
    {
        if (!_atoms.TryGetValue(name, out var atom))
        {
            atom = Xlib.XInternAtom(Handle, name, 0);
            _atoms[name] = atom;
        }
        return atom;
    }

    public string? AtomName(nuint atom)
    {
        var p = Xlib.XGetAtomName(Handle, atom);
        if (p == 0) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { Xlib.XFree((void*)p); }
    }

    /// <summary>A 32-bit-format property (CARDINAL, WINDOW, ATOM). Xlib hands these back as C
    /// longs, i.e. 8 bytes each on 64-bit, with the value in the low 32 bits.</summary>
    public nuint[]? GetLongs(nuint window, string property, nuint type)
    {
        if (!GetRaw(window, property, type, out var format, out var count, out var data)) return null;
        try
        {
            if (format != 32) return null;
            var result = new nuint[(int)count];
            var src = (nuint*)data;
            for (var i = 0; i < result.Length; i++) result[i] = src[i] & 0xFFFFFFFF;
            return result;
        }
        finally { Xlib.XFree((void*)data); }
    }

    /// <summary>An 8-bit-format property (STRING, UTF8_STRING) decoded as text.</summary>
    public string? GetText(nuint window, string property, nuint type, Encoding encoding)
    {
        if (!GetRaw(window, property, type, out var format, out var count, out var data)) return null;
        try
        {
            if (format != 8) return null;
            var text = encoding.GetString((byte*)data, (int)count);
            var nul = text.IndexOf('\0');
            return nul >= 0 ? text[..nul] : text;
        }
        finally { Xlib.XFree((void*)data); }
    }

    private bool GetRaw(nuint window, string property, nuint type, out int format, out nuint count, out nint data)
    {
        // long_length is in 32-bit units; 1M is far more than any property we read.
        var status = Xlib.XGetWindowProperty(Handle, window, Atom(property), 0, 1 << 20, 0, type,
            out var actualType, out format, out count, out _, out data);
        if (status != Xlib.Success || data == 0)
        {
            data = 0;
            return false;
        }
        if (actualType == 0 || count == 0)
        {
            Xlib.XFree((void*)data);
            data = 0;
            return false;
        }
        return true;
    }

    public void Dispose()
    {
        var h = Handle;
        if (h == 0) return;
        Handle = 0;
        X11Errors.Unregister(h);
        Xlib.XCloseDisplay(h);
    }
}

/// <summary>
/// Catches X protocol errors (BadAccess when another program already grabbed a hotkey,
/// BadWindow when a window closes while we read it) on Snipium's own connections instead of
/// letting Xlib's default handler print and <c>exit()</c> the process. The error handler is
/// process-wide, so errors on any other connection (Avalonia's) are passed on to whatever
/// handler was installed before ours, keeping Avalonia's behaviour unchanged.
/// </summary>
internal static unsafe class X11Errors
{
    private static readonly object InitGate = new();
    private static readonly ConcurrentDictionary<nint, byte> OurDisplays = new();
    private static bool _threadsInitialised;
    private static nint _previous;

    /// <summary>Xlib delivers an error on the thread that reads the reply, so a per-thread slot
    /// is enough: each of our displays is only used by one thread at a time.</summary>
    [ThreadStatic] private static byte t_lastError;

    /// <summary>XInitThreads must run before any other Xlib call in the process. Avalonia calls
    /// it itself at start-up; calling it again is harmless.</summary>
    public static void EnsureThreads()
    {
        lock (InitGate)
        {
            if (_threadsInitialised) return;
            Xlib.XInitThreads();
            _threadsInitialised = true;
        }
    }

    public static void Register(nint display)
    {
        OurDisplays[display] = 0;
        Install();
    }

    public static void Unregister(nint display) => OurDisplays.TryRemove(display, out _);

    /// <summary>(Re)installs our handler, chaining to whatever is there if it isn't ours. Called
    /// before every operation whose errors matter, because Avalonia may install its own handler
    /// after we did.</summary>
    public static void Install()
    {
        lock (InitGate)
        {
            var ours = (nint)(delegate* unmanaged<nint, XErrorEvent*, int>)&OnError;
            var previous = Xlib.XSetErrorHandler(ours);
            if (previous != ours && previous != 0) _previous = previous;
        }
    }

    /// <summary>Clears this thread's recorded error before a checked operation.</summary>
    public static void Reset() => t_lastError = 0;

    /// <summary>Round-trips to the server so every error from earlier requests has arrived, then
    /// returns (and clears) the first one recorded on this thread; 0 if none.</summary>
    public static byte SyncAndTake(nint display)
    {
        Xlib.XSync(display, 0);
        var code = t_lastError;
        t_lastError = 0;
        return code;
    }

    [UnmanagedCallersOnly]
    private static int OnError(nint display, XErrorEvent* error)
    {
        if (OurDisplays.ContainsKey(display))
        {
            if (t_lastError == 0) t_lastError = error->error_code;
            return 0;
        }
        var previous = _previous;
        return previous != 0 ? ((delegate* unmanaged<nint, XErrorEvent*, int>)previous)(display, error) : 0;
    }
}

/// <summary>
/// The connection shared by capture, cursor position and window listing. Opened on first use;
/// if that fails (no libX11, no server) the reason is kept for UnavailableReason and every call
/// fails fast instead of crashing.
/// </summary>
internal sealed class X11Session : IDisposable
{
    private readonly Lazy<X11Display?> _display;

    public X11Session()
    {
        _display = new Lazy<X11Display?>(() =>
        {
            try { return X11Display.Open(); }
            catch (DllNotFoundException ex) { Error = $"The X11 libraries aren't installed ({ex.Message})."; }
            catch (EntryPointNotFoundException ex) { Error = $"The X11 libraries are too old ({ex.Message})."; }
            catch (InvalidOperationException ex) { Error = ex.Message; }
            return null;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string? Error { get; private set; }

    /// <summary>Opens the connection if needed; null when X11 can't be used (see <see cref="Error"/>).</summary>
    public X11Display? Display => _display.Value;

    /// <summary>Runs <paramref name="work"/> with the connection locked, our error handler
    /// installed and this thread's error slot cleared. Pending errors are flushed at the end so
    /// they can't leak into the next caller.</summary>
    public T Use<T>(Func<X11Display, T> work)
    {
        var display = Display ?? throw new InvalidOperationException(Error ?? "X11 isn't available.");
        lock (display.Gate)
        {
            X11Errors.Install();
            X11Errors.Reset();
            try { return work(display); }
            finally { X11Errors.SyncAndTake(display.Handle); }
        }
    }

    public void Dispose()
    {
        if (_display.IsValueCreated) _display.Value?.Dispose();
    }
}
