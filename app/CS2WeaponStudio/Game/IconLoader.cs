using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace CS2WeaponStudio.Game;

/// <summary>The game's inventory pictures, read straight from the packages at the size they are shown with: that takes about a
/// millisecond, less than a copy on the disk would. The list keeps the pictures it showed last; everything else is read again.</summary>
public sealed class IconLoader(GameFiles game)
{
    sealed class Thumb
    {
        public Bitmap? Picture;         // null: the game has none
        public long Used;
    }

    const long MaxBytes = 96 << 20;
    readonly Dictionary<string, Thumb> _thumbs = new();
    readonly object _lock = new();
    readonly Queue<string> _wanted = new();             // what the list shows now and doesn't have yet
    readonly HashSet<string> _reading = new();
    readonly ConcurrentQueue<(string Key, Bitmap? Picture, PixelSize Box)> _done = new();
    readonly int _most = Math.Clamp(Environment.ProcessorCount - 2, 1, 6);
    int _workers, _posted;
    PixelSize _box = new(1, 1);
    long _bytes, _clock;

    /// <summary>Pictures come from the Perfect World layer where it has them.</summary>
    public bool PerfectWorld { get; set; }
    /// <summary>Pictures of the list arrived.</summary>
    public event Action? Arrived;

    string KeyOf(string path, bool perfectWorld) => perfectWorld && game.HasPerfectWorldVersion(path) ? "pw:" + path : path;

    /// <summary>Pictures of the list are still on their way.</summary>
    public bool Busy { get { lock (_lock) return _wanted.Count + _reading.Count > 0; } }

    // ------------------------------------------------------------------ the list

    /// <summary>A picture of the list, or null while it is on its way. Asked for with Want.</summary>
    public Bitmap? Get(string path)
    {
        if (!_thumbs.TryGetValue(KeyOf(path, PerfectWorld), out var t)) return null;
        t.Used = ++_clock;
        return t.Picture;
    }

    /// <summary>What the list shows now, the most important first, in a box of this many pixels. What an earlier call asked for and
    /// nobody has begun to read is forgotten: so a fast scroll doesn't read everything it passes.</summary>
    public void Want(IEnumerable<string> paths, PixelSize box)
    {
        if (box != _box)
        {
            // another screen: every picture in its sharpness
            lock (_lock) _box = box;
            foreach (var t in _thumbs.Values) t.Picture?.Dispose();
            _thumbs.Clear();
            _bytes = 0;
        }
        lock (_lock)
        {
            _wanted.Clear();
            foreach (var p in paths)
            {
                var key = KeyOf(p, PerfectWorld);
                if (p.Length > 0 && !_thumbs.ContainsKey(key) && !_reading.Contains(key)) _wanted.Enqueue(key);
            }
            for (int n = Math.Min(_wanted.Count, _most - _workers); n > 0; n--)
            {
                _workers++;
                _ = View3D.Worker.Run(Work);
            }
        }
    }

    void Work()
    {
        while (true)
        {
            string key;
            PixelSize box;
            lock (_lock)
            {
                box = _box;
                if (!_wanted.TryDequeue(out key!)) { _workers--; return; }
                if (!_reading.Add(key)) continue;
            }
            var b = Read(key, box.Width, box.Height);
            _done.Enqueue((key, b, box));
            if (Interlocked.Exchange(ref _posted, 1) == 0) Dispatcher.UIThread.Post(Deliver, DispatcherPriority.Background);
        }
    }

    void Deliver()
    {
        Volatile.Write(ref _posted, 0);
        bool any = false;
        while (_done.TryDequeue(out var d))
        {
            lock (_lock) _reading.Remove(d.Key);
            if (d.Box != _box) { d.Picture?.Dispose(); any = true; continue; }
            if (_thumbs.TryAdd(d.Key, new Thumb { Picture = d.Picture, Used = ++_clock })) _bytes += Size(d.Picture);
            any = true;
        }
        if (_bytes > MaxBytes)
            foreach (var (k, t) in _thumbs.OrderBy(x => x.Value.Used).ToList())
            {
                if (_bytes < MaxBytes * 3 / 4) break;
                _bytes -= Size(t.Picture);
                t.Picture?.Dispose();           // a frame that still draws it holds on to it by itself
                _thumbs.Remove(k);
            }
        if (any) Arrived?.Invoke();
    }

    static long Size(Bitmap? b) => b == null ? 0 : b.PixelSize.Width * 4L * b.PixelSize.Height;

    // ------------------------------------------------------------------ single pictures

    readonly Dictionary<(string, int, int), Task<Bitmap?>> _single = new();

    /// <summary>One picture for the editor, a tile or the sidebar, fitted into a box of this many pixels.</summary>
    public Task<Bitmap?> Single(string path, int width, int height) => Single(path, PerfectWorld, width, height);

    public Task<Bitmap?> Single(string path, bool perfectWorld, int width, int height)
    {
        if (path.Length == 0) return Task.FromResult<Bitmap?>(null);
        var key = (KeyOf(path, perfectWorld), width, height);
        lock (_single)
        {
            if (_single.TryGetValue(key, out var t)) return t;
            if (_single.Count > 150) _single.Clear();       // what is on the screen keeps its picture
            return _single[key] = View3D.Worker.Run(() => Read(key.Item1, width, height));
        }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>The program's own picture of an item the game only has an old one of (grenades, the bomb, the healthshot), or null.</summary>
    public static Stream? Own(string path) => path.StartsWith("previews/") ? typeof(IconLoader).Assembly.GetManifestResourceStream($"preview/{path["previews/".Length..path.IndexOf('|')]}.webp")
        : path.Contains("/base_weapons/") && path.EndsWith("_png.vtex_c")
        ? typeof(IconLoader).Assembly.GetManifestResourceStream($"preview/{path[(path.LastIndexOf('/') + 1)..^"_png.vtex_c".Length]}.png") : null;

    static Bitmap Fitted(SKImage image, int width, int height, SKSamplingOptions how)
    {
        double k = Math.Min(1, Math.Min(width / (double)image.Width, height / (double)image.Height));
        int w = Math.Max(1, (int)Math.Round(image.Width * k)), h = Math.Max(1, (int)Math.Round(image.Height * k));
        using var small = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(small))
        {
            c.Clear(SKColors.Transparent);
            c.DrawImage(image, new SKRect(0, 0, w, h), how);
        }
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, small.GetPixels(), new PixelSize(w, h), new Vector(96, 96), small.RowBytes);
    }

    Bitmap? Read(string key, int width, int height)
    {
        bool pw = key.StartsWith("pw:");
        var path = pw ? key[3..] : key;
        try
        {
            if (Own(path) is { } own)
            {
                using var from = own;
                using var picture = SKImage.FromEncodedData(from);
                return Fitted(picture, width, height, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            if (path.StartsWith("previews/")) path = path[(path.IndexOf('|') + 1)..];         // a trophy newer than this program: the game's picture
            if (game.Lend(path, pw) is not { } file) return null;
            using var back = file;
            using var resource = new Resource();
            resource.Read(file.Open());
            if (resource.DataBlock is not Texture tex) return null;
            double k = Math.Min(1, Math.Min(width / (double)tex.Width, height / (double)tex.Height));
            // the smallest stored level that still has every pixel
            int level = 0;
            while (level + 1 < tex.NumMipLevels && 1.0 / (2 << level) >= k) level++;
            using var bmp = tex.GenerateBitmap(0, Texture.CubemapFace.PositiveX, (uint)level);
            int w = Math.Max(1, (int)Math.Round(tex.Width * k)), h = Math.Max(1, (int)Math.Round(tex.Height * k));
            using var small = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(small))
            using (var image = SKImage.FromBitmap(bmp))
            {
                c.Clear(SKColors.Transparent);
                c.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, small.GetPixels(), new PixelSize(w, h), new Vector(96, 96), small.RowBytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"picture {path}: {e.Message}");
            return null;
        }
    }
}
