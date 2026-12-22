using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Core.Imaging;

namespace Snipium.Platform.Windows;

/// <summary>
/// Pictures the Windows compositor (DirectComposition) keeps and moves by itself. Moving, clipping
/// or stretching one costs next to nothing, where repainting a 4K window takes a slow graphics
/// card a whole frame. Nothing shows until <see cref="Commit"/>, which applies every change since
/// the last one, on every window, in the same frame.
/// <para>All positions are device pixels from the window's top-left. Not thread-safe, except
/// <see cref="WaitForCommit"/>.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsComposition : IDisposable
{
    private const uint Bgra8 = 87;      // DXGI_FORMAT_B8G8R8A8_UNORM
    private const uint Premultiplied = 1;
    private const uint IgnoreAlpha = 3;

    private static readonly Guid DxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid CompositionDeviceId = new("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
    private static readonly Guid Texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly List<nint> _owned = [];
    private nint _d3d;
    private nint _context;
    private nint _device;

    public WindowsComposition()
    {
        try
        {
            // Hardware only: without a graphics card this has no advantage over ordinary drawing.
            Check(D3D11CreateDevice(0, 1, 0, 0x20 /* BGRA */, 0, 0, 7, out _d3d, out _, out _context));
            nint dxgi;
            fixed (Guid* id = &DxgiDeviceId) Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(_d3d, 0))(_d3d, id, &dxgi));
            try { Check(DCompositionCreateDevice(dxgi, CompositionDeviceId, out _device)); }
            finally { Release(dxgi); }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The root of what's drawn over everything the window itself draws.</summary>
    public Sprite AddWindow(nint hwnd)
    {
        nint target;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Method(_device, 6))(_device, hwnd, 1, &target));
        _owned.Add(target);
        var root = new Sprite(this);
        Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(target, 3))(target, root.Handle));
        return root;
    }

    /// <summary>A picture sprites can show. Opaque ones ignore the alpha they're given.</summary>
    public Surface CreateSurface(int width, int height, bool opaque)
    {
        nint surface;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, nint*, int>)Method(_device, 8))(
            _device, (uint)width, (uint)height, Bgra8, opaque ? IgnoreAlpha : Premultiplied, &surface));
        return new Surface(this, surface, width, height);
    }

    public void Commit() => Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(_device, 3))(_device));

    /// <summary>Blocks until the compositor has taken up the last commit: the moment to send the
    /// next, so commits neither queue up nor miss a frame. May be called on any thread.</summary>
    public void WaitForCommit() => Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(_device, 4))(_device));

    public void Dispose()
    {
        for (var i = _owned.Count - 1; i >= 0; i--) Release(_owned[i]);
        _owned.Clear();
        // Letting go is a change like any other: without a last commit Windows never hears of it
        // and keeps the device and every monitor's picture. The result doesn't matter here, as
        // the graphics card may already be gone.
        if (_device != 0) _ = ((delegate* unmanaged[Stdcall]<nint, int>)Method(_device, 3))(_device);
        Release(_device);
        Release(_context);
        Release(_d3d);
        _device = _context = _d3d = 0;
    }

    private static void* Method(nint obj, int index) => (*(void***)obj)[index];

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    private static void Release(nint obj)
    {
        if (obj != 0) Marshal.Release(obj);
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint levels, uint levelCount,
        uint sdkVersion, out nint device, out int level, out nint context);

    [LibraryImport("dcomp.dll")]
    private static partial int DCompositionCreateDevice(nint dxgiDevice, in Guid id, out nint device);

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Offset { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF { public float Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Matrix { public float M11, M12, M21, M22, Dx, Dy; }

    /// <summary>A picture held by the graphics card.</summary>
    public sealed class Surface : IDisposable
    {
        private readonly WindowsComposition _owner;
        internal nint Handle { get; private set; }

        internal Surface(WindowsComposition owner, nint handle, int width, int height)
        {
            _owner = owner;
            Handle = handle;
            Width = width;
            Height = height;
            owner._owned.Add(handle);
        }

        public int Width { get; }
        public int Height { get; }

        /// <summary>Replaces the whole picture with BGRA pixels (premultiplied unless opaque).</summary>
        public void Write(ReadOnlySpan<byte> pixels, int stride)
        {
            if (pixels.Length < (long)stride * (Height - 1) + Width * 4) throw new ArgumentException("Too few pixels for the surface.", nameof(pixels));
            nint texture;
            Offset at;
            fixed (Guid* id = &Texture2DId)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, void*, Guid*, nint*, Offset*, int>)Method(Handle, 3))(Handle, null, id, &texture, &at));
            }
            try
            {
                // Windows may hand out a part of a larger shared texture, hence the offset.
                var box = new Box { Left = (uint)at.X, Top = (uint)at.Y, Front = 0, Right = (uint)(at.X + Width), Bottom = (uint)(at.Y + Height), Back = 1 };
                fixed (byte* p = pixels)
                {
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, Box*, void*, uint, uint, void>)Method(_owner._context, 48))(
                        _owner._context, texture, 0, &box, p, (uint)stride, 0);
                }
            }
            finally
            {
                Release(texture);
                Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(Handle, 4))(Handle));
            }
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            _owner._owned.Remove(Handle);
            Release(Handle);
            Handle = 0;
        }
    }

    /// <summary>One movable piece: a surface, where it is, how it's stretched and clipped. Later
    /// children are in front of earlier ones.</summary>
    public sealed class Sprite
    {
        private readonly WindowsComposition _owner;
        private Surface? _surface;
        private (float X, float Y, float ScaleX, float ScaleY)? _placed;
        private PixelRect? _clip;
        private Sprite? _front;
        internal nint Handle { get; }

        internal Sprite(WindowsComposition owner)
        {
            _owner = owner;
            nint visual;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(owner._device, 7))(owner._device, &visual));
            Handle = visual;
            owner._owned.Add(visual);
            // Whole pixels, hard edges: everything is placed 1:1.
            Check(((delegate* unmanaged[Stdcall]<nint, int, int>)Method(visual, 11))(visual, 0));
            Check(((delegate* unmanaged[Stdcall]<nint, int, int>)Method(visual, 12))(visual, 1));
        }

        public Sprite AddChild()
        {
            var child = new Sprite(_owner);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int, nint, int>)Method(Handle, 16))(Handle, child.Handle, 1, _front?.Handle ?? 0));
            _front = child;
            return child;
        }

        /// <summary>What it shows; null hides it.</summary>
        public void Show(Surface? surface)
        {
            if (ReferenceEquals(surface, _surface)) return;
            _surface = surface;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(Handle, 15))(Handle, surface?.Handle ?? 0));
        }

        public void MoveTo(int x, int y) => Place(x, y, 1, 1);

        /// <summary>Stretches the surface over the given area.</summary>
        public void Fill(PixelRect area) =>
            Place(area.X, area.Y, (float)area.Width / _surface!.Width, (float)area.Height / _surface.Height);

        private void Place(float x, float y, float scaleX, float scaleY)
        {
            if (_placed == (x, y, scaleX, scaleY)) return;
            _placed = (x, y, scaleX, scaleY);
            var m = new Matrix { M11 = scaleX, M22 = scaleY, Dx = x, Dy = y };
            Check(((delegate* unmanaged[Stdcall]<nint, Matrix*, int>)Method(Handle, 8))(Handle, &m));
        }

        /// <summary>Shows only this part, in the sprite's own pixels.</summary>
        public void Clip(PixelRect area)
        {
            if (_clip == area) return;
            _clip = area;
            var r = new RectF { Left = area.X, Top = area.Y, Right = area.Right, Bottom = area.Bottom };
            Check(((delegate* unmanaged[Stdcall]<nint, RectF*, int>)Method(Handle, 14))(Handle, &r));
        }
    }
}
