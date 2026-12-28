using System.Runtime.InteropServices;

namespace CS2WeaponStudio.Audio;

/// <summary>A sound, ready to mix: 44100 a second, left and right in turn.</summary>
public sealed record Pcm(float[] Data)
{
    public const int Rate = 44100;
    public double Seconds => Data.Length / 2.0 / Rate;
}

/// <summary>Makes sound data of the game's files: WAV with 16 bits, or MP3. Windows brings a decoder for that along, the Linux version has its own
/// (NLayer).</summary>
public static unsafe class Decode
{
    public static Pcm? Wav(ReadOnlySpan<byte> file)
    {
        int at = 12, channels = 1, rate = Pcm.Rate, bits = 16;
        while (at + 8 <= file.Length)
        {
            var id = file.Slice(at, 4);
            int size = Math.Min(BitConverter.ToInt32(file[(at + 4)..]), file.Length - at - 8);
            if (size < 0) return null;
            if (id.SequenceEqual("fmt "u8)) (channels, rate, bits) = (BitConverter.ToInt16(file[(at + 10)..]), BitConverter.ToInt32(file[(at + 12)..]), BitConverter.ToInt16(file[(at + 22)..]));
            else if (id.SequenceEqual("data"u8)) return bits == 16 && channels > 0 && rate > 0 ? From(MemoryMarshal.Cast<byte, short>(file.Slice(at + 8, size & ~1)), channels, rate) : null;
            at += 8 + size + (size & 1);
        }
        return null;
    }

    static Pcm From(ReadOnlySpan<short> s, int channels, int rate)
    {
        int n = s.Length / channels;
        int count = (int)((long)n * Pcm.Rate / rate);
        var o = new float[count * 2];
        for (int i = 0; i < count; i++)
        {
            double p = i * (double)rate / Pcm.Rate;
            int a = Math.Min((int)p, n - 1), b = Math.Min(a + 1, n - 1);
            float w = (float)(p - a);
            for (int c = 0; c < 2; c++)
            {
                int k = Math.Min(c, channels - 1);
                o[i * 2 + c] = (s[a * channels + k] * (1 - w) + s[b * channels + k] * w) / 32768f;
            }
        }
        return new(o);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, Bytes;
        public ushort Block, Bits, Extra;
        // MPEGLAYER3WAVEFORMAT
        public ushort Id;
        public uint Flags;
        public ushort Size, Frames, Delay;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public uint Struct, Status;
        public nint User;
        public byte* Src;
        public uint SrcLength, SrcUsed;
        public nint SrcUser;
        public byte* Dst;
        public uint DstLength, DstUsed;
        public nint DstUser;
        public fixed uint Reserved[15];
    }

    [DllImport("msacm32.dll")] static extern int acmStreamOpen(out nint stream, nint driver, Format* src, Format* dst, nint filter, nint callback, nint instance, uint flags);
    [DllImport("msacm32.dll")] static extern int acmStreamPrepareHeader(nint stream, Header* h, uint flags);
    [DllImport("msacm32.dll")] static extern int acmStreamConvert(nint stream, Header* h, uint flags);
    [DllImport("msacm32.dll")] static extern int acmStreamUnprepareHeader(nint stream, Header* h, uint flags);
    [DllImport("msacm32.dll")] static extern int acmStreamClose(nint stream, uint flags);

    static readonly int[] Rates = [44100, 48000, 32000];
    static readonly int[] Kbit1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0], Kbit2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];

    static bool IsFrame(byte[] f, int at) => f[at] == 0xFF && (f[at + 1] & 0xE6) == 0xE2 && f[at + 2] >> 4 is > 0 and < 15 && (f[at + 2] >> 2 & 3) != 3;

    public static Pcm? Mp3(byte[] file) =>
#if NLAYER
        !OperatingSystem.IsWindows() ? Managed(file) :
#endif
        OperatingSystem.IsWindows() ? Windows(file) : null;

#if NLAYER
    public static Pcm? Managed(byte[] file)
    {
        // The first frame can hold a note of the encoder instead of sound. NLayer cuts the silence it tells of, Windows plays it: without the
        // note both begin at the same moment, and FromStart cuts the silence for both alike
        file = (byte[])file.Clone();
        var begin = file.AsSpan(0, Math.Min(file.Length, 4096));
        foreach (var note in new[] { "Xing", "Info", "VBRI" })
            if (begin.IndexOf(System.Text.Encoding.ASCII.GetBytes(note)) is >= 0 and var at) begin.Slice(at, 4).Clear();
        using var mp3 = new NLayer.MpegFile(new MemoryStream(file));
        int channels = mp3.Channels, rate = mp3.SampleRate;
        if (channels is not (1 or 2) || rate <= 0) return null;
        var o = new List<short>(file.Length * 6);
        var buffer = new float[1152 * 16];
        for (int n; (n = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0;)
            for (int i = 0; i < n; i++) o.Add((short)MathF.Round(Math.Clamp(buffer[i] * 32768, -32768, 32767)));
        return FromStart(o, channels, rate);
    }
#endif

    /// <summary>Every MP3 begins with a little silence the encoder put there: a shot would be late.</summary>
    static Pcm? FromStart(List<short> o, int channels, int rate)
    {
        if (o.Count < channels * 2) return null;
        int skip = 0, most = Math.Min(1700 * channels, o.Count);
        while (skip < most && Math.Abs((int)o[skip]) < 24) skip++;
        return From(CollectionsMarshal.AsSpan(o)[(skip / channels * channels)..], channels, rate);
    }

    public static Pcm? Windows(byte[] file)
    {
        int at = 0;
        // a tag before the sound
        if (file.Length > 10 && file[0] == 'I' && file[1] == 'D' && file[2] == '3') at = 10 + (file[6] << 21 | file[7] << 14 | file[8] << 7 | file[9]);
        while (at + 4 < file.Length && !IsFrame(file, at)) at++;
        if (at + 4 >= file.Length) return null;
        int version = file[at + 1] >> 3 & 3;            // 3: MPEG 1, 2: MPEG 2, 0: MPEG 2.5
        int rate = Rates[file[at + 2] >> 2 & 3] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        int kbit = (version == 3 ? Kbit1 : Kbit2)[file[at + 2] >> 4], channels = file[at + 3] >> 6 == 3 ? 1 : 2;
        var src = new Format { Tag = 0x55, Channels = (ushort)channels, Rate = (uint)rate, Bytes = (uint)(kbit * 125), Block = 1, Extra = 12, Id = 1, Flags = 2, Size = (ushort)((version == 3 ? 144000 : 72000) * kbit / rate), Frames = 1 };
        var dst = new Format { Tag = 1, Channels = (ushort)channels, Rate = (uint)rate, Bits = 16, Block = (ushort)(channels * 2), Bytes = (uint)(rate * channels * 2) };
        if (acmStreamOpen(out var stream, 0, &src, &dst, 0, 0, 0, 4) != 0) return null;
        try
        {
            var o = new List<short>(file.Length * 6);
            var buffer = new byte[1 << 18];
            fixed (byte* f = file)
            fixed (byte* b = buffer)
            {
                while (at < file.Length)
                {
                    uint give = (uint)Math.Min(8192, file.Length - at);
                    var h = new Header { Struct = (uint)sizeof(Header), Src = f + at, SrcLength = give, Dst = b, DstLength = (uint)buffer.Length };
                    if (acmStreamPrepareHeader(stream, &h, 0) != 0) break;
                    // whole frames only, until the last piece
                    int e = acmStreamConvert(stream, &h, at + give >= file.Length ? 0x20u : 0x4u);
                    uint used = h.SrcUsed;
                    foreach (var s in MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, (int)h.DstUsed))) o.Add(s);
                    acmStreamUnprepareHeader(stream, &h, 0);
                    if (e != 0 || used == 0) break;
                    at += (int)used;
                }
            }
            return FromStart(o, channels, rate);
        }
        finally { acmStreamClose(stream, 0); }
    }
}
