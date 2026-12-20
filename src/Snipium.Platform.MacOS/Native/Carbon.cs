using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Snipium.Platform.MacOS.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct EventHotKeyID
{
    public uint Signature;
    public uint Id;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EventTypeSpec
{
    public uint EventClass;
    public uint EventKind;
}

/// <summary>
/// Carbon Event Manager hot keys (HIToolbox, re-exported by Carbon.framework). Deprecated as a
/// framework but still the only public way to get a system-wide key combination without the
/// Accessibility or Input Monitoring permission; every Mac hotkey library (MASShortcut,
/// KeyboardShortcuts, HotKey) still uses it.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class Carbon
{
    private const string Lib = "/System/Library/Frameworks/Carbon.framework/Carbon";

    public static readonly uint kEventClassKeyboard = FourCC("keyb");
    public const uint kEventHotKeyPressed = 5;
    public static readonly uint kEventParamDirectObject = FourCC("----");
    public static readonly uint typeEventHotKeyID = FourCC("hkid");

    public const int noErr = 0;
    public const int eventNotHandledErr = -9874;

    // Modifier masks (Events.h).
    public const uint cmdKey = 1 << 8;
    public const uint shiftKey = 1 << 9;
    public const uint optionKey = 1 << 11;
    public const uint controlKey = 1 << 12;

    [LibraryImport(Lib)]
    public static partial nint GetApplicationEventTarget();

    [LibraryImport(Lib)]
    public static unsafe partial int InstallEventHandler(
        nint target,
        delegate* unmanaged<nint, nint, nint, int> handler,
        nuint numTypes,
        EventTypeSpec* typeList,
        nint userData,
        out nint handlerRef);

    [LibraryImport(Lib)]
    public static partial int RemoveEventHandler(nint handlerRef);

    [LibraryImport(Lib)]
    public static partial int RegisterEventHotKey(
        uint hotKeyCode, uint hotKeyModifiers, EventHotKeyID hotKeyId, nint target, uint options, out nint hotKeyRef);

    [LibraryImport(Lib)]
    public static partial int UnregisterEventHotKey(nint hotKeyRef);

    [LibraryImport(Lib)]
    public static unsafe partial int GetEventParameter(
        nint inEvent, uint name, uint desiredType, uint* actualType, nuint bufferSize, nuint* actualSize, void* data);

    /// <summary>A Mac four-character code ('keyb') as the big-endian number Carbon expects.</summary>
    public static uint FourCC(string code) =>
        (uint)code[0] << 24 | (uint)code[1] << 16 | (uint)code[2] << 8 | code[3];
}
