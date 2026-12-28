using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Logging;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio;

/// <summary>One thing that happened.</summary>
public sealed record LogLine(DateTime At, string Area, string Text, bool Problem)
{
    public override string ToString() => $"{At:HH:mm:ss.fff} {(Problem ? "!" : " ")} {Area,-9} {Text}";
}

/// <summary>What the program does, line by line: in log.txt in the data folder, in the terminal, and in the log window. Every line is
/// written at once, so the last ones are there even if the program is torn down. Names of people don't get in: see Clean.</summary>
public static partial class LiveLog
{
    const int Most = 4000;                      // lines the window can show
    const long Biggest = 8 << 20;               // of the file, in one run

    static readonly Lock Gate = new();
    static readonly Queue<LogLine> Lines = new();
    static StreamWriter? _file;
    static TextWriter? _terminal;
    static long _written;
    static LogLine? _last;
    static int _again;

    /// <summary>The name of a build for testers, or "" for a normal one. A test build opens the log window by itself.</summary>
    public static string TestBuild { get; } = typeof(LiveLog).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "TestBuild")?.Value ?? "";

    public static bool On { get; private set; }
    public static string FilePath => Path.Combine(AppPaths.DataFolder, "log.txt");
    /// <summary>Counts up with every line, so the window knows when to look.</summary>
    public static long Count { get; private set; }

    /// <summary>Begins a new log. The one of the run before stays as log-before.txt: after a crash the program is often started again.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (On) return;
            On = true;
            if (!OperatingSystem.IsWindows()) _terminal = Console.Out;
            try
            {
                if (File.Exists(FilePath)) File.Move(FilePath, Path.Combine(AppPaths.DataFolder, "log-before.txt"), true);
                _file = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _file = null; }        // a second program, or a full disk
        }
        Console.SetError(new ErrorOutput());
        Note("start", $"CS2 Weapon Studio {BlenderLink.ProgramVersion}{(TestBuild.Length > 0 ? ", " + TestBuild : "")}, {DateTime.Now:yyyy-MM-dd}");
        foreach (var l in SystemInfo()) Note("system", l);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Note("end", "The program ended");
    }

    public static void Note(string area, string text) => Add(area, text, false);
    public static void Problem(string area, string text) => Add(area, text, true);

    static void Add(string area, string text, bool problem)
    {
        if (!On) return;
        var line = new LogLine(DateTime.Now, area, Clean(text).TrimEnd(), problem);
        lock (Gate)
        {
            if (_last is { } l && l.Area == line.Area && l.Text == line.Text) { _again++; return; }
            if (_again > 0 && _last is { } r) Write(r with { At = line.At, Text = $"(the same {_again} more time{(_again > 1 ? "s" : "")})" });
            _again = 0;
            _last = line;
            Write(line);
        }
    }

    static void Write(LogLine line)
    {
        Lines.Enqueue(line);
        while (Lines.Count > Most) Lines.Dequeue();
        Count++;
        var text = line.ToString();
        try
        {
            if (_written < Biggest) _file?.WriteLine(text);
            _written += text.Length + 2;
            if (_written >= Biggest && _written - text.Length - 2 < Biggest) _file?.WriteLine("The file is full. What follows is only in the window.");
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { _file = null; }
        try { _terminal?.WriteLine(text); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { _terminal = null; }            // the terminal was closed
    }

    /// <summary>The lines after the first "seen" ones, how many there were in all, and the problems among those that are kept.</summary>
    public static (List<LogLine> Fresh, long Count, int Problems) Since(long seen)
    {
        lock (Gate) return (Count == seen ? [] : Lines.Skip((int)Math.Max(0, Lines.Count - (Count - seen))).ToList(), Count, Count == seen ? -1 : Lines.Count(l => l.Problem));
    }
    public static List<LogLine> All() { lock (Gate) return [.. Lines]; }
    public static string AllText() => string.Join(Environment.NewLine, All()) + Environment.NewLine;

    // ------------------------------------------------------------------ what must not get in

    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly Regex User = new(@"(?<=[/\\])" + Regex.Escape(Environment.UserName.Length > 0 ? Environment.UserName : "\n") + @"(?=[/\\]|$|[\s""'):,])", RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : 0));
    [GeneratedRegex(@"steamcommunity\.com/[^\s""']+", RegexOptions.IgnoreCase)] private static partial Regex Profile();
    [GeneratedRegex(@"steam://\S+", RegexOptions.IgnoreCase)] private static partial Regex Inspect();
    [GeneratedRegex(@"(?<!\d)7656119\d{10}(?!\d)")] private static partial Regex SteamId();

    static volatile string _owner = "";
    /// <summary>The name on the inventory that is shown.</summary>
    public static void Hide(string owner) => _owner = owner;

    /// <summary>The home folder becomes ~, and the user's name in other paths, Steam profiles and inspect links are taken out.</summary>
    public static string Clean(string text)
    {
        if (Home.Length > 3) text = text.Replace(Home, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (_owner.Length > 0) text = text.Replace("inventory of " + _owner, "inventory of (name)");
        text = User.Replace(text, "(user)");
        text = Profile().Replace(text, "steamcommunity.com/(profile)");
        text = Inspect().Replace(text, "steam://(inspect link)");
        return SteamId().Replace(text, "(Steam number)");
    }

    // ------------------------------------------------------------------ the computer

    static IEnumerable<string> SystemInfo()
    {
        yield return $"{Read("/etc/os-release", "PRETTY_NAME") ?? RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}, kernel {Environment.OSVersion.Version}";
        yield return $"{Read("/proc/cpuinfo", "model name") ?? "processor"} with {Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1e9:0} GB memory";
        if (OperatingSystem.IsWindows()) yield break;
        yield return $"desktop {Env("XDG_CURRENT_DESKTOP")}, session {Env("XDG_SESSION_TYPE")}, Wayland {Env("WAYLAND_DISPLAY")}, X11 {Env("DISPLAY")}";
        if (File.Exists("/.flatpak-info")) yield return "the program runs inside a Flatpak";
        if (Read("/proc/driver/nvidia/version", "NVRM version") is { } nv) yield return "NVIDIA driver: " + nv;
    }

    static string Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : "none";

    /// <summary>The value behind a name in a file with one "name = value" or "name: value" in a line.</summary>
    static string? Read(string file, string name)
    {
        try
        {
            if (!File.Exists(file)) return null;
            foreach (var l in File.ReadLines(file).Take(200))
                if (l.StartsWith(name, StringComparison.Ordinal) && l.IndexOfAny(['=', ':']) is > 0 and var i) return Regex.Replace(l[(i + 1)..].Trim().Trim('"'), @"\s+", " ");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // ------------------------------------------------------------------ what others say

    /// <summary>What the program writes as an error in many places.</summary>
    sealed class ErrorOutput : TextWriter
    {
        readonly StringBuilder _line = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char c)
        {
            string? full = null;
            lock (_line)
            {
                if (c != '\n') { if (c != '\r') _line.Append(c); return; }
                full = _line.ToString();
                _line.Clear();
            }
            Split(full);
        }
        public override void WriteLine(string? value) => Split(value ?? "");
        static void Split(string l)
        {
            if (l.Trim().Length == 0) return;
            int i = l.IndexOf(": ", StringComparison.Ordinal);
            if (i is > 0 and < 10 && l.AsSpan(0, i).IndexOf(' ') < 0) Problem(l[..i], l[(i + 2)..]); else Problem("program", l);
        }
    }

    /// <summary>What the window's framework reports: a missing graphics driver, for example.</summary>
    public sealed class Framework : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => On && level >= LogEventLevel.Warning && area is not (LogArea.Binding or LogArea.Layout or LogArea.Property);
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (!IsEnabled(level, area)) return;
            int n = 0;
            var text = Regex.Replace(messageTemplate, @"\{[^}]*\}", m => n < propertyValues.Length ? propertyValues[n++]?.ToString() ?? "null" : m.Value);
            Problem("window", $"{area}: {text}");
        }
    }
}
