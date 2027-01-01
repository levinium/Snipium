using Snipium.Core.Hotkeys;

namespace Snipium.Platform.Windows.Hotkeys;

/// <summary>What the hook should do with one key event.</summary>
[Flags]
internal enum KeyDecision
{
    PassThrough = 0,

    /// <summary>Return 1 from the hook so no one else (Snipping Tool, the focused app) sees the key.</summary>
    Swallow = 1,

    /// <summary>
    /// Press and release a key that means nothing while Win or Alt is still held. The shell
    /// opens Start when it sees Win go down and up with no other key between, and apps focus
    /// their menu bar on a lone Alt; the trigger key was swallowed, so without a stand-in they
    /// would see exactly that.
    /// </summary>
    InjectMask = 2,
}

/// <summary>
/// The pure part of the keyboard hook: given key events, decides which to swallow and which
/// binding fired. No Win32 here beyond virtual-key numbers, so it can be tested by feeding it
/// events.
/// <para>
/// Modifiers are tracked from the events themselves, because inside a low-level hook the
/// keyboard state for the current event isn't updated yet and other hooks can change what the
/// rest of the system sees. A missed key-up (Win+L: the lock screen takes it) would otherwise
/// leave a modifier "stuck", so <see cref="PhysicalModifiers"/> is consulted to drop any
/// tracked modifier the hardware says is not down.
/// </para>
/// </summary>
internal sealed class HotkeyMatcher
{
    internal const int VK_CANCEL = 0x03; // Ctrl+Pause arrives as this (Break).
    internal const int VK_PAUSE = 0x13;
    internal const int VK_SNAPSHOT = 0x2C;
    internal const int VK_LWIN = 0x5B;
    internal const int VK_RWIN = 0x5C;
    internal const int VK_LSHIFT = 0xA0;
    internal const int VK_RSHIFT = 0xA1;
    internal const int VK_LCONTROL = 0xA2;
    internal const int VK_RCONTROL = 0xA3;
    internal const int VK_LMENU = 0xA4;
    internal const int VK_RMENU = 0xA5;

    // The generic codes; low-level hooks normally report the left/right ones above, but
    // injected input may use these.
    internal const int VK_SHIFT = 0x10;
    internal const int VK_CONTROL = 0x11;
    internal const int VK_MENU = 0x12;

    /// <summary>Bindings keyed by (virtual key, exact modifiers). Replaced whole by
    /// <see cref="SetBindings"/>, so the hook thread only ever reads a complete table.</summary>
    private volatile Dictionary<(int Vk, HotkeyModifiers Mods), CaptureAction> _bindings = new();

    /// <summary>Keys whose key-down was swallowed, so their auto-repeats and key-up are swallowed
    /// too. A bit per VK; only the hook thread touches it.</summary>
    private readonly bool[] _swallowed = new bool[256];

    private HotkeyModifiers _held;

    /// <summary>Returns the modifiers the keyboard says are physically down; used only to drop
    /// stale tracked ones. Null in tests (trust the events).</summary>
    public Func<HotkeyModifiers>? PhysicalModifiers { get; set; }

    /// <summary>Pass everything through untouched (the Settings hotkey box is recording).</summary>
    public volatile bool Suspended;

    /// <summary>Replaces the bindings; returns those that duplicate an earlier one.</summary>
    public IReadOnlyList<HotkeyBinding> SetBindings(IReadOnlyList<HotkeyBinding> bindings)
    {
        var table = new Dictionary<(int, HotkeyModifiers), CaptureAction>();
        var rejected = new List<HotkeyBinding>();
        foreach (var b in bindings)
        {
            if (b.Hotkey.IsNone) continue;
            var vk = ToVirtualKey(b.Hotkey.Key);
            if (vk == 0 || !table.TryAdd((vk, b.Hotkey.Modifiers), b.Action)) rejected.Add(b);
        }
        _bindings = table;
        return rejected;
    }

    /// <summary>The current bindings as (virtual key, modifiers, action).</summary>
    public IReadOnlyList<(int Vk, HotkeyModifiers Mods, CaptureAction Action)> Bindings =>
        [.. _bindings.Select(b => (b.Key.Vk, b.Key.Mods, b.Value))];

    /// <summary>Processes one key event; <paramref name="fired"/> is set when a binding matched.</summary>
    public KeyDecision Process(int vk, bool isUp, out CaptureAction? fired)
    {
        fired = null;
        vk &= 0xFF;

        var modifier = ModifierOf(vk);
        if (modifier != HotkeyModifiers.None)
        {
            if (isUp) _held &= ~modifier;
            else _held |= modifier;
            return KeyDecision.PassThrough;
        }

        if (isUp)
        {
            // The key-up that belongs to a swallowed key-down is swallowed too, even if the
            // hotkeys were suspended or changed in between: the focused app never saw the
            // key go down, so a lone key-up would only confuse it.
            if (_swallowed[vk])
            {
                _swallowed[vk] = false;
                return KeyDecision.Swallow;
            }
            return KeyDecision.PassThrough;
        }

        // Auto-repeat of a key we already took: keep taking it, but fire only once per press.
        if (_swallowed[vk]) return KeyDecision.Swallow;

        if (Suspended) return KeyDecision.PassThrough;

        var bindings = _bindings;
        if (bindings.Count == 0) return KeyDecision.PassThrough;

        // Ctrl+Pause is reported as VK_CANCEL; to the user it is still the Pause key.
        var lookupVk = vk == VK_CANCEL ? VK_PAUSE : vk;

        if (PhysicalModifiers is { } physical && _held != HotkeyModifiers.None) _held &= physical();

        if (!bindings.TryGetValue((lookupVk, _held), out var action)) return KeyDecision.PassThrough;

        fired = action;
        _swallowed[vk] = true;
        return (_held & (HotkeyModifiers.Meta | HotkeyModifiers.Alt)) != 0
            ? KeyDecision.Swallow | KeyDecision.InjectMask
            : KeyDecision.Swallow;
    }

    internal static HotkeyModifiers ModifierOf(int vk) => vk switch
    {
        VK_LSHIFT or VK_RSHIFT or VK_SHIFT => HotkeyModifiers.Shift,
        VK_LCONTROL or VK_RCONTROL or VK_CONTROL => HotkeyModifiers.Ctrl,
        VK_LMENU or VK_RMENU or VK_MENU => HotkeyModifiers.Alt,
        VK_LWIN or VK_RWIN => HotkeyModifiers.Meta,
        _ => HotkeyModifiers.None,
    };

    internal static int ToVirtualKey(HotkeyKey key) => key switch
    {
        HotkeyKey.PrintScreen => VK_SNAPSHOT,
        >= HotkeyKey.A and <= HotkeyKey.Z => 0x41 + (key - HotkeyKey.A),
        >= HotkeyKey.D0 and <= HotkeyKey.D9 => 0x30 + (key - HotkeyKey.D0),
        >= HotkeyKey.F1 and <= HotkeyKey.F24 => 0x70 + (key - HotkeyKey.F1),
        HotkeyKey.Insert => 0x2D,
        HotkeyKey.Pause => VK_PAUSE,
        HotkeyKey.ScrollLock => 0x91,
        _ => 0,
    };
}
