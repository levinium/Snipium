using System.Runtime.Versioning;
using Snipium.Core.Hotkeys;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows.Hotkeys;

/// <summary>
/// The stand-in for the keyboard hook while a program with more rights than Snipium is in front.
/// Windows still delivers RegisterHotKey there when it gives the hook nothing. Registered only
/// for that time: the hook is better everywhere else (see <see cref="WindowsGlobalHotkeys"/>).
/// <para>Windows holds back keys pressed without Ctrl, Alt or Win there, even from
/// RegisterHotKey. For Print Screen on its own there is still a sign of the press: nobody takes
/// the key, so Windows copies the screen to the clipboard, as a picture that no window owns. A
/// program that copies a picture owns it, which tells the two apart. So while a more privileged
/// window is in front, Snipium is told when the clipboard changes; it never opens it to look at
/// what's there. Other single keys, such as F9, can't be seen at all.</para>
/// <para>Hotkeys belong to the thread that registers them, so every call must come from the same
/// one, and that thread receives the WM_HOTKEY messages.</para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class RegisteredHotkeys
{
    private readonly Dictionary<int, CaptureAction> _registered = [];
    private IReadOnlyList<(int Vk, HotkeyModifiers Mods, CaptureAction Action)>? _source;

    /// <summary>A message-only window that hears about clipboard changes; 0 when not needed.</summary>
    private nint _clipboardWindow;
    private CaptureAction _plainPrintScreen;

    /// <summary>Registers these bindings in place of the last ones; null removes them all. A
    /// shortcut another program has already registered stays theirs.</summary>
    public void Set(IReadOnlyList<(int Vk, HotkeyModifiers Mods, CaptureAction Action)>? bindings)
    {
        if (bindings is null ? _source is null : _source is not null && bindings.SequenceEqual(_source)) return;

        foreach (var id in _registered.Keys) User32.UnregisterHotKey(0, id);
        _registered.Clear();
        if (_clipboardWindow != 0) User32.DestroyWindow(_clipboardWindow);
        _clipboardWindow = 0;
        _source = bindings;
        if (bindings is null) return;

        foreach (var (vk, mods, action) in bindings)
        {
            if (vk == HotkeyMatcher.VK_SNAPSHOT && mods == HotkeyModifiers.None) ListenForPrintScreen(action);
        }

        for (var i = 0; i < bindings.Count; i++)
        {
            var (vk, mods, action) = bindings[i];
            // Ctrl+Pause arrives as Break.
            if (vk == HotkeyMatcher.VK_PAUSE && mods.HasFlag(HotkeyModifiers.Ctrl)) vk = HotkeyMatcher.VK_CANCEL;
            if (User32.RegisterHotKey(0, i + 1, ToNative(mods) | User32.MOD_NOREPEAT, (uint)vk)) _registered[i + 1] = action;
        }
    }

    private void ListenForPrintScreen(CaptureAction action)
    {
        _clipboardWindow = User32.CreateWindowEx(0, "Static", null, 0, 0, 0, 0, 0, User32.HWND_MESSAGE, 0, 0, 0);
        if (_clipboardWindow == 0) return;
        User32.AddClipboardFormatListener(_clipboardWindow);
        _plainPrintScreen = action;
    }

    /// <summary>For a WM_CLIPBOARDUPDATE: whether it came from Print Screen being pressed.</summary>
    public bool IsPrintScreen(nint window, out CaptureAction action)
    {
        action = _plainPrintScreen;
        return window != 0 && window == _clipboardWindow &&
               User32.IsClipboardFormatAvailable(User32.CF_BITMAP) && User32.GetClipboardOwner() == 0;
    }

    public bool TryGet(nint id, out CaptureAction action) => _registered.TryGetValue((int)id, out action);

    private static uint ToNative(HotkeyModifiers mods) =>
        (mods.HasFlag(HotkeyModifiers.Alt) ? User32.MOD_ALT : 0) |
        (mods.HasFlag(HotkeyModifiers.Ctrl) ? User32.MOD_CONTROL : 0) |
        (mods.HasFlag(HotkeyModifiers.Shift) ? User32.MOD_SHIFT : 0) |
        (mods.HasFlag(HotkeyModifiers.Meta) ? User32.MOD_WIN : 0);
}
