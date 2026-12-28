using Microsoft.Win32.SafeHandles;
using ValvePak;

namespace CS2WeaponStudio.Game;

/// <summary>One of the game's packages: a list (pak01_dir.vpk) and its numbered parts. A part is open only while something is read
/// from it and for a moment after: Steam can't replace an open file, and the game has to update while the program runs.
/// Any number of threads can read at the same time.</summary>
public sealed class Pak : IDisposable
{
    sealed class Part(SafeFileHandle file)
    {
        public readonly SafeFileHandle File = file;
        public int Users;
        public long Last;
    }

    const int Inside = 0x7FFF;              // the part number of files that are behind the list itself
    const int Keep = 300;                   // ms
    readonly Package _list = new();
    readonly string _name;
    readonly byte[] _file;
    readonly long _behind;
    readonly Dictionary<int, Part> _open = new();
    readonly Timer _tidy;
    bool _closed;

    /// <param name="file">The path of the _dir.vpk file.</param>
    public Pak(string file)
    {
        _name = file[..^"_dir.vpk".Length];
        using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            _file = new byte[f.Length];
            f.ReadExactly(_file);
        }
        _list.OptimizeEntriesForBinarySearch(StringComparison.OrdinalIgnoreCase);
        _list.SetFileName(file);
        _list.Read(new MemoryStream(_file));
        _behind = (_list.Version == 1 ? 12 : 28) + _list.TreeSize;
        _tidy = new Timer(_ => Tidy());
    }

    public bool Has(string path) => _list.FindEntry(path) != null;

    /// <summary>The files of one type.</summary>
    public IReadOnlyList<PackageEntry> Of(string type) => _list.Entries != null && _list.Entries.TryGetValue(type, out var l) ? l : [];

    public byte[]? Read(string path) => Read(path, n => GC.AllocateUninitializedArray<byte>(n), out _);

    /// <summary>The file in a block that get gives for this many bytes; it may be bigger.</summary>
    public byte[]? Read(string path, Func<int, byte[]> get, out int length)
    {
        length = 0;
        if (_list.FindEntry(path) is not { } e) return null;
        var start = e.SmallData ?? [];
        length = start.Length + (int)e.Length;
        var data = get(length);
        start.CopyTo(data, 0);
        var rest = data.AsSpan(start.Length, (int)e.Length);
        if (rest.Length == 0) return data;
        if (e.ArchiveIndex == Inside)
        {
            _file.AsSpan((int)(_behind + e.Offset), rest.Length).CopyTo(rest);
            return data;
        }
        var part = Take(e.ArchiveIndex);
        try
        {
            for (long at = e.Offset; rest.Length > 0;)
            {
                int n = RandomAccess.Read(part.File, rest, at);
                if (n <= 0) throw new EndOfStreamException($"{path} is cut off");
                rest = rest[n..];
                at += n;
            }
        }
        finally { Release(part); }
        return data;
    }

    Part Take(int index)
    {
        lock (_open)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_open.TryGetValue(index, out var p))
            {
                p = _open[index] = new Part(File.OpenHandle($"{_name}_{index:D3}.vpk", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess));
                if (_open.Count == 1) _tidy.Change(Keep, Keep);
            }
            p.Users++;
            return p;
        }
    }

    void Release(Part p)
    {
        lock (_open)
        {
            p.Users--;
            p.Last = Environment.TickCount64;
            if (_closed && p.Users == 0) p.File.Dispose();
        }
    }

    void Tidy()
    {
        lock (_open)
        {
            foreach (var (i, p) in _open.Where(x => x.Value.Users == 0 && Environment.TickCount64 - x.Value.Last >= Keep).ToList())
            {
                p.File.Dispose();
                _open.Remove(i);
            }
            if (_open.Count == 0 && !_closed) _tidy.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        lock (_open)
        {
            if (_closed) return;
            _closed = true;
            foreach (var p in _open.Values.Where(p => p.Users == 0)) p.File.Dispose();
            _open.Clear();
            _tidy.Dispose();
        }
        _list.Dispose();
    }
}
