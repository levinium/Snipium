namespace Snipium.Core.Hotkeys;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    /// <summary>Windows key, Command on macOS, Super on Linux.</summary>
    Meta = 8,
}

/// <summary>Keys a global hotkey can use. Kept to keys that exist on every platform's keyboard
/// API, so a binding saved on one machine means the same on another.</summary>
public enum HotkeyKey
{
    None = 0,
    PrintScreen,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
    Insert, Pause, ScrollLock,
}

/// <summary>What a hotkey (or the command line, or the tray) asks Snipium to do.</summary>
public enum CaptureAction
{
    Region,
    Window,
    FullScreen,
    /// <summary>The monitor under the mouse.</summary>
    ActiveMonitor,
    LastRegion,
    DelayedRegion,
    /// <summary>Select an area and copy the text in it (OCR); no image is kept.</summary>
    TextRegion,
    /// <summary>Open the editor with the image on the clipboard.</summary>
    EditClipboard,
}

public readonly record struct Hotkey(HotkeyModifiers Modifiers, HotkeyKey Key)
{
    public bool IsNone => Key == HotkeyKey.None;

    public override string ToString()
    {
        if (IsNone) return "";
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Meta)) parts.Add(OperatingSystem.IsMacOS() ? "Cmd" : "Win");
        parts.Add(Key switch
        {
            HotkeyKey.PrintScreen => "PrintScreen",
            >= HotkeyKey.D0 and <= HotkeyKey.D9 => ((int)(Key - HotkeyKey.D0)).ToString(),
            _ => Key.ToString(),
        });
        return string.Join('+', parts);
    }

    /// <summary>Parses "Ctrl+Shift+PrintScreen", "Win+Shift+S", "PrtSc"; empty gives None.</summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var modifiers = HotkeyModifiers.None;
        var key = HotkeyKey.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= HotkeyModifiers.Ctrl; break;
                case "alt" or "option" or "opt": modifiers |= HotkeyModifiers.Alt; break;
                case "shift": modifiers |= HotkeyModifiers.Shift; break;
                case "win" or "meta" or "cmd" or "command" or "super": modifiers |= HotkeyModifiers.Meta; break;
                case "prtsc" or "prtscn" or "print" or "printscreen" or "prints": key = HotkeyKey.PrintScreen; break;
                default:
                    if (raw.Length == 1 && char.IsAsciiDigit(raw[0])) key = HotkeyKey.D0 + (raw[0] - '0');
                    else if (Enum.TryParse<HotkeyKey>(raw, true, out var k) && k != HotkeyKey.None) key = k;
                    else return false;
                    break;
            }
        }
        if (key == HotkeyKey.None) return false;
        hotkey = new Hotkey(modifiers, key);
        return true;
    }
}

public sealed record HotkeyBinding(CaptureAction Action, Hotkey Hotkey);
