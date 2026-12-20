using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Snipium.Platform.MacOS.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct CFRange
{
    public nint Location;
    public nint Length;
}

/// <summary>The handful of CoreFoundation calls needed to read the CFArray/CFDictionary that
/// CGWindowListCopyWindowInfo returns.</summary>
[SupportedOSPlatform("macos")]
internal static partial class CoreFoundation
{
    private const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    public const nint kCFNumberSInt64Type = 4;
    public const nint kCFNumberDoubleType = 13;
    public const uint kCFStringEncodingUTF8 = 0x08000100;

    [LibraryImport(Lib)]
    public static partial void CFRelease(nint cf);

    [LibraryImport(Lib)]
    public static partial nuint CFGetTypeID(nint cf);

    [LibraryImport(Lib)]
    public static partial nuint CFStringGetTypeID();

    [LibraryImport(Lib)]
    public static partial nuint CFNumberGetTypeID();

    [LibraryImport(Lib)]
    public static partial nuint CFDictionaryGetTypeID();

    [LibraryImport(Lib)]
    public static partial nint CFArrayGetCount(nint array);

    [LibraryImport(Lib)]
    public static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(Lib)]
    public static partial nint CFDictionaryGetValue(nint dict, nint key);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CFNumberGetValue(nint number, nint type, out long value);

    [LibraryImport(Lib, EntryPoint = "CFNumberGetValue")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CFNumberGetDoubleValue(nint number, nint type, out double value);

    [LibraryImport(Lib)]
    public static partial nint CFStringGetLength(nint str);

    [LibraryImport(Lib)]
    public static unsafe partial void CFStringGetCharacters(nint str, CFRange range, char* buffer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint CFStringCreateWithCString(nint allocator, string cStr, uint encoding);

    /// <summary>Copies a CFString (or toll-free bridged NSString) into a .NET string; null when
    /// the value is missing or not a string.</summary>
    public static unsafe string? ToManagedString(nint str)
    {
        if (str == 0 || CFGetTypeID(str) != CFStringGetTypeID()) return null;
        var length = CFStringGetLength(str);
        if (length <= 0) return "";
        var result = new string('\0', (int)length);
        fixed (char* buffer = result)
        {
            CFStringGetCharacters(str, new CFRange { Location = 0, Length = length }, buffer);
        }
        return result;
    }

    /// <summary>Reads a CFNumber of any stored type as a 64-bit integer; null when missing.</summary>
    public static long? ToInt64(nint number)
    {
        if (number == 0 || CFGetTypeID(number) != CFNumberGetTypeID()) return null;
        if (CFNumberGetValue(number, kCFNumberSInt64Type, out var value)) return value;
        // A float stored number converts lossily (and reports false) but still fills the value.
        return CFNumberGetDoubleValue(number, kCFNumberDoubleType, out var d) ? (long)d : value;
    }

    public static double? ToDouble(nint number)
    {
        if (number == 0 || CFGetTypeID(number) != CFNumberGetTypeID()) return null;
        CFNumberGetDoubleValue(number, kCFNumberDoubleType, out var value);
        return value;
    }
}
