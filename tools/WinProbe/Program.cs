// Throwaway probe: exercises Snipium.Platform.Windows against the real desktop.
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;
using Snipium.Platform.Windows;
using Snipium.Platform.Windows.Hotkeys;

[assembly: SupportedOSPlatform("windows")]

var outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "winprobe");
Directory.CreateDirectory(outDir);

using var platform = new WindowsPlatform(acceptInjectedKeys: true);

// ---- Screens & desktop capture ----
var screens = WindowsScreenCapture.GetScreens();
foreach (var s in screens) Console.WriteLine($"Screen {s.Name} bounds={s.Bounds} work={s.WorkArea} scale={s.Scale} primary={s.IsPrimary}");

var sw = Stopwatch.StartNew();
var warm = await platform.Capture.CaptureDesktopAsync(includeCursor: true);
Console.WriteLine($"Desktop capture (first, async incl. thread hop): {sw.ElapsedMilliseconds} ms, {warm.Bounds}");
for (var i = 0; i < 3; i++)
{
    sw.Restart();
    var snap = WindowsScreenCapture.CaptureDesktop(includeCursor: true);
    Console.WriteLine($"Desktop capture (sync #{i + 1}): {sw.ElapsedMilliseconds} ms");
}
sw.Restart();
WritePng(Path.Combine(outDir, "desktop.png"), warm.Image);
Console.WriteLine($"PNG encode: {sw.ElapsedMilliseconds} ms");
Console.WriteLine($"Cursor: {platform.Capture.GetCursorPosition()}");
Console.WriteLine($"Pixel(0,0) ARGB=0x{warm.Image.GetArgb(0, 0):X8}");

// ---- Windows ----
sw.Restart();
var windows = platform.Windows.GetVisibleWindows();
Console.WriteLine($"GetVisibleWindows: {windows.Count} in {sw.ElapsedMilliseconds} ms");
foreach (var w in windows.Take(15)) Console.WriteLine($"  0x{w.Handle:X} [{w.ProcessName}] \"{w.Title}\" {w.Bounds}");
var fg = platform.Windows.GetForegroundWindow();
Console.WriteLine($"Foreground: {(fg is null ? "none" : $"[{fg.ProcessName}] \"{fg.Title}\" {fg.Bounds}")}");

var target = windows.FirstOrDefault(w => w.Title.Length > 0 && w.Bounds.Width > 200 && w.Bounds.Height > 200);
if (target is not null)
{
    sw.Restart();
    var img = platform.Windows.CaptureWindow(target);
    Console.WriteLine($"CaptureWindow \"{target.Title}\": {(img is null ? "null" : $"{img.Width}x{img.Height}")} in {sw.ElapsedMilliseconds} ms (bounds {target.Bounds})");
    if (img is not null) WritePng(Path.Combine(outDir, "window.png"), img);
}

// ---- Hotkey matcher, pure ----
var m = new HotkeyMatcher();
m.SetBindings([new(CaptureAction.Region, new Hotkey(HotkeyModifiers.None, HotkeyKey.PrintScreen)),
               new(CaptureAction.Window, new Hotkey(HotkeyModifiers.Alt, HotkeyKey.PrintScreen)),
               new(CaptureAction.TextRegion, new Hotkey(HotkeyModifiers.Meta | HotkeyModifiers.Shift, HotkeyKey.T))]);
Check("PrtSc down", m.Process(0x2C, false, out var f1) == KeyDecision.Swallow && f1 == CaptureAction.Region);
Check("PrtSc repeat swallowed, no fire", m.Process(0x2C, false, out var f2) == KeyDecision.Swallow && f2 is null);
Check("PrtSc up swallowed", m.Process(0x2C, true, out _) == KeyDecision.Swallow);
m.Process(0xA4, false, out _);
Check("Alt+PrtSc -> Window + mask", m.Process(0x2C, false, out var f3) == (KeyDecision.Swallow | KeyDecision.InjectMask) && f3 == CaptureAction.Window);
m.Process(0x2C, true, out _); m.Process(0xA4, true, out _);
m.Process(0x5B, false, out _); m.Process(0xA0, false, out _);
Check("Win+Shift+T -> TextRegion + mask", m.Process(0x54, false, out var f4) == (KeyDecision.Swallow | KeyDecision.InjectMask) && f4 == CaptureAction.TextRegion);
m.Process(0x54, true, out _); m.Process(0xA0, true, out _); m.Process(0x5B, true, out _);
Check("Plain T passes", m.Process(0x54, false, out var f5) == KeyDecision.PassThrough && f5 is null);
m.Process(0x54, true, out _);
m.Process(0xA2, false, out _);
Check("Ctrl+PrtSc (unbound) passes", m.Process(0x2C, false, out _) == KeyDecision.PassThrough);
m.Process(0x2C, true, out _); m.Process(0xA2, true, out _);
m.Suspended = true;
Check("Suspended passes", m.Process(0x2C, false, out _) == KeyDecision.PassThrough);
m.Process(0x2C, true, out _);
var dup = m.SetBindings([new(CaptureAction.Region, new Hotkey(HotkeyModifiers.None, HotkeyKey.PrintScreen)),
                         new(CaptureAction.FullScreen, new Hotkey(HotkeyModifiers.None, HotkeyKey.PrintScreen))]);
Check("Duplicate rejected", dup.Count == 1 && dup[0].Action == CaptureAction.FullScreen);

// ---- Hotkeys via the real hook (injected) ----
var hits = new System.Collections.Concurrent.ConcurrentQueue<(CaptureAction Action, int Thread)>();
platform.Hotkeys.Pressed += (_, a) => hits.Enqueue((a, Environment.CurrentManagedThreadId));
var rejected = platform.Hotkeys.Apply([new(CaptureAction.Region, new Hotkey(HotkeyModifiers.None, HotkeyKey.PrintScreen)),
                                       new(CaptureAction.Window, new Hotkey(HotkeyModifiers.Alt, HotkeyKey.PrintScreen))]);
Console.WriteLine($"Hook unavailable reason: {platform.Hotkeys.UnavailableReason ?? "(none)"}; rejected {rejected.Count}");

SendKeys((0x2C, false), (0x2C, true));
await Task.Delay(300);
Check("Injected PrtSc fired Region", hits.TryDequeue(out var h1) && h1.Action == CaptureAction.Region);
SendKeys((0xA4, false), (0x2C, false), (0x2C, true), (0xA4, true));
await Task.Delay(300);
Check("Injected Alt+PrtSc fired Window", hits.TryDequeue(out var h2) && h2.Action == CaptureAction.Window);
Check("No extra events", hits.IsEmpty);

platform.Integration.PlayCaptureSound();
Console.WriteLine($"StartsWithOs={platform.Integration.StartsWithOs} OsPrintScreenDisabled={platform.Integration.OsPrintScreenDisabled}");
await Task.Delay(300);
Console.WriteLine("Done.");
return;

static void Check(string name, bool ok) => Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");

static void SendKeys(params (ushort Vk, bool Up)[] keys)
{
    var inputs = new INPUT[keys.Length];
    for (var i = 0; i < keys.Length; i++)
    {
        inputs[i].type = 1;
        inputs[i].ki.wVk = keys[i].Vk;
        inputs[i].ki.dwFlags = keys[i].Up ? 2u : 0u;
    }
    SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
}

[DllImport("user32.dll")]
static extern uint SendInput(uint count, INPUT[] inputs, int size);

static void WritePng(string path, PixelImage image)
{
    using var file = File.Create(path);
    file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    var ihdr = new byte[13];
    BinaryPrimitives.WriteInt32BigEndian(ihdr, image.Width);
    BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), image.Height);
    ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
    Chunk(file, "IHDR", ihdr);

    using var raw = new MemoryStream();
    using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
    {
        var row = new byte[1 + image.Width * 4];
        for (var y = 0; y < image.Height; y++)
        {
            row[0] = 0;
            var src = image.Pixels.AsSpan(y * image.Stride, image.Stride);
            for (var x = 0; x < image.Width; x++)
            {
                row[1 + x * 4] = src[x * 4 + 2];
                row[2 + x * 4] = src[x * 4 + 1];
                row[3 + x * 4] = src[x * 4];
                row[4 + x * 4] = src[x * 4 + 3];
            }
            z.Write(row);
        }
    }
    Chunk(file, "IDAT", raw.ToArray());
    Chunk(file, "IEND", []);
}

static void Chunk(Stream s, string type, byte[] data)
{
    Span<byte> len = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
    s.Write(len);
    var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
    s.Write(typeBytes);
    s.Write(data);
    var crc = Crc32(Crc32(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
    BinaryPrimitives.WriteUInt32BigEndian(len, crc);
    s.Write(len);
}

static uint Crc32(uint crc, byte[] data)
{
    var table = new uint[256];
    for (uint n = 0; n < 256; n++)
    {
        var c = n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        table[n] = c;
    }
    foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
    return crc;
}

[StructLayout(LayoutKind.Sequential)]
struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public nuint dwExtraInfo; }

[StructLayout(LayoutKind.Explicit, Size = 40)]
struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }
