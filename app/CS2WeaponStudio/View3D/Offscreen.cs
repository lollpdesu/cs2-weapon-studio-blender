using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace CS2WeaponStudio.View3D;

/// <summary>An OpenGL context without a window, for the self-tests: the same ANGLE library the window uses.</summary>
public sealed unsafe class Offscreen : IDisposable
{
    const string Lib = "av_libglesv2";
    [DllImport(Lib, EntryPoint = "EGL_GetPlatformDisplayEXT")] static extern IntPtr GetPlatformDisplay(int platform, IntPtr native, int* attribs);
    [DllImport(Lib, EntryPoint = "EGL_Initialize")] static extern int Initialize(IntPtr d, int* major, int* minor);
    [DllImport(Lib, EntryPoint = "EGL_ChooseConfig")] static extern int ChooseConfig(IntPtr d, int* attribs, IntPtr* configs, int size, int* count);
    [DllImport(Lib, EntryPoint = "EGL_CreateContext")] static extern IntPtr CreateContext(IntPtr d, IntPtr config, IntPtr share, int* attribs);
    [DllImport(Lib, EntryPoint = "EGL_CreatePbufferSurface")] static extern IntPtr CreatePbuffer(IntPtr d, IntPtr config, int* attribs);
    [DllImport(Lib, EntryPoint = "EGL_MakeCurrent")] static extern int MakeCurrent(IntPtr d, IntPtr draw, IntPtr read, IntPtr ctx);
    [DllImport(Lib, EntryPoint = "EGL_GetProcAddress")] static extern IntPtr GetProc([MarshalAs(UnmanagedType.LPStr)] string name);

    public Gl Gl { get; }
    readonly int _fbo, _rb;
    readonly LinuxContext? _linux;
    readonly IntPtr _display, _context, _surface, _device, _wrapped;          // only for a device of its own
    [DllImport(Lib, EntryPoint = "EGL_DestroyContext")] static extern int DestroyContext(IntPtr d, IntPtr c);
    [DllImport(Lib, EntryPoint = "EGL_DestroySurface")] static extern int DestroySurface(IntPtr d, IntPtr s);
    [DllImport(Lib, EntryPoint = "EGL_Terminate")] static extern int Terminate(IntPtr d);
    [DllImport(Lib, EntryPoint = "EGL_ReleaseDeviceANGLE")] static extern int ReleaseDevice(IntPtr device);
    public int Width { get; }
    public int Height { get; }
    public int Fbo => _fbo;

    [DllImport(Lib, EntryPoint = "EGL_CreateDeviceANGLE")] static extern IntPtr CreateDevice(int type, IntPtr device, IntPtr* attribs);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint levelCount, uint sdk, IntPtr* device, int* level, IntPtr* context);

    [DllImport(Lib, EntryPoint = "EGL_GetCurrentDisplay")] static extern IntPtr GetCurrentDisplay();
    [DllImport(Lib, EntryPoint = "EGL_QueryDisplayAttribEXT")] static extern int QueryDisplay(IntPtr d, int attribute, IntPtr* value);
    [DllImport(Lib, EntryPoint = "EGL_QueryDeviceAttribEXT")] static extern int QueryDevice(IntPtr d, int attribute, IntPtr* value);

    /// <summary>The graphics adapter and the Direct3D feature level of the context that is current on this thread. Finished
    /// shader programs are only taken by a device that is the same in both.</summary>
    public static (IntPtr Adapter, int Level)? CurrentDevice()
    {
        IntPtr egl, dev, dxgi, adapter;
        if (QueryDisplay(GetCurrentDisplay(), 0x322C, &egl) == 0 || QueryDevice(egl, 0x33A1, &dev) == 0 || dev == IntPtr.Zero) return null;
        var v = *(IntPtr**)dev;
        int level = ((delegate* unmanaged<IntPtr, int>)v[37])(dev);                    // ID3D11Device::GetFeatureLevel
        var id = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");                     // IDXGIDevice
        if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)v[0])(dev, &id, &dxgi) < 0) return null;
        var dv = *(IntPtr**)dxgi;
        int hr = ((delegate* unmanaged<IntPtr, IntPtr*, int>)dv[7])(dxgi, &adapter);   // IDXGIDevice::GetAdapter
        ((delegate* unmanaged<IntPtr, uint>)dv[2])(dxgi);
        return hr < 0 ? null : (adapter, level);
    }

    /// <summary>A graphics device nobody else uses, on the first graphics card.</summary>
    public static readonly (IntPtr Adapter, int Level)? Own = (IntPtr.Zero, 0xb000);

    /// <summary>device: a graphics device of its own on this adapter, so another thread can use the context.</summary>
    public Offscreen(int w, int h, (IntPtr Adapter, int Level)? device = null)
    {
        Width = w;
        Height = h;
        if (!OperatingSystem.IsWindows())
        {
            _linux = new LinuxContext();
            Gl = new Gl(LinuxContext.Proc, true);
            (_rb, _fbo) = Target(w, h);
            return;
        }
        IntPtr dpy;
        if (device is { } own)
        {
            int got, level = own.Level;
            IntPtr dev, ctx11;
            if (D3D11CreateDevice(own.Adapter, own.Adapter == IntPtr.Zero ? 1 : 0, IntPtr.Zero, 0, &level, 1, 7, &dev, &got, &ctx11) < 0) throw new InvalidOperationException("no Direct3D 11 device");
            ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)ctx11)[2])(ctx11);
            var wrapped = CreateDevice(0x33A1, dev, null);
            dpy = GetPlatformDisplay(0x313F, wrapped, null);
            if (own.Adapter == IntPtr.Zero) (_display, _device, _wrapped) = (dpy, dev, wrapped);
        }
        else
        {
            var pa = stackalloc int[] { 0x3203, 0x3208, 0x3038 };                      // ANGLE on Direct3D 11
            dpy = GetPlatformDisplay(0x3202, IntPtr.Zero, pa);
        }
        int a, b, n;
        if (Initialize(dpy, &a, &b) == 0) throw new InvalidOperationException("EGL not started");
        var ca = stackalloc int[] { 0x3033, 1, 0x3040, 0x40, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3038 };
        IntPtr cfg;
        ChooseConfig(dpy, ca, &cfg, 1, &n);
        var xa = stackalloc int[] { 0x3098, 3, 0x3038 };
        var ctx = CreateContext(dpy, cfg, IntPtr.Zero, xa);
        var sa = stackalloc int[] { 0x3057, 16, 0x3056, 16, 0x3038 };
        var surf = CreatePbuffer(dpy, cfg, sa);
        if (MakeCurrent(dpy, surf, surf, ctx) == 0) throw new InvalidOperationException("EGL context not current");
        if (_display != IntPtr.Zero) (_context, _surface) = (ctx, surf);
        Gl = new Gl(GetProc, true);
        (_rb, _fbo) = Target(w, h);
    }

    (int, int) Target(int w, int h)
    {
        int rb = Gl.GenRenderbuffer(), fbo = Gl.GenFramebuffer();
        Gl.RenderbufferStorage(rb, 0, Gl.RGBA8, w, h);
        Gl.BindFramebuffer(Gl.FRAMEBUFFER, fbo);
        Gl.FramebufferRenderbuffer(Gl.COLOR_ATTACHMENT0, rb);
        return (rb, fbo);
    }

    public void Save(string path)
    {
        Gl.BindFramebuffer(Gl.FRAMEBUFFER, _fbo);
        var px = new byte[Width * Height * 4];
        Gl.ReadPixels(0, 0, Width, Height, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
        using var bmp = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var to = new Span<byte>((void*)bmp.GetPixels(), px.Length);
        int row = Width * 4;
        for (int y = 0; y < Height; y++) px.AsSpan((Height - 1 - y) * row, row).CopyTo(to.Slice(y * row, row));
        using var f = File.Create(path);
        bmp.Encode(f, SKEncodedImageFormat.Png, 100);
    }

    public void Dispose()
    {
        Gl.DeleteFramebuffer(_fbo);
        Gl.DeleteRenderbuffer(_rb);
        _linux?.Dispose();
        if (_display == IntPtr.Zero) return;
        MakeCurrent(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        DestroySurface(_display, _surface);
        DestroyContext(_display, _context);
        Terminate(_display);
        ReleaseDevice(_wrapped);
        ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)_device)[2])(_device);
    }
}

/// <summary>Camera matrices as OpenGL wants them (row vectors, depth from -1 to 1).</summary>
public static class Cam
{
    public static Matrix4x4 Perspective(float fovY, float aspect, float near, float far)
    {
        float f = 1 / MathF.Tan(fovY / 2);
        return new Matrix4x4(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (far + near) / (near - far), -1, 0, 0, 2 * far * near / (near - far), 0);
    }
}
