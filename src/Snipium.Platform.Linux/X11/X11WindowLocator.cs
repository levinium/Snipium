using System.Text;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Platform.Linux.Native;

namespace Snipium.Platform.Linux.X11;

/// <summary>
/// Lists top-level windows through the EWMH properties every mainstream X11 window manager
/// keeps on the root window (<c>_NET_CLIENT_LIST_STACKING</c>, <c>_NET_ACTIVE_WINDOW</c>), so
/// we see application windows rather than the window manager's frame windows. Bounds include
/// the window manager's decorations (<c>_NET_FRAME_EXTENTS</c>) and exclude GTK's invisible
/// client-side shadow (<c>_GTK_FRAME_EXTENTS</c>), so a window capture looks like the window.
/// </summary>
internal sealed class X11WindowLocator(X11Session session) : IWindowLocator
{
    private static readonly int OwnPid = Environment.ProcessId;

    public bool IsSupported => session.Display is not null;

    public IReadOnlyList<WindowInfo> GetVisibleWindows()
    {
        if (session.Display is null) return [];
        return session.Use(display =>
        {
            var stacking = display.GetLongs(display.Root, "_NET_CLIENT_LIST_STACKING", Xlib.XA_WINDOW)
                           ?? display.GetLongs(display.Root, "_NET_CLIENT_LIST", Xlib.XA_WINDOW)
                           ?? [];
            var currentDesktop = display.GetLongs(display.Root, "_NET_CURRENT_DESKTOP", Xlib.XA_CARDINAL) is [var d, ..] ? d : (nuint?)null;
            var result = new List<WindowInfo>();
            // The list is bottom-to-top; the contract wants front-most first.
            for (var i = stacking.Length - 1; i >= 0; i--)
            {
                var info = Describe(display, stacking[i], currentDesktop, requireVisible: true);
                if (info is not null) result.Add(info);
            }
            return (IReadOnlyList<WindowInfo>)result;
        });
    }

    public WindowInfo? GetForegroundWindow()
    {
        if (session.Display is null) return null;
        return session.Use(display =>
            display.GetLongs(display.Root, "_NET_ACTIVE_WINDOW", Xlib.XA_WINDOW) is [var w, ..] && w != 0
                ? Describe(display, w, null, requireVisible: false)
                : null);
    }

    private static WindowInfo? Describe(X11Display display, nuint window, nuint? currentDesktop, bool requireVisible)
    {
        var pid = display.GetLongs(window, "_NET_WM_PID", Xlib.XA_CARDINAL) is [var p, ..] ? (int)p : 0;
        if (pid == OwnPid) return null;

        var types = display.GetLongs(window, "_NET_WM_WINDOW_TYPE", Xlib.XA_ATOM) ?? [];
        if (types.Contains(display.Atom("_NET_WM_WINDOW_TYPE_DESKTOP")) || types.Contains(display.Atom("_NET_WM_WINDOW_TYPE_DOCK"))) return null;

        if (requireVisible)
        {
            var states = display.GetLongs(window, "_NET_WM_STATE", Xlib.XA_ATOM) ?? [];
            if (states.Contains(display.Atom("_NET_WM_STATE_HIDDEN"))) return null;
            // 0xFFFFFFFF means "on all desktops".
            if (currentDesktop is { } cd && display.GetLongs(window, "_NET_WM_DESKTOP", Xlib.XA_CARDINAL) is [var wd, ..]
                && wd != 0xFFFFFFFF && wd != cd) return null;
        }

        // A window that vanished between listing and now raises BadWindow, which our error
        // handler swallows; the call then reports failure and we skip it.
        if (Xlib.XGetWindowAttributes(display.Handle, window, out var attributes) == 0) return null;
        if (requireVisible && attributes.map_state != Xlib.IsViewable) return null;
        if (Xlib.XTranslateCoordinates(display.Handle, window, display.Root, 0, 0, out var x, out var y, out _) == 0) return null;

        var bounds = new PixelRect(x, y, attributes.width, attributes.height);
        if (display.GetLongs(window, "_NET_FRAME_EXTENTS", Xlib.XA_CARDINAL) is [var l, var r, var t, var b, ..])
        {
            bounds = new PixelRect(bounds.X - (int)l, bounds.Y - (int)t, bounds.Width + (int)(l + r), bounds.Height + (int)(t + b));
        }
        // Mutter sets _NET_FRAME_EXTENTS to zeros for client-side-decorated windows, so check
        // both rather than one or the other; in practice only one is ever non-zero.
        if (display.GetLongs(window, "_GTK_FRAME_EXTENTS", Xlib.XA_CARDINAL) is [var gl, var gr, var gt, var gb, ..])
        {
            bounds = new PixelRect(bounds.X + (int)gl, bounds.Y + (int)gt, bounds.Width - (int)(gl + gr), bounds.Height - (int)(gt + gb));
        }
        if (bounds.IsEmpty) return null;

        var title = display.GetText(window, "_NET_WM_NAME", display.Atom("UTF8_STRING"), Encoding.UTF8)
                    ?? display.GetText(window, "WM_NAME", Xlib.AnyPropertyType, Encoding.Latin1)
                    ?? "";
        return new WindowInfo((nint)window, title, ProcessName(pid), bounds);
    }

    private static string ProcessName(int pid)
    {
        if (pid <= 0) return "";
        try { return File.ReadAllText($"/proc/{pid}/comm").Trim(); }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }
}
