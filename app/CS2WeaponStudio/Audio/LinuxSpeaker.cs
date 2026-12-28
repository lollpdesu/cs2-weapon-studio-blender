using System.Runtime.InteropServices;

namespace CS2WeaponStudio.Audio;

/// <summary>A sound device that takes 16-bit sound, left and right in turn, and waits while it has enough.</summary>
public interface ISpeaker : IDisposable
{
    string Name { get; }
    /// <summary>False: the device is gone.</summary>
    bool Write(ReadOnlySpan<short> sound);
}

/// <summary>The standard device on Linux: through PulseAudio's interface, which PipeWire has as well, else through ALSA. Both are libraries of
/// the system; where one is missing, or nobody answers, the other is tried.</summary>
public static unsafe class LinuxSpeaker
{
    const int Latency = 50;             // milliseconds of sound on the way to the device

    /// <summary>why: what each of them said, if none works.</summary>
    public static ISpeaker? Open(out string why)
    {
        why = "";
        foreach (var (name, open) in new (string, Func<(ISpeaker?, string)>)[] { ("PulseAudio or PipeWire", Pulse.Open), ("ALSA", Alsa.Open) })
        {
            string said;
            try
            {
                (var speaker, said) = open();
                if (speaker != null) return speaker;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { said = "its library isn't there"; }
            why += (why.Length > 0 ? "; " : "") + name + ": " + said;
        }
        return null;
    }

    sealed class Pulse(nint stream) : ISpeaker
    {
        const string Lib = "libpulse-simple.so.0";
        [StructLayout(LayoutKind.Sequential)] struct Spec { public int Format; public uint Rate; public byte Channels; }
        [StructLayout(LayoutKind.Sequential)] struct Buffer { public uint Most, Target, Before, Least, Piece; }
        [DllImport(Lib)] static extern nint pa_simple_new(nint server, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int direction, nint device, [MarshalAs(UnmanagedType.LPUTF8Str)] string stream, in Spec spec, nint map, in Buffer buffer, out int error);
        [DllImport(Lib)] static extern int pa_simple_write(nint stream, short* data, nuint bytes, out int error);
        [DllImport(Lib)] static extern void pa_simple_free(nint stream);

        public string Name => "PulseAudio's interface (PulseAudio or PipeWire)";

        public static (ISpeaker?, string) Open()
        {
            const uint Usual = uint.MaxValue;
            var spec = new Spec { Format = 3, Rate = Pcm.Rate, Channels = 2 };          // 3: 16 bits, little end first
            var buffer = new Buffer { Most = Usual, Target = Pcm.Rate * 4 * Latency / 1000, Before = Usual, Least = Usual, Piece = Usual };
            var s = pa_simple_new(0, "CS2 Weapon Studio", 1, 0, "Weapon sounds", spec, 0, buffer, out int error);          // 1: to play
            return s != 0 ? (new Pulse(s), "") : (null, "error " + error);
        }

        public bool Write(ReadOnlySpan<short> sound)
        {
            fixed (short* d = sound) return pa_simple_write(stream, d, (nuint)(sound.Length * 2), out _) >= 0;
        }

        public void Dispose() => pa_simple_free(stream);
    }

    sealed class Alsa(nint device) : ISpeaker
    {
        const string Lib = "libasound.so.2";
        [DllImport(Lib)] static extern int snd_pcm_open(out nint device, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int direction, int mode);
        [DllImport(Lib)] static extern int snd_pcm_set_params(nint device, int format, int access, uint channels, uint rate, int resample, uint latency);
        [DllImport(Lib)] static extern nint snd_pcm_writei(nint device, short* data, nuint frames);
        [DllImport(Lib)] static extern int snd_pcm_recover(nint device, int error, int silent);
        [DllImport(Lib)] static extern int snd_pcm_close(nint device);

        public string Name => "ALSA";

        public static (ISpeaker?, string) Open()
        {
            int e = snd_pcm_open(out var d, "default", 0, 0);           // to play, and writing waits
            if (e < 0) return (null, "error " + e);
            e = snd_pcm_set_params(d, 2, 3, 2, Pcm.Rate, 1, Latency * 1000);            // 16 bits, little end first; left and right in turn
            if (e >= 0) return (new Alsa(d), "");
            snd_pcm_close(d);
            return (null, "error " + e);
        }

        public bool Write(ReadOnlySpan<short> sound)
        {
            fixed (short* d = sound)
                for (int at = 0, all = sound.Length / 2; at < all;)
                {
                    var n = snd_pcm_writei(device, d + at * 2, (nuint)(all - at));
                    // it ran dry, or the computer slept: it goes on
                    if (n < 0 && snd_pcm_recover(device, (int)n, 1) < 0) return false;
                    if (n > 0) at += (int)n;
                }
            return true;
        }

        public void Dispose() => snd_pcm_close(device);
    }
}
