namespace CS2WeaponStudio.Game;

/// <summary>Large blocks of memory for files and textures, used again and again. A new block of many megabytes for every texture keeps
/// .NET's memory cleanup busy, and the 3D view feels it. At most Most bytes are kept for later; those nobody took for longest go first.</summary>
public static class Blocks
{
    const long Most = 128 << 20;
    const int Step = 64 << 10;
    static readonly List<byte[]> Free = new();          // the last ones returned at the end
    static long _kept;
    /// <summary>How many bytes are kept for later.</summary>
    public static long Kept { get { lock (Free) return _kept; } }
    /// <summary>Lets go of them all.</summary>
    public static void Clear() { lock (Free) { Free.Clear(); _kept = 0; } }

    /// <summary>A block with room for at least this many bytes, perhaps much more. What is in it is undefined.</summary>
    public static byte[] Take(int bytes)
    {
        lock (Free)
        {
            int best = -1;
            for (int i = Free.Count - 1; i >= 0; i--)
                if (Free[i].Length >= bytes && Free[i].Length <= Math.Max(4 * Step, bytes * 2.5) && (best < 0 || Free[i].Length < Free[best].Length)) best = i;
            if (best >= 0)
            {
                var b = Free[best];
                Free.RemoveAt(best);
                _kept -= b.Length;
                return b;
            }
        }
        return GC.AllocateUninitializedArray<byte>((bytes + Step - 1) / Step * Step);
    }

    /// <summary>Nobody uses the block any more.</summary>
    public static void Return(byte[] b)
    {
        if (b.Length == 0) return;
        lock (Free)
        {
            Free.Add(b);
            _kept += b.Length;
            int old = 0;
            while (_kept > Most) _kept -= Free[old++].Length;
            if (old > 0) Free.RemoveRange(0, old);
        }
    }
}
