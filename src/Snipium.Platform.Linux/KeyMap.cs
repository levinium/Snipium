using Snipium.Core.Hotkeys;

namespace Snipium.Platform.Linux;

/// <summary>
/// Maps Snipium's portable keys to X keysyms (for XGrabKey) and to the XKB keysym names the
/// freedesktop shortcuts specification uses in GlobalShortcuts' <c>preferred_trigger</c>.
/// Values are from X11/keysymdef.h.
/// </summary>
internal static class KeyMap
{
    public static nuint Keysym(HotkeyKey key) => key switch
    {
        HotkeyKey.PrintScreen => 0xff61,
        HotkeyKey.Insert => 0xff63,
        HotkeyKey.Pause => 0xff13,
        HotkeyKey.ScrollLock => 0xff14,
        // Lower-case letter keysyms: XKeysymToKeycode finds the physical key either way.
        >= HotkeyKey.A and <= HotkeyKey.Z => (nuint)('a' + (key - HotkeyKey.A)),
        >= HotkeyKey.D0 and <= HotkeyKey.D9 => (nuint)('0' + (key - HotkeyKey.D0)),
        >= HotkeyKey.F1 and <= HotkeyKey.F24 => (nuint)(0xffbe + (key - HotkeyKey.F1)),
        _ => 0,
    };

    public static string? KeysymName(HotkeyKey key) => key switch
    {
        HotkeyKey.PrintScreen => "Print",
        HotkeyKey.Insert => "Insert",
        HotkeyKey.Pause => "Pause",
        HotkeyKey.ScrollLock => "Scroll_Lock",
        >= HotkeyKey.A and <= HotkeyKey.Z => ((char)('a' + (key - HotkeyKey.A))).ToString(),
        >= HotkeyKey.D0 and <= HotkeyKey.D9 => ((char)('0' + (key - HotkeyKey.D0))).ToString(),
        >= HotkeyKey.F1 and <= HotkeyKey.F24 => "F" + (1 + (key - HotkeyKey.F1)),
        _ => null,
    };

    /// <summary>"CTRL+SHIFT+Print" etc., per the freedesktop shortcuts spec (modifiers
    /// SHIFT, CTRL, ALT, LOGO).</summary>
    public static string? Trigger(Hotkey hotkey)
    {
        var name = KeysymName(hotkey.Key);
        if (name is null) return null;
        var parts = new List<string>();
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("CTRL");
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("ALT");
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("SHIFT");
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Meta)) parts.Add("LOGO");
        parts.Add(name);
        return string.Join('+', parts);
    }

    public static string Describe(CaptureAction action) => action switch
    {
        CaptureAction.Region => "Capture a region",
        CaptureAction.Window => "Capture a window",
        CaptureAction.FullScreen => "Capture the full screen",
        CaptureAction.ActiveMonitor => "Capture the monitor under the mouse",
        CaptureAction.LastRegion => "Capture the last region again",
        CaptureAction.DelayedRegion => "Capture a region after a delay",
        CaptureAction.TextRegion => "Copy text from a region (OCR)",
        CaptureAction.EditClipboard => "Edit the image on the clipboard",
        _ => action.ToString(),
    };
}
