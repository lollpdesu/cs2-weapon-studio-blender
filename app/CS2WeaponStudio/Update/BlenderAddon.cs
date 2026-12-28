using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Update;

/// <summary>The add-on in a Blender, beside the one this program carries. Changed: the same version with other files. Broken: an installation
/// that was cut off. Elsewhere: in a place the program doesn't install to.</summary>
public enum AddonState { Missing, Current, Older, Changed, Newer, Broken, Elsewhere }

/// <summary>A Blender on this computer and the add-on in it. Flatpak: it runs in a box of its own and is only started through flatpak.</summary>
public sealed record BlenderInstall(string Exe, Version Version, string Extensions, AddonState State, string Addon, bool Flatpak = false)
{
    public string Name => "Blender " + Version.ToString(2) + (Flatpak ? " (Flatpak)" : "");
}

/// <summary>Installs and updates the Blender add-on. The program carries the add-on that belongs to it, and Blender's own command puts it in
/// place, started with factory settings: so it knows nothing of the user's preferences and can't change them. Only while no Blender is open.</summary>
public sealed class BlenderAddon
{
    const string Id = "cs2_weapon_studio", Repository = "user_default", Resource = "addon.zip";
    static readonly Version Oldest = new(5, 3);
    const string Boxed = "org.blender.Blender";
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Where Flatpak keeps its programs, and where each of them has its settings.</summary>
    public string[] FlatpakApps { get; init; } = OperatingSystem.IsLinux() ? ["/var/lib/flatpak/app", Path.Combine(Home, ".local", "share", "flatpak", "app")] : [];
    public string FlatpakData { get; init; } = Path.Combine(Home, ".var", "app");

    /// <summary>The folder with Blender's settings of all versions. Override (BLENDER_USER_RESOURCES) replaces that of every version, as in Blender.</summary>
    public string Profiles { get; init; } = OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blender Foundation", "Blender")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "blender");
    public string Override { get; init; } = Environment.GetEnvironmentVariable("BLENDER_USER_RESOURCES") ?? "";
    /// <summary>The files of the Blenders that are open. The tests put their own in here.</summary>
    public Func<List<string>> Running { get; init; } = OpenBlenders;
    /// <summary>The add-on as a package.</summary>
    public Func<Stream> Package { get; init; } = () => typeof(BlenderAddon).Assembly.GetManifestResourceStream(Resource) ?? throw new UpdateException("The program carries no add-on");

    string? _version;
    /// <summary>The version of the add-on the program carries.</summary>
    public string Version => _version ??= Read();

    string Read()
    {
        using var zip = new ZipArchive(Package());
        using var r = new StreamReader(zip.GetEntry("blender_manifest.toml")!.Open());
        return ManifestVersion(r.ReadToEnd());
    }

    static string ManifestVersion(string toml) => Regex.Match(toml, "^version\\s*=\\s*\"([^\"]+)\"", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : "";

    // ------------------------------------------------------------------ finding

    /// <summary>Every open Blender: an empty text where the system doesn't say which file it is.</summary>
    static List<string> OpenBlenders()
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcessesByName("blender"))
            using (p)
                try { list.Add(p.MainModule?.FileName ?? ""); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { list.Add(""); }
        return list;
    }

    /// <summary>The Blenders the add-on works with, newest first, one for each settings folder. known: files that were seen before.</summary>
    public List<BlenderInstall> Find(IEnumerable<string> known, IEnumerable<string> libraries)
    {
        var files = new List<string>(known);
        if (OperatingSystem.IsWindows())
        {
            files.AddRange(libraries.Select(l => Path.Combine(l, "steamapps", "common", "Blender", "blender.exe")));
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var dir = Path.Combine(Environment.GetFolderPath(root), "Blender Foundation");
                if (Directory.Exists(dir)) files.AddRange(Directory.GetDirectories(dir).Select(d => Path.Combine(d, "blender.exe")));
            }
        }
        else
        {
            files.AddRange(libraries.Select(l => Path.Combine(l, "steamapps", "common", "Blender", "blender")));
            files.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d, "blender")));
            files.Add("/snap/blender/current/blender");
            // unpacked from blender.org: the folder is called like the version
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var dir in new[] { "/opt", home, Path.Combine(home, "Downloads"), Path.Combine(home, "Applications") })
                try { if (Directory.Exists(dir)) files.AddRange(Directory.GetDirectories(dir, "blender*").Select(d => Path.Combine(d, "blender"))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var found = new List<BlenderInstall>();
        foreach (var f in files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            if (VersionOf(f) is { } v && v >= Oldest && Look(f, v) is var b && found.All(o => o.Extensions != b.Extensions)) found.Add(b);
        foreach (var (exe, v) in Flatpaks())
            if (v >= Oldest && Look(exe, v, true) is var b && found.All(o => o.Extensions != b.Extensions)) found.Add(b);
        return found.OrderByDescending(b => b.Version).ToList();
    }

    /// <summary>The Blenders from Flathub: the program lies in blender/, with a folder called like the version beside it.</summary>
    List<(string Exe, Version Version)> Flatpaks()
    {
        var list = new List<(string, Version)>();
        foreach (var apps in FlatpakApps)
        {
            var folder = Path.Combine(apps, Boxed, "current", "active", "files", "blender");
            if (NewestIn(folder) is { } v) list.Add((Path.Combine(folder, "blender"), v));
        }
        return list;
    }

    /// <summary>For the log: a Blender from Flatpak that can't be used.</summary>
    public string Unusable() => FlatpakApps.Any(a => Directory.Exists(Path.Combine(a, Boxed))) ? ". There is one from Flatpak, but it is older or its version can't be read" : "";

    /// <summary>The newest of the folders in there that are called like a version.</summary>
    static Version? NewestIn(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder).Select(x => System.Version.TryParse(Path.GetFileName(x), out var v) ? v : null).Where(v => v != null).Max() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static Version? VersionOf(string exe)
    {
        if (OperatingSystem.IsWindows())
            return FileVersionInfo.GetVersionInfo(exe) is { FileMajorPart: > 0 } i ? new Version(i.FileMajorPart, i.FileMinorPart) : null;
        // beside the program lies a folder called like the version
        var dir = Path.GetDirectoryName(new FileInfo(exe).ResolveLinkTarget(true)?.FullName ?? exe)!;
        // from the distribution it lies in /usr/bin, and the folder in /usr/share/blender
        return NewestIn(dir) ?? NewestIn(Path.Combine(dir, "..", "share", "blender"));
    }

    /// <summary>The add-on in one Blender.</summary>
    public BlenderInstall Look(string exe, Version version, bool flatpak = false)
    {
        if (flatpak)
        {
            // in the box ~/.config is this folder
            var boxed = Path.Combine(FlatpakData, Boxed, "config", "blender", version.ToString(2), "extensions");
            var (its, has) = StateIn(boxed);
            return new(exe, version, boxed, its, has, true);
        }
        var portable = Path.Combine(Path.GetDirectoryName(exe)!, "portable");
        var extensions = Path.Combine(Override.Length > 0 ? Override : Directory.Exists(portable) ? portable : Path.Combine(Profiles, version.ToString(2)), "extensions");
        var (state, addon) = StateIn(extensions);
        return new(exe, version, extensions, state, addon);
    }

    (AddonState, string) StateIn(string extensions)
    {
        var folder = Path.Combine(extensions, Repository, Id);
        if (!Directory.Exists(folder))
            return (Directory.Exists(extensions) && Directory.GetDirectories(extensions).Any(d => Directory.Exists(Path.Combine(d, Id))) ? AddonState.Elsewhere : AddonState.Missing, "");
        string text = "";
        try { text = File.ReadAllText(Path.Combine(folder, "blender_manifest.toml")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var has = ManifestVersion(text);
        if (!System.Version.TryParse(has, out var theirs)) return (AddonState.Broken, "");
        int order = theirs.CompareTo(System.Version.Parse(Version));
        return (order < 0 ? AddonState.Older : order > 0 ? AddonState.Newer : Same(folder) ? AddonState.Current : AddonState.Changed, has);
    }

    /// <summary>True if every file of the package lies in the folder just like that.</summary>
    bool Same(string folder)
    {
        using var zip = new ZipArchive(Package());
        byte[] a = new byte[64 * 1024], b = new byte[64 * 1024];
        foreach (var e in zip.Entries)
        {
            if (e.Name.Length == 0) continue;
            var file = new FileInfo(Path.Combine(folder, e.FullName));
            if (!file.Exists || file.Length != e.Length) return false;
            try
            {
                using var x = e.Open();
                using var y = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                for (int n; (n = x.ReadAtLeast(a, a.Length, false)) > 0;)
                    if (y.ReadAtLeast(b.AsSpan(0, n), n, false) != n || !a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }

    // ------------------------------------------------------------------ installing

    /// <summary>What is started to install the package. In the box Blender sees the user's files, and to be sure the package's folder.</summary>
    public static (string Command, string[] Arguments) Command(BlenderInstall b, string file)
    {
        string[] install = ["--factory-startup", "--command", "extension", "install-file", "--repo", Repository, "--no-prefs", file];
        return b.Flatpak ? ("flatpak", ["run", $"--filesystem={Path.GetDirectoryName(file)}:ro", Boxed, .. install]) : (b.Exe, install);
    }

    /// <summary>Installs the add-on, or puts it over an older one. A new one still has to be switched on in Blender: that is written in the
    /// user's preferences, which the program leaves alone.</summary>
    public async Task<BlenderInstall> Install(BlenderInstall b, CancellationToken ct = default)
    {
        if (b.State is AddonState.Newer or AddonState.Elsewhere) throw new UpdateException("This Blender has an add-on the program doesn't replace");
        if (Running().Count > 0) throw new UpdateException("Close Blender first");
        var dir = Path.Combine(AppPaths.DataFolder, "addon");
        var file = Path.Combine(dir, $"{Id}-{Version}.zip");
        string said;
        try
        {
            Directory.CreateDirectory(dir);
            await using (var to = File.Create(file))
            await using (var from = Package()) await from.CopyToAsync(to, ct);
            var (command, arguments) = Command(b, file);
            var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in arguments) start.ArgumentList.Add(a);
            using var p = Process.Start(start) ?? throw new UpdateException("Blender didn't start");
            var (o, e) = (p.StandardOutput.ReadToEndAsync(ct), p.StandardError.ReadToEndAsync(ct));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { p.Kill(); throw new UpdateException("Blender didn't finish the installation in time"); }
            said = (await o + await e).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { throw new UpdateException("The add-on could not be installed: " + e.Message); }
        finally
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        // what counts is what lies there now
        var now = Look(b.Exe, b.Version, b.Flatpak);
        if (now.State == AddonState.Current) return now;
        Console.Error.WriteLine("add-on: " + said);
        throw new UpdateException("Blender didn't install the add-on" + (said.Split('\n').LastOrDefault(l => l.Contains("rror")) is { } line ? ": " + line.Trim() : ""));
    }
}
