using System.Runtime.InteropServices;

namespace CS2WeaponStudio.View3D;

/// <summary>Work beside the 3D view: with less priority than the threads that draw, so that loading never takes a picture's time.</summary>
public static class Worker
{
    static int _busy;
    /// <summary>Something is being read or made right now.</summary>
    public static bool Busy => Volatile.Read(ref _busy) > 0;

    public static Task Run(Action work, CancellationToken ct = default) => Run(() => { work(); return 0; }, ct);

    public static Task<T> Run<T>(Func<T> work, CancellationToken ct = default) => Task.Run(() =>
    {
        Interlocked.Increment(ref _busy);
        try { using var _ = Lower(); return work(); }
        finally { Interlocked.Decrement(ref _busy); }
    }, ct);

    /// <summary>The thread it is called on works with less priority until Dispose.</summary>
    public static Lowered Lower() => new(Thread.CurrentThread);

    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] static extern uint timeEndPeriod(uint ms);
    static bool _fine;

    /// <summary>While pictures are drawn Windows has to keep time to the millisecond. Before .NET tidies up its memory it waits "1 ms"
    /// for a loading thread to stop; with Windows' usual clock that takes up to 15.6 ms, sometimes three times in a row, and the view
    /// stands still.</summary>
    public static void FineClock(bool on)
    {
        if (on == _fine || !OperatingSystem.IsWindows()) return;
        _fine = on;
        _ = on ? timeBeginPeriod(1) : timeEndPeriod(1);
    }

    public readonly struct Lowered : IDisposable
    {
        readonly Thread _thread;
        readonly ThreadPriority _was;
        internal Lowered(Thread t) { (_thread, _was) = (t, t.Priority); t.Priority = ThreadPriority.BelowNormal; }
        public void Dispose() => _thread.Priority = _was;
    }
}
