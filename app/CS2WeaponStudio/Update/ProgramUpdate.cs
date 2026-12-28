using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio.Update;

/// <summary>A published version. Url, Size, Sha256: its file for this system (Url empty: there is none).</summary>
public sealed record Release(Version Version, string Url, long Size, string Sha256)
{
    public string Name => Version.ToString(3);
}

/// <summary>Why an update didn't work, in words for the user.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>Finds new versions on the project's GitHub page, downloads them beside the program, and puts them in its place when it closes.
/// A file only counts if its checksum is the one GitHub gives and it starts and names its version.</summary>
public sealed class ProgramUpdater
{
    const string Project = "lollpdesu/cs2-weapon-studio-blender";
    public const string Page = "https://github.com/" + Project + "/releases/latest";
    public const string Files = "https://github.com/" + Project + "/releases/download/";
    const long Biggest = 400L << 20;

    /// <summary>The file of a release for this system.</summary>
    public static string FileName => OperatingSystem.IsWindows() ? "CS2WeaponStudio.exe" : "CS2WeaponStudio-linux-x64";

    /// <summary>Asks for the newest release, and for a file. The tests put their own in here.</summary>
    public Func<CancellationToken, Task<(int Status, string Text)>> Ask { get; init; } = AskGitHub;
    public Func<string, CancellationToken, Task<Stream>> Get { get; init; } = (url, ct) => Http.Value.GetStreamAsync(url, ct);
    public Version Mine { get; init; } = Version.Parse(BlenderLink.ProgramVersion);
    /// <summary>The program's own file.</summary>
    public string Exe { get; init; } = Environment.ProcessPath ?? "";

    static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(15), UseCookies = false }) { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CS2WeaponStudio/" + BlenderLink.ProgramVersion);
        return c;
    });

    static async Task<(int, string)> AskGitHub(CancellationToken ct)
    {
        using var r = await Http.Value.GetAsync($"https://api.github.com/repos/{Project}/releases/latest", ct);
        return ((int)r.StatusCode, await r.Content.ReadAsStringAsync(ct));
    }

    // ------------------------------------------------------------------ looking

    /// <summary>The newest release if it is newer than this program, else null.</summary>
    public async Task<Release?> Newer(CancellationToken ct = default)
    {
        (int Status, string Text) r;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        try { r = await Ask(limit.Token); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new UpdateException("GitHub can't be reached"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub didn't answer in time"); }
        if (r.Status != 200) throw new UpdateException(r.Status is 403 or 429 ? "GitHub wants a pause. Try again later" : $"GitHub didn't answer as expected ({r.Status})");
        try
        {
            using var doc = JsonDocument.Parse(r.Text);
            var root = doc.RootElement;
            if (!Version.TryParse((root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V'), out var v)) throw new UpdateException("The newest release has no version number");
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            if (v <= Mine) return null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != FileName) continue;
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                var sum = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
                long size = a.GetProperty("size").GetInt64();
                // only files of this project, and only with a checksum
                if (url.StartsWith(Files, StringComparison.Ordinal) && sum.StartsWith("sha256:") && sum.Length == 71 && size is > 0 and <= Biggest) return new Release(v, url, size, sum[7..].ToLowerInvariant());
            }
            return new Release(v, "", 0, "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new UpdateException("GitHub sent something unreadable"); }
    }

    // ------------------------------------------------------------------ downloading

    // it has to end in .exe, or Windows doesn't start it for the check
    string Fresh => Path.Combine(Path.GetDirectoryName(Exe)!, Path.GetFileNameWithoutExtension(Exe) + ".new" + Path.GetExtension(Exe));
    static string Aside(string exe) => exe + ".old";

    /// <summary>False: the program can't replace itself here, because it isn't one file (a build for development) or may not write into its folder.</summary>
    public bool CanReplace()
    {
        if (!File.Exists(Exe) || File.Exists(Path.Combine(Path.GetDirectoryName(Exe)!, "CS2WeaponStudio.dll"))) return false;
        try
        {
            using (new FileStream(Exe + ".try", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Downloads a release beside the program and checks it. Returns the file, ready to take the program's place.</summary>
    public async Task<string> Download(Release r, Action<double>? progress = null, CancellationToken ct = default)
    {
        if (r.Url.Length == 0) throw new UpdateException($"Version {r.Name} has no file for this system");
        try
        {
            if (!await Good(Fresh, r, ct))
            {
                await using (var from = await Get(r.Url, ct))
                await using (var to = new FileStream(Fresh, FileMode.Create, FileAccess.Write, FileShare.None, 1, useAsync: true))
                {
                    var buffer = new byte[80 * 1024];
                    long done = 0;
                    for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
                    {
                        done += n;
                        if (done > r.Size) break;
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                        progress?.Invoke(done / (double)r.Size);
                    }
                }
                if (!await Good(Fresh, r, ct)) throw new UpdateException("The download is damaged. It is tried again later");
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Fresh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            if (await Tells(Fresh, ct) != r.Name) throw new UpdateException($"Version {r.Name} doesn't start on this computer");
            return Fresh;
        }
        catch (Exception e)
        {
            if (e is UpdateException) Remove(Fresh);
            if (e is HttpRequestException or IOException or UnauthorizedAccessException) throw new UpdateException("The download failed: " + e.Message);
            if (e is OperationCanceledException && !ct.IsCancellationRequested) throw new UpdateException("The download took too long");
            throw;
        }
    }

    static async Task<bool> Good(string file, Release r, CancellationToken ct)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != r.Size) return false;
        await using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct)) == r.Sha256;
    }

    /// <summary>The version a program file gives when asked for it, or "".</summary>
    static async Task<string> Tells(string file, CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, "--version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (p == null) return "";
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var said = await p.StandardOutput.ReadToEndAsync(limit.Token);
                await p.WaitForExitAsync(limit.Token);
                return p.ExitCode == 0 ? said.Trim() : "";
            }
            catch (OperationCanceledException) { p.Kill(); throw; }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException || e is OperationCanceledException && !ct.IsCancellationRequested) { return ""; }
    }

    // ------------------------------------------------------------------ taking its place

    /// <summary>Puts the new file in the program's place. The running program keeps its own, under another name, until the next start.</summary>
    public static void Swap(string exe, string fresh)
    {
        var old = Aside(exe);
        File.Delete(old);
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>Removes the version before, which the update left behind.</summary>
    public void Clean() => Remove(Aside(Exe));

    static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // what is left to do once the window is closed
    static string _fresh = "", _exe = "";
    static bool _again;
    public static void AtClose(string exe, string fresh) => (_exe, _fresh) = (exe, fresh);
    public static void StartAgain() => _again = true;

    /// <summary>The last thing the program does: the update takes its place, and starts if the user asked for it.</summary>
    public static void Finish()
    {
        if (_fresh.Length == 0) return;
        try { Swap(_exe, _fresh); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("update: " + e.Message); }
        // if it didn't work, the program as it was starts again
        if (_again) Process.Start(new ProcessStartInfo(_exe, Program.WindowSystem) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_exe)! })?.Dispose();
    }
}
