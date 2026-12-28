using Avalonia.Threading;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio;

/// <summary>An error that nobody expected goes to errors.txt in the data folder, and the program stays open.</summary>
public static class ErrorLog
{
    const int Most = 40;                    // entries of one run
    const long Biggest = 512 * 1024;        // then the file starts anew
    static readonly Lock Gate = new();
    static int _written;

    /// <summary>A short message for the status bar, on the window's thread.</summary>
    public static event Action<string>? Happened;

    /// <summary>Errors on other threads: written down before the program closes.</summary>
    public static void Start()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception); e.SetObserved(); };
    }

    /// <summary>Errors of the window: written down, shown in the status bar, and the program goes on.</summary>
    public static void Watch() => Dispatcher.UIThread.UnhandledException += (_, e) =>
    {
        e.Handled = true;
        Write(e.Exception);
        try { Happened?.Invoke($"Something went wrong: {e.Exception.Message} (written to {AppPaths.ErrorLog})"); }
        catch (Exception) { }       // the window itself is broken
    };

    static void Write(Exception? e)
    {
        if (e != null) LiveLog.Problem("error", e.ToString());
        if (e == null || Interlocked.Increment(ref _written) > Most) return;
        lock (Gate)
            try
            {
                var file = new FileInfo(AppPaths.ErrorLog);
                var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  version {BlenderLink.ProgramVersion}{Environment.NewLine}{e}{Environment.NewLine}{Environment.NewLine}";
                if (file.Exists && file.Length > Biggest) File.WriteAllText(file.FullName, text); else File.AppendAllText(file.FullName, text);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
