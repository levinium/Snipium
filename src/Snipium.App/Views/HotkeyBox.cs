using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Snipium.Core.Hotkeys;

namespace Snipium.App.Views;

/// <summary>
/// Click, then press the keys: records a global hotkey. Global hotkeys are paused while it
/// listens so pressing the current one records it instead of taking a screenshot. Backspace
/// clears; Esc cancels.
/// </summary>
internal sealed class HotkeyBox : Button
{
    private readonly Action<bool> _suspend;
    private bool _recording;
    private string _value;

    public HotkeyBox(string value, Action<bool> suspend)
    {
        _value = value;
        _suspend = suspend;
        Width = 230;
        Classes.Add("keycap");
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Show();
        Click += (_, _) => Start();
        LostFocus += (_, _) => Stop();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    public event EventHandler<string>? Changed;

    public string Value => _value;

    private void Start()
    {
        _recording = true;
        _suspend(true);
        Content = "Press the keys…";
        Classes.Set("recording", true);
        Focus();
    }

    private void Stop()
    {
        if (!_recording) return;
        _recording = false;
        _suspend(false);
        Show();
    }

    private void Show()
    {
        Content = string.IsNullOrEmpty(_value) ? "Not set" : _value.Replace("+", " + ", StringComparison.Ordinal);
        Classes.Set("empty", string.IsNullOrEmpty(_value));
        Classes.Set("recording", false);
    }

    /// <summary>Removes the shortcut, as Backspace does.</summary>
    public void Clear() => Set("");

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_recording)
        {
            base.OnKeyDown(e);
            return;
        }
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape:
                Stop();
                return;
            case Key.Back or Key.Delete when e.KeyModifiers == KeyModifiers.None:
                Set("");
                return;
        }
        TryRecord(e.Key, e.KeyModifiers);
    }

    /// <summary>Windows sends Print Screen as a key-up only.</summary>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_recording && e.Key == Key.PrintScreen)
        {
            e.Handled = true;
            TryRecord(e.Key, e.KeyModifiers);
            return;
        }
        base.OnKeyUp(e);
    }

    private void TryRecord(Key key, KeyModifiers modifiers)
    {
        var k = Map(key);
        if (k == HotkeyKey.None) return; // a modifier on its own: keep listening
        var mods = HotkeyModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Control)) mods |= HotkeyModifiers.Ctrl;
        if (modifiers.HasFlag(KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Meta)) mods |= HotkeyModifiers.Meta;
        // A plain letter or digit would fire while typing; require a modifier for those.
        if (mods == HotkeyModifiers.None && k is >= HotkeyKey.A and <= HotkeyKey.D9)
        {
            Content = OperatingSystem.IsMacOS() ? "Add ⌘, ⌥, ⌃ or ⇧…" : "Add Ctrl, Alt, Shift or Win…";
            return;
        }
        Set(new Hotkey(mods, k).ToString());
    }

    private void Set(string value)
    {
        _value = value;
        Stop();
        Changed?.Invoke(this, value);
    }

    private static HotkeyKey Map(Key key) => key switch
    {
        Key.PrintScreen => HotkeyKey.PrintScreen,
        >= Key.A and <= Key.Z => HotkeyKey.A + (key - Key.A),
        >= Key.D0 and <= Key.D9 => HotkeyKey.D0 + (key - Key.D0),
        >= Key.F1 and <= Key.F24 => HotkeyKey.F1 + (key - Key.F1),
        Key.Insert => HotkeyKey.Insert,
        Key.Pause => HotkeyKey.Pause,
        Key.Scroll => HotkeyKey.ScrollLock,
        _ => HotkeyKey.None,
    };
}
