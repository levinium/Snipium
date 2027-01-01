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

    public bool? IsAdministrator => ElevatedStart.IsElevated;

    /// <summary>Explorer passes it to the desktop already running, which has ordinary rights; a
    /// browser started by Snipium itself would be running as administrator.</summary>
    public bool TryOpenUrl(string url)
    {
        if (!ElevatedStart.IsElevated) return false;
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{url}\"") { UseShellExecute = false });
        return true;
    }

    public void PlayCaptureSound() => ShutterPlayer.Play();

    public void PrepareCaptureSound() => ShutterPlayer.Wake();
}

/// <summary>
/// Plays the built-in shutter recording from memory (no file, and it works when the Windows
/// sound scheme is muted or set to "No sounds").
/// <para>
/// Wireless and USB headsets put their audio link to sleep after a few seconds of quiet, and
/// the first part of the next sound is lost while they wake: for a shutter that's the click
/// itself. So a capture starts a long silent sound to wake the device and keep it awake while
/// the user picks an area, and the shutter gets a short silent lead-in only when the device
/// hasn't had time to wake (an instant capture, or the Settings "Hear it" button).
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class ShutterPlayer
{
    /// <summary>How long a sleeping audio device may take to start playing.</summary>
    private const int WakeMs = 300;

    /// <summary>How long the silent sound keeps the device awake.</summary>
    private const int AwakeMs = 20_000;

    private static readonly Lock Gate = new();

    /// <summary>16-bit mono PCM of the recording and its sample rate.</summary>
    private static readonly (byte[] Pcm, int Rate) Shutter = ReadPcm(ShutterSound.Wav);

    /// <summary>The shutter with no lead-in. Pinned and static because PlaySound with SND_ASYNC
    /// keeps reading the buffer after the call returns: if the GC moved or freed it mid-play the
    /// result would be noise or a crash.</summary>
    private static readonly byte[] Wav = MakeWav(Shutter.Pcm, Shutter.Rate, 0);

    /// <summary>Silence, as 8-bit mono 8 kHz, long enough to cover picking an area.</summary>
    private static readonly byte[] Silence = MakeSilence(AwakeMs);

    /// <summary>The buffer playing now, held so it outlives the asynchronous play.</summary>
    private static byte[]? _playing;
    private static long _wokenAt;

    /// <summary>Starts the silent sound that wakes the audio device ahead of the shutter.</summary>
    public static void Wake()
    {
        lock (Gate)
        {
            Start(Silence);
            _wokenAt = Stopwatch.GetTimestamp();
        }
    }

    public static void Play()
    {
        lock (Gate)
        {
            var sinceWake = _wokenAt == 0 ? double.MaxValue : Stopwatch.GetElapsedTime(_wokenAt).TotalMilliseconds;
            var leadIn = sinceWake > AwakeMs ? WakeMs : Math.Max(0, WakeMs - (int)sinceWake);
            Start(leadIn == 0 ? Wav : MakeWav(Shutter.Pcm, Shutter.Rate, leadIn));
            _wokenAt = 0;
        }
    }

    private static void Start(byte[] wav)
    {
        // A new PlaySound stops the one before, so the old buffer can be let go after this call.
        fixed (byte* p = wav)
        {
            Winmm.PlaySound(p, 0, Winmm.SND_MEMORY | Winmm.SND_ASYNC | Winmm.SND_NODEFAULT);
        }
        _playing = wav;
    }

    /// <summary>The samples of a 16-bit mono PCM WAV, found by walking its chunks.</summary>
    internal static (byte[] Pcm, int Rate) ReadPcm(byte[] wav)
    {
        var span = wav.AsSpan();
        var rate = 44100;
        for (var at = 12; at + 8 <= span.Length;)
        {
            var id = span.Slice(at, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 4)..]);
            if (id.SequenceEqual("fmt "u8)) rate = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 12)..]);
            if (id.SequenceEqual("data"u8)) return (span.Slice(at + 8, Math.Min(size, span.Length - at - 8)).ToArray(), rate);
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("The shutter sound has no audio data.");
    }

    /// <summary>A pinned 16-bit mono WAV of <paramref name="pcm"/> after <paramref name="leadInMs"/> of silence.</summary>
    internal static byte[] MakeWav(byte[] pcm, int rate, int leadInMs)
    {
        var lead = rate * leadInMs / 1000 * 2;
        var wav = Header(rate, 16, lead + pcm.Length);
        pcm.CopyTo(wav, 44 + lead);
        return wav;
    }

    private static byte[] MakeSilence(int ms)
    {
        const int rate = 8000;
        var length = rate * ms / 1000;
        var wav = Header(rate, 8, length);
        wav.AsSpan(44).Fill(0x80); // 8-bit PCM is unsigned: 128 is silence
        return wav;
    }

    private static byte[] Header(int rate, int bits, int dataBytes)
    {
        var wav = GC.AllocateArray<byte>(44 + dataBytes, pinned: true);
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);                    // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);                    // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], rate * bits / 8);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(bits / 8));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], (short)bits);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);
        return wav;
    }
}
