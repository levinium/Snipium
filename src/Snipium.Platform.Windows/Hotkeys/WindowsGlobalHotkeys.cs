using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Hotkeys;
using Snipium.Core.Platform;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows.Hotkeys;

/// <summary>
/// Global hotkeys through a WH_KEYBOARD_LL hook on a dedicated thread with its own message loop.
/// <para>
/// Not RegisterHotKey: on Windows 11 a RegisterHotKey on PrintScreen still lets the key through
/// to the shell, which opens Snipping Tool on top of Snipium's overlay. A low-level hook sits
/// ahead of the shell and can swallow the key, so Snipium works without asking the user to
/// change any Windows setting first. It also lets us take Win combinations the shell reserves.
/// </para>
/// <para>
/// The callback must be quick: if it overruns LowLevelHooksTimeout (about a second) Windows
/// silently removes the hook. So it only does a dictionary lookup and queues the work; the
/// <see cref="Pressed"/> event is raised from the thread pool. A watchdog re-arms the hook
/// periodically in case Windows dropped it anyway.
/// </para>
/// <para>
/// Windows gives the hook no keys at all while a program running as administrator is in front
/// (unless Snipium is too), so for that time the shortcuts are registered with RegisterHotKey
/// instead: see <see cref="RegisteredHotkeys"/>.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsGlobalHotkeys : IGlobalHotkeys
{
    /// <summary>"SNIP": tags the mask keys we inject, so the hook never acts on its own input.</summary>
    private const nuint SentinelExtraInfo = 0x534E4950;

    /// <summary>An unassigned virtual-key code: produces no text and no command, but the shell
    /// still counts it as "another key was pressed while Win was held". AutoHotkey uses the same
    /// key for the same job.</summary>
    private const ushort VK_MASK = 0xE8;

    private const uint WM_REHOOK = User32.WM_APP + 1;

    /// <summary>Look again at which window is in front and which shortcuts are set.</summary>
    private const uint WM_SYNC = User32.WM_APP + 2;

    private readonly HotkeyMatcher _matcher = new();
    private readonly bool _acceptInjected;
    private readonly INPUT[] _maskInput = new INPUT[2];
    private readonly Thread _thread;
    private readonly Timer _watchdog;

    // Held in a field so the GC cannot collect the delegate while Windows holds a pointer to it.
    private User32.HookProc? _callback;
    private User32.WinEventProc? _foregroundChanged;
    private readonly RegisteredHotkeys _registered = new();
    private nint _hook;
    private uint _threadId;
    private long _lastCallbackTicks;
    private int _disposed;

    /// <param name="acceptInjected">Also act on synthesised key events (SendInput from other
    /// programs). Off in the app: remote-control tools and macro utilities inject keys, and the
    /// contract is about the user pressing a key. On for the probe, which can only test by
    /// injecting.</param>
    public WindowsGlobalHotkeys(bool acceptInjected = false)
    {
        _acceptInjected = acceptInjected;
        _matcher.PhysicalModifiers = ReadPhysicalModifiers;

        var down = new INPUT
        {
            type = User32.INPUT_KEYBOARD,
            u = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_MASK, dwExtraInfo = SentinelExtraInfo } },
        };
        _maskInput[0] = down;
        _maskInput[1] = down;
        _maskInput[1].u.ki.dwFlags = User32.KEYEVENTF_KEYUP;

        using var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() => Run(ready))
        {
            IsBackground = true,
            Name = "Snipium keyboard hook",
            // Less chance that scheduling delay under load pushes a callback past the timeout.
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));

        _watchdog = new Timer(_ => Watchdog(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    public string? UnavailableReason => _hook == 0
        ? "Snipium could not install its keyboard hook, so hotkeys won't work. Restarting Snipium usually fixes this."
        : null;

    public event EventHandler<CaptureAction>? Pressed;

    public bool Suspended
    {
        get => _matcher.Suspended;
        set => _matcher.Suspended = value;
    }

    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings)
    {
        var rejected = _matcher.SetBindings(bindings);
        if (_threadId != 0) User32.PostThreadMessage(_threadId, WM_SYNC, 0, 0);
        return rejected;
    }

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = Kernel32.GetCurrentThreadId();
        // Make sure the thread has a message queue before anyone posts to it.
        User32.PeekMessage(out _, 0, 0, 0, 0);
        Install();
        _foregroundChanged = (_, _, hwnd, _, _, _, _) => SyncRegistered(hwnd);
        var foregroundHook = User32.SetWinEventHook(User32.EVENT_SYSTEM_FOREGROUND, User32.EVENT_SYSTEM_FOREGROUND,
            0, _foregroundChanged, 0, 0, User32.WINEVENT_OUTOFCONTEXT);
        ready.Set();

        while (User32.GetMessage(out var msg, 0, 0, 0) > 0)
        {
            // Thread messages have no window, so DispatchMessage would drop them; handle here.
            if (msg.hwnd == 0 && msg.message == WM_REHOOK)
            {
                Reinstall();
                continue;
            }
            if (msg.hwnd == 0 && msg.message == WM_SYNC)
            {
                SyncRegistered(User32.GetForegroundWindow());
                continue;
            }
            if (msg.message == User32.WM_HOTKEY)
            {
                if (!Suspended && _registered.TryGet(msg.wParam, out var action)) QueueRaise(action);
                continue;
            }
            if (msg.message == User32.WM_CLIPBOARDUPDATE)
            {
                if (!Suspended && _registered.IsPrintScreen(msg.hwnd, out var action)) QueueRaise(action);
                continue;
            }
            User32.TranslateMessage(ref msg);
            User32.DispatchMessage(ref msg);
        }

        _registered.Set(null);
        if (foregroundHook != 0) User32.UnhookWinEvent(foregroundHook);
        if (_hook != 0)
        {
            User32.UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
    }

    private void SyncRegistered(nint foreground) =>
        _registered.Set(ElevatedForeground.OutranksUs(foreground) ? _matcher.Bindings : null);

    private void Install()
    {
        _callback = HookCallback;
        _hook = User32.SetWindowsHookEx(User32.WH_KEYBOARD_LL, _callback, Kernel32.GetModuleHandle(null), 0);
        Volatile.Write(ref _lastCallbackTicks, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Installs the replacement before removing the old hook, so there is never a moment with
    /// no hook in which a PrintScreen could reach Snipping Tool. Reinstalling also moves us back
    /// to the front of the hook chain if another program hooked the keyboard after us.
    /// </summary>
    private void Reinstall()
    {
        var previous = _hook;
        var previousCallback = _callback;
        Install();
        if (_hook == 0)
        {
            _hook = previous;
            _callback = previousCallback;
            return;
        }
        if (previous != 0) User32.UnhookWindowsHookEx(previous);
        GC.KeepAlive(previousCallback);
    }

    /// <summary>
    /// Windows removes a hook that once ran too long without telling anyone, and there's no
    /// cheap way to ask whether it's still there. A hook idle for 30 s is re-armed: harmless if
    /// it was fine (microseconds, and there's never a gap), and it bounds how long hotkeys can
    /// stay dead.
    /// </summary>
    private void Watchdog()
    {
        var idle = (Stopwatch.GetTimestamp() - Volatile.Read(ref _lastCallbackTicks)) / (double)Stopwatch.Frequency;
        // In case a change of window was missed; does nothing when all is as it should be.
        if (_threadId != 0) User32.PostThreadMessage(_threadId, WM_SYNC, 0, 0);
        if (idle > 30 && _threadId != 0) User32.PostThreadMessage(_threadId, WM_REHOOK, 0, 0);
    }

    private unsafe nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode != User32.HC_ACTION) return User32.CallNextHookEx(0, nCode, wParam, lParam);
        Volatile.Write(ref _lastCallbackTicks, Stopwatch.GetTimestamp());

        try
        {
            // Read straight from the pointer: Marshal.PtrToStructure allocates.
            var kb = Unsafe.Read<KBDLLHOOKSTRUCT>((void*)lParam);
            if (kb.dwExtraInfo == SentinelExtraInfo) return User32.CallNextHookEx(0, nCode, wParam, lParam);

            var injected = (kb.flags & User32.LLKHF_INJECTED) != 0;
            var message = (uint)wParam;
            var isUp = message is User32.WM_KEYUP or User32.WM_SYSKEYUP;

            // Injected modifiers still update the tracked state (an on-screen keyboard's Alt is
            // a real Alt to the user), but an injected trigger key doesn't fire unless allowed.
            if (injected && !_acceptInjected && HotkeyMatcher.ModifierOf((int)kb.vkCode) == HotkeyModifiers.None)
            {
                return User32.CallNextHookEx(0, nCode, wParam, lParam);
            }

            var decision = _matcher.Process((int)kb.vkCode, isUp, out var fired);

            if ((decision & KeyDecision.InjectMask) != 0)
            {
                User32.SendInput(2, _maskInput, sizeof(INPUT));
            }

            if (fired is { } action)
            {
                // Never raise the event here: a slow handler would get the hook removed.
                QueueRaise(action);
            }

            if ((decision & KeyDecision.Swallow) != 0) return 1;
        }
        catch
        {
            // An exception escaping a hook callback takes the process down; there is nothing
            // useful to do with it here.
        }

        return User32.CallNextHookEx(0, nCode, wParam, lParam);
    }

    private void QueueRaise(CaptureAction action) =>
        ThreadPool.UnsafeQueueUserWorkItem(static state => state.Self.Raise(state.Action),
            (Self: this, Action: action), preferLocal: false);

    private void Raise(CaptureAction action)
    {
        try
        {
            Pressed?.Invoke(this, action);
        }
        catch (Exception ex)
        {
            // An unhandled exception on the thread pool would end the app over a hotkey.
            Trace.TraceError($"Snipium hotkey handler failed: {ex}");
        }
    }

    private static HotkeyModifiers ReadPhysicalModifiers()
    {
        var mods = HotkeyModifiers.None;
        if (IsDown(0x10)) mods |= HotkeyModifiers.Shift;
        if (IsDown(0x11)) mods |= HotkeyModifiers.Ctrl;
        if (IsDown(0x12)) mods |= HotkeyModifiers.Alt;
        if (IsDown(0x5B) || IsDown(0x5C)) mods |= HotkeyModifiers.Meta;
        return mods;

        static bool IsDown(int vk) => (User32.GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _watchdog.Dispose();
        if (_threadId != 0) User32.PostThreadMessage(_threadId, User32.WM_QUIT, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        GC.KeepAlive(_callback);
        GC.KeepAlive(_foregroundChanged);
    }
}
