using System.Text.Json;
using System.Text.Json.Serialization;

namespace CS2WeaponStudio;

/// <summary>Where the program keeps its settings. CS2WS_DATA overrides the folder (used by tests).</summary>
public static class AppPaths
{
    public static string DataFolder { get; } = Resolve();

    static string Resolve()
    {
        var env = Environment.GetEnvironmentVariable("CS2WS_DATA");
        string dir;
        if (!string.IsNullOrEmpty(env)) dir = env;
        else if (OperatingSystem.IsWindows())
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CS2WeaponStudio");
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrEmpty(xdg)) xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            dir = Path.Combine(xdg, "cs2weaponstudio");
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string ErrorLog => Path.Combine(DataFolder, "errors.txt");
    public static string ShaderCache => Path.Combine(DataFolder, "shaders");
    public static string SettingsFile => Path.Combine(DataFolder, "settings.json");
}

/// <summary>Where the textures of an import go.</summary>
public enum TextureMode { Blend, Both, Folder }

public sealed class Settings
{
    public string Cs2Path { get; set; } = "";
    public int BlenderPort { get; set; } = Link.BlenderLink.DefaultPort;

    // recently picked, newest first: skins as "defindex/paintindex", stickers and charms by id
    public List<string> RecentSkins { get; set; } = new();
    public List<int> RecentStickers { get; set; } = new();
    public List<int> RecentCharms { get; set; } = new();
    public List<int> RecentPatches { get; set; } = new();
    public const int RecentMax = 30;

    // the viewmodel's view, as the console values
    public double ViewFov { get; set; } = 68;
    public double ViewX { get; set; } = 2.5;
    public double ViewY { get; set; }
    public double ViewZ { get; set; } = -1.5;
    public bool ViewLeft { get; set; }
    public bool ViewCamera { get; set; } = true;
    public bool ViewBody { get; set; } = true;          // the whole agent comes along with a viewmodel
    public int ViewFps { get; set; } = 30;
    public bool ViewOpen { get; set; }

    /// <summary>The size of everything in the windows, in percent.</summary>
    public int UiScale { get; set; } = 100;
    public int FrameRate { get; set; }                  // pictures a second in the 3D view; 0: the monitor's

    // where the window was, and the item that was open
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public bool OpenLast { get; set; } = true;
    public bool InventoryOpen { get; set; }
    public bool SoundOn { get; set; } = true;
    public bool EffectsOn { get; set; } = true;
    public double SoundVolume { get; set; } = 60;

    // the user's folder for textures, and when the program last asked whether to keep them
    public TextureMode TextureMode { get; set; } = TextureMode.Both;
    public string TextureFolder { get; set; } = "";

    // Export FBX: a ZIP or a folder, pictures of 1K, 2K or 4K, which way the green of the normal map points, and where it goes
    public bool ExportFolders { get; set; }
    public int ExportSize { get; set; } = 1;
    public bool ExportDirectX { get; set; }
    public bool ExportStickers { get; set; } = true;
    public string BakeFolder { get; set; } = "";
    public bool AskTextures { get; set; } = true;
    public DateTime TexturesAsked { get; set; }

    // updates: the version that ran last, the Blenders that were seen open, and whether a new add-on still has to be switched on in Blender
    public bool AutoUpdate { get; set; } = true;
    public string LastVersion { get; set; } = "";
    public List<string> Blenders { get; set; } = new();
    public bool SwitchOn { get; set; }
    public ItemState? Last { get; set; }

    public static void Remember<T>(List<T> list, T item)
    {
        list.Remove(item);
        list.Insert(0, item);
        if (list.Count > RecentMax) list.RemoveRange(RecentMax, list.Count - RecentMax);
    }

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize(File.ReadAllText(AppPaths.SettingsFile), SettingsJson.Default.Settings) ?? new Settings();
        }
        catch (Exception) { }
        return new Settings();
    }

    static readonly Lock Writing = new();
    static int _version;

    /// <summary>Writes the settings. later: beside the window's thread, so that no picture waits for the disk.</summary>
    public void Save(bool later = false)
    {
        var text = JsonSerializer.Serialize(this, SettingsJson.Default.Settings);
        int version = Interlocked.Increment(ref _version);
        if (later) _ = Task.Run(Write);
        else Write();

        void Write()
        {
            lock (Writing)
                try
                {
                    if (version != Volatile.Read(ref _version)) return;         // newer ones are on their way
                    var tmp = AppPaths.SettingsFile + ".tmp";
                    File.WriteAllText(tmp, text);
                    File.Move(tmp, AppPaths.SettingsFile, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("settings: " + e.Message); }      // a full disk must not stop the work
        }
    }

    /// <summary>Earlier versions kept a copy of every picture here, hundreds of megabytes. They are read from the game now.</summary>
    public static void RemoveOldCache()
    {
        var old = new DirectoryInfo(Path.Combine(AppPaths.DataFolder, "icons"));
        try
        {
            // only what the program put there: pictures
            if (old.Exists && old.LinkTarget == null && old.EnumerateFiles("*", SearchOption.AllDirectories).All(f => f.Extension is ".png" or ".tmp")) old.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal partial class SettingsJson : JsonSerializerContext { }
