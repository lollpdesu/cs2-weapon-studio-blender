using System.Runtime.Versioning;

namespace CS2WeaponStudio.Game;

/// <summary>Finds the Counter-Strike 2 install through Steam's library list, on Windows and Linux.</summary>
public static class Cs2Locator
{
    public const string GameFolder = "Counter-Strike Global Offensive";

    public static string VpkPath(string cs2Root) => Path.Combine(cs2Root, "game", "csgo", "pak01_dir.vpk");

    public static bool IsValid(string? cs2Root) => !string.IsNullOrEmpty(cs2Root) && File.Exists(VpkPath(cs2Root));

    /// <summary>The folder as it is spelled on disk (Steam's library list keeps paths in lower case on Windows).</summary>
    public static string Display(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var root = Path.GetPathRoot(full) ?? "";
            var current = root.ToUpperInvariant();
            foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var match = Directory.EnumerateFileSystemEntries(current, part).FirstOrDefault();
                current = match ?? Path.Combine(current, part);
            }
            return current;
        }
        catch (Exception)
        {
            return path;
        }
    }

    public static string Find()
    {
        var libraries = Libraries();
        LiveLog.Note("game", libraries.Count == 0 ? "Steam was not found in any of its usual places" : "Steam keeps games in " + string.Join(", ", libraries));
        foreach (var lib in libraries)
        {
            var cand = Path.Combine(lib, "steamapps", "common", GameFolder);
            if (IsValid(cand)) return cand;
        }
        return "";
    }

    /// <summary>The folders Steam keeps games in.</summary>
    public static List<string> Libraries()
    {
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            roots.AddRange(RegistryRoots());
            roots.Add(@"C:\Program Files (x86)\Steam");
            roots.Add(@"C:\Program Files\Steam");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(Path.Combine(home, ".steam", "steam"));
            roots.Add(Path.Combine(home, ".local", "share", "Steam"));
            roots.Add(Path.Combine(home, ".steam", "debian-installation"));
            roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));  // Flatpak
            roots.Add(Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"));                  // Snap
        }
        var libraries = new List<string>();
        foreach (var r in roots)
        {
            if (!Directory.Exists(r)) continue;
            Add(libraries, r);
            var vdf = Path.Combine(r, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                var lib = Kv1.Parse(File.ReadAllText(vdf)).First;
                foreach (var (_, v) in lib?.Entries ?? [])
                    if (v is KvBlock b && b.Str("path") is { Length: > 0 } p)
                        Add(libraries, p);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LiveLog.Problem("game", e.Message); }
        }
        return libraries;
    }

    static void Add(List<string> list, string p)
    {
        p = Path.GetFullPath(p);
        if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
    }

    [SupportedOSPlatform("windows")]
    static IEnumerable<string> RegistryRoots()
    {
        foreach (var (hive, key) in new[] {
            (Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam") })
        {
            using var k = hive.OpenSubKey(key);
            foreach (var name in new[] { "SteamPath", "InstallPath" })
                if (k?.GetValue(name) is string s && s.Length > 0)
                    yield return s;
        }
    }
}
