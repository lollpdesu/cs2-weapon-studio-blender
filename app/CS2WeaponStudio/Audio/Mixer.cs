using System.Runtime.InteropServices;

namespace CS2WeaponStudio.Audio;

/// <summary>Plays sounds over each other through the standard device. The device is opened with the first sound and closed again when it
/// was quiet for a while. Without a device nothing happens.</summary>
public sealed unsafe class Mixer : IDisposable
{
    const int Frames = Pcm.Rate / 100, Buffers = 4;            // 10 ms each

    sealed class Voice
    {
        public required float[] Data;
        public double At, Step;
        public float Gain;
        public int Wait;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Format { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Block, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public nint Data; public uint Length, Recorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out nint h, int device, in Format f, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint h, Header* w, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint h, Header* w, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(nint h, Header* w, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(nint h);
    [DllImport("winmm.dll")] static extern int waveOutClose(nint h);

    readonly List<Voice> _voices = new();
    readonly AutoResetEvent _wake = new(false);
    Thread? _thread;
    bool _runs;                         // under the lock of _voices
    volatile bool _end;
    volatile float _volume = 0.6f;
    long _retry;                        // no device: not again before this moment

    /// <summary>0 to 1.</summary>
    public float Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 1); }
    public int Playing { get { lock (_voices) return _voices.Count; } }
    /// <summary>For the tests: sounds are only collected, no device is used.</summary>
    public bool Silent { get; set; }
    /// <summary>Opens the device where it isn't Windows' own (null: there is none). The tests put theirs in here.</summary>
    public Func<ISpeaker?>? Speaker { get; init; } = OperatingSystem.IsLinux() ? OpenLinux : null;
    static string _told = "";

    static ISpeaker? OpenLinux()
    {
        var s = LinuxSpeaker.Open(out var why);
        var text = s != null ? "plays through " + s.Name : why;
        if (text != _told)
        {
            _told = text;
            if (s != null) LiveLog.Note("sound", text);
            else LiveLog.Problem("sound", "No sound device answers. " + text);
        }
        return s;
    }

    public void Play(Pcm sound, float gain, float pitch = 1, double delay = 0)
    {
        if (_end || gain <= 0 || sound.Data.Length < 4) return;
        lock (_voices)
        {
            if (_voices.Count >= 24) _voices.RemoveAt(0);
            _voices.Add(new Voice { Data = sound.Data, Step = Math.Clamp(pitch, 0.25f, 4), Gain = gain, Wait = (int)(delay * Pcm.Rate) });
            if (Silent || _runs) return;
            if (Speaker == null && !OperatingSystem.IsWindows() || Environment.TickCount64 < _retry) { _voices.Clear(); return; }
            _runs = true;
            _thread = new Thread(Speaker is { } open ? () => Run(open) : Run) { IsBackground = true, Name = "sound", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    public void Stop() { lock (_voices) _voices.Clear(); }

    /// <summary>The next frames of everything that plays.</summary>
    public void Mix(Span<float> o)
    {
        o.Clear();
        lock (_voices)
        {
            for (int k = _voices.Count - 1; k >= 0; k--)
            {
                var v = _voices[k];
                int n = v.Data.Length / 2;
                for (int i = 0; i < o.Length / 2; i++)
                {
                    if (v.Wait > 0) { v.Wait--; continue; }
                    int a = (int)v.At;
                    if (a >= n - 1) { _voices.RemoveAt(k); break; }
                    float w = (float)(v.At - a);
                    o[i * 2] += (v.Data[a * 2] * (1 - w) + v.Data[a * 2 + 2] * w) * v.Gain;
                    o[i * 2 + 1] += (v.Data[a * 2 + 1] * (1 - w) + v.Data[a * 2 + 3] * w) * v.Gain;
                    v.At += v.Step;
                }
            }
        }
        float volume = _volume * _volume;                      // evenly louder for the ear
        for (int i = 0; i < o.Length; i++)
        {
            // several loud sounds together are held back instead of cut off
            float x = o[i] * volume, m = MathF.Abs(x);
            o[i] = m <= 0.7f ? x : MathF.Sign(x) * (0.7f + 0.3f * MathF.Tanh((m - 0.7f) / 0.3f));
        }
    }

    static void Whole(float[] mixed, Span<short> to)
    {
        for (int s = 0; s < mixed.Length; s++) to[s] = (short)(Math.Clamp(mixed[s], -1, 1) * 32767);
    }

    /// <summary>Through a device that waits by itself while it has enough.</summary>
    void Run(Func<ISpeaker?> open)
    {
        using var speaker = open();
        if (speaker == null)
        {
            lock (_voices) { _voices.Clear(); _runs = false; _retry = Environment.TickCount64 + 5000; }
            return;
        }
        var mixed = new float[Frames * 2];
        var whole = new short[Frames * 2];
        int quiet = 0;
        while (!_end)
        {
            quiet = Playing == 0 ? quiet + 1 : 0;
            Mix(mixed);
            Whole(mixed, whole);
            if (!speaker.Write(whole))
            {
                // the device is gone: the next sound asks for the one there is then
                lock (_voices) { _voices.Clear(); _runs = false; _retry = Environment.TickCount64 + 1000; }
                return;
            }
            if (quiet > 300) lock (_voices) if (_voices.Count == 0) { _runs = false; return; }
        }
    }

    void Run()
    {
        var f = new Format { Tag = 1, Channels = 2, Rate = Pcm.Rate, Bits = 16, Block = 4, Bytes = Pcm.Rate * 4 };
        // the standard device, told through an event when it needs more
        if (waveOutOpen(out var h, -1, f, _wake.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000) != 0)
        {
            lock (_voices) { _voices.Clear(); _runs = false; _retry = Environment.TickCount64 + 5000; }
            return;
        }
        int size = Frames * 4, step = sizeof(Header) + size;
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)(Buffers * step));
        var mixed = new float[Frames * 2];
        const uint Done = 1;
        for (int i = 0; i < Buffers; i++)
        {
            var w = (Header*)(memory + i * step);
            *w = new Header { Data = (nint)(w + 1), Length = (uint)size };
            waveOutPrepareHeader(h, w, sizeof(Header));
            w->Flags |= Done;
        }
        int quiet = 0;
        bool good = true;
        while (good && !_end)
        {
            bool wrote = false;
            for (int i = 0; i < Buffers && good; i++)
            {
                var w = (Header*)(memory + i * step);
                if ((Volatile.Read(ref w->Flags) & Done) == 0) continue;
                quiet = Playing == 0 ? quiet + 1 : 0;
                Mix(mixed);
                Whole(mixed, new Span<short>((void*)w->Data, mixed.Length));
                w->Flags &= ~Done;
                good = waveOutWrite(h, w, sizeof(Header)) == 0;             // false: the device is gone
                wrote = true;
            }
            if (quiet > 300) lock (_voices) if (_voices.Count == 0) { _runs = false; break; }
            if (!wrote) _wake.WaitOne(50);
        }
        waveOutReset(h);
        for (int i = 0; i < Buffers; i++) waveOutUnprepareHeader(h, (Header*)(memory + i * step), sizeof(Header));
        waveOutClose(h);
        NativeMemory.Free(memory);
        if (!good) lock (_voices) { _voices.Clear(); _runs = false; _retry = Environment.TickCount64 + 1000; }
    }

    public void Dispose()
    {
        _end = true;
        _wake.Set();
        _thread?.Join(500);
    }
}
