using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CS2WeaponStudio.View3D;

/// <summary>How many pictures a second the 3D view draws: as many as the monitor shows, or fewer if somebody chose that in the settings. Windows
/// holds the view to the monitor by itself, and a second clock beside that would only make it stutter; so the view waits by its own clock only
/// for a lower rate, or where the system doesn't hold it (on Wayland it drew thousands).</summary>
public static class ScreenRate
{
    /// <summary>What is drawn while the monitor's rate isn't known.</summary>
    public const int Unknown = 120;
    public static readonly int[] Steps = [60, 75, 90, 100, 120, 144, 165, 180, 240, 360];

    /// <summary>The monitor's rate; 0: not known.</summary>
    public static double Monitor { get; private set; }
    /// <summary>Chosen in the settings; 0: the monitor's.</summary>
    public static int Wanted { get; set; }

    static readonly double Fixed = double.TryParse(Environment.GetEnvironmentVariable("CS2WS_RATE"), CultureInfo.InvariantCulture, out var r) && r is >= 10 and <= 1000 ? r : 0;    // for tests
    static bool _held = OperatingSystem.IsWindows();        // the system waits for the monitor
    static int _tooMany;
    static bool _asked;
    static string _told = "";

    /// <summary>The rate the view has to keep by its own clock; 0: the system does it.</summary>
    public static double Hold
    {
        get
        {
            if (Fixed > 0) return Fixed;
            if (_held && (Wanted == 0 || Monitor > 0 && Wanted >= Monitor - 1)) return 0;
            double rate = Wanted > 0 ? Wanted : Monitor > 0 ? Monitor : Unknown;
            return OperatingSystem.IsWindows() && Monitor > 0 ? Math.Min(rate, Monitor) : rate;
        }
    }

    /// <summary>Asks for the rate of the monitor the window is on. Not on the window's thread: it can take a while.</summary>
    public static void Look(nint window)
    {
        double rate = Monitor;
        if (OperatingSystem.IsWindows()) rate = FromWindows(window);
        else if (OperatingSystem.IsLinux() && !_asked) { _asked = true; rate = FromX11(); }
        Monitor = rate is >= 24 and <= 1000 ? rate : 0;
        var now = (Monitor > 0 ? $"the monitor shows {Monitor:0} pictures a second" : "the monitor's rate isn't known") + (Wanted > 0 ? $", {Wanted} are chosen" : "") + (Hold > 0 ? $", the view draws {Hold:0}" : ", the system holds the view to it");
        if (now == _told) return;
        _told = now;
        LiveLog.Note("3d", now);
    }

    /// <summary>How many were drawn lately. More than the monitor shows, twice in a row: nothing holds the view.</summary>
    public static void Drawn(double rate)
    {
        if (!_held || Monitor <= 0) return;
        _tooMany = rate > Monitor * 1.15 ? _tooMany + 1 : 0;
        if (_tooMany >= 2) _held = false;
    }

    static double FromWindows(nint window)
    {
        try
        {
            // MONITORINFOEXW, then DEVMODEW: only the size to fill in and one value of each
            var info = new byte[104];
            BitConverter.TryWriteBytes(info, 104);
            if (window == 0 || !GetMonitorInfoW(MonitorFromWindow(window, 2), info)) return 0;
            var device = Encoding.Unicode.GetString(info, 40, 64).TrimEnd('\0');
            var mode = new byte[220];
            BitConverter.TryWriteBytes(mode.AsSpan(68), (ushort)220);
            // 0 and 1 mean "the usual one"
            return EnumDisplaySettingsW(device, -1, mode) && BitConverter.ToInt32(mode, 184) is > 1 and var hz ? hz : 0;
        }
        catch (EntryPointNotFoundException) { return 0; }
    }

    /// <summary>X11 knows the rate, also the one inside a Wayland desktop. 0: there is none.</summary>
    static double FromX11()
    {
        try
        {
            var display = XOpenDisplay(0);
            if (display == 0) return 0;
            try
            {
                var info = XRRGetScreenInfo(display, XDefaultRootWindow(display));
                if (info == 0) return 0;
                double rate = XRRConfigCurrentRate(info);
                XRRFreeScreenConfigInfo(info);
                return rate;
            }
            finally { XCloseDisplay(display); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return 0; }
    }

    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetMonitorInfoW(nint monitor, [In, Out] byte[] info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool EnumDisplaySettingsW(string device, int mode, [In, Out] byte[] values);
    [DllImport("libX11.so.6")] static extern nint XOpenDisplay(nint name);
    [DllImport("libX11.so.6")] static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] static extern int XCloseDisplay(nint display);
    [DllImport("libXrandr.so.2")] static extern nint XRRGetScreenInfo(nint display, nint window);
    [DllImport("libXrandr.so.2")] static extern short XRRConfigCurrentRate(nint info);
    [DllImport("libXrandr.so.2")] static extern void XRRFreeScreenConfigInfo(nint info);
}
