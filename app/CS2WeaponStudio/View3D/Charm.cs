using System.Numerics;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>A charm in the view. Offsets: the point it hangs from, in inches on the weapon's model (all 0: the weapon's own charm
/// point). Override: the artwork a community charm puts on the shared blank model. SlabMaterial: the sticker in a sticker slab.</summary>
public sealed record ViewCharm(int Id, string Model, string Override, int Pattern, double X, double Y, double Z, bool PerfectWorld)
{
    public int SlabId { get; init; }
    public string SlabMaterial { get; init; } = "";
    public string SlabName { get; init; } = "";
    public string SlabColor { get; init; } = "#b0c3d9";
    public string Key => $"{Id}/{Pattern}/{PerfectWorld}/{SlabId}";
    public bool AtDefault => X == 0 && Y == 0 && Z == 0;
}

/// <summary>An area of a weapon where the game lets a charm hang (its KeychainMarkup), and the part of the weapon it moves with.</summary>
public sealed record CharmArea(string Bone, Vector3 A, Vector3 B, Vector3 C, Vector3 D, bool Default)
{
    /// <summary>Where it faces: the charm's mount lies flat on it.</summary>
    public Vector3 Out { get; init; } = Vector3.Cross(D - A, C - B) is var n && n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;

    /// <summary>The axes of a charm on a surface that faces this way: Y out of it, Z as upright as the surface allows, X along it.</summary>
    public static (Vector3 X, Vector3 Y, Vector3 Z) Axes(Vector3 facing)
    {
        var up = Vector3.UnitZ - facing * facing.Z;
        up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.UnitX;
        return (Vector3.Cross(facing, up), facing, up);
    }

    /// <summary>From a charm's own axes into the gun's.</summary>
    public static Matrix4x4 Frame(Vector3 point, Vector3 facing)
    {
        var (x, y, z) = Axes(facing);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, point.X, point.Y, point.Z, 1);
    }

    public Vector3 Closest(Vector3 p)
    {
        var (u, v) = (OnTriangle(p, A, B, C), OnTriangle(p, B, D, C));
        return (u - p).LengthSquared() <= (v - p).LengthSquared() ? u : v;
    }

    static Vector3 OnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        // Ericson, Real-Time Collision Detection: the closest point by the region p lies in
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float k = 1 / (va + vb + vc);
        return a + ab * (vb * k) + ac * (vc * k);
    }
}

/// <summary>What a charm rests on: the gun as it is seen along the direction the charm's place faces. One map for each direction, made
/// when it is first needed.</summary>
public sealed class GunSide(MeshData mesh)
{
    readonly Dictionary<(int, int, int, int), SideMap?> _maps = new();

    /// <summary>The map for a place and the direction it faces. wait: false returns null until it is ready.</summary>
    public SideMap? Map(Vector3 point, Vector3 facing, bool wait = true)
    {
        // what lies far in front of the place doesn't count: the magazine behind a grip, the other one of two pistols
        int layer = (int)MathF.Floor(Vector3.Dot(point, facing) * 2);
        float most = layer * 0.5f + 2.5f;
        var key = ((int)MathF.Round(facing.X * 100), (int)MathF.Round(facing.Y * 100), (int)MathF.Round(facing.Z * 100), layer);
        lock (_maps)
        {
            if (_maps.TryGetValue(key, out var had) && (had != null || !wait)) return had;
            if (_maps.Count > 16) _maps.Clear();
            if (!wait)
            {
                _maps[key] = null;
                _ = Worker.Run(() => { var made = new SideMap(mesh, facing, most); lock (_maps) _maps[key] = made; });
                return null;
            }
        }
        var map = new SideMap(mesh, facing, most);
        lock (_maps) _maps[key] = map;
        return map;
    }
}

/// <summary>How far the gun reaches towards a charm hanging on it: the charm rests on it instead of sinking in.</summary>
public sealed class SideMap
{
    readonly Vector3 _ax, _ay, _az;                         // along the surface, out of it, up
    const float Cell = 0.08f;
    readonly float[] _y = [];
    readonly int _w, _h;
    readonly Vector2 _min;

    public SideMap(MeshData m, Vector3 facing, float most)
    {
        (_ax, _ay, _az) = CharmArea.Axes(facing);
        var vs = new Vector3[m.Vertices.Length];
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 0; i < vs.Length; i++) { vs[i] = On(m.Vertices[i].Pos); lo = Vector3.Min(lo, vs[i]); hi = Vector3.Max(hi, vs[i]); }
        _min = new Vector2(lo.X, lo.Z) - new Vector2(Cell);
        _w = (int)((hi.X - _min.X) / Cell) + 2;
        _h = (int)((hi.Z - _min.Y) / Cell) + 2;
        _y = new float[_w * _h];
        Array.Fill(_y, float.MinValue);
        for (int t = 0; t < m.Indices.Length; t += 3)
        {
            var (a, b, c) = (At(vs[m.Indices[t]]), At(vs[m.Indices[t + 1]]), At(vs[m.Indices[t + 2]]));
            if (Math.Max(a.Z, Math.Max(b.Z, c.Z)) > most) continue;
            int x0 = (int)Math.Min(a.X, Math.Min(b.X, c.X)), x1 = (int)Math.Max(a.X, Math.Max(b.X, c.X)), y0 = (int)Math.Min(a.Y, Math.Min(b.Y, c.Y)), y1 = (int)Math.Max(a.Y, Math.Max(b.Y, c.Y));
            float det = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            foreach (var p in new[] { a, b, c }) Put((int)p.X, (int)p.Y, p.Z);
            if (MathF.Abs(det) < 1e-6f) continue;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f - a.X, py = y + 0.5f - a.Y, u = (px * (c.Y - a.Y) - (c.X - a.X) * py) / det, w = ((b.X - a.X) * py - px * (b.Y - a.Y)) / det;
                    if (u >= 0 && w >= 0 && u + w <= 1) Put(x, y, a.Z + (b.Z - a.Z) * u + (c.Z - a.Z) * w);
                }
        }
        Soften();
    }

    // steps in the gun's side become slopes, so a charm finds its place on them
    void Soften()
    {
        for (int pass = 0; pass < 2; pass++)
        {
            var was = (float[])_y.Clone();
            for (int y = 0; y < _h; y++)
                for (int x = 0; x < _w; x++)
                {
                    float sum = 0, top = float.MinValue;
                    int n = 0;
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                            if (x + i >= 0 && y + j >= 0 && x + i < _w && y + j < _h && was[(y + j) * _w + x + i] is > float.MinValue and var v) { sum += v; n++; top = Math.Max(top, v); }
                    if (n > 0) _y[y * _w + x] = was[y * _w + x] > float.MinValue ? sum / n : top - 0.3f * (pass + 1);
                }
        }
    }

    /// <summary>A point of the gun in the map's own axes.</summary>
    public Vector3 On(Vector3 p) => new(Vector3.Dot(p, _ax), Vector3.Dot(p, _ay), Vector3.Dot(p, _az));
    Vector3 At(Vector3 p) => new((p.X - _min.X) / Cell, (p.Z - _min.Y) / Cell, p.Y);
    void Put(int x, int y, float v) { if (x >= 0 && y >= 0 && x < _w && y < _h) _y[y * _w + x] = Math.Max(_y[y * _w + x], v); }
    float Get(float x, float z)
    {
        float u = (x - _min.X) / Cell - 0.5f, v = (z - _min.Y) / Cell - 0.5f;
        int i = (int)MathF.Floor(u), j = (int)MathF.Floor(v);
        if (i < 0 || j < 0 || i >= _w - 1 || j >= _h - 1) return float.MinValue;
        float a = _y[j * _w + i], b = _y[j * _w + i + 1], c = _y[(j + 1) * _w + i], d = _y[(j + 1) * _w + i + 1], low = Math.Max(Math.Max(a, b), Math.Max(c, d));
        if (low == float.MinValue) return low;
        low -= 0.6f;
        (a, b, c, d) = (Math.Max(a, low), Math.Max(b, low), Math.Max(c, low), Math.Max(d, low));
        u -= i;
        v -= j;
        return (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v;
    }

    static readonly Vector2[] Disc = Enumerable.Range(0, 13).Select(i => i == 0 ? Vector2.Zero
        : new Vector2(MathF.Cos(i * MathF.Tau / 6 + (i > 6 ? 0.5f : 0)), MathF.Sin(i * MathF.Tau / 6 + (i > 6 ? 0.5f : 0))) * (i > 6 ? 0.9f : 0.5f)).ToArray();

    /// <summary>For the tests: an endless wall where the charm hangs, as it was until 3.0.0. It pushed charms on a scope or a barrel out into the air.</summary>
    internal static bool TestWall;

    /// <summary>How far a ball has to move away from the gun to rest on it. Where the gun ends there is nothing to rest on: the charm's own
    /// joints keep it from swinging far under it.</summary>
    public float Push(Vector3 p, float radius, float wall) => Math.Max(0, Depth(p, radius, wall));

    /// <summary>How deep a ball lies in the gun; below 0: how far away from it.</summary>
    public float Depth(Vector3 p, float radius, float wall)
    {
        float most = TestWall ? wall - 0.12f + radius - p.Y : -99;
        foreach (var d in Disc)
        {
            float y = Get(p.X + d.X * radius, p.Z + d.Y * radius);
            if (y > float.MinValue) most = Math.Max(most, y + radius * MathF.Sqrt(1 - d.LengthSquared()) - p.Y);
        }
        return most;
    }
}

/// <summary>Where charms hang on a weapon model.</summary>
public sealed class CharmPlaces
{
    public Vector3 Point { get; private set; }              // the weapon's own charm point
    public string Bone { get; private set; } = "";
    public Vector3 Out { get; private set; } = Vector3.UnitY;      // where the surface faces there
    public List<CharmArea> Areas { get; } = new();

    public static CharmPlaces Of(GameModel model, bool legacy)
    {
        var att = model.Attachments();
        var at = legacy && att.TryGetValue("keychain_legacy", out var l) ? l : att.GetValueOrDefault("keychain");
        var r = new CharmPlaces { Point = at.Bone != null ? at.Place.Translation : default, Bone = at.Bone ?? "" };
        foreach (var a in model.KeyValues.List("KeychainMarkup"))
        {
            if (a.Bool("LegacyModel") != legacy) continue;
            var c = a.Floats("Corners");
            if (c.Length < 12) continue;
            Vector3 At(int i) => new(c[i * 3], c[i * 3 + 1], c[i * 3 + 2]);
            r.Areas.Add(new CharmArea(a.Str("BoneName"), At(0), At(1), At(2), At(3), a.Bool("DefaultLocation")));
        }
        // one area of every gun is marked as the place of a charm that wasn't moved. The mark can be 0.03 inches small: on the MAG-7 it
        // lies on a bevelled edge and faces 30 degrees down, into the side below it. Then the surface it lies on counts
        if (r.Areas.FindIndex(a => a.Default) is >= 0 and var mark)
        {
            var m = r.Areas[mark];
            var mid = (m.A + m.B + m.C + m.D) / 4;
            var under = r.Areas.Where(a => !a.Default && a.Bone == m.Bone).Select(a => (Area: a, Far: (a.Closest(mid) - mid).Length())).Where(x => x.Far < 0.05f).OrderBy(x => x.Far).FirstOrDefault().Area;
            if (under != null && Vector3.Dot(under.Out, m.Out) < 0.966f) r.Areas[mark] = m with { Out = under.Out };
        }
        if (r.Areas.FirstOrDefault(a => a.Default) is { } own) (r.Point, r.Bone, r.Out) = ((own.A + own.B + own.C + own.D) / 4, own.Bone, own.Out);
        else if (r.Areas.Count > 0) r.Out = r.Nearest(r.Point).Out;
        return r;
    }

    /// <summary>The allowed point next to p, the bone it moves with and where the surface faces there.</summary>
    public (Vector3 Point, string Bone, Vector3 Out) Nearest(Vector3 p)
    {
        var best = (Point: p, Bone, Out: Vector3.UnitY, Far: float.MaxValue);
        foreach (var a in Areas)
        {
            var q = a.Closest(p);
            // the way along the surface counts, not how far p floats in front of it
            var d = q - p;
            float over = Vector3.Dot(d, a.Out), far = d.LengthSquared() - over * over * 0.95f;
            if (far < best.Far) best = (q, a.Bone, a.Out, far);
        }
        return (best.Point, best.Bone, best.Out);
    }

    /// <summary>The allowed point a line of sight meets, or comes closest to. look: the line on the resting gun, for the part of it a bone
    /// moves. Areas that face away can't be reached.</summary>
    public (Vector3 Point, string Bone, Vector3 Out)? Toward(Func<string, (Vector3 From, Vector3 Dir)?> look)
    {
        (Vector3 Point, string Bone, Vector3 Out)? best = null;
        float nearest = float.MaxValue, first = float.MaxValue;
        foreach (var group in Areas.GroupBy(a => a.Bone))
        {
            if (look(group.Key) is not var (o, dir)) continue;
            foreach (var a in group)
            {
                float facing = -Vector3.Dot(a.Out, dir);
                if (facing < 0.08f) continue;
                var q = a.Closest(o + dir * (Vector3.Dot(a.A - o, a.Out) / -facing));
                float along = Vector3.Dot(q - o, dir), off = (q - o - dir * along).Length();
                // on several at once: the one in front
                if (along <= 0 || off > nearest + 1e-3f || off > nearest - 1e-3f && along >= first) continue;
                (best, nearest, first) = ((q, a.Bone, a.Out), off, along);
            }
        }
        return best;
    }
}

/// <summary>A charm ready to draw: its mesh, materials and textures, its cloth and what its liquid does.</summary>
public sealed class CharmData
{
    public string Key = "", Model = "";
    public DrawData Draw = new();
    public Dictionary<string, TextureData> Textures = new();
    public CharmCloth? Cloth;
    public StickerData? Slab;                               // the sticker in a sticker slab
    /// <summary>How far the mount reaches behind the hang point and its radius, in inches.</summary>
    public float MountBack, MountRadius;
}

/// <summary>Values of a charm material beyond MaterialData: see uCh, uL and uB in the shaders.</summary>
public sealed class CharmLook
{
    public string TintMask = "", Detail = "", LiquidMask = "", RefractMask = "";
    public Vector4 Refract;                                 // clear plastic (w: its opacity, 0: none), see uRefract in the shaders
    public Vector2 RefractLook;
    public Vector4[] Values = [];
    public bool Liquid;
    public Vector4[] L = [], B = [];
    public bool Display;                                    // the bomb's: its detail texture has a row for every digit typed
    public Vector3 Centre;
    public byte[]? Agitation, Gravity;                      // the material's expressions for a stirred liquid
    public byte[]? Shown, Turn, Place;                      // and for the answer in the 8 Ball
    public Vector2 DetailScale;
    public float Seed;

    /// <summary>Where the detail texture lies, as two rows for its coordinates: scaled and turned about its middle, as the game's shaders do it.</summary>
    public static Vector4[] DetailRows(Vector2 scale, Vector2 offset, float angle)
    {
        var (c, s) = (MathF.Cos(angle), MathF.Sin(angle));
        return [new(scale.X * c, -scale.X * s, 0.5f + offset.X - 0.5f * scale.X * (c - s), 0), new(scale.Y * s, scale.Y * c, 0.5f + offset.Y - 0.5f * scale.Y * (s + c), 0)];
    }

    static readonly uint ShakeName = VfxExpr.Hash("$ent_weapon_shake");
    Vector2 _answeredFor = new(float.NaN);
    (float Shown, Vector4 U, Vector4 V) _answer;
    /// <summary>The answer in the 8 Ball by the material's own expressions. shake: the seconds since the last one, and its moment, which says
    /// which answer it is (from 0 to 3: MID, B, A).</summary>
    public (float Shown, Vector4 U, Vector4 V) Answer(Vector2 shake)
    {
        if (shake == _answeredFor) return _answer;
        _answeredFor = shake;
        var vars = new Dictionary<uint, object> { [ShakeName] = new Vector4(shake, 0, 0) };
        Vector4 Of(byte[]? code) => code != null ? VfxExpr.Run(code, vars)[0] : default;
        var place = Of(Place);
        var rows = DetailRows(DetailScale, new(place.X, place.Y), Of(Turn).X * MathF.PI / 180);
        return _answer = (Of(Shown).X, rows[0], rows[1]);
    }

    static readonly uint SurfaceUp = VfxExpr.Hash("$bone_upvector$liquid_surface"), SeedName = VfxExpr.Hash("$keychainseed");
    readonly Dictionary<uint, object> _vars = new();
    Vector3 _stirredFor;
    (Vector3, float) _stirred;

    /// <summary>The liquid's gravity and its agitation for a tilt of its surface, by the material's own expressions.</summary>
    public (Vector3 Gravity, float Agitation) Stir(Vector3 up)
    {
        if ((up - _stirredFor).LengthSquared() < 1e-9f) return _stirred;
        _stirredFor = up;
        _vars[SurfaceUp] = new Vector4(up, 0);
        _vars[SeedName] = new Vector4(Seed);
        var g = Gravity != null ? VfxExpr.Run(Gravity, _vars)[0] : new Vector4(0, 0, -1, 0);
        float a = Agitation != null ? VfxExpr.Run(Agitation, _vars)[0].X : L[0].X;
        var dir = new Vector3(g.X, g.Y, g.Z);
        return _stirred = (dir.LengthSquared() > 1e-8f ? dir : -Vector3.UnitZ, a);
    }
}

/// <summary>The cloth a charm's model brings along (the FeModel in its PHYS block): a chain of rigid plates on hinges with limits,
/// and, in a charm with a liquid, a pendulum for its surface. Every charm of the game is built this way.</summary>
public sealed class CharmCloth
{
    public sealed record Quad(int[] Node, Vector3[] Shape, float[] Weight, int Fixed);
    public sealed record Hinge(int[] Node, float W4, float W5, float Centre, float Extent);
    public sealed record Rod(int A, int B, float Min, float Max, float ShareA);
    public sealed record Base(int Node, int X0, int X1, int Y0, int Y1, int Anchor);
    /// <summary>One of the three joints: a point on its axis, the axis, and how far it opens from the resting pose.</summary>
    public sealed record Joint(Vector3 At, Vector3 Axis, float Low, float High);

    public int Static, Count;
    public Vector3[] Rest = [];
    public float[] Gravity = [], InvMass = [];
    public List<Quad> Quads = new();
    public List<Hinge> Hinges = new();
    public List<Rod> Rods = new();
    /// <summary>The bones the plates move. joint1 stays where it is and turns with the first one.</summary>
    public Base? Joint1, Joint2, Joint3;
    public bool[] Simulated = [];
    public int LiquidAt = -1, LiquidEnd = -1;
    public int Iterations = 8;
    /// <summary>The nodes of the charm's body, which keeps its shape, and the balls around them that touch the gun.</summary>
    public int[] Body = [];
    public float[] Radius = [];
    /// <summary>How much a ball sticks to the gun it touches (1 for round charms: they don't roll along it).</summary>
    public float[] Friction = [];
    /// <summary>The rivet's long axis, the ring's end and the body's (empty: a cloth of another kind).</summary>
    public Joint[] Joints = [];
    /// <summary>The middle of the body's weight.</summary>
    public Vector3 Middle;

    /// <summary>Finds the joints, as read_chain in charm_swing.py does.</summary>
    void FindJoints()
    {
        if (Quads.Count != 3) return;
        var q = Quads.Select(x => x.Node.ToHashSet()).ToArray();
        int[][] pins = [Quads[0].Node.Where(n => n < Static).ToArray(), q[0].Where(n => n >= Static && q[1].Contains(n)).Order().ToArray(), q[1].Where(q[2].Contains).Order().ToArray()];
        if (pins.Any(p => p.Length != 2)) return;
        int[][] links = [pins[1], pins[2], q[2].Concat(Body).Except(pins[2]).Order().ToArray()];
        float all = 0;
        foreach (var n in links[2]) { float m = 1 / Math.Max(InvMass[n], 1e-6f); Middle += Rest[n] * m; all += m; }
        Middle /= Math.Max(all, 1e-9f);
        // a rod from one plate to the next limits the joint between them; a joint's nodes belong to both of its plates
        var plates = new Dictionary<int, int[]>();
        for (int n = 0; n < Static; n++) plates[n] = [-1];
        for (int k = 0; k < 3; k++) foreach (var n in pins[k]) plates[n] = [k - 1, k];
        foreach (var n in links[2]) plates[n] = [2];
        Joints = Enumerable.Range(0, 3).Select(k =>
        {
            Vector3 at = Rest[pins[k][0]], axis = Vector3.Normalize(Rest[pins[k][1]] - at);
            float lo = -MathF.PI, hi = MathF.PI;
            foreach (var h in Hinges.Where(h => pins[k].ToHashSet().SetEquals(h.Node.Take(2))))
            {
                var (a, b) = (Vector3.Lerp(Rest[h.Node[2]], Rest[h.Node[4]], h.W4), Vector3.Lerp(Rest[h.Node[3]], Rest[h.Node[5]], h.W5));
                float centre = Vector3.Dot(Rest[h.Node[1]] - Rest[h.Node[0]], axis) < 0 ? -h.Centre : h.Centre, off = MathF.IEEERemainder(AngleOf(axis, a - at, b - at) - centre, MathF.Tau);
                (lo, hi) = (Math.Max(lo, -h.Extent - off), Math.Min(hi, h.Extent - off));
            }
            (lo, hi) = (Math.Min(lo, 0), Math.Max(hi, 0));
            var moving = links.Skip(k).SelectMany(l => l).ToHashSet();
            var rods = Rods.Where(r => plates.TryGetValue(r.A, out var x) && plates.TryGetValue(r.B, out var y)
                && x.SelectMany(i => y.Select(j => (Math.Abs(i - j), Math.Max(i, j)))).Min() == (1, k)).ToList();
            bool Free(float angle) => rods.All(r =>
            {
                Vector3 On(int n) => moving.Contains(n) ? Turned(Rest[n], at, axis, angle) : Rest[n];
                return (On(r.A) - On(r.B)).Length() is var d && d >= r.Min - 0.008f && d <= r.Max + 0.008f;
            });
            if (rods.Count > 0)
            {
                float To(float sign, float end) { float a = 0; while (a < end && Free(sign * Math.Min(a + 0.01f, end))) a = Math.Min(a + 0.01f, end); return a; }
                (lo, hi) = (-To(-1, -lo), To(1, hi));
            }
            return new Joint(at, axis, lo, hi);
        }).ToArray();
    }

    static float AngleOf(Vector3 axis, Vector3 a, Vector3 b)
    {
        (a, b) = (a - axis * Vector3.Dot(a, axis), b - axis * Vector3.Dot(b, axis));
        return MathF.Atan2(Vector3.Dot(Vector3.Cross(a, b), axis), Vector3.Dot(a, b));
    }

    static Vector3 Turned(Vector3 p, Vector3 at, Vector3 axis, float angle) => at + Vector3.Transform(p - at, Quaternion.CreateFromAxisAngle(axis, angle));

    // where something on the gun sticks out next to the charm, its ring leans out over it: at most so far, until no ball sinks in deeper
    // than this, with the body tipped out as far as the gun's soft push tips it. Only where its own joints can't bring the charm out: not
    // at all up to the first of these depths, fully from the second on (charm_swing.py has the same numbers)
    const float LeanMost = 0.6f, LeanLeaves = 0.06f, LeanTip = 0.1f, LeanFrom = 0.05f, LeanFull = 0.12f;

    internal static bool TestStiff;                         // as if the ring never leaned
    internal static bool TestAllBalls;                      // as if every ball touched the gun (until 2026-12-24)
    /// <summary>How far the ring leans out on this side of a gun: an angle about the ring's joint. Its own limits are narrow, so a long,
    /// stiff charm would hang inside of the gun. 0 on a flat side.</summary>
    public float Lean(SideMap side, Vector3 point)
    {
        if (Joints.Length != 3 || TestStiff) return 0;
        var (rivet, ring, body) = (Joints[0], Joints[1], Joints[2]);
        float roll = Math.Clamp(AngleOf(rivet.Axis, Middle - rivet.At, -Vector3.UnitZ), rivet.Low, rivet.High);
        Vector3 Pose(Vector3 p, float lean, float tip) => Turned(Turned(Turned(p, body.At, body.Axis, tip), ring.At, ring.Axis, lean), rivet.At, rivet.Axis, roll);
        // which way each of the two tips the body out of the gun
        float home = Pose(Middle, 0, 0).Y, out1 = Pose(Middle, 0.01f, 0).Y > home ? 1 : -1, out2 = Pose(Middle, 0, 0.01f).Y > home ? 1 : -1;
        float Deep(float lean, float tip)
        {
            float most = float.MinValue;
            foreach (var i in Body) if (Radius[i] > 0) most = Math.Max(most, side.Depth(Pose(Rest[i], out1 * lean, tip) + point, Radius[i], point.Y));
            return most - LeanLeaves;
        }
        float stuck = float.MaxValue;
        for (int r = 0; r <= 4 && stuck + LeanLeaves > LeanFrom; r++)
            for (int k = 0; k <= 8; k++) stuck = Math.Min(stuck, Deep(out1 * (ring.Low + (ring.High - ring.Low) * r / 4), body.Low + (body.High - body.Low) * k / 8));
        stuck += LeanLeaves;
        if (stuck <= LeanFrom) return 0;                // its own joints bring it out
        float share = out1 * Math.Min(1, (stuck - LeanFrom) / (LeanFull - LeanFrom)), usual = Math.Clamp(out2 * LeanTip, body.Low, body.High), was = Deep(0, usual);
        if (was <= 0) return 0;
        for (int k = 1; k <= 12; k++)
        {
            float now = Deep(k * LeanMost / 12, usual);
            if (now <= 0) return share * LeanMost / 12 * (k - 1 + was / (was - now));
            was = now;
        }
        return share * LeanMost;
    }

    public static CharmCloth? Load(GameFiles game, string path)
    {
        using var r = Kv.Open(game, path);
        var phys = r?.Blocks.FirstOrDefault(b => b.Type == ValveResourceFormat.BlockType.PHYS);
        var fe = (phys switch
        {
            ValveResourceFormat.ResourceTypes.BinaryKV3 k => k.Data,
            ValveResourceFormat.ResourceTypes.KeyValuesOrNTRO n => n.Data,
            _ => null,
        }).Get("m_pFeModel");
        if (fe == null) return null;
        var names = fe.List("m_CtrlName").Select(x => x.ToString()).ToList();
        var c = new CharmCloth { Count = names.Count, Static = (int)fe.Num("m_nStaticNodes") };
        c.Rest = fe.List("m_InitPose").Select(Kv.Floats).Select(f => new Vector3(f[0], f[1], f[2])).ToArray();
        c.InvMass = fe.Floats("m_NodeInvMasses");
        c.Gravity = fe.List("m_NodeIntegrator").Select(n => (float)n.Num("flGravity", 360)).ToArray();
        if (c.Rest.Length < c.Count || c.Gravity.Length < c.Count || c.InvMass.Length < c.Count) return null;
        static int[] Ints(ValveKeyValue.KVObject o, string key) => o.Floats(key).Select(f => (int)f).ToArray();
        foreach (var q in fe.List("m_Quads"))
        {
            var node = Ints(q, "nNode");
            var s = q.List("vShape").Select(Kv.Floats).ToArray();
            c.Quads.Add(new Quad(node, s.Select(v => new Vector3(v[0], v[1], v[2])).ToArray(), s.Select(v => v[3]).ToArray(), node.Count(n => n < c.Static)));
        }
        foreach (var h in fe.List("m_HingeLimits"))
            c.Hinges.Add(new Hinge(Ints(h, "nNode"), (float)h.Num("flWeight4"), (float)h.Num("flWeight5"), (float)h.Num("flAngleCenter"), (float)h.Num("flAngleExtents")));
        var seen = new HashSet<(int, int)>();
        foreach (var d in fe.List("m_Rods"))
        {
            var n = Ints(d, "nNode");
            if (seen.Add((n[0], n[1]))) c.Rods.Add(new Rod(n[0], n[1], (float)d.Num("flMinDist"), (float)d.Num("flMaxDist"), (float)d.Num("flWeight0", 0.5)));
        }
        var anchors = fe.List("m_ReverseOffsets").ToDictionary(o => (int)o.Num("nBoneCtrl"), o => (int)o.Num("nTargetNode"));
        Base? Bone(string name)
        {
            int n = names.IndexOf(name);
            var b = fe.List("m_NodeBases").FirstOrDefault(x => (int)x.Num("nNode") == n);
            return n < 0 || b == null ? null : new Base(n, (int)b.Num("nNodeX0"), (int)b.Num("nNodeX1"), (int)b.Num("nNodeY0"), (int)b.Num("nNodeY1"), anchors.GetValueOrDefault(n, (int)b.Num("nNodeX0")));
        }
        (c.Joint1, c.Joint2, c.Joint3) = (Bone("joint1"), Bone("joint2"), Bone("joint3"));
        if (c.Joint1 is { } j1) c.Joint1 = j1 with { Anchor = j1.Node };
        if (c.Joint2 == null || c.Joint3 == null || c.Quads.Count == 0) return null;
        c.LiquidAt = names.IndexOf("liquid_surface");
        c.LiquidEnd = names.IndexOf("$cloth_node_liquid_node_b");
        c.Simulated = new bool[c.Count];
        foreach (var q in c.Quads) foreach (var n in q.Node) if (n >= c.Static) c.Simulated[n] = true;
        int driven = (int)fe.Num("m_nFirstPositionDrivenNode", c.Count);
        var values = fe.Floats("m_VertexMapValues");
        if (fe.List("m_VertexMaps").FirstOrDefault(m => m.Num("flVolumetricSolveStrength") > 0) is { } map)
        {
            int at = (int)map.Num("nVertexBase"), n = (int)map.Num("nVertexCount"), off = (int)map.Num("nMapOffset");
            c.Body = Enumerable.Range(0, n).Where(i => at + i >= c.Static && at + i < driven && off + i < values.Length && values[off + i] > 127).Select(i => at + i).ToArray();
            foreach (var n2 in c.Body) c.Simulated[n2] = true;
        }
        var radii = fe.Floats("m_NodeCollisionRadii");
        var friction = fe.Floats("m_DynNodeFriction");
        float Moving(float[] of, int i) => i >= c.Static && i - c.Static < of.Length ? of[i - c.Static] : 0;
        // a ball whose mask is 0 touches nothing. Most charms have one behind them, half an inch deep in the gun: it is only there for its weight
        var masks = fe.Floats("m_TreeCollisionMasks");
        c.Radius = Enumerable.Range(0, c.Count).Select(i => masks.Length == 0 || TestAllBalls || Moving(masks, i) > 0 ? Moving(radii, i) : 0).ToArray();
        c.Friction = Enumerable.Range(0, c.Count).Select(i => Moving(friction, i)).ToArray();
        c.FindJoints();
        return c;
    }
}

/// <summary>Swings a charm in the space of the place it hangs on (see CharmArea.Axes): there its mount never moves, so nothing can jump, however fast the gun
/// is turned. The gun's movement reaches the charm as a force, smoothed and limited. Fixed steps of a 120th of a second, positions by
/// Verlet, the constraints one after the other as the game's solver does them, and the picture between two steps.</summary>
public sealed class CharmSwing
{
    const float Step = 1 / 120f;
    /// <summary>What the air takes from the swing each second, and from the liquid. The files have none; without it the chain would swing
    /// on for a long time.</summary>
    const float Drag = 0.8f, LiquidDrag = 1.2f;
    /// <summary>The fastest the gun seems to move for the charm (inches a second), how long a change of speed takes to reach it, and
    /// the strongest push (gravity is 360).</summary>
    const float FeltSpeed = 17, FeltDelay = 0.04f, FeltPush = 460, TurnDelay = 0.05f;

    readonly CharmCloth _c;
    readonly Vector3[] _p, _q, _was;
    readonly Matrix4x4 _rest1 = Matrix4x4.Identity, _rest2, _rest3;
    readonly Vector3 _bodyRest;
    readonly Rigid? _body;
    readonly Rigid?[] _plates;
    readonly bool[] _hit;
    readonly float[] _deep, _heavier;                       // how deep a ball lies in the gun; how much heavier the charm is there than the ball alone
    float _left, _still;
    bool _started;
    Vector3 _end, _endPrev, _endWas;
    // how the gun moves: the charm's place in the world, the speed it feels, and "up" and the push in the gun's space
    Vector3 _at, _speed, _up = Vector3.UnitZ, _push;
    Matrix4x4 _gun = Matrix4x4.Identity;

    /// <summary>The gun the charm rests on (null: it hangs freely) and the point it hangs from in that map's axes.</summary>
    public SideMap? Side { get; private set; }
    Vector3 Point { get; set; }
    public void RestOn(SideMap? side, Vector3 point)
    {
        var at = side?.On(point) ?? default;
        if (side == Side && at == Point) return;
        (Side, Point) = (side, at);
        if (side != null) _leanTo = _c.Lean(side, at);          // while a new side is still being made it stays
    }

    // how far the ring leans out over what sticks out of the gun there (see CharmCloth.Lean): the chain is worked out in a space that is
    // turned about the ring's joint, and only the mount stays flat on the gun
    float _leanTo, _leanNow;
    Matrix4x4 _lean = Matrix4x4.Identity, _leanBack = Matrix4x4.Identity;
    const float LeanDelay = 0.06f;

    void LeanBy(float angle)
    {
        if (angle == _leanNow) return;
        _leanNow = angle;
        if (angle == 0 || _c.Joints.Length != 3) { _lean = _leanBack = Matrix4x4.Identity; return; }
        var j = _c.Joints[1];
        _lean = Matrix4x4.CreateTranslation(-j.At) * Matrix4x4.CreateFromAxisAngle(j.Axis, angle) * Matrix4x4.CreateTranslation(j.At);
        _leanBack = Matrix4x4.CreateTranslation(-j.At) * Matrix4x4.CreateFromAxisAngle(j.Axis, -angle) * Matrix4x4.CreateTranslation(j.At);
    }
    Matrix4x4 _joint3 = Matrix4x4.Identity;
    /// <summary>The charm's bones joint1, joint2 and joint3 (and the liquid's): from its resting model to where they are now, in the
    /// gun's space with the hang point as the origin.</summary>
    public Matrix4x4[] Bones { get; } = [Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity];
    /// <summary>"Up" of the liquid's surface in the gun's space.</summary>
    public Vector3 SurfaceUp { get; private set; } = Vector3.UnitZ;
    public CharmCloth Cloth => _c;
    /// <summary>How fast the fastest point moves on the gun, inches a second.</summary>
    public float Speed { get; private set; }

    public CharmSwing(CharmCloth cloth)
    {
        _c = cloth;
        _p = new Vector3[cloth.Count];
        _q = new Vector3[cloth.Count];
        _was = new Vector3[cloth.Count];
        _hit = new bool[cloth.Count];
        _deep = new float[cloth.Count];
        _heavier = Heavier(cloth);
        if (cloth.Joint1 != null) Matrix4x4.Invert(FrameOf(cloth.Rest, cloth.Joint1), out _rest1);
        Matrix4x4.Invert(FrameOf(cloth.Rest, cloth.Joint2!), out _rest2);
        Matrix4x4.Invert(FrameOf(cloth.Rest, cloth.Joint3!), out _rest3);
        _body = cloth.Body.Length > 2 ? new Rigid(cloth, cloth.Body) : null;
        _bodyRest = _body?.Centre ?? new(0, 0, -1);
        _plates = cloth.Quads.Select(q => q.Fixed == 0 ? new Rigid(cloth, q.Node) : null).ToArray();
    }

    /// <summary>Nodes that keep their shape: the place and the turn that lay the resting ones on the moved ones best, by their masses.
    /// That changes neither their common centre nor their spin, so what is in balance hangs straight. (Mueller and others, "A robust
    /// method to extract the rotational part of deformations".)</summary>
    sealed class Rigid
    {
        readonly int[] _node;
        readonly Vector3[] _rest;
        readonly float[] _mass;
        readonly float _all;
        Quaternion _turn = Quaternion.Identity;
        public Vector3 Centre { get; }

        public Rigid(CharmCloth c, int[] node)
        {
            _node = node;
            _mass = node.Select(i => 1 / Math.Max(c.InvMass[i], 1e-6f)).ToArray();
            _all = _mass.Sum();
            for (int i = 0; i < node.Length; i++) Centre += c.Rest[node[i]] * (_mass[i] / _all);
            _rest = node.Select(i => c.Rest[i] - Centre).ToArray();
        }

        public void Reset() => _turn = Quaternion.Identity;

        public void Keep(Vector3[] p)
        {
            var c = Vector3.Zero;
            for (int i = 0; i < _node.Length; i++) c += p[_node[i]] * (_mass[i] / _all);
            Vector3 ax = default, ay = default, az = default;
            for (int i = 0; i < _node.Length; i++)
            {
                var d = (p[_node[i]] - c) * _mass[i];
                ax += d * _rest[i].X; ay += d * _rest[i].Y; az += d * _rest[i].Z;
            }
            for (int k = 0; k < 8; k++)
            {
                var (x, y, z) = (Vector3.Transform(Vector3.UnitX, _turn), Vector3.Transform(Vector3.UnitY, _turn), Vector3.Transform(Vector3.UnitZ, _turn));
                var w = (Vector3.Cross(x, ax) + Vector3.Cross(y, ay) + Vector3.Cross(z, az)) / (MathF.Abs(Vector3.Dot(x, ax) + Vector3.Dot(y, ay) + Vector3.Dot(z, az)) + 1e-9f);
                float l = w.Length();
                if (l < 1e-7f) break;
                _turn = Quaternion.Normalize(Quaternion.Concatenate(_turn, Quaternion.CreateFromAxisAngle(w / l, l)));
            }
            for (int i = 0; i < _node.Length; i++) p[_node[i]] = c + Vector3.Transform(_rest[i], _turn);
        }
    }

    /// <summary>What it takes to push the charm away from the gun at each of its balls, by the weight of the ball alone. More than 6 times
    /// throws it when it is pulled along the gun fast.</summary>
    static float[] Heavier(CharmCloth c)
    {
        var r = new float[c.Count];
        float Mass(int i) => 1 / Math.Max(c.InvMass[i], 1e-6f);
        float all = c.Body.Sum(Mass);
        if (all <= 0) return r;
        var mid = Vector3.Zero;
        foreach (var i in c.Body) mid += c.Rest[i] * (Mass(i) / all);
        float spin = Math.Max(c.Body.Sum(i => (c.Rest[i] - mid).LengthSquared() * Mass(i)) * 0.5f, 1e-6f);
        foreach (var i in c.Body)
        {
            var d = c.Rest[i] - mid;
            r[i] = Math.Min(6, 1 / (Mass(i) * (1 / all + (d.X * d.X + d.Z * d.Z) / spin)));
        }
        return r;
    }

    void Plates() { for (int i = 0; i < _plates.Length; i++) if (_plates[i] is { } r) r.Keep(_p); else Flap(_c.Quads[i]); }

    static Matrix4x4 FrameOf(Vector3[] p, CharmCloth.Base b)
    {
        var x = Vector3.Normalize(p[b.X1] - p[b.X0]);
        var z = Vector3.Cross(x, p[b.Y1] - p[b.Y0]);
        z = z.LengthSquared() > 1e-10f ? Vector3.Normalize(z) : Vector3.UnitZ;
        var y = Vector3.Cross(z, x);
        var o = p[b.Anchor];
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1);
    }

    /// <summary>Hangs still. gun: from the gun's space (the hang point as the origin) into the world.</summary>
    public void Reset(in Matrix4x4 place)
    {
        LeanBy(_leanTo);
        var gun = _lean * place;
        for (int i = 0; i < _p.Length; i++) _p[i] = _q[i] = _was[i] = _c.Rest[i];
        _body?.Reset();
        foreach (var r in _plates) r?.Reset();
        (_gun, _up) = (gun, UpOf(gun));
        _at = Vector3.Transform(_bodyRest, gun);
        _speed = _push = default;
        // joint2 and joint3 turn until nothing moves any more
        for (int k = 0; k < 360; k++) Advance(8);
        for (int i = 0; i < _p.Length; i++) _q[i] = _was[i] = _p[i];
        _left = _still = 0;
        _started = true;
        Pose(1);
        _end = _endWas = _endPrev = Attach() - _up * Length();
        SurfaceUp = Vector3.TransformNormal(_up, _lean);
        Speed = 0;
    }

    float Length() => _c.LiquidAt >= 0 && _c.LiquidEnd >= 0 ? (_c.Rest[_c.LiquidEnd] - _c.Rest[_c.LiquidAt]).Length() : 1;
    Vector3 Attach() => _c.LiquidAt >= 0 ? Vector3.Transform(_c.Rest[_c.LiquidAt], _joint3) : default;

    // the world's "up" as the gun sees it
    static Vector3 UpOf(in Matrix4x4 gun) { var up = new Vector3(gun.M13, gun.M23, gun.M33); return up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitZ; }

    /// <summary>Moves the charm on by the time that passed; gun: where the gun is now (see Reset).</summary>
    public void Move(in Matrix4x4 place, float seconds)
    {
        if (!_started) { Reset(place); return; }
        if (seconds <= 0) return;
        LeanBy(MathF.Abs(_leanTo - _leanNow) < 1e-4f ? _leanTo : _leanNow + (_leanTo - _leanNow) * (1 - MathF.Exp(-seconds / LeanDelay)));
        var gun = _lean * place;
        bool still = (gun.Translation - _gun.Translation).LengthSquared() < 1e-8f && MathF.Abs(gun.M11 - _gun.M11) + MathF.Abs(gun.M22 - _gun.M22) + MathF.Abs(gun.M33 - _gun.M33) < 1e-6f;
        _gun = gun;
        // gravity turns with the gun; a gun spun round a finger makes it weaker on average instead of throwing the charm over
        _up += (UpOf(gun) - _up) * (1 - MathF.Exp(-seconds / TurnDelay));
        // the speed of the place where the charm hangs: fast movements count less and less, sudden ones arrive a little later
        var at = Vector3.Transform(_bodyRest, gun);
        var speed = (at - _at) / Math.Max(seconds, 1e-3f);
        _at = at;
        speed *= FeltSpeed / (FeltSpeed + speed.Length());
        var felt = _speed + (speed - _speed) * (1 - MathF.Exp(-seconds / FeltDelay));
        var push = (_speed - felt) / Math.Max(seconds, 1e-3f);
        _speed = felt;
        float strong = push.Length();
        if (strong > FeltPush) push *= FeltPush / strong;
        _push = new(Vector3.Dot(push, Row(gun, 0)), Vector3.Dot(push, Row(gun, 1)), Vector3.Dot(push, Row(gun, 2)));

        _still = still && _speed.LengthSquared() < 0.01f ? _still + seconds : 0;
        if (_still > 6) { Speed = 0; return; }              // it hangs still: nothing to work out
        // the last little swings die away
        float drag = Drag + MathF.Pow(Math.Max(0, _still - 1.5f), 2) * 6, fastest = 0;
        _left += Math.Min(seconds, 0.1f);
        int steps = (int)(_left / Step);
        for (int s = 0; s < steps; s++)
        {
            for (int i = 0; i < _p.Length; i++) _was[i] = _p[i];
            _endWas = _end;
            Advance(drag);
            for (int i = _c.Static; i < _p.Length; i++) if (_c.Simulated[i]) fastest = Math.Max(fastest, (_p[i] - _was[i]).Length() / Step);
            if (_c.LiquidEnd >= 0) Liquid();
        }
        _left -= steps * Step;
        if (steps > 0) Speed = fastest;
        Pose(_left / Step);
    }

    static Vector3 Row(in Matrix4x4 m, int i)
    {
        var r = i == 0 ? new Vector3(m.M11, m.M12, m.M13) : i == 1 ? new Vector3(m.M21, m.M22, m.M23) : new Vector3(m.M31, m.M32, m.M33);
        float l = r.Length();
        return l > 1e-6f ? r / l : default;
    }

    void Advance(float drag)
    {
        float keep = MathF.Exp(-drag * Step);
        for (int i = _c.Static; i < _p.Length; i++)
        {
            if (!_c.Simulated[i]) continue;
            var now = _p[i];
            _p[i] = now + (now - _q[i]) * keep + (_push - _up * _c.Gravity[i]) * (Step * Step);
            _q[i] = now;
        }
        for (int k = 0; k < _c.Iterations; k++)
        {
            Plates();
            if (Side != null) Touch();
            _body?.Keep(_p);
            foreach (var h in _c.Hinges) Limit(h);
            foreach (var r in _c.Rods) if (r.A != _c.LiquidAt) Hold(r);
        }
        // touching the gun takes the movement towards it, and a little of the slide
        bool hit = false;
        if (Side != null) foreach (var i in _c.Body) hit |= _hit[i];
        if (hit)
        {
            // pushed out firmly, it doesn't bounce either
            float most = 0;
            foreach (var i in _c.Body) most = Math.Max(most, _deep[i]);
            float lost = 0.25f + 0.5f * Firm(most);
            foreach (var i in _c.Body)
            {
                var d = _p[i] - _q[i];
                _q[i] += new Vector3(d.X * 0.004f, d.Y * lost, d.Z * 0.004f);
            }
        }
        // last word to the plates: no visible stretching
        Plates();
    }

    /// <summary>The first plate turns around the gun's end of the charm (the long axis of joint1): two of its nodes never move.</summary>
    void Flap(CharmCloth.Quad q)
    {
        var (a, b) = (_p[q.Node[0]], _p[q.Node[1]]);
        var x = Vector3.Normalize(b - a);
        var z = Vector3.Cross(x, _p[q.Node[3]] - _p[q.Node[2]]);
        if (z.LengthSquared() < 1e-12f) return;
        z = Vector3.Normalize(z);
        var (y, o) = (Vector3.Cross(z, x), (a + b) / 2);
        for (int i = 2; i < 4; i++) _p[q.Node[i]] = o + x * q.Shape[i].X + y * q.Shape[i].Y + z * q.Shape[i].Z;
    }

    // a ball that sinks in deeper than the first of these takes the whole charm along, from the second on fully: alone it only pushes with
    // its own small weight, and a charm lying on a gun that is turned on its side would sink in
    const float FirmFrom = 0.03f, FirmFull = 0.1f;
    static float Firm(float deep) => Math.Clamp((deep - FirmFrom) / (FirmFull - FirmFrom), 0, 1);

    /// <summary>The balls of the body stay outside of the gun. They leave it gently, so a step in the gun's side doesn't throw them.</summary>
    void Touch()
    {
        // several that sink in share the work
        float share = 0;
        bool any = false;
        foreach (var i in _c.Body)
        {
            _deep[i] = _c.Radius[i] <= 0 ? 0 : Side!.Push(Vector3.Transform(_p[i], _lean) + Point, _c.Radius[i], Point.Y);
            any |= _hit[i] = _deep[i] > 0;
            share += Firm(_deep[i]);
        }
        if (!any) return;
        share = Math.Max(share, 1);
        foreach (var i in _c.Body)
        {
            if (!_hit[i]) continue;
            var p = Vector3.Transform(_p[i], _lean);
            float push = _deep[i];
            var by = new Vector3(0, Math.Min(push * 0.4f, 0.02f) * (1 + Firm(push) * Math.Max(0, _heavier[i] / share - 1)), 0);
            if (_c.Friction[i] > 0)
            {
                // it sticks as far as it is pressed on
                var q = Vector3.Transform(_q[i], _lean);
                var slide = new Vector3(p.X - q.X, 0, p.Z - q.Z);
                float l = slide.Length();
                if (l > 1e-7f) by -= slide * Math.Min(1, _c.Friction[i] * push / l);
            }
            _p[i] += Vector3.TransformNormal(by, _leanBack);
        }
    }

    void Limit(CharmCloth.Hinge h)
    {
        var (o, e) = (_p[h.Node[0]], _p[h.Node[1]]);
        var axis = Vector3.Normalize(e - o);
        var a = Vector3.Lerp(_p[h.Node[2]], _p[h.Node[4]], h.W4) - o;
        var b = Vector3.Lerp(_p[h.Node[3]], _p[h.Node[5]], h.W5) - o;
        a -= axis * Vector3.Dot(a, axis);
        b -= axis * Vector3.Dot(b, axis);
        float now = MathF.Atan2(Vector3.Dot(Vector3.Cross(a, b), axis), Vector3.Dot(a, b)), off = now - h.Centre;
        while (off > MathF.PI) off -= MathF.Tau;
        while (off < -MathF.PI) off += MathF.Tau;
        float over = off > h.Extent ? off - h.Extent : off < -h.Extent ? off + h.Extent : 0;
        if (over == 0) return;
        // both sides give way by what they weigh; the gun doesn't
        float Heavy(int n, int m) => n < _c.Static || m < _c.Static ? float.PositiveInfinity : Weight(n) + (m != n ? Weight(m) : 0);
        float Weight(int n) { var d = _p[n] - o; d -= axis * Vector3.Dot(d, axis); return d.LengthSquared() / Math.Max(_c.InvMass[n], 1e-6f); }
        float ha = Heavy(h.Node[2], h.Node[4]), hb = Heavy(h.Node[3], h.Node[5]), share = float.IsPositiveInfinity(ha) ? 1 : ha / Math.Max(ha + hb, 1e-9f);
        Turn(h.Node[3], h.Node[5], -over * share);
        if (share < 1) Turn(h.Node[2], h.Node[4], over * (1 - share));
        void Turn(int n, int m, float by)
        {
            var turn = Quaternion.CreateFromAxisAngle(axis, by);
            _p[n] = o + Vector3.Transform(_p[n] - o, turn);
            if (m != n) _p[m] = o + Vector3.Transform(_p[m] - o, turn);
        }
    }

    void Hold(CharmCloth.Rod r)
    {
        var d = _p[r.B] - _p[r.A];
        float l = d.Length(), want = Math.Clamp(l, r.Min, r.Max);
        if (l < 1e-6f || want == l || !_c.Simulated[Math.Max(r.A, r.B)]) return;
        d *= (l - want) / l;
        bool fa = r.A < _c.Static, fb = r.B < _c.Static;
        float share = fa ? 0 : fb ? 1 : r.ShareA;
        if (!fa) _p[r.A] += d * share;
        if (!fb) _p[r.B] -= d * (1 - share);
    }

    /// <summary>The surface of the liquid is a pendulum in the charm, with its own weaker gravity.</summary>
    void Liquid()
    {
        _joint3 = _rest3 * FrameOf(_p, _c.Joint3!);
        var at = Attach();
        var now = _end;
        var next = now + (now - _endPrev) * MathF.Exp(-LiquidDrag * Step) + (_push * 0.5f - _up * _c.Gravity[_c.LiquidEnd]) * (Step * Step);
        _endPrev = now;
        var d = next - at;
        _end = at + d * (Length() / Math.Max(d.Length(), 1e-6f));
    }

    void Pose(float k)
    {
        Span<Vector3> keep = stackalloc Vector3[_p.Length];
        for (int i = 0; i < _p.Length; i++) { keep[i] = _p[i]; _p[i] = Vector3.Lerp(_was[i], _p[i], k); }
        if (_c.Joint1 != null) Bones[0] = _rest1 * FrameOf(_p, _c.Joint1);
        Bones[1] = _rest2 * FrameOf(_p, _c.Joint2!) * _lean;
        _joint3 = _rest3 * FrameOf(_p, _c.Joint3!);
        Bones[2] = _joint3 * _lean;
        for (int i = 0; i < _p.Length; i++) _p[i] = keep[i];
        Bones[3] = Bones[2];
        if (_c.LiquidEnd < 0) return;
        var up = Attach() - Vector3.Lerp(_endWas, _end, k);
        SurfaceUp = Vector3.TransformNormal(up.LengthSquared() > 1e-8f ? Vector3.Normalize(up) : Vector3.UnitZ, _lean);
    }
}
