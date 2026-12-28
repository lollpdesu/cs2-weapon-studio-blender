using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CS2WeaponStudio.Game;

/// <summary>The textures of one day in the user's texture folder. Items: what was imported. Projects: the .blend files that link to them and
/// are still there (one that keeps its textures itself isn't among them).</summary>
public sealed record TextureDay(string Folder, DateTime Day, List<string> Files, long Bytes, List<string> Items, List<string> Projects);

/// <summary>The user's texture folder: a folder for each day, written by the Blender add-on with a list of its files (saved.py). Only what is on
/// that list counts and is ever deleted.</summary>
public static class SavedTextures
{
    const string List = "cs2-textures.json";

    /// <summary>The days in the folder, newest first.</summary>
    public static List<TextureDay> Find(string root)
    {
        var days = new List<TextureDay>();
        if (root.Length == 0 || !Directory.Exists(root)) return days;
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
            if (dir.LinkTarget == null && DateTime.TryParseExact(dir.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && Read(dir, day) is { } d) days.Add(d);
        return days.OrderByDescending(d => d.Day).ToList();
    }

    static TextureDay? Read(DirectoryInfo dir, DateTime day)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, List)));
            var root = doc.RootElement;
            var files = new List<string>();
            long bytes = 0;
            foreach (var f in root.GetProperty("files").EnumerateObject())
            {
                // a plain name of a file in this very folder, nothing else
                if (f.Name.Length == 0 || f.Name != Path.GetFileName(f.Name) || f.Name is "." or "..") continue;
                var file = new FileInfo(Path.Combine(dir.FullName, f.Name));
                if (!file.Exists) continue;
                files.Add(file.FullName);
                bytes += file.Length;
            }
            List<string> Texts(string name) => root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
            return files.Count == 0 ? null : new TextureDay(dir.FullName, day, files, bytes, Texts("items"), Texts("projects").Where(File.Exists).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>Puts the textures of a day into the recycle bin. What the user put into the folder stays there. Returns a problem, or "".</summary>
    public static string Delete(TextureDay day, Func<List<string>, string>? recycle = null)
    {
        var list = Path.Combine(day.Folder, List);
        var ours = day.Files.Append(list).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            bool only = Directory.EnumerateFileSystemEntries(day.Folder).All(ours.Contains);
            // the whole folder, if there is nothing else in it: that is easier to bring back
            return (recycle ?? Recycle)(only ? [day.Folder] : ours.Where(File.Exists).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{Math.Max(1, bytes >> 10)} KB";

    // ------------------------------------------------------------------ the recycle bin

    static string Recycle(List<string> paths)
    {
        if (paths.Count == 0) return "";
        string problem = "";
        if (OperatingSystem.IsWindows())
        {
            // the shell wants a thread of its own kind
            var t = new Thread(() => problem = Shell(paths)) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
        }
        else
        {
            try
            {
                var start = new ProcessStartInfo("gio") { UseShellExecute = false, RedirectStandardError = true };
                foreach (var a in paths.Prepend("trash")) start.ArgumentList.Add(a);
                using var p = Process.Start(start)!;
                var said = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) problem = said.Trim();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { problem = "This system has no trash the program can use. Delete the folder by hand"; }
        }
        return problem.Length > 0 ? problem : paths.Any(p => File.Exists(p) || Directory.Exists(p)) ? "Not everything could be deleted. Is a file still open in Blender?" : "";
    }

    static unsafe string Shell(List<string> paths)
    {
        // several paths, each ended by a zero and all of them by another
        var from = Marshal.StringToHGlobalUni(string.Join('\0', paths) + "\0\0");
        try
        {
            // into the bin (0x40), without questions (0x10), windows (0x04) or error boxes (0x400), but with a warning where there is no bin (0x4000)
            var op = new FileOperation { What = 3, From = from, Flags = 0x40 | 0x10 | 0x04 | 0x400 | 0x4000 };
            int r = SHFileOperationW(&op);
            return op.Aborted != 0 ? "Nothing was deleted" : r != 0 ? $"Windows couldn't delete the textures (error {r}). Is a file still open in Blender?" : "";
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileOperation
    {
        public IntPtr Window;
        public uint What;
        public IntPtr From, To;
        public ushort Flags;
        public int Aborted;
        public IntPtr Names, Title;
    }

    [DllImport("shell32")] static extern unsafe int SHFileOperationW(FileOperation* op);
}
