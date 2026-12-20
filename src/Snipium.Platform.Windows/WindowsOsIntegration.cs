using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Snipium.Core.Platform;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows;

/// <summary>Start-with-Windows, the Print Screen setting, Explorer and the shutter sound.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsOsIntegration : IOsIntegration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Snipium";
    private const string KeyboardKeyPath = @"Control Panel\Keyboard";
    private const string PrintScreenValueName = "PrintScreenKeyForSnippingEnabled";

    /// <summary>The per-user Run key: no admin rights needed, and it's where Task Manager's
    /// Startup page looks, so the user can see and switch it off there too.</summary>
    public bool StartsWithOs
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return key?.GetValue(RunValueName) is string s && s.Length > 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    public void SetStartWithOs(bool enabled, string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled)
        {
            // --tray: start quietly in the notification area rather than opening a window at sign-in.
            key.SetValue(RunValueName, $"\"{executable}\" --tray", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// Windows 11's "Use the Print screen key to open screen capture". A missing value means the
    /// Windows 11 default, which is on, so it reads as not disabled.
    /// </summary>
    public bool? OsPrintScreenDisabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath);
                return key?.GetValue(PrintScreenValueName) is int v && v == 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Flips the same registry value the Settings toggle writes. Explorer only reads it at sign-in,
    /// but that doesn't matter while Snipium runs: the keyboard hook already takes the key before
    /// the shell sees it. The setting is for when Snipium isn't running.
    /// </summary>
    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyboardKeyPath, writable: true);
            key.SetValue(PrintScreenValueName, disabled ? 0 : 1, RegistryValueKind.DWord);
            message = null;
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            message = "Windows didn't let Snipium change this. Open Settings > Accessibility > Keyboard and switch " +
                      "\"Use the Print screen key to open screen capture\" " + (disabled ? "off." : "on.");
            return false;
        }
    }

    public void RevealInFileManager(string path)
    {
        var start = Directory.Exists(path)
            ? new ProcessStartInfo("explorer.exe", $"\"{path}\"")
            : new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"");
        start.UseShellExecute = false;
        using var _ = Process.Start(start);
    }

    public void PlayCaptureSound() => ShutterSound.Play();
}

/// <summary>
/// A short camera-shutter click, made up in code rather than shipped as a file or borrowed from
/// the Windows sound scheme (which has no shutter sound, and the user may have muted the
/// scheme): two quick noise bursts, a click and a softer clack, each decaying fast.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class ShutterSound
{
    private const int SampleRate = 44100;

    /// <summary>The whole WAV file in memory. Pinned and static because PlaySound with SND_ASYNC
    /// keeps reading it after the call returns: if the GC moved or freed it mid-play the result
    /// would be noise or a crash.</summary>
    private static readonly byte[] Wav = Build();

    public static void Play()
    {
        fixed (byte* p = Wav)
        {
            Winmm.PlaySound(p, 0, Winmm.SND_MEMORY | Winmm.SND_ASYNC | Winmm.SND_NODEFAULT);
        }
    }

    private static byte[] Build()
    {
        var samples = SampleRate * 120 / 1000;
        var dataBytes = samples * 2;
        var wav = GC.AllocateArray<byte>(44 + dataBytes, pinned: true);
        var span = wav.AsSpan();

        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);         // fmt chunk size
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);          // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);          // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);          // block align
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);         // bits per sample
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);

        // A fixed seed: the same click every time, and no start-up cost worth mentioning.
        var random = new Random(1234);
        var secondStart = SampleRate * 55 / 1000;
        double lowPass = 0;
        for (var i = 0; i < samples; i++)
        {
            var t = i / (double)SampleRate;
            var envelope = Math.Exp(-t / 0.008);
            if (i >= secondStart) envelope += 0.6 * Math.Exp(-(t - secondStart / (double)SampleRate) / 0.010);

            // A light low-pass takes the hiss off white noise so it sounds mechanical, not static.
            var noise = random.NextDouble() * 2 - 1;
            lowPass += 0.45 * (noise - lowPass);

            var value = lowPass * envelope * 0.35;
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], (short)Math.Clamp(value * short.MaxValue, short.MinValue, short.MaxValue));
        }
        return wav;
    }
}
