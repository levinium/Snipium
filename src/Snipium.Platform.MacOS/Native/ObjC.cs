using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Snipium.Platform.MacOS.Native;

/// <summary>
/// Minimal Objective-C runtime access, for the few AppKit facts CoreGraphics doesn't offer
/// (work area, display names, front-most app). objc_msgSend has no fixed signature: each
/// overload below is the same symbol declared with the argument/return types of one method
/// shape, which is how C callers use it too.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    private const string AppKitPath = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(Lib)]
    public static partial nint objc_autoreleasePoolPush();

    [LibraryImport(Lib)]
    public static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendPtr(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendPtr(nint receiver, nint selector, nint arg);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendPtrIndex(nint receiver, nint selector, nuint index);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nuint SendUInt(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial uint SendUInt32(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial int SendInt32(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SendBool(nint receiver, nint selector, nint arg);

    /// <summary>arm64: methods returning a 32-byte struct go through plain objc_msgSend (the
    /// struct comes back in d0–d3 for an all-double struct).</summary>
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    private static partial CGRect SendRectArm64(nint receiver, nint selector);

    /// <summary>x86-64: structs larger than 16 bytes come back through a hidden pointer, which
    /// needs objc_msgSend_stret (the symbol doesn't exist on arm64, but is only bound when
    /// called).</summary>
    [LibraryImport(Lib, EntryPoint = "objc_msgSend_stret")]
    private static partial void SendRectX64(out CGRect result, nint receiver, nint selector);

    public static CGRect SendRect(nint receiver, nint selector)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            SendRectX64(out var rect, receiver, selector);
            return rect;
        }
        return SendRectArm64(receiver, selector);
    }

    private static readonly Lazy<bool> AppKitLoaded = new(() => NativeLibrary.TryLoad(AppKitPath, out _));

    /// <summary>Looks up an AppKit/Foundation class, loading AppKit first in case nothing else
    /// has (Avalonia normally has).</summary>
    public static nint Class(string name)
    {
        _ = AppKitLoaded.Value;
        return objc_getClass(name);
    }

    public static nint Sel(string name) => sel_registerName(name);

    /// <summary>An NSString's text (via its UTF8String), or null.</summary>
    public static string? ToManagedString(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(SendPtr(nsString, Sel("UTF8String")));
}
