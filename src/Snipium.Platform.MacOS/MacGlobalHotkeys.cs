using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Hotkeys;
using Snipium.Core.Platform;
using Snipium.Platform.MacOS.Native;

namespace Snipium.Platform.MacOS;

/// <summary>
/// System-wide hotkeys through Carbon's RegisterEventHotKey, which needs no Accessibility or
/// Input Monitoring permission and swallows the key combination so the front app doesn't also
/// get it.
/// <para>
/// <b>Threading requirement:</b> <see cref="Apply"/>, setting <see cref="Suspended"/> and
/// <see cref="Dispose"/> must be called on the main thread. Carbon delivers hotkey events to the
/// application event target through the main run loop, which on macOS Avalonia runs inside
/// NSApplication on the main thread — so Avalonia's UI thread is the right one. Calling from
/// another thread registers hotkeys that may never fire. <see cref="Pressed"/> is raised on a
/// thread-pool thread.
/// </para>
/// <para>
/// Keys: Macs have no Print Screen key. Apple keyboards have F13 where PC keyboards have Print
/// Screen, and macOS reports a PC keyboard's Print Screen as F13, so PrintScreen maps to
/// kVK_F13; likewise Scroll Lock → F14, Pause → F15 and Insert → Help, which is how macOS
/// labels those PC keys. F21–F24 don't exist on macOS and are reported as not registered.
/// macOS 15 also rejects hotkeys whose only modifiers are Option and/or Shift; those come back
/// from <see cref="Apply"/> as not registered, like a combination taken by another app.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacGlobalHotkeys : IGlobalHotkeys
{
    /// <summary>'Snip': tags our hotkey ids so events from other registrations are ignored.</summary>
    private static readonly uint Signature = Carbon.FourCC("Snip");

    private readonly object _gate = new();
    private readonly List<(HotkeyBinding Binding, uint KeyCode, uint Modifiers)> _wanted = [];
    private readonly List<nint> _registered = [];
    private readonly Dictionary<uint, CaptureAction> _actions = [];
    private GCHandle _self;
    private nint _handler;
    private uint _nextId;
    private bool _suspended;
    private bool _disposed;

    /// <summary>Always null: Carbon hotkeys need no permission.</summary>
    public string? UnavailableReason => null;

    public event EventHandler<CaptureAction>? Pressed;

    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            UnregisterAll();
            _wanted.Clear();
            var failed = new List<HotkeyBinding>();
            foreach (var binding in bindings)
            {
                if (binding.Hotkey.IsNone) continue;
                if (KeyCode(binding.Hotkey.Key) is { } code)
                {
                    _wanted.Add((binding, code, Modifiers(binding.Hotkey.Modifiers)));
                }
                else
                {
                    failed.Add(binding);
                }
            }
            // While suspended nothing is registered, so taken combinations can't be detected yet;
            // they will simply stay inactive when Suspended goes back to false.
            if (!_suspended) failed.AddRange(RegisterAll());
            return failed;
        }
    }

    /// <summary>True unregisters every hotkey, so the keys reach Snipium's own Settings window
    /// while it records a new combination (merely ignoring events would still swallow them);
    /// false registers them again.</summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            lock (_gate)
            {
                if (_disposed || _suspended == value) return;
                _suspended = value;
                if (value) UnregisterAll();
                else RegisterAll();
            }
        }
    }

    private List<HotkeyBinding> RegisterAll()
    {
        var failed = new List<HotkeyBinding>();
        if (_wanted.Count == 0) return failed;
        var target = Carbon.GetApplicationEventTarget();
        if (!EnsureHandler(target))
        {
            failed.AddRange(_wanted.Select(w => w.Binding));
            return failed;
        }
        foreach (var (binding, keyCode, modifiers) in _wanted)
        {
            var id = ++_nextId;
            var status = Carbon.RegisterEventHotKey(
                keyCode, modifiers, new EventHotKeyID { Signature = Signature, Id = id }, target, 0, out var hotKeyRef);
            if (status == Carbon.noErr && hotKeyRef != 0)
            {
                _registered.Add(hotKeyRef);
                _actions[id] = binding.Action;
            }
            else
            {
                // eventHotKeyExistsErr (-9878): taken by another app or a duplicate in this list;
                // eventHotKeyInvalidErr (-9879) and others: the system won't allow this combination.
                failed.Add(binding);
            }
        }
        return failed;
    }

    private void UnregisterAll()
    {
        foreach (var hotKeyRef in _registered) Carbon.UnregisterEventHotKey(hotKeyRef);
        _registered.Clear();
        _actions.Clear();
    }

    /// <summary>Installs the kEventHotKeyPressed handler once, on the first registration (which
    /// happens on the main thread, unlike construction).</summary>
    private unsafe bool EnsureHandler(nint target)
    {
        if (_handler != 0) return true;
        if (!_self.IsAllocated) _self = GCHandle.Alloc(this, GCHandleType.Weak);
        var spec = new EventTypeSpec { EventClass = Carbon.kEventClassKeyboard, EventKind = Carbon.kEventHotKeyPressed };
        var status = Carbon.InstallEventHandler(target, &OnHotKeyEvent, 1, &spec, GCHandle.ToIntPtr(_self), out var handler);
        if (status != Carbon.noErr) return false;
        _handler = handler;
        return true;
    }

    /// <summary>Called by Carbon on the main thread. Does nothing but look up the action and hand
    /// it to the thread pool, so the UI thread is never blocked by subscribers.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int OnHotKeyEvent(nint handlerCallRef, nint carbonEvent, nint userData)
    {
        try
        {
            EventHotKeyID hotKey;
            var status = Carbon.GetEventParameter(
                carbonEvent, Carbon.kEventParamDirectObject, Carbon.typeEventHotKeyID,
                null, (nuint)sizeof(EventHotKeyID), null, &hotKey);
            if (status != Carbon.noErr || hotKey.Signature != Signature) return Carbon.eventNotHandledErr;
            if (userData == 0 || GCHandle.FromIntPtr(userData).Target is not MacGlobalHotkeys self) return Carbon.eventNotHandledErr;
            return self.OnPressed(hotKey.Id) ? Carbon.noErr : Carbon.eventNotHandledErr;
        }
        catch
        {
            // Never let an exception unwind into Carbon.
            return Carbon.eventNotHandledErr;
        }
    }

    private bool OnPressed(uint id)
    {
        CaptureAction action;
        lock (_gate)
        {
            if (_suspended || !_actions.TryGetValue(id, out action)) return false;
        }
        ThreadPool.QueueUserWorkItem(_ => Pressed?.Invoke(this, action));
        return true;
    }

    /// <summary>Snipium modifiers to Carbon's modifier mask.</summary>
    internal static uint Modifiers(HotkeyModifiers modifiers)
    {
        uint mask = 0;
        if (modifiers.HasFlag(HotkeyModifiers.Ctrl)) mask |= Carbon.controlKey;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) mask |= Carbon.optionKey;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) mask |= Carbon.shiftKey;
        if (modifiers.HasFlag(HotkeyModifiers.Meta)) mask |= Carbon.cmdKey;
        return mask;
    }

    /// <summary>Snipium keys to macOS virtual key codes (kVK_* in HIToolbox/Events.h). These are
    /// positions on an ANSI layout, so letters follow the key's place, not the active layout —
    /// the same as every other Mac hotkey registration.</summary>
    internal static uint? KeyCode(HotkeyKey key) => key switch
    {
        HotkeyKey.PrintScreen => 0x69, // kVK_F13
        HotkeyKey.A => 0x00, HotkeyKey.S => 0x01, HotkeyKey.D => 0x02, HotkeyKey.F => 0x03,
        HotkeyKey.H => 0x04, HotkeyKey.G => 0x05, HotkeyKey.Z => 0x06, HotkeyKey.X => 0x07,
        HotkeyKey.C => 0x08, HotkeyKey.V => 0x09, HotkeyKey.B => 0x0B, HotkeyKey.Q => 0x0C,
        HotkeyKey.W => 0x0D, HotkeyKey.E => 0x0E, HotkeyKey.R => 0x0F, HotkeyKey.Y => 0x10,
        HotkeyKey.T => 0x11, HotkeyKey.O => 0x1F, HotkeyKey.U => 0x20, HotkeyKey.I => 0x22,
        HotkeyKey.P => 0x23, HotkeyKey.L => 0x25, HotkeyKey.J => 0x26, HotkeyKey.K => 0x28,
        HotkeyKey.N => 0x2D, HotkeyKey.M => 0x2E,
        HotkeyKey.D1 => 0x12, HotkeyKey.D2 => 0x13, HotkeyKey.D3 => 0x14, HotkeyKey.D4 => 0x15,
        HotkeyKey.D6 => 0x16, HotkeyKey.D5 => 0x17, HotkeyKey.D9 => 0x19, HotkeyKey.D7 => 0x1A,
        HotkeyKey.D8 => 0x1C, HotkeyKey.D0 => 0x1D,
        HotkeyKey.F1 => 0x7A, HotkeyKey.F2 => 0x78, HotkeyKey.F3 => 0x63, HotkeyKey.F4 => 0x76,
        HotkeyKey.F5 => 0x60, HotkeyKey.F6 => 0x61, HotkeyKey.F7 => 0x62, HotkeyKey.F8 => 0x64,
        HotkeyKey.F9 => 0x65, HotkeyKey.F10 => 0x6D, HotkeyKey.F11 => 0x67, HotkeyKey.F12 => 0x6F,
        HotkeyKey.F13 => 0x69, HotkeyKey.F14 => 0x6B, HotkeyKey.F15 => 0x71, HotkeyKey.F16 => 0x6A,
        HotkeyKey.F17 => 0x40, HotkeyKey.F18 => 0x4F, HotkeyKey.F19 => 0x50, HotkeyKey.F20 => 0x5A,
        HotkeyKey.Insert => 0x72, // kVK_Help
        HotkeyKey.ScrollLock => 0x6B, // kVK_F14
        HotkeyKey.Pause => 0x71, // kVK_F15
        _ => null,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            UnregisterAll();
            _wanted.Clear();
            if (_handler != 0)
            {
                Carbon.RemoveEventHandler(_handler);
                _handler = 0;
            }
            if (_self.IsAllocated) _self.Free();
        }
    }
}
