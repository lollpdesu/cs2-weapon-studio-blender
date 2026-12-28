namespace CS2WeaponStudio.Game;

/// <summary>Read access to the game's main package (game/csgo/pak01_dir.vpk), from any thread.</summary>
public sealed class GameFiles : IDisposable
{
    readonly Pak _main;
    readonly Pak? _lv;
    readonly Lazy<Pak?> _core;

    public string Root { get; }
    /// <summary>The package's stamp when it was opened; StampOf tells the one it has now.</summary>
    public string Stamp { get; }

    GameFiles(string root)
    {
        Root = root;
        Stamp = StampOf(root);
        _main = new Pak(Cs2Locator.VpkPath(root));
        // the Perfect World (China) layer: replaces skin and sticker materials, textures and icons at the same paths
        var lv = Path.Combine(root, "game", "csgo_lv", "pak01_dir.vpk");
        if (File.Exists(lv)) _lv = new Pak(lv);
        // the engine's own package: some of the effects' pictures are only there
        var core = Path.Combine(root, "game", "core", "pak01_dir.vpk");
        _core = new(() => File.Exists(core) ? new Pak(core) : null);
    }

    public static GameFiles Open(string root) => new(root);

    /// <summary>Another text after every update of the game; empty if the package isn't there.</summary>
    public static string StampOf(string root)
    {
        if (TestStamp.Length > 0) return TestStamp;
        var f = new FileInfo(Cs2Locator.VpkPath(root));
        return f.Exists ? $"{f.Length}-{f.LastWriteTimeUtc.Ticks}" : "";
    }

    /// <summary>Set by a self-test that plays an update.</summary>
    internal static string TestStamp = "";

    public bool HasPerfectWorld => _lv != null;

    /// <summary>True when the Perfect World layer has its own version of the file.</summary>
    public bool HasPerfectWorldVersion(string path) => _lv?.Has(path) == true;

    /// <summary>The file, from the Perfect World layer when asked and it has one.</summary>
    public byte[]? Read(string path, bool perfectWorld) => perfectWorld && _lv?.Read(path) is { } own ? own : Read(path);

    public byte[]? Read(string path) => _main.Read(path) ?? Core(path)?.Read(path);

    Pak? Core(string path) => path.StartsWith("materials/particle/", StringComparison.OrdinalIgnoreCase) && !_main.Has(path) ? _core.Value : null;

    /// <summary>The same for files that are only looked through: the block goes back with Dispose and is used for the next one.</summary>
    public Lent? Lend(string path, bool perfectWorld)
    {
        if (perfectWorld && _lv?.Read(path, Blocks.Take, out int own) is { } theirs) return new Lent(theirs, own);
        return (_main.Read(path, Blocks.Take, out int length) ?? Core(path)?.Read(path, Blocks.Take, out length)) is { } data ? new Lent(data, length) : null;
    }

    public readonly struct Lent(byte[] data, int length) : IDisposable
    {
        public MemoryStream Open() => new(data, 0, length, false);
        public ReadOnlySpan<byte> Data => data.AsSpan(0, length);
        public void Dispose() => Blocks.Return(data);
    }

    public bool Exists(string path) => _main.Has(path) || Core(path)?.Has(path) == true;

    /// <summary>File names (without extension) of one type in one folder, e.g. ("vtex_c", "panorama/images/econ/default_generated").</summary>
    public List<string> Names(string type, string folder) =>
        _main.Of(type).Where(e => string.Equals(e.DirectoryName, folder, StringComparison.OrdinalIgnoreCase)).Select(e => e.FileName).ToList();

    /// <summary>Every file of one type under a folder: its full path without the extension.</summary>
    public IEnumerable<string> Paths(string type, string under) =>
        _main.Of(type).Where(e => e.DirectoryName?.StartsWith(under, StringComparison.OrdinalIgnoreCase) == true).Select(e => $"{e.DirectoryName}/{e.FileName}");

    public void Dispose()
    {
        _main.Dispose();
        _lv?.Dispose();
        if (_core.IsValueCreated) _core.Value?.Dispose();
    }
}
