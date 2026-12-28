using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CS2WeaponStudio.Link;

/// <summary>Focus: Blender's Open CS2 Studio button was clicked while the program runs, so it comes to the front.
/// Busy: Blender is there but doesn't answer, because it renders or imports.</summary>
public sealed record LinkStatus(bool Connected, string AddonVersion, string BlenderVersion, string Problem, bool Focus = false, bool Busy = false)
{
    /// <summary>The file of this Blender as it says itself; empty from an older add-on, or from inside a Flatpak, where the path means nothing outside.</summary>
    public string Exe { get; init; } = "";
}

/// <summary>What to import and how, matching the add-on's New Imports options.</summary>
public sealed record ImportRequest(int DefIndex, int PaintIndex, double Wear, int Seed)
{
    public bool Uncapped { get; init; }
    public bool StatTrak { get; init; }
    public int Kills { get; init; }
    public string NameTag { get; init; } = "";
    public string Model { get; init; } = "DEFAULT";
    public bool Armature { get; init; }
    public int GloveResolution { get; init; } = 1024;
    public double Wet { get; init; }
    public double Frost { get; init; }
    public List<StickerRequest> Stickers { get; init; } = new();
    public CharmRequest? Charm { get; init; }
    public bool PerfectWorld { get; init; }
    /// <summary>The glitter as fine as in first person.</summary>
    public bool SmallFlakes { get; init; }
    /// <summary>How many digits of its code stand on the bomb's display (0 to 7).</summary>
    public int BombCode { get; init; }
    /// <summary>The colours of the multimeter's wires: 0 blue and yellow, 1 blue and green, 2 green and yellow.</summary>
    public int Wires { get; init; }
    /// <summary>What a trophy prints instead of its own text; empty: its own.</summary>
    public string[] TrophyText { get; init; } = [];
    /// <summary>A chicken, a chick or an egg.</summary>
    public PetRequest? Pet { get; init; }
    /// <summary>The item's name, for the list in the texture folder.</summary>
    public string Title { get; init; } = "";
}

/// <summary>What a chicken has that nothing else does: its key in the lists, its life stage and, by itself, the clips it plays. Arranged: they become a sequence.</summary>
public sealed record PetRequest(string Key, int Stage)
{
    /// <summary>What it wears (Pets.Hats), "" for nothing.</summary>
    public string Hat { get; init; } = "";
    public double Fps { get; init; } = 60;
    public bool Sounds { get; init; }
    public bool Arranged { get; init; }
    public List<View3D.SeqEntry> Sequence { get; init; } = [];

    public JsonObject Json() => new()
    {
        ["stage"] = Stage, ["hat"] = Hat, ["fps"] = Fps, ["sounds"] = Sounds, ["arranged"] = Arranged, ["sequence"] = BlenderLink.Entries(Sequence),
    };
}

/// <summary>A sticker in a game slot; offsets and rotation are a custom placement (from an inspect link).</summary>
public sealed record StickerRequest(int Slot, int StickerId, double Wear, double OffsetX = 0, double OffsetY = 0, double Rotation = 0);

/// <summary>A charm; offsets in inches (0: the weapon's own charm point), the sticker inside a sticker slab.</summary>
public sealed record CharmRequest(int Id, int Pattern, double OffsetX = 0, double OffsetY = 0, double OffsetZ = 0, int WrappedSticker = 0)
{
    /// <summary>What the 8 Ball says: 0 MID, 1 B, 2 A.</summary>
    public int Answer { get; init; }
}

public sealed record StickerSlot(int Number, int Index, string Identifier);

/// <summary>The user's folder for textures. InBlend: the .blend keeps them too, and the files are copies.</summary>
public sealed record TextureTarget(string Folder, bool InBlend);

/// <summary>An item among several that are imported together: Blender lays them out side by side in one collection. Id is the same for all.</summary>
public sealed record BatchPlace(string Id, int Count);

/// <summary>A first-person viewmodel: the weapon in the arms of an agent (empty: the default CT), with gloves (null: the
/// agent's own), the view (viewmodel_fov and offsets), the hand, a camera, the frame rate and the clip it plays.</summary>
public sealed record ViewmodelRequest(ImportRequest Weapon)
{
    public ImportRequest? Gloves { get; init; }
    public string Agent { get; init; } = "";
    public double Fov { get; init; } = 68;
    public double X { get; init; } = 2.5;
    public double Y { get; init; }
    public double Z { get; init; } = -1.5;
    public bool Left { get; init; }
    public bool Camera { get; init; } = true;
    public int Fps { get; init; } = 30;
    public bool Sounds { get; init; } = true;
    public bool Effects { get; init; } = true;
    public string Clip { get; init; } = "";
    /// <summary>The agent around the view: the third-person clips that go with the first-person ones (BodyClips), or null for the viewmodel alone.</summary>
    public JsonObject? Body { get; init; }
    /// <summary>Several clips in a row for Blender's sequencer (empty: just the clip).</summary>
    public List<View3D.SeqEntry> Sequence { get; init; } = new();
}

/// <summary>A whole agent for Blender. Weapon: what they hold, null for empty hands. Patches: by place, "" for none.</summary>
public sealed record AgentRequest(string Agent, string Title)
{
    public ImportRequest? Weapon { get; init; }
    public ImportRequest? Gloves { get; init; }
    public string[] Patches { get; init; } = [];
    public bool PerfectWorld { get; init; }
    public int Fps { get; init; } = 30;
    public bool Sounds { get; init; } = true;
    public bool Effects { get; init; } = true;
    /// <summary>When a CT wears the defuse kit: defusing, always or never.</summary>
    public string Kit { get; init; } = "defusing";
    /// <summary>The colours of the multimeter's wires, as in ImportRequest; -1: like the game.</summary>
    public int Wires { get; init; } = -1;
    /// <summary>The animations, with their files. Arranged: they become a sequence, not just clips to choose from.</summary>
    public List<View3D.SeqEntry> Sequence { get; init; } = new();
    public bool Arranged { get; init; }
    /// <summary>Every animation that fits, to pick another one in Blender.</summary>
    public IReadOnlyList<View3D.WorldClip> Library { get; init; } = [];

    /// <summary>The library as [group, name, file], packed: as it is it would be longer than a request may be.</summary>
    public string PackedLibrary()
    {
        if (Library.Count == 0) return "";
        var list = new JsonArray(Library.Select(c => (JsonNode)new JsonArray(c.Group, c.Name, c.Path)).ToArray());
        using var to = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(to, System.IO.Compression.CompressionLevel.SmallestSize, true)) z.Write(System.Text.Encoding.UTF8.GetBytes(list.ToJsonString()));
        return Convert.ToBase64String(to.ToArray());
    }
}

/// <summary>The weapon's first-person clips and the one the add-on plays first.</summary>
public sealed record ClipList(List<string> Clips, string Default);

/// <summary>Talks to the CS2 Weapon Studio add-on inside Blender over a local connection (127.0.0.1 only).
/// One JSON object per line; every connection starts with "hello" so both sides can check their versions.</summary>
public sealed class BlenderLink
{
    public const int DefaultPort = 47615;
    public const int Protocol = 1;
    public const int TestPort = 47699;
    public static string ProgramVersion =>
        typeof(BlenderLink).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public int Port { get; set; } = DefaultPort;
    /// <summary>Where the textures of an import go besides the .blend (null: nowhere).</summary>
    public TextureTarget? Textures { get; set; }

    public async Task<LinkStatus> Hello(CancellationToken ct = default)
    {
        try
        {
            using var session = await Session.Open(Port, TimeSpan.FromSeconds(2), ct);
            return session.Status;
        }
        catch (BusyException) { return new LinkStatus(false, "", "", "", Busy: true); }
        catch (Exception e) when (e is SocketException or IOException or TimeoutException or OperationCanceledException or LinkException or JsonException or InvalidOperationException)
        {
            return new LinkStatus(false, "", "", e is LinkException ? e.Message : "");
        }
    }

    /// <summary>Imports a weapon, knife or gloves with a finish into the open Blender scene. Returns the add-on's message.</summary>
    public async Task<string> ImportSkin(ImportRequest r, CancellationToken ct = default) => (await ImportSkin(r, null, ct)).Message;

    /// <summary>The same for one of several items. Placed: false if the add-on is too old to lay them out.</summary>
    public async Task<(string Message, bool Placed)> ImportSkin(ImportRequest r, BatchPlace? batch, CancellationToken ct = default)
    {
        using var session = await Session.Open(Port, TimeSpan.FromSeconds(3), ct);
        var request = Item(r);
        request["cmd"] = "import_skin";
        AddTextures(request, r);
        if (batch != null) request["batch"] = new JsonObject { ["id"] = batch.Id, ["count"] = batch.Count };
        var reply = await session.Call(request, TimeSpan.FromMinutes(5), ct);
        return ((reply["message"]?.GetValue<string>() ?? "Imported") + SavedNote(request, reply), reply["batch"] != null);
    }

    void AddTextures(JsonObject request, ImportRequest r)
    {
        if (Textures is { } t) request["textures"] = new JsonObject { ["folder"] = t.Folder, ["in_blend"] = t.InBlend, ["item"] = r.Title };
    }

    /// <summary>What became of the textures, for the message.</summary>
    static string SavedNote(JsonObject request, JsonObject reply)
    {
        if (request["textures"] == null) return "";
        if (reply["textures"] is not JsonObject t) return ". The textures are only in the .blend: install the new add-on for the texture folder";
        if (t["error"]?.GetValue<string>() is { Length: > 0 } e) return $". The textures are only in the .blend: {e}";
        return $", {t["files"]?.GetValue<int>() ?? 0} textures saved in {Path.GetFileName(t["folder"]?.GetValue<string>() ?? "")}";
    }

    /// <summary>Imports a whole first-person viewmodel into the open Blender scene. Returns the add-on's message.</summary>
    public async Task<string> ImportViewmodel(ViewmodelRequest r, CancellationToken ct = default)
    {
        using var session = await Session.Open(Port, TimeSpan.FromSeconds(3), ct);
        var request = new JsonObject
        {
            ["cmd"] = "import_viewmodel", ["weapon"] = Item(r.Weapon), ["gloves"] = r.Gloves is { } g ? Item(g) : null,
            ["agent"] = r.Agent, ["fps"] = r.Fps, ["clip"] = r.Clip,
            ["sequence"] = new JsonArray(r.Sequence.Select(e => (JsonNode)new JsonObject
            {
                ["clip"] = e.Clip, ["repeat"] = e.Repeat, ["speed"] = e.Speed, ["blend"] = e.Blend, ["hold"] = e.Hold, ["cut_start"] = e.CutStart, ["cut_end"] = e.CutEnd,
            }).ToArray()),
            ["sounds"] = r.Sounds,
            ["effects"] = r.Effects,
            ["body"] = r.Body?.DeepClone(),
            ["view"] = new JsonObject { ["fov"] = r.Fov, ["x"] = r.X, ["y"] = r.Y, ["z"] = r.Z, ["left"] = r.Left, ["camera"] = r.Camera },
        };
        AddTextures(request, r.Weapon);
        var reply = await session.Call(request, TimeSpan.FromMinutes(10), ct);
        var message = (reply["message"]?.GetValue<string>() ?? "Imported") + SavedNote(request, reply);
        // an add-on from before the sequencer link plays the first clip only
        return r.Sequence.Count > 0 && reply["sequence"] == null ? message + ". Only the first clip: install the new add-on for sequences" : message;
    }

    public static JsonObject AgentJson(AgentRequest r) => new()
    {
        ["cmd"] = "import_agent", ["agent"] = r.Agent, ["title"] = r.Title, ["weapon"] = r.Weapon is { } w ? Item(w) : null, ["gloves"] = r.Gloves is { } g ? Item(g) : null,
        ["patches"] = new JsonArray(r.Patches.Select(p => (JsonNode)p).ToArray()), ["perfect_world"] = r.PerfectWorld, ["fps"] = r.Fps, ["sounds"] = r.Sounds, ["effects"] = r.Effects, ["kit"] = r.Kit, ["wires"] = r.Wires,
        ["arranged"] = r.Arranged, ["library"] = r.PackedLibrary(),
        ["sequence"] = Entries(r.Sequence),
    };

    /// <summary>Clips with their files, as the add-on reads them.</summary>
    public static JsonArray Entries(IEnumerable<View3D.SeqEntry> list) => new(list.Select(e => (JsonNode)new JsonObject
    {
        ["clip"] = e.Clip, ["path"] = e.Path, ["repeat"] = e.Repeat, ["speed"] = e.Speed, ["blend"] = e.Blend, ["hold"] = e.Hold, ["cut_start"] = e.CutStart, ["cut_end"] = e.CutEnd,
    }).ToArray());

    public async Task<string> ImportAgent(AgentRequest r, CancellationToken ct = default)
    {
        using var session = await Session.Open(Port, TimeSpan.FromSeconds(3), ct);
        var request = AgentJson(r);
        AddTextures(request, new ImportRequest(0, 0, 0, 0) { Title = r.Title });
        JsonObject reply;
        try { reply = await session.Call(request, TimeSpan.FromMinutes(10), ct); }
        catch (Exception e) when (e.Message.Contains("Unknown request", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("the add-on in Blender doesn't know agents yet. Close Blender and use File > Settings > Install Again", e);
        }
        return (reply["message"]?.GetValue<string>() ?? "Imported") + SavedNote(request, reply);
    }

    /// <summary>The first-person clips of a weapon or knife.</summary>
    public async Task<ClipList> Clips(int defIndex, CancellationToken ct = default)
    {
        using var session = await Session.Open(Port, TimeSpan.FromSeconds(3), ct);
        var reply = await session.Call(new JsonObject { ["cmd"] = "clips", ["defindex"] = defIndex }, TimeSpan.FromSeconds(60), ct);
        return new ClipList((reply["clips"] as JsonArray ?? []).Select(n => n?.GetValue<string>() ?? "").Where(n => n.Length > 0).ToList(),
            reply["default"]?.GetValue<string>() ?? "");
    }

    static JsonObject Item(ImportRequest r) => new()
    {
            ["defindex"] = r.DefIndex, ["paintindex"] = r.PaintIndex, ["wear"] = r.Wear, ["seed"] = r.Seed,
            ["uncapped"] = r.Uncapped, ["stattrak"] = r.StatTrak, ["kills"] = r.Kills, ["nametag"] = r.NameTag,
            ["model"] = r.Model, ["armature"] = r.Armature, ["glove_res"] = r.GloveResolution, ["wet"] = r.Wet, ["frost"] = r.Frost,
            ["stickers"] = new JsonArray(r.Stickers.Select(s => (JsonNode)new JsonObject
            {
                ["slot"] = s.Slot, ["sticker_id"] = s.StickerId, ["wear"] = s.Wear,
                ["offset_x"] = s.OffsetX, ["offset_y"] = s.OffsetY, ["rotation"] = s.Rotation,
            }).ToArray()),
            ["charm"] = r.Charm is { } c ? new JsonObject
            {
                ["id"] = c.Id, ["pattern"] = c.Pattern, ["offset_x"] = c.OffsetX, ["offset_y"] = c.OffsetY, ["offset_z"] = c.OffsetZ,
                ["wrapped_sticker"] = c.WrappedSticker, ["answer"] = c.Answer,
            } : null,
            ["perfect_world"] = r.PerfectWorld, ["small_glitter"] = r.SmallFlakes, ["bomb_code"] = r.BombCode, ["wires"] = r.Wires,
            ["trophy_text"] = new JsonArray(r.TrophyText.Select(t => (JsonNode)t).ToArray()),
            ["pet"] = r.Pet?.Json(),
    };

    /// <summary>The weapon's sticker slots with this finish and model, in the add-on's order.</summary>
    public async Task<List<StickerSlot>> StickerSlots(int defIndex, int paintIndex, string model, CancellationToken ct = default)
    {
        using var session = await Session.Open(Port, TimeSpan.FromSeconds(3), ct);
        var reply = await session.Call(new JsonObject
        {
            ["cmd"] = "sticker_slots", ["defindex"] = defIndex, ["paintindex"] = paintIndex, ["model"] = model,
        }, TimeSpan.FromSeconds(30), ct);
        return (reply["slots"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(o => new StickerSlot(o["number"]!.GetValue<int>(), o["index"]!.GetValue<int>(), o["identifier"]?.GetValue<string>() ?? ""))
            .ToList();
    }

    sealed class Session : IDisposable
    {
        readonly TcpClient _tcp;
        readonly StreamReader _reader;
        readonly StreamWriter _writer;
        public LinkStatus Status { get; private set; } = new(false, "", "", "");

        Session(TcpClient tcp)
        {
            _tcp = tcp;
            var stream = tcp.GetStream();
            _reader = new StreamReader(stream, new UTF8Encoding(false));
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        }

        public static async Task<Session> Open(int port, TimeSpan timeout, CancellationToken ct)
        {
            var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                await tcp.ConnectAsync("127.0.0.1", port, cts.Token);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
            var s = new Session(tcp);
            try { await s.Greet(timeout, ct); }
            catch (Exception e)
            {
                s.Dispose();
                if (e is OperationCanceledException && !ct.IsCancellationRequested) throw new BusyException();
                throw;
            }
            return s;
        }

        async Task Greet(TimeSpan timeout, CancellationToken ct)
        {
            var hello = await Call(new JsonObject
            {
                ["cmd"] = "hello", ["protocol"] = Protocol, ["client"] = "CS2 Weapon Studio", ["version"] = ProgramVersion,
                // where the program runs from: Blender's Open CS2 Studio button starts it from there
                ["path"] = Environment.ProcessPath ?? "",
            }, timeout, ct);
            var addon = hello["addon_version"]?.GetValue<string>() ?? "";
            var problem = addon == ProgramVersion ? "" : $"The add-on is version {addon}, the program {ProgramVersion}";
            Status = new LinkStatus(true, addon, hello["blender"]?.GetValue<string>() ?? "", problem, hello["focus"]?.GetValue<bool>() == true)
                { Exe = hello["exe"]?.GetValue<string>() ?? "" };
        }

        public async Task<JsonObject> Call(JsonObject request, TimeSpan timeout, CancellationToken ct)
        {
            var cmd = request["cmd"]?.GetValue<string>() ?? "";
            if (cmd == "hello") return await Ask(request, timeout, ct);         // every few seconds
            var clock = System.Diagnostics.Stopwatch.StartNew();
            LiveLog.Note("blender", $"asked for {cmd}");
            try
            {
                var reply = await Ask(request, timeout, ct);
                LiveLog.Note("blender", $"{cmd} took {clock.Elapsed.TotalSeconds:0.0} s: {reply["message"]?.GetValue<string>() ?? "done"}");
                return reply;
            }
            catch (Exception e)
            {
                LiveLog.Problem("blender", $"{cmd} failed after {clock.Elapsed.TotalSeconds:0.0} s: {e.GetType().Name}, {e.Message}");
                throw;
            }
        }

        async Task<JsonObject> Ask(JsonObject request, TimeSpan timeout, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            await _writer.WriteLineAsync(request.ToJsonString().AsMemory(), cts.Token);
            var line = await _reader.ReadLineAsync(cts.Token) ?? throw new IOException("Blender closed the connection");
            var reply = JsonNode.Parse(line) as JsonObject ?? throw new LinkException("Blender sent an unreadable reply");
            if (reply["ok"]?.GetValue<bool>() != true)
                throw new LinkException(reply["error"]?.GetValue<string>() ?? "Blender reported an error");
            return reply;
        }

        public void Dispose() => _tcp.Dispose();
    }
}

public class LinkException(string message) : Exception(message);

/// <summary>Blender took the connection but didn't answer in time.</summary>
public sealed class BusyException() : LinkException("Blender is busy. Try again when it is done");
