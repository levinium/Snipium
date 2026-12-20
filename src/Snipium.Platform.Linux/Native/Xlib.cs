using System.Runtime.InteropServices;

namespace Snipium.Platform.Linux.Native;

/// <summary>
/// The few Xlib, XRandR, XFixes and libc entry points Snipium uses. Declared by hand (rather
/// than through a binding package) because the surface is small and the struct layouts below
/// must match the 64-bit C ABI exactly: on LP64 Linux every C <c>long</c> / <c>unsigned long</c>
/// (XID, Atom, Window, Time, masks) is 8 bytes, which is why those are <see cref="nuint"/> here.
/// Xlib <c>Bool</c> is a C <c>int</c>, so it is declared as <see cref="int"/>.
/// </summary>
internal static unsafe partial class Xlib
{
    private const string X11 = "libX11.so.6";
    private const string Xrandr = "libXrandr.so.2";
    private const string Xfixes = "libXfixes.so.3";

    public const int Success = 0;
    public const int ZPixmap = 2;
    public const int GrabModeAsync = 1;
    public const int KeyPress = 2;
    public const int KeyRelease = 3;
    public const int IsViewable = 2;
    public const byte BadAccess = 10;
    public const nuint AnyPropertyType = 0;
    public const nuint XA_ATOM = 4;
    public const nuint XA_CARDINAL = 6;
    public const nuint XA_STRING = 31;
    public const nuint XA_WINDOW = 33;

    public const uint ShiftMask = 1 << 0;
    public const uint LockMask = 1 << 1;
    public const uint ControlMask = 1 << 2;
    public const uint Mod1Mask = 1 << 3;
    public const uint Mod2Mask = 1 << 4;
    public const uint Mod4Mask = 1 << 6;

    [LibraryImport(X11)] public static partial int XInitThreads();
    [LibraryImport(X11)] public static partial nint XOpenDisplay(nint name);
    [LibraryImport(X11)] public static partial int XCloseDisplay(nint display);
    [LibraryImport(X11)] public static partial int XDefaultScreen(nint display);
    [LibraryImport(X11)] public static partial nuint XRootWindow(nint display, int screen);
    [LibraryImport(X11)] public static partial int XDisplayWidth(nint display, int screen);
    [LibraryImport(X11)] public static partial int XDisplayHeight(nint display, int screen);
    [LibraryImport(X11)] public static partial int XConnectionNumber(nint display);
    [LibraryImport(X11)] public static partial int XSync(nint display, int discard);
    [LibraryImport(X11)] public static partial int XFlush(nint display);
    [LibraryImport(X11)] public static partial int XPending(nint display);
    [LibraryImport(X11)] public static partial int XNextEvent(nint display, XEvent* ev);
    [LibraryImport(X11)] public static partial int XFree(void* data);
    [LibraryImport(X11)] public static partial nint XSetErrorHandler(nint handler);

    [LibraryImport(X11)]
    public static partial XImage* XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planeMask, int format);

    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nuint XInternAtom(nint display, string name, int onlyIfExists);

    /// <summary>Returns a char* the caller frees with <see cref="XFree"/>.</summary>
    [LibraryImport(X11)] public static partial nint XGetAtomName(nint display, nuint atom);

    [LibraryImport(X11)]
    public static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint longOffset, nint longLength,
        int delete, nuint reqType, out nuint actualType, out int actualFormat, out nuint itemCount, out nuint bytesAfter, out nint data);

    [LibraryImport(X11)] public static partial int XGetWindowAttributes(nint display, nuint window, out XWindowAttributes attributes);

    [LibraryImport(X11)]
    public static partial int XTranslateCoordinates(nint display, nuint source, nuint destination, int x, int y, out int destX, out int destY, out nuint child);

    [LibraryImport(X11)]
    public static partial int XQueryPointer(nint display, nuint window, out nuint root, out nuint child, out int rootX, out int rootY,
        out int winX, out int winY, out uint mask);

    [LibraryImport(X11)] public static partial byte XKeysymToKeycode(nint display, nuint keysym);
    [LibraryImport(X11)] public static partial int XGrabKey(nint display, int keycode, uint modifiers, nuint grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(X11)] public static partial int XUngrabKey(nint display, int keycode, uint modifiers, nuint grabWindow);
    [LibraryImport(X11)] public static partial XModifierKeymap* XGetModifierMapping(nint display);
    [LibraryImport(X11)] public static partial int XFreeModifiermap(XModifierKeymap* map);
    [LibraryImport(X11)] public static partial int XkbSetDetectableAutoRepeat(nint display, int detectable, out int supported);

    /// <summary>The RESOURCE_MANAGER string (xrdb), owned by Xlib: do not free.</summary>
    [LibraryImport(X11)] public static partial nint XResourceManagerString(nint display);

    [LibraryImport(Xrandr)] public static partial int XRRQueryVersion(nint display, out int major, out int minor);
    [LibraryImport(Xrandr)] public static partial XRRMonitorInfo* XRRGetMonitors(nint display, nuint window, int getActive, out int count);
    [LibraryImport(Xrandr)] public static partial void XRRFreeMonitors(XRRMonitorInfo* monitors);

    [LibraryImport(Xfixes)] public static partial int XFixesQueryExtension(nint display, out int eventBase, out int errorBase);
    /// <summary>Freed with <see cref="XFree"/>.</summary>
    [LibraryImport(Xfixes)] public static partial XFixesCursorImage* XFixesGetCursorImage(nint display);

    /// <summary>Reads an Xlib-owned C string as UTF-8, or null.</summary>
    public static string? PtrToString(nint p) => p == 0 ? null : Marshal.PtrToStringUTF8(p);
}

/// <summary>Xlib's XImage. Field order and padding follow Xlib.h on LP64; <c>f</c> is the
/// table of per-image functions, of which only <c>destroy_image</c> (second entry) is used,
/// because <c>XDestroyImage</c> is a macro over it in older libX11 headers.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XImage
{
    public int width, height, xoffset, format;
    public byte* data;
    public int byte_order, bitmap_unit, bitmap_bit_order, bitmap_pad, depth, bytes_per_line, bits_per_pixel;
    public nuint red_mask, green_mask, blue_mask;
    public nint obdata;
    public nint create_image;
    public delegate* unmanaged<XImage*, int> destroy_image;
    public nint get_pixel, put_pixel, sub_image, add_pixel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XWindowAttributes
{
    public int x, y, width, height, border_width, depth;
    public nint visual;
    public nuint root;
    public int @class, bit_gravity, win_gravity, backing_store;
    public nuint backing_planes, backing_pixel;
    public int save_under;
    public nuint colormap;
    public int map_installed, map_state;
    public nint all_event_masks, your_event_mask, do_not_propagate_mask;
    public int override_redirect;
    public nint screen;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XErrorEvent
{
    public int type;
    public nint display;
    public nuint resourceid;
    public nuint serial;
    public byte error_code, request_code, minor_code;
}

/// <summary>The XEvent union is 24 longs (192 bytes on LP64). Only key events are read, at
/// the offsets of XKeyEvent.</summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
internal struct XEvent
{
    [FieldOffset(0)] public int type;
    [FieldOffset(80)] public uint keyState;
    [FieldOffset(84)] public uint keyCode;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XModifierKeymap
{
    public int max_keypermod;
    public byte* modifiermap;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XRRMonitorInfo
{
    public nuint name;
    public int primary, automatic, noutput;
    public int x, y, width, height, mwidth, mheight;
    public nint outputs;
}

/// <summary>XFixesCursorImage. <c>x</c>/<c>y</c> are the pointer position in root coordinates;
/// <c>pixels</c> are premultiplied ARGB stored one per C <c>unsigned long</c> (8 bytes on
/// x64, upper half unused).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XFixesCursorImage
{
    public short x, y;
    public ushort width, height, xhot, yhot;
    public nuint cursor_serial;
    public nuint* pixels;
}

/// <summary>Just enough libc for a wake-able poll() loop in the hotkey thread.</summary>
internal static unsafe partial class LibC
{
    private const string Lib = "libc.so.6";
    public const short POLLIN = 1;
    public const int EFD_CLOEXEC = 0x80000;
    public const int EFD_NONBLOCK = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int fd; public short events; public short revents; }

    [LibraryImport(Lib, SetLastError = true)] public static partial int poll(PollFd* fds, nuint count, int timeout);
    [LibraryImport(Lib, SetLastError = true)] public static partial int eventfd(uint initval, int flags);
    [LibraryImport(Lib)] public static partial nint read(int fd, void* buffer, nint count);
    [LibraryImport(Lib)] public static partial nint write(int fd, void* buffer, nint count);
    [LibraryImport(Lib)] public static partial int close(int fd);
}
