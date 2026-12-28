using System.Runtime.InteropServices;

namespace CS2WeaponStudio.View3D;

/// <summary>An OpenGL ES context without a window on Linux, through the system's own EGL. It has a connection of its own to the graphics card, so the window's
/// one (X11 or Wayland) isn't touched.</summary>
public sealed unsafe class LinuxContext : IDisposable
{
    const string Lib = "libEGL.so.1";
    [DllImport(Lib)] static extern IntPtr eglGetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);
    [DllImport(Lib)] static extern int eglInitialize(IntPtr d, int* major, int* minor);
    [DllImport(Lib)] static extern int eglBindAPI(uint api);
    [DllImport(Lib)] static extern int eglChooseConfig(IntPtr d, int* attribs, IntPtr* configs, int size, int* count);
    [DllImport(Lib)] static extern IntPtr eglCreateContext(IntPtr d, IntPtr config, IntPtr share, int* attribs);
    [DllImport(Lib)] static extern IntPtr eglCreatePbufferSurface(IntPtr d, IntPtr config, int* attribs);
    [DllImport(Lib)] static extern int eglMakeCurrent(IntPtr d, IntPtr draw, IntPtr read, IntPtr context);
    [DllImport(Lib)] static extern int eglDestroyContext(IntPtr d, IntPtr c);
    [DllImport(Lib)] static extern int eglDestroySurface(IntPtr d, IntPtr s);
    [DllImport(Lib)] static extern int eglReleaseThread();

    readonly IntPtr _display, _context, _surface;

    public static IntPtr Proc(string name) => eglGetProcAddress(name);

    public LinuxContext()
    {
        var open = (delegate* unmanaged<int, IntPtr, int*, IntPtr>)eglGetProcAddress("eglGetPlatformDisplayEXT");
        if (open == null) throw new InvalidOperationException("this system's EGL can't work without a window");
        var why = "no graphics card answers";
        // Mesa's way without a screen first, then the graphics cards one by one (NVIDIA)
        var ways = new List<(int Platform, IntPtr What)> { (0x31DD, IntPtr.Zero) };
        var query = (delegate* unmanaged<int, IntPtr*, int*, int>)eglGetProcAddress("eglQueryDevicesEXT");
        var devices = stackalloc IntPtr[8];
        int found = 0;
        if (query != null && query(8, devices, &found) != 0) for (int i = 0; i < found; i++) ways.Add((0x313F, devices[i]));
        foreach (var (platform, what) in ways)
        {
            int a, b, n = 0;
            var d = open(platform, what, null);
            if (d == IntPtr.Zero || eglInitialize(d, &a, &b) == 0) continue;
            eglBindAPI(0x30A0);                                                         // OpenGL ES
            IntPtr config = IntPtr.Zero;
            var want = stackalloc int[] { 0x3033, 1, 0x3040, 0x40, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3038 };
            if (eglChooseConfig(d, want, &config, 1, &n) == 0 || n == 0)
            {
                want[1] = 0;                                                            // without any surface
                if (eglChooseConfig(d, want, &config, 1, &n) == 0 || n == 0) { why = "it has no fitting format"; continue; }
            }
            var version = stackalloc int[] { 0x3098, 3, 0x3038 };
            var context = eglCreateContext(d, config, IntPtr.Zero, version);
            if (context == IntPtr.Zero) { why = "it has no OpenGL ES 3"; continue; }
            var size = stackalloc int[] { 0x3057, 16, 0x3056, 16, 0x3038 };
            var surface = eglCreatePbufferSurface(d, config, size);
            if (eglMakeCurrent(d, surface, surface, context) == 0) { eglDestroyContext(d, context); why = "its context can't be used"; continue; }
            (_display, _context, _surface) = (d, context, surface);
            return;
        }
        throw new InvalidOperationException("the textures can't be drawn on this graphics card: " + why);
    }

    public void Dispose()
    {
        eglMakeCurrent(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_surface != IntPtr.Zero) eglDestroySurface(_display, _surface);
        eglDestroyContext(_display, _context);
        eglReleaseThread();
    }
}
