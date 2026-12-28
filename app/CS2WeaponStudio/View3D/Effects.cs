using System.Numerics;
using System.Runtime.InteropServices;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

[StructLayout(LayoutKind.Sequential)]
public struct EffectVertex
{
    public Vector3 Pos;
    public Vector2 Now, Next;           // the first picture, and the one after it in its strip
    public float Mix;
    public Vector4 Color;               // linear, w: opacity
    public Vector2 Second, Third;       // the pictures laid over it
    public const int Size = 64;
}

/// <summary>What the renderer draws in one go.</summary>
public readonly record struct EffectBatch(EffectDraw Draw, int Start, int Count, float Factor, float Second, float Third);

static class Effects
{
    public static Vector3 Linear(Vector3 c)
    {
        static float L(float x) => x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
        return new(L(c.X), L(c.Y), L(c.Z));
    }

    /// <summary>The game's angles (pitch, yaw, roll in degrees) as a turn.</summary>
    public static Matrix4x4 Euler(float pitch, float yaw, float roll)
    {
        const float R = MathF.PI / 180;
        return Matrix4x4.CreateRotationX(roll * R) * Matrix4x4.CreateRotationY(pitch * R) * Matrix4x4.CreateRotationZ(yaw * R);
    }

    public static float Chance(int seed, int id)
    {
        uint h = (uint)(seed * 73856093 ^ id * 83492791);
        h = (h ^ h >> 16) * 0x7feb352d;
        h = (h ^ h >> 15) * 0x846ca68b;
        h ^= h >> 16;
        return (h & 0xffffff) / 16777216f;
    }

    /// <summary>A smooth field that whirls without gathering anywhere: the noise that drives smoke.</summary>
    public static Vector3 Swirl(Vector3 p, float t, int seed)
    {
        float s = seed % 97;
        return new(
            MathF.Sin(p.Y * 1.7f + s + t * 2) * MathF.Cos(p.Z * 1.3f - s) + 0.5f * MathF.Sin(p.Z * 3.1f + s * 2 - t * 3),
            MathF.Sin(p.Z * 1.9f - s + t * 2.3f) * MathF.Cos(p.X * 1.5f + s) + 0.5f * MathF.Sin(p.X * 2.9f + s * 3 + t * 3),
            MathF.Sin(p.X * 1.6f + s - t * 1.7f) * MathF.Cos(p.Y * 1.8f + s) + 0.5f * MathF.Sin(p.Y * 3.3f - s + t * 2.6f));
    }
}

/// <summary>An effect that runs: its particles and those of the effects it started.</summary>
public sealed class EffectRun
{
    public const int PointCount = 8;

    public readonly EffectFile File;
    public readonly int Seed;
    public readonly bool Own;
    public EffectRun? Parent { get; private init; }
    readonly Random _random;
    readonly List<(EffectRun Run, float Delay)> _children = new();
    readonly int _most;
    int _made;

    public Grain[] Grains, First;
    public Vector3[] Push;
    public int Count;
    public float Age, Due;
    public bool Fresh = true;
    public readonly Vector3[] Points = new Vector3[PointCount], Were = new Vector3[PointCount];
    public Quaternion Rotation = Quaternion.Identity, WasRotation = Quaternion.Identity;

    public EffectRun(EffectFile file, int seed, bool own)
    {
        (File, Seed, Own, _random) = (file, seed & 0xffffff, file.Own ?? own, new(seed));
        _most = Math.Min(file.Most, 256);
        int n = file.Emit.Count > 0 || file.AtStart > 0 ? Math.Max(_most, 1) : 0;
        (Grains, First, Push) = (new Grain[n], new Grain[n], new Vector3[n]);
        var on = new bool[file.Children.Count];
        Array.Fill(on, true);
        foreach (var (group, count) in file.Choices)
        {
            var some = Enumerable.Range(0, on.Length).Where(i => file.Children[i].File.Group == group).ToList();
            int keep = (int)MathF.Round(count.At(this, default));
            for (; some.Count > keep; some.RemoveAt(some.Count - 1))
            {
                int k = _random.Next(some.Count);
                on[some[k]] = false;
                (some[k], some[^1]) = (some[^1], some[k]);
            }
        }
        for (int i = 0; i < on.Length; i++)
            if (on[i]) _children.Add((new EffectRun(file.Children[i].File, seed * 31 + i + 1, Own) { Parent = this }, file.Children[i].Delay));
    }

    public float Next() => _random.NextSingle();
    public int Pick(int n) => n > 1 ? _random.Next(n) : 0;
    public float Between(float a, float b) => a + (b - a) * _random.NextSingle();
    public Vector3 Between(Vector3 a, Vector3 b) => new(Between(a.X, b.X), Between(a.Y, b.Y), Between(a.Z, b.Z));
    public Quaternion Turn(int point) => point == 0 ? Rotation : Quaternion.Identity;

    public Vector3 Direction()
    {
        Vector3 d;
        do d = Between(new Vector3(-1), Vector3.One); while (d.LengthSquared() is > 1 or < 1e-4f);
        return Vector3.Normalize(d);
    }

    public void Add(int n)
    {
        for (; n > 0 && Count < Math.Min(_most, Grains.Length); n--)
        {
            ref var g = ref Grains[Count];
            g = File.Fresh;
            g.Id = _made++;
            g.At = Points[0];
            foreach (var s in File.Start) s(this, ref g);
            First[Count] = g;
            Push[Count] = default;
            Count++;
        }
    }

    /// <summary>Gives the effect and its children their points; before the first step also as where they were.</summary>
    public void Place(ReadOnlySpan<Vector3> points, Quaternion turn)
    {
        points.CopyTo(Points);
        Rotation = turn;
        if (Fresh)
        {
            points.CopyTo(Were);
            WasRotation = turn;
        }
        foreach (var (r, _) in _children) r.Place(points, turn);
    }

    public void Step(float h)
    {
        Age += h;
        foreach (var b in File.Before) b(this, h);
        if (Fresh && File.AtStart > 0) Add(File.AtStart);
        for (int i = 0; i < Count; i++) Grains[i].Age += h;
        foreach (var e in File.Emit) e(this, h);
        foreach (var m in File.Move) m(this, h);
        for (int i = 0; i < Count; i++)
            if (Grains[i].Life < 0)
            {
                // the order stays: a band runs from the first to the last
                Array.Copy(Grains, i + 1, Grains, i, Count - i - 1);
                Array.Copy(First, i + 1, First, i, Count - i - 1);
                Count--;
                i--;
            }
        // what this effect gave its points holds for its children as well
        foreach (var (r, delay) in _children)
        {
            if (File.Before.Count > 0) for (int i = 1; i < PointCount; i++) r.Points[i] = Points[i];
            if (Age >= delay) r.Step(h);
        }
        Points.CopyTo(Were, 0);
        WasRotation = Rotation;
        Fresh = false;
    }

    /// <summary>Nothing of it is left to see.</summary>
    public bool Over => Age > 0.5f && Count == 0 && _children.All(c => c.Run.Over && Age > c.Delay) || Age > 6 || File.StopAfter is { } s && Age > s.At(this, default);

    public IEnumerable<EffectRun> All()
    {
        yield return this;
        foreach (var (c, _) in _children) foreach (var x in c.All()) yield return x;
    }
}

/// <summary>What a weapon can set off: its effects, its casings and its tracer.</summary>
public sealed class EffectSet
{
    public Dictionary<string, EffectFile> Files = new();
    public Dictionary<string, DrawData> Shells = new();
    public Dictionary<string, (string Bone, Matrix4x4 Place)> Attach = new();
    public string Tracer = "";
    public int Every = 1, Bullets = 1;
    public float Wide;                  // how far the pellets of a shotgun spread
    public bool Silenced;

    /// <summary>The effects in the clips of a weapon, and what its data says about its bullets.</summary>
    public static EffectSet? Load(GameFiles game, IReadOnlyList<string> clips, WeaponSounds data, string key, string weaponClass, GameModel model)
    {
        var set = new EffectSet { Silenced = key is "usp_silencer" or "m4a1_silencer", Attach = model.Attachments() };
        var known = new Dictionary<string, EffectFile?>();
        void Take(string path)
        {
            if (path.Length > 0 && !set.Files.ContainsKey(path) && EffectFile.Read(game, path, known) is { } f && f.All().Any(x => x.Draws.Count + x.Models.Count > 0)) set.Files[path] = f;
        }
        foreach (var path in clips.AsParallel().AsOrdered().SelectMany(p => ClipData.Events(game, p, 1).Where(c => c.Kind == CueKind.Effect).Select(c => c.Name)).Distinct().ToList()) Take(path);
        if (data.Weapon(weaponClass) is { } w)
        {
            set.Tracer = Kv.Path(w.Str("m_szTracerParticle"));
            Take(set.Tracer);
            static float First(ValveKeyValue.KVObject? o, string k, float d) => o.Get(k) switch { null => d, { IsArray: true } a => (float)Kv.AsNum(Kv.Items(a).First(), d), { IsCollection: true } c => (float)Kv.AsNum(c.First().Value, d), var v => (float)Kv.AsNum(v, d) };
            set.Every = Math.Max(1, (int)First(w, "m_nTracerFrequency", 1));
            set.Bullets = Math.Clamp((int)First(w, "m_nNumBullets", 1), 1, 12);
            set.Wide = First(w, "m_flSpread", 0) / 1000;
        }
        return set.Files.Count == 0 ? null : set;
    }

    /// <summary>The same effects for another scene, which has its own casings.</summary>
    public EffectSet Copy() => new() { Files = Files, Attach = Attach, Tracer = Tracer, Every = Every, Bullets = Bullets, Wide = Wide, Silenced = Silenced };

    public IEnumerable<EffectFile> All => Files.Values.SelectMany(f => f.All()).Distinct();
}

/// <summary>The effects that run in the first-person view. Those the game draws as a part of the world are seen through its wider lens
/// and so are smaller than the weapon they come from (see Fire).</summary>
public sealed class EffectStage(EffectSet set)
{
    const int Room = 4096;
    readonly List<EffectRun> _runs = new();
    readonly List<(EffectRun Run, List<(int Point, string At, Vector3 Offset)> Setup)> _setups = new();
    readonly List<EffectBatch> _batches = new();
    readonly List<(DrawData Mesh, Matrix4x4 Place)> _shells = new();
    EffectVertex[] _corners = new EffectVertex[Room];
    int _n, _shots, _seed = 7355608;

    public EffectSet Set => set;
    public IReadOnlyList<EffectBatch> Batches => _batches;
    public ReadOnlySpan<EffectVertex> Corners => _corners.AsSpan(0, _n);
    /// <summary>The casings in the air, each with its place in the scene.</summary>
    public IReadOnlyList<(DrawData Mesh, Matrix4x4 Place)> Shells => _shells;
    public bool Busy => _setups.Count > 0;
    public int Grains => _setups.Sum(r => r.Run.All().Sum(x => x.Count));
    public IEnumerable<EffectRun> Runs => _setups.Select(s => s.Run);

    public void Clear(bool shots = true)
    {
        _setups.Clear();
        _batches.Clear();
        _shells.Clear();
        _n = 0;
        if (shots) _shots = 0;
    }

    /// <summary>The way into the world's space: the eye stands in both at the same point.</summary>
    static Vector3 Out(Vector3 p, Vector3 eye, float scale) => eye + (p - eye) / scale;

    (Vector3, Quaternion) Attached(string at, Viewmodel vm, DrawData weapon)
    {
        if (!set.Attach.TryGetValue(at, out var a) && !set.Attach.TryGetValue("muzzle_flash", out a)) return default;
        var m = a.Place * vm.Moved(weapon, a.Bone);
        var x = Vector3.Normalize(new(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23) - x * Vector3.Dot(x, new(m.M21, m.M22, m.M23)));
        var z = Vector3.Cross(x, y);
        return (m.Translation, Quaternion.CreateFromRotationMatrix(new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }

    void Place(EffectRun r, List<(int Point, string At, Vector3 Offset)> setup, Viewmodel vm, DrawData weapon, Vector3 eye, float scale)
    {
        Span<Vector3> p = stackalloc Vector3[EffectRun.PointCount];
        var turn = Quaternion.Identity;
        foreach (var (point, at, offset) in setup)
        {
            if (point is < 0 or >= EffectRun.PointCount) continue;
            if (at.Length == 0) { p[point] = offset; continue; }
            var (pos, rot) = Attached(at, vm, weapon);
            if (rot == default) rot = Quaternion.Identity;
            if (!r.Own) pos = Out(pos, eye, scale);
            p[point] = pos + Vector3.Transform(offset, rot);
            if (point == 0) turn = rot;
        }
        r.Place(p, turn);
    }

    /// <summary>An effect or a shot of the clip that plays.</summary>
    public void Happen(Cue c, Viewmodel vm, DrawData weapon, Vector3 eye, float scale, int seed = 0)
    {
        // the same moment of a sequence looks the same every time one goes there
        if (seed != 0) _seed = seed * 64 + (c.Kind == CueKind.Shot ? 32 : (c.Name.Length & 31));
        if (_setups.Count > 40) return;
        if (c.Kind == CueKind.Effect)
        {
            if (c.Tags.Contains("unsilenced") ? set.Silenced : c.Tags.Contains("silenced") && !set.Silenced) return;
            if (!set.Files.TryGetValue(c.Name, out var f)) return;
            var setup = f.Setups.GetValueOrDefault(c.Setup);
            if (setup == null || !setup.Any(d => d.Point == 0 && d.At.Length > 0)) setup = [(0, c.Point.Length > 0 ? c.Point : "muzzle_flash", default)];
            Begin(new EffectRun(f, _seed++, false), setup);
        }
        else if (c.Kind == CueKind.Shot && set.Files.TryGetValue(set.Tracer, out var t))
        {
            if (_shots++ % set.Every != 0) return;
            for (int i = 0; i < set.Bullets; i++)
            {
                var run = new EffectRun(t, _seed++, false);
                // to where the crosshair points, far away
                float a = run.Next() * MathF.Tau, r = set.Bullets > 1 ? run.Next() * set.Wide : 0;
                bool taser = set.Tracer.Contains("taser");
                Begin(run, [(0, set.Silenced && set.Attach.ContainsKey("muzzle_flash2") ? "muzzle_flash2" : "muzzle_flash", default), (1, "", eye + new Vector3(1, MathF.Cos(a) * r, MathF.Sin(a) * r) * (taser ? 180 : 3000))]);
            }
        }
        void Begin(EffectRun run, List<(int, string, Vector3)> setup)
        {
            Place(run, setup, vm, weapon, eye, scale);
            // there at once: a flash is over before the next picture but two
            run.Step(1 / 480f);
            _setups.Add((run, setup));
        }
    }

    public void Move(float seconds, Viewmodel vm, DrawData weapon, Vector3 eye, float scale)
    {
        for (int i = _setups.Count - 1; i >= 0; i--)
        {
            var (r, setup) = _setups[i];
            Place(r, setup, vm, weapon, eye, scale);
            for (float left = Math.Min(seconds, 0.1f); left > 1e-5f; left -= 1 / 60f) r.Step(Math.Min(left, 1 / 60f));
            if (r.Over) _setups.RemoveAt(i);
        }
    }

    readonly List<Cue> _missed = new();

    /// <summary>Lets every effect run once while the weapon is loading, so the first shot finds everything ready.</summary>
    public static void Warm(EffectSet set)
    {
        var stage = new EffectStage(set);
        Span<Vector3> p = stackalloc Vector3[EffectRun.PointCount];
        p[1] = new(500, 0, 0);
        foreach (var f in set.Files.Values)
        {
            var run = new EffectRun(f, 1, false);
            run.Place(p, Quaternion.Identity);
            stage._setups.Add((run, []));
        }
        for (int i = 0; i < 8; i++)
        {
            foreach (var (r, _) in stage._setups) r.Step(1 / 90f);
            stage.Build(-Vector3.UnitY, Vector3.UnitZ, new(-10, 0, 0), new(-10, 0, 0), 0.7f, 1);
        }
    }

    /// <summary>After a jump to another moment: what was set off shortly before it is in the air there.</summary>
    public void CatchUp(Viewmodel vm, DrawData weapon, Vector3 eye, float scale)
    {
        Clear();
        if (vm.Plan is not { Cues.Count: > 0 } plan) return;
        double to = vm.Time, from = Math.Max(0, to - 0.8);
        _missed.Clear();
        plan.Between(from, to + 1e-4, _missed);
        if (!_missed.Any(c => c.Kind != CueKind.Sound)) return;
        var v = new FrameView();
        const double H = 1 / 90.0;
        for (double t = from; t < to + 1e-4; t += H)
        {
            vm.Time = Math.Min(t, to);
            double end = Math.Min(t + H, to + 1e-4);
            bool any = false;
            foreach (var (at, _) in plan.Cues) any |= at >= t && at < end;
            if (!Busy && !any) continue;
            vm.Pose(ref v);
            Move((float)Math.Min(H, to - t + 1e-4) * vm.Speed, vm, weapon, eye, scale);
            foreach (var (at, c) in plan.Cues) if (at >= t && at < end) Happen(c, vm, weapon, eye, scale, 1 + (int)Math.Round(at * 1000) % 100000);
        }
        vm.Time = to;
    }

    // ------------------------------------------------------------------ what there is to draw

    static Vector4 Frame(Vector4[] f, int i) => f[Math.Clamp(i, 0, f.Length - 1)];
    static Vector2 In(Vector4 tile, Vector2 uv) => new(tile.X + (tile.Z - tile.X) * uv.X, tile.Y + (tile.W - tile.Y) * uv.Y);

    /// <summary>The corners of everything, facing the camera at eye. home: the player's own eye, from which the world looks smaller. light: how bright the scene is for what doesn't shine by itself.</summary>
    public void Build(Vector3 right, Vector3 up, Vector3 eye, Vector3 home, float scale, float light)
    {
        _n = 0;
        _batches.Clear();
        _shells.Clear();
        foreach (var (run, _) in _setups)
            foreach (var r in run.All())
            {
                float k = r.Own ? 1 : scale;
                foreach (var d in r.File.Draws) if (r.Count > 0) Draw(r, d, right, up, eye, home, k, light);
                foreach (var (path, size) in r.File.Models)
                    if (set.Shells.TryGetValue(path, out var mesh))
                        for (int i = 0; i < r.Count; i++)
                        {
                            ref var g = ref r.Grains[i];
                            if (g.Alpha <= 0.01f || g.At.Z < -120) continue;
                            var x = g.Normal.LengthSquared() > 1e-9f ? Vector3.Normalize(g.Normal) : Vector3.UnitX;
                            var y = Vector3.Normalize(MathF.Abs(x.Z) < 0.9f ? Vector3.Cross(Vector3.UnitZ, x) : Vector3.Cross(Vector3.UnitY, x));
                            var z = Vector3.Cross(x, y);
                            var m = Matrix4x4.CreateScale(g.Radius * size.At(r, g) * k) * Effects.Euler(g.Pitch, g.Yaw, g.Roll) * new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
                            m.Translation = home + (g.At - home) * k;
                            _shells.Add((mesh, m));
                        }
            }
    }

    void Draw(EffectRun r, EffectDraw d, Vector3 right, Vector3 up, Vector3 eye, Vector3 home, float scale, float light)
    {
        int start = _n;
        var first = r.Grains[0];
        var layers = d.Layers;
        float factor = d.Over.At(r, first) * (1 + d.Self.At(r, first)) * (d.Own.At(r, first) + light * d.Lit.At(r, first));
        var forward = Vector3.Cross(up, right);
        if (d.Shape == EffectShape.Ropes) Rope(r, d, eye, home, scale);
        else for (int i = 0; i < r.Count && _n + 6 <= Room; i++)
        {
            ref var g = ref r.Grains[i];
            float alpha = g.Alpha * g.Alpha2 * d.Alpha.At(r, g), radius = g.Radius * d.Radius.At(r, g);
            if (alpha <= 0.002f || radius <= 0) continue;
            var color = g.Color * d.Color.At(r, g);
            var at = home + (g.At - home) * scale;
            // sizes on the screen: a part of its width, seen through the world's lens
            float far = Math.Max(0.1f, MathF.Abs(Vector3.Dot(at - eye, forward)) / scale) * 2;
            float half = Math.Clamp(radius, d.MinSize * far, Math.Max(d.MinSize, d.MaxSize) * far) * scale;
            Vector3 a, b, c, e;                     // left top, left bottom, right bottom, right top
            Vector4 head = new(color, alpha), tail = head;
            int parts = 1;
            if (d.Shape == EffectShape.Sprites)
            {
                var (sin, cos) = MathF.SinCos(g.Roll * MathF.PI / 180);
                Vector3 x = right, y = up;
                if (d.Flat && g.Normal.LengthSquared() > 1e-6f)
                {
                    var n = Vector3.Normalize(g.Normal);
                    x = Vector3.Normalize(MathF.Abs(n.Z) < 0.95f ? Vector3.Cross(Vector3.UnitZ, n) : Vector3.Cross(Vector3.UnitY, n));
                    y = Vector3.Cross(n, x);
                }
                Vector3 u = (x * cos + y * sin) * half, v = (y * cos - x * sin) * half;
                (a, b, c, e) = (at - u + v, at - u - v, at + u - v, at + u + v);
            }
            else
            {
                float speed = g.Speed.Length();
                if (speed < 1e-3f) continue;
                float length = d.LengthScale * g.Trail * speed * (d.LengthFade > 0 ? Math.Min(1, g.Age / d.LengthFade) : 1);
                length = Math.Max(d.MinLength, Math.Min(d.MaxLength, length)) * scale;
                half = Math.Min(half, d.Ratio * length);
                var back = -g.Speed / speed;
                var side = Vector3.Cross(back, eye - at);
                if (side.LengthSquared() < 1e-9f) continue;
                side = Vector3.Normalize(side);
                float wide = half * d.HeadWide.At(r, g), thin = half * d.TailWide.At(r, g);
                var end = at + back * length;
                // a strip that gets wider: in one piece its two triangles would pull the picture to one side
                if (MathF.Max(wide, thin) > 1.25f * MathF.Min(wide, thin)) parts = 5;
                (a, b, c, e) = (at - side * wide, end - side * thin, end + side * thin, at + side * wide);
                head = new(color * d.HeadColor.At(r, g), Math.Clamp(alpha * d.HeadAlpha.At(r, g), 0, 1));
                tail = new(color * d.TailColor.At(r, g), Math.Clamp(alpha * d.TailAlpha.At(r, g), 0, 1));
            }
            var strip = layers[0].Frames[((g.Sequence % layers[0].Frames.Length) + layers[0].Frames.Length) % layers[0].Frames.Length];
            float t = strip.Length < 2 ? 0 : d.Timing switch
            {
                1 => g.Part * d.Rate * (strip.Length - 1), 2 => Math.Clamp(g.Picture, 0, 1) * (strip.Length - 1), _ => g.Age * d.Rate * strip.Length,
            };
            int now = (int)t, next = now + 1;
            if (d.Timing == 0 && strip.Length > 1) (now, next) = (now % strip.Length, next % strip.Length);
            Vector4 A = Frame(strip, now), B = Frame(strip, next);
            EffectVertex V(Vector3 p, float x, float y, Vector4 col, ref Grain q)
            {
                var uv = layers[0].Place(r, q, x, y);
                return new() { Pos = p, Now = In(A, uv), Next = In(B, uv), Mix = t - MathF.Floor(t), Color = col, Second = Over(1, x, y, ref q), Third = Over(2, x, y, ref q) };
            }
            Vector2 Over(int l, float x, float y, ref Grain q)
            {
                if (l >= layers.Count) return default;
                var set = layers[l].Frames;
                var f = set[((q.Sequence2 % set.Length) + set.Length) % set.Length];
                return In(Frame(f, f.Length < 2 ? 0 : (int)(Math.Clamp(q.Picture, 0, 1) * (f.Length - 1))), layers[l].Place(r, q, x, y));
            }
            for (int k = 0; k < parts && _n + 6 <= Room; k++)
            {
                float y0 = (float)k / parts, y1 = (k + 1f) / parts;
                Vector3 a0 = Vector3.Lerp(a, b, y0), b0 = Vector3.Lerp(a, b, y1), c0 = Vector3.Lerp(e, c, y1), e0 = Vector3.Lerp(e, c, y0);
                Vector4 h = Vector4.Lerp(head, tail, y0), l = Vector4.Lerp(head, tail, y1);
                _corners[_n++] = V(a0, 0, y0, h, ref g);
                _corners[_n++] = V(b0, 0, y1, l, ref g);
                _corners[_n++] = V(c0, 1, y1, l, ref g);
                _corners[_n++] = V(a0, 0, y0, h, ref g);
                _corners[_n++] = V(c0, 1, y1, l, ref g);
                _corners[_n++] = V(e0, 1, y0, h, ref g);
            }
        }
        if (_n > start) _batches.Add(new(d, start, _n - start, factor, layers.Count > 1 ? Math.Clamp(layers[1].Blend.At(r, first), 0, 1) : 0, layers.Count > 2 ? Math.Clamp(layers[2].Blend.At(r, first), 0, 1) : 0));
    }

    /// <summary>One band through all particles. Along the line of sight it goes away, as the game has it.</summary>
    void Rope(EffectRun r, EffectDraw d, Vector3 eye, Vector3 home, float scale)
    {
        if (r.Count < 2) return;
        var layers = d.Layers;
        float world = Math.Max(0.1f, d.WorldSize.At(r, r.Grains[0])), v = d.Offset.At(r, r.Grains[0]) + d.Scroll.At(r, r.Grains[0]) * r.Age;
        for (int i = 0; i + 1 < r.Count && _n + 6 <= Room; i++)
        {
            Vector3 p = home + (r.Grains[i].At - home) * scale, q = home + (r.Grains[i + 1].At - home) * scale;
            var way = q - p;
            float l = way.Length();
            if (l < 1e-4f) continue;
            float next = v + l / scale / world;
            (Vector3 Side, Vector4 Color) End(ref Grain g, Vector3 at)
            {
                var look = at - eye;
                float far = Math.Max(0.1f, look.Length()), dot = MathF.Abs(Vector3.Dot(look / far, way / l));
                float shown = d.FadeFrom < 1 ? 1 - Math.Clamp((dot - d.FadeFrom) / Math.Max(1e-5f, d.FadeTo - d.FadeFrom), 0, 1) : 1;
                float half = Math.Clamp(g.Radius * d.Radius.At(r, g), d.MinSize * far / scale * 2, Math.Max(d.MinSize, d.MaxSize) * far / scale * 2) * scale;
                var side = Vector3.Cross(way, look);
                return (side.LengthSquared() > 1e-9f ? Vector3.Normalize(side) * half : default, new(g.Color * d.Color.At(r, g), Math.Clamp(g.Alpha * g.Alpha2 * d.Alpha.At(r, g) * shown, 0, 1)));
            }
            var (sp, cp) = End(ref r.Grains[i], p);
            var (sq, cq) = End(ref r.Grains[i + 1], q);
            if (cp.W > 0.002f || cq.W > 0.002f)
            {
                EffectVertex V(Vector3 at, float x, float y, Vector4 c, ref Grain g)
                {
                    var uv = layers[0].Place(r, g, x, y);
                    return new() { Pos = at, Now = uv, Next = uv, Color = c, Second = layers.Count > 1 ? layers[1].Place(r, g, x, y) : default, Third = layers.Count > 2 ? layers[2].Place(r, g, x, y) : default };
                }
                _corners[_n++] = V(p - sp, 0, v, cp, ref r.Grains[i]);
                _corners[_n++] = V(q - sq, 0, next, cq, ref r.Grains[i + 1]);
                _corners[_n++] = V(q + sq, 1, next, cq, ref r.Grains[i + 1]);
                _corners[_n++] = V(p - sp, 0, v, cp, ref r.Grains[i]);
                _corners[_n++] = V(q + sq, 1, next, cq, ref r.Grains[i + 1]);
                _corners[_n++] = V(p + sp, 1, v, cp, ref r.Grains[i]);
            }
            v = next;
        }
    }
}
