using System.Collections.Concurrent;
using System.Diagnostics;
using CS2WeaponStudio.Audio;
using CS2WeaponStudio.View3D;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;

namespace CS2WeaponStudio.Game;

/// <summary>The game's sound events (soundevents/game_sounds_weapons.vsndevts): which files a name plays, how loud and how high. The add-on
/// reads the same ones (sounds.py).</summary>
public sealed class WeaponSounds(GameFiles game)
{
    const string Table = "soundevents/game_sounds_weapons.vsndevts", Menus = "soundevents/game_sounds_ui.vsndevts", World = "soundevents/game_sounds_world.vsndevts", Physics = "soundevents/game_sounds_physics.vsndevts", Weapons = "scripts/weapons.vdata";

    /// <summary>One name: its files (one of them is picked), and other names that sound with it.</summary>
    public sealed record Event(string[] Files, float Volume, float Pitch, float PitchLow, float PitchHigh, float Delay, string[] With);

    static Dictionary<string, KVObject> Read(GameFiles game, params string[] tables) => tables.SelectMany(t => Kv.Data(game, t) is { } d ? d.Where(x => x.Value.IsCollection) : [])
        .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
    readonly Lazy<Dictionary<string, KVObject>> _table = new(() => Read(game, Table));
    /// <summary>What the chickens sound like is with the menus and the world.</summary>
    readonly Lazy<Dictionary<string, KVObject>> _more = new(() => Read(game, Menus, World, Physics));
    readonly Lazy<KVObject?> _weapons = new(() => Kv.Data(game, Weapons));
    readonly ConcurrentDictionary<string, Event?> _events = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Pcm?>> _files = new();
    readonly ConcurrentDictionary<string, int> _last = new();

    public IEnumerable<string> Names => _table.Value.Keys;
    const long MostBytes = 64 << 20;
    /// <summary>How much memory the sounds take that were read.</summary>
    public long Bytes => _files.Values.Where(f => f.IsValueCreated).Sum(f => f.Value?.Data.LongLength * 4 ?? 0);

    /// <summary>What the game says about a weapon (scripts/weapons.vdata).</summary>
    public KVObject? Weapon(string weapon) => _weapons.Value?.Get(weapon);

    /// <summary>What a shot of a weapon sounds like (weapon: its class, weapon_ak47). With a silencer on: the silenced one.</summary>
    public string? Shot(string weapon)
    {
        if (_weapons.Value?.Get(weapon) is not { } w || w.Get("m_aShootSounds") is not { } s) return null;
        var quiet = weapon.EndsWith("_silencer") ? s.Str("WEAPON_SOUND_SPECIAL1") : "";
        return quiet.Length > 0 ? quiet : s.Str("WEAPON_SOUND_SINGLE") is { Length: > 0 } n ? n : null;
    }

    public Event? Find(string name) => _events.GetOrAdd(name, n =>
    {
        if (!_table.Value.TryGetValue(n, out var e) && !_more.Value.TryGetValue(n, out e)) return null;
        string[] List(string key) => e.Get(key) switch { null => [], { IsArray: true } a => Kv.Items(a).Select(x => x.ToString() ?? "").ToArray(), var one => [one.ToString() ?? ""] };
        var files = List("vsnd_files_track_01").Concat(List("vsnd_files")).Select(f => f.Replace("resource:", "").Trim('"')).Where(f => f.EndsWith(".vsnd")).ToArray();
        // as loud as it is for the player who holds the weapon: the curve over the distance, at its near end
        float near = 1;
        if (e.Num("use_distance_volume_mapping_curve") != 0 && e.Get("distance_volume_mapping_curve") is { IsArray: true } c && Kv.Items(c).FirstOrDefault() is { } first)
            near = Kv.Floats(first) is { Length: > 1 } p ? p[1] : 1;
        var with = e.Num("enable_child_events") != 0 ? Enumerable.Range(1, 4).SelectMany(i => List($"soundevent_0{i}")).Where(x => x.Length > 0).ToArray() : [];
        return new Event(files, (float)e.Num("volume", 1) * near, (float)e.Num("pitch", 1), (float)e.Num("pitch_random_min"), (float)e.Num("pitch_random_max"), (float)e.Num("delay"), with);
    });

    /// <summary>A name and everything that sounds with it.</summary>
    public IEnumerable<Event> All(string name, int depth = 0)
    {
        if (Find(name) is not { } e) yield break;
        yield return e;
        if (depth < 3) foreach (var w in e.With) foreach (var x in All(w, depth + 1)) yield return x;
    }

    public Pcm? File(string path) => _files.GetOrAdd(path, p => new Lazy<Pcm?>(() =>
    {
        try
        {
            using var r = Kv.Open(game, p);
            if (r?.DataBlock is not Sound s) return null;
            var data = s.GetSound();
            return data.Length < 16 ? null : data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ? Decode.Wav(data) : Decode.Mp3(data);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) { return null; }
    })).Value;

    bool Ready(string path) => _files.TryGetValue(path, out var f) && f.IsValueCreated;

    /// <summary>Reads what will be needed soon.</summary>
    public void Prepare(IEnumerable<string> names)
    {
        var list = names.Distinct().ToList();
        if (list.Count == 0) return;
        if (Bytes > MostBytes) _files.Clear();          // what plays keeps its sound
        _ = Worker.Run(() => { foreach (var n in list) foreach (var e in All(n)) foreach (var f in e.Files) File(f); });
    }

    public void Play(string name, Mixer mixer)
    {
        var asked = Stopwatch.GetTimestamp();
        if (!_events.TryGetValue(name, out var known) || known != null && known.Files.Any(f => !Ready(f)))
        {
            // the first time: read it now, and only play it if that was quick
            _ = Worker.Run(() => { foreach (var e in All(name)) foreach (var f in e.Files) File(f); if (Stopwatch.GetElapsedTime(asked).TotalSeconds < 0.15) Now(name, mixer); });
            return;
        }
        Now(name, mixer);
    }

    void Now(string name, Mixer mixer)
    {
        foreach (var e in All(name))
        {
            if (e.Files.Length == 0 || e.Volume <= 0.001f) continue;
            // not the same one twice in a row
            int i = Random.Shared.Next(e.Files.Length);
            if (e.Files.Length > 1 && _last.TryGetValue(name, out var was) && was == i) i = (i + 1) % e.Files.Length;
            _last[name] = i;
            if (File(e.Files[i]) is { } pcm) mixer.Play(pcm, e.Volume, e.Pitch + e.PitchLow + Random.Shared.NextSingle() * (e.PitchHigh - e.PitchLow), e.Delay);
        }
    }
}
