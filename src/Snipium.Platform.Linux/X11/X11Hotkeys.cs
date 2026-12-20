using System.Collections.Concurrent;
using Snipium.Core.Hotkeys;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.Native;

namespace Snipium.Platform.Linux.X11;

/// <summary>
/// Global hotkeys on X11 through passive key grabs (<c>XGrabKey</c> on the root window). A grab
/// delivers the key to us instead of the focused window or the desktop, which is exactly the
/// "swallow PrintScreen" behaviour the contract asks for. If another client (the desktop's own
/// screenshot tool, usually) already holds the grab the server answers BadAccess, which we
/// catch and report as a failed binding.
/// <para>
/// Everything Xlib happens on one dedicated thread with its own connection. That thread blocks
/// in <c>poll()</c> on the X socket and an eventfd; <see cref="Apply"/>, <see cref="Suspended"/>
/// and <see cref="Dispose"/> queue work and write the eventfd to wake it. Without libc's
/// eventfd (non-glibc systems) it falls back to polling the queue every 50 ms.
/// </para>
/// </summary>
internal sealed unsafe class X11Hotkeys : IGlobalHotkeys
{
    private const uint RelevantModifiers = Xlib.ShiftMask | Xlib.ControlMask | Xlib.Mod1Mask | Xlib.Mod4Mask;

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly SemaphoreSlim _fallbackWake = new(0);
    private readonly Thread? _thread;
    private readonly HashSet<uint> _keysDown = [];
    private X11Display? _display;
    private volatile int _eventFd = -1;
    private volatile bool _stopping;
    private bool _suspended;
    private List<HotkeyBinding> _wanted = [];
    private List<Grab> _grabs = [];

    private readonly record struct Grab(HotkeyBinding Binding, int KeyCode, uint Modifiers);

    public X11Hotkeys()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => ThreadMain(ready)) { IsBackground = true, Name = "Snipium X11 hotkeys" };
        _thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(5))) UnavailableReason ??= "The X11 hotkey thread didn't start.";
    }

    public string? UnavailableReason { get; private set; }

    public event EventHandler<CaptureAction>? Pressed;

    public bool Suspended
    {
        get => _suspended;
        set
        {
            if (UnavailableReason is not null) { _suspended = value; return; }
            Run(() =>
            {
                if (_suspended == value) return 0;
                _suspended = value;
                // Release the keys while suspended so the Settings hotkey box can record them.
                if (value) UngrabAll();
                else GrabAll();
                return 0;
            });
        }
    }

    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings)
    {
        var wanted = bindings.Where(b => !b.Hotkey.IsNone).ToList();
        if (UnavailableReason is not null) return wanted;
        return Invoke(() =>
        {
            UngrabAll();
            _wanted = wanted;
            return _suspended ? [] : GrabAll();
        }) ?? wanted;
    }

    /// <summary>Runs <paramref name="work"/> on the hotkey thread and waits for its result;
    /// null if the thread didn't answer in time.</summary>
    private T? Invoke<T>(Func<T> work) where T : class
    {
        if (Environment.CurrentManagedThreadId == _thread?.ManagedThreadId) return work();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        Wake();
        return tcs.Task.Wait(TimeSpan.FromSeconds(5)) ? tcs.Task.Result : null;
    }

    private void Run(Func<int> work) => Invoke<object>(() => work());

    private void Wake()
    {
        if (_eventFd >= 0)
        {
            ulong one = 1;
            LibC.write(_eventFd, &one, sizeof(ulong));
        }
        else
        {
            _fallbackWake.Release();
        }
    }

    private void ThreadMain(ManualResetEventSlim ready)
    {
        try
        {
            _display = X11Display.Open();
            Xlib.XkbSetDetectableAutoRepeat(_display.Handle, 1, out _);
            try { _eventFd = LibC.eventfd(0, LibC.EFD_CLOEXEC | LibC.EFD_NONBLOCK); }
            catch (DllNotFoundException) { _eventFd = -1; }
            catch (EntryPointNotFoundException) { _eventFd = -1; }
        }
        catch (DllNotFoundException ex) { UnavailableReason = $"The X11 libraries aren't installed ({ex.Message})."; }
        catch (InvalidOperationException ex) { UnavailableReason = ex.Message; }
        finally { ready.Set(); }
        if (_display is null) return;

        var display = _display.Handle;
        var xfd = Xlib.XConnectionNumber(display);
        XEvent ev;
        var fds = stackalloc LibC.PollFd[2];
        try
        {
            while (!_stopping)
            {
                while (_work.TryDequeue(out var work)) work();
                if (_stopping) break;

                while (Xlib.XPending(display) > 0)
                {
                    Xlib.XNextEvent(display, &ev);
                    HandleEvent(ev);
                }

                if (_eventFd >= 0)
                {
                    fds[0] = new LibC.PollFd { fd = xfd, events = LibC.POLLIN };
                    fds[1] = new LibC.PollFd { fd = _eventFd, events = LibC.POLLIN };
                    LibC.poll(fds, 2, -1);
                    if ((fds[1].revents & LibC.POLLIN) != 0)
                    {
                        ulong drained;
                        LibC.read(_eventFd, &drained, sizeof(ulong));
                    }
                }
                else
                {
                    _fallbackWake.Wait(50);
                }
            }
        }
        finally
        {
            UngrabAll();
            Xlib.XSync(display, 0);
            var fd = _eventFd;
            _eventFd = -1;
            if (fd >= 0) LibC.close(fd);
            _display.Dispose();
        }
    }

    private void HandleEvent(XEvent ev)
    {
        if (ev.type == Xlib.KeyRelease)
        {
            _keysDown.Remove(ev.keyCode);
            return;
        }
        if (ev.type != Xlib.KeyPress) return;
        // With detectable auto-repeat a held key repeats KeyPress without KeyRelease; one
        // capture per physical press is what people expect.
        if (!_keysDown.Add(ev.keyCode) || _suspended) return;

        var modifiers = ev.keyState & RelevantModifiers;
        foreach (var grab in _grabs)
        {
            if (grab.KeyCode == ev.keyCode && grab.Modifiers == modifiers)
            {
                var action = grab.Binding.Action;
                ThreadPool.QueueUserWorkItem(_ => Pressed?.Invoke(this, action));
                return;
            }
        }
    }

    /// <summary>Grabs every wanted binding; returns those another client already holds or that
    /// have no key on this keyboard.</summary>
    private List<HotkeyBinding> GrabAll()
    {
        var failed = new List<HotkeyBinding>();
        if (_display is null) return failed;
        var dpy = _display.Handle;
        var lockCombos = LockModifierCombinations(dpy);
        X11Errors.Install();
        foreach (var binding in _wanted)
        {
            var keysym = KeyMap.Keysym(binding.Hotkey.Key);
            var keycode = keysym == 0 ? 0 : Xlib.XKeysymToKeycode(dpy, keysym);
            if (keycode == 0)
            {
                failed.Add(binding);
                continue;
            }
            var mods = ToX(binding.Hotkey.Modifiers);
            X11Errors.Reset();
            // Grab once per combination of Caps/Num/Scroll Lock: the server matches modifier
            // state exactly, so without these the hotkey would stop working with NumLock on.
            foreach (var lockMods in lockCombos)
            {
                Xlib.XGrabKey(dpy, keycode, mods | lockMods, _display.Root, 0, Xlib.GrabModeAsync, Xlib.GrabModeAsync);
            }
            if (X11Errors.SyncAndTake(dpy) == Xlib.BadAccess)
            {
                foreach (var lockMods in lockCombos) Xlib.XUngrabKey(dpy, keycode, mods | lockMods, _display.Root);
                X11Errors.SyncAndTake(dpy);
                failed.Add(binding);
                continue;
            }
            _grabs.Add(new Grab(binding, keycode, mods));
        }
        return failed;
    }

    private void UngrabAll()
    {
        if (_display is null || _grabs.Count == 0) return;
        var dpy = _display.Handle;
        var lockCombos = LockModifierCombinations(dpy);
        X11Errors.Install();
        X11Errors.Reset();
        foreach (var grab in _grabs)
        {
            foreach (var lockMods in lockCombos) Xlib.XUngrabKey(dpy, grab.KeyCode, grab.Modifiers | lockMods, _display.Root);
        }
        X11Errors.SyncAndTake(dpy);
        _grabs = [];
        _keysDown.Clear();
    }

    private static uint ToX(HotkeyModifiers m) =>
        (m.HasFlag(HotkeyModifiers.Ctrl) ? Xlib.ControlMask : 0) |
        (m.HasFlag(HotkeyModifiers.Shift) ? Xlib.ShiftMask : 0) |
        (m.HasFlag(HotkeyModifiers.Alt) ? Xlib.Mod1Mask : 0) |
        (m.HasFlag(HotkeyModifiers.Meta) ? Xlib.Mod4Mask : 0);

    /// <summary>
    /// Every subset of {CapsLock, NumLock, ScrollLock}. Which ModN carries NumLock and
    /// ScrollLock depends on the keymap (NumLock is usually Mod2; ScrollLock is often unmapped,
    /// and Mod5 is frequently AltGr), so they're looked up in the modifier mapping.
    /// </summary>
    private static uint[] LockModifierCombinations(nint dpy)
    {
        var numLock = MaskOf(dpy, 0xff7f) ?? Xlib.Mod2Mask;
        var scrollLock = MaskOf(dpy, 0xff14) ?? 0;
        var locks = new[] { Xlib.LockMask, numLock, scrollLock }.Where(m => m != 0).Distinct().ToArray();
        var combos = new List<uint>();
        for (var bits = 0; bits < 1 << locks.Length; bits++)
        {
            uint mask = 0;
            for (var i = 0; i < locks.Length; i++) if ((bits & (1 << i)) != 0) mask |= locks[i];
            combos.Add(mask);
        }
        return [.. combos.Distinct()];
    }

    private static uint? MaskOf(nint dpy, nuint keysym)
    {
        var keycode = Xlib.XKeysymToKeycode(dpy, keysym);
        if (keycode == 0) return null;
        var map = Xlib.XGetModifierMapping(dpy);
        if (map == null) return null;
        try
        {
            for (var mod = 0; mod < 8; mod++)
            {
                for (var k = 0; k < map->max_keypermod; k++)
                {
                    if (map->modifiermap[mod * map->max_keypermod + k] == keycode) return 1u << mod;
                }
            }
            return null;
        }
        finally { Xlib.XFreeModifiermap(map); }
    }

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        if (_thread is { IsAlive: true })
        {
            Wake();
            _thread.Join(TimeSpan.FromSeconds(2));
        }
        // _fallbackWake is deliberately not disposed: if Join timed out the thread may still
        // be waiting on it.
    }
}
