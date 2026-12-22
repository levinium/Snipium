using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Snipium.Platform.Windows;

/// <summary>Waits to a fraction of a millisecond, for work timed against the screen's refresh.
/// Ordinary sleeps are only good to about 15 ms.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class FrameClock : IDisposable
{
    // 0 before Windows 10 1803: waits then return at once, and frames simply go out early.
    private readonly nint _timer = CreateWaitableTimerExW(0, 0, 2 /* high resolution */, 0x1F0003);

    /// <summary>The time between refreshes of the fastest monitor, which sets Windows' own pace.</summary>
    public static TimeSpan RefreshPeriod()
    {
        var fastest = 0;
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref device, 0); i++)
        {
            var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
            if ((device.State & 1) != 0 && EnumDisplaySettingsW(device.Name, -1, ref mode)) fastest = Math.Max(fastest, (int)mode.Frequency);
        }
        // 0 and 1 mean "the hardware's default". 59 is how Windows writes 59.94.
        return TimeSpan.FromSeconds(1.0 / (fastest < 24 ? 60 : fastest == 59 ? 60 : fastest));
    }

    /// <summary>Blocks until <see cref="Stopwatch.GetTimestamp"/> reaches the given value.</summary>
    public void WaitUntil(long timestamp)
    {
        var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), timestamp);
        if (_timer == 0 || left <= TimeSpan.Zero) return;
        var due = -left.Ticks;
        if (SetWaitableTimer(_timer, in due, 0, 0, 0, false)) _ = WaitForSingleObject(_timer, 1000);
    }

    public void Dispose()
    {
        if (_timer != 0) CloseHandle(_timer);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, Width, Height, Flags, Frequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

#pragma warning disable SYSLIB1054 // The structures hold strings, which only DllImport marshals.
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice result, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode result);
#pragma warning restore SYSLIB1054

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, in long due, int period, nint callback, nint state, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
