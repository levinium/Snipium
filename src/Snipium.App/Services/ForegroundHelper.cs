using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Snipium.App.Services;

/// <summary>
/// Windows only lets the app that received the last input take the foreground. A global hotkey
/// arrives through a keyboard hook, which doesn't count, so the overlay would open without
/// keyboard focus (Esc wouldn't work). Attaching to the foreground window's input queue for a
/// moment is the documented way round it.
/// </summary>
internal static partial class ForegroundHelper
{
    /// <summary>
    /// Puts an already-open window in front of everything: un-minimises it, shows it if hidden,
    /// and takes the foreground (a plain Activate from the tray menu only flashes the taskbar).
    /// </summary>
    public static void BringToFront(Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        // After the tray menu has closed, or the menu would take the focus straight back.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ForceActivate(window), Avalonia.Threading.DispatcherPriority.Background);
    }

    public static void ForceActivate(Window window)
    {
        window.Activate();
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } hwnd) return;
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == hwnd) return;
            var foregroundThread = GetWindowThreadProcessId(foreground, out _);
            var thisThread = GetCurrentThreadId();
            var attached = foregroundThread != thisThread && AttachThreadInput(thisThread, foregroundThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(thisThread, foregroundThread, false);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BringWindowToTop(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint hwnd);
}
