namespace CS2WeaponStudio.Game;

/// <summary>Reads the game files while the window is still being made.</summary>
public static class Preload
{
    static string _root = "";
    static Task<(GameFiles, Catalog)>? _reading;

    public static void Start()
    {
        _root = Settings.Load().Cs2Path;
        if (!Cs2Locator.IsValid(_root)) return;
        _reading = Task.Run(() => Read(_root));
    }

    /// <summary>What Start reads, the first time it is asked for this folder.</summary>
    public static Task<(GameFiles, Catalog)>? Take(string root)
    {
        var t = root == _root ? _reading : null;
        _reading = null;
        return t;
    }

    public static (GameFiles, Catalog) Read(string root)
    {
        var game = GameFiles.Open(root);
        try { return (game, Catalog.Build(game)); }
        catch (Exception) { game.Dispose(); throw; }
    }
}
