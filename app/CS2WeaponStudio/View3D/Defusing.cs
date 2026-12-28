using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>One of the two wires between the multimeter and the bomb: ten points at even distances (the cloth in the game's model). Both ends
/// are held, the wire is stiff, falls and lies on the floor. The add-on lays its wires with the same steps (defusing.py).</summary>
public sealed class Wire
{
    public const int Points = 10;
    const float Piece = 5.3788f, Gravity = 360, Step = 1 / 120f, Drag = 2.5f, Floor = 0.3f, Stiff = 0.25f;
    readonly Vector3[] _was = new Vector3[Points];
    float _left;
    bool _laid;

    public Vector3[] At { get; } = new Vector3[Points];

    /// <summary>Lays the wire down new. side: where its slack goes.</summary>
    public void Lay(Vector3 from, Vector3 to, Vector3 side)
    {
        for (int i = 0; i < Points; i++)
        {
            float t = i / (Points - 1f), bow = 4 * t * (1 - t);
            At[i] = _was[i] = Vector3.Lerp(from, to, t) + side * bow;
        }
        for (int i = 0; i < 600; i++) One(8);
        At.CopyTo(_was, 0);
        (_laid, _left) = (true, 0);
    }

    /// <summary>On by the time that passed, with its ends where they are now.</summary>
    public void Move(Vector3 from, Vector3 to, Vector3 side, float seconds)
    {
        if (!_laid || Vector3.Distance(from, At[0]) > 5 || Vector3.Distance(to, At[^1]) > 1) { Lay(from, to, side); return; }
        (At[0], At[^1]) = (from, to);
        _left += Math.Min(seconds, 0.1f);
        for (; _left >= Step; _left -= Step) One(Drag);
    }

    void One(float drag)
    {
        float keep = MathF.Exp(-drag * Step);
        for (int i = 1; i < Points - 1; i++)
        {
            var now = At[i];
            At[i] = now + (now - _was[i]) * keep - new Vector3(0, 0, Gravity * Step * Step);
            _was[i] = now;
        }
        for (int k = 0; k < 24; k++)
        {
            for (int i = 0; i < Points - 2; i++) Hold(i, i + 2, 2 * Piece, Stiff);
            for (int i = 0; i < Points - 1; i++) Hold(i, i + 1, Piece, 1);
            for (int i = 1; i < Points - 1; i++)
                if (At[i].Z < Floor)
                {
                    // it lies there: hardly any sliding
                    At[i].Z = Floor;
                    _was[i] = Vector3.Lerp(_was[i], At[i], 0.02f);
                }
        }
    }

    void Hold(int a, int b, float far, float much)
    {
        var d = At[b] - At[a];
        float l = Math.Max(d.Length(), 1e-4f);
        d *= (l - far) / l * much;
        bool first = a == 0, last = b == Points - 1;
        if (first && last) return;
        if (first) At[b] -= d;
        else if (last) At[a] += d;
        else { At[a] += d * 0.5f; At[b] -= d * 0.5f; }
    }

    /// <summary>The bones of the wire: each looks along it, without a twist. start: how the meter is turned.</summary>
    public void Bones(Quaternion start, Span<Matrix4x4> into)
    {
        var turn = start;
        for (int i = 0; i < Points; i++)
        {
            var along = Vector3.Normalize(At[Math.Min(i + 1, Points - 1)] - At[Math.Max(i - 1, 0)]);
            var now = Vector3.Transform(Vector3.UnitX, turn);
            float d = Vector3.Dot(now, along);
            if (d < 0.99999f && d > -0.9999f) turn = Quaternion.Normalize(Quaternion.Concatenate(turn, new Quaternion(Vector3.Cross(now, along), 1 + d)));
            into[i] = Matrix4x4.CreateFromQuaternion(turn);
            into[i].Translation = At[i];
        }
    }
}

/// <summary>What the game shows while somebody defuses: the multimeter in the left hand, with its two wires in the planted bomb.</summary>
public static class Defusing
{
    public const string Meter = "weapons/models/c4/defuse_multimeter.vmdl", Bomb = "weapons/models/c4/weapon_c4.vmdl";
    /// <summary>How the game hangs it on the bone hand_L: moved by 5.65, 1.26, -1.58 and turned by 40.85, -27.3, -134.84 (pitch, yaw, roll).
    /// The numbers are in its program, not in a model.</summary>
    public static readonly Matrix4x4 InHand = Turned(40.85f, -27.3f, -134.84f, new(5.65f, 1.26f, -1.58f));

    static Matrix4x4 Turned(float pitch, float yaw, float roll, Vector3 at)
    {
        var (sp, cp) = MathF.SinCos(pitch * MathF.PI / 180);
        var (sy, cy) = MathF.SinCos(yaw * MathF.PI / 180);
        var (sr, cr) = MathF.SinCos(roll * MathF.PI / 180);
        return new Matrix4x4(cp * cy, cp * sy, -sp, 0, sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp, 0, cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp, 0, at.X, at.Y, at.Z, 1);
    }
    /// <summary>Where the bomb lies: in front of the feet, so far that the wires reach it however the agent stands.</summary>
    public static readonly Vector3 Planted = new(22, -11, 0);
    /// <summary>The two sockets on the bomb (its attachments defuse_cable_a and _b, seen from its bone weapon_offset).</summary>
    public static readonly Vector3 SocketA = new(2.7259f, 5.8791f, -2.2122f), SocketB = new(1.577f, 0.8782f, -1.935f);

    /// <summary>Where the slack of the two wires falls: forward, away from the knees.</summary>
    public static readonly Vector3[] Slack = [new(9, -8, 0), new(9, -12, 0)];

    public static bool Is(string path) => path.Contains("/defuse/");

    /// <summary>The colours of the two wires. The game has blue with yellow, and with green for whoever has a defuse kit; the third pair is ours.</summary>
    public const int BlueYellow = 0, BlueGreen = 1, GreenYellow = 2;

    /// <summary>The material a part of the meter shows with these colours.</summary>
    public static string Look(string material, int wires) => wires == GreenYellow ? material.Replace("_cable_a", "_cable_c") : wires == BlueGreen ? material.Replace("_cable_b", "_cable_c") : material;

    /// <summary>Where the wires begin on the meter, and how long they are.</summary>
    public const float WireStart = 5.3759f, WireLength = 48.4094f;
    static readonly float[] Beside = [1.229f, 0.0544f];
    const float Level = 0.1787f;

    /// <summary>The same mesh with wires that can bend: the game's have a ring of points every five inches only. Each point follows the two
    /// bones it lies between.</summary>
    public static MeshData Fine(MeshData m)
    {
        const float Longest = 0.7f;
        var v = m.Vertices.ToList();
        var index = new List<int>();
        var parts = new List<MeshPart>();
        var middles = new Dictionary<(int, int), int>();
        int Middle(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (middles.TryGetValue(key, out int at)) return at;
            var (p, q) = (v[a], v[b]);
            var t = (p.Tangent + q.Tangent) / 2;
            v.Add(new Vertex { Pos = (p.Pos + q.Pos) / 2, Normal = Vector3.Normalize(p.Normal + q.Normal), Tangent = new(t.X, t.Y, t.Z, p.Tangent.W), Uv0 = (p.Uv0 + q.Uv0) / 2, Uv1 = (p.Uv1 + q.Uv1) / 2, Bones = p.Bones, Weights = p.Weights });
            return middles[key] = v.Count - 1;
        }
        void Split(int a, int b, int c)
        {
            // at the middle of the edge that goes furthest along the wire, so the triangle beside it splits there too
            float ab = MathF.Abs(v[a].Pos.X - v[b].Pos.X), bc = MathF.Abs(v[b].Pos.X - v[c].Pos.X), ca = MathF.Abs(v[c].Pos.X - v[a].Pos.X);
            if (Math.Max(ab, Math.Max(bc, ca)) <= Longest) { index.AddRange([a, b, c]); return; }
            if (bc > ab && bc >= ca) (a, b, c) = (b, c, a);
            else if (ca > ab && ca > bc) (a, b, c) = (c, a, b);
            int d = Middle(a, b);
            Split(a, d, c);
            Split(d, b, c);
        }
        foreach (var p in m.Parts)
        {
            int from = index.Count;
            if (!p.Material.Contains("_cable_")) index.AddRange(m.Indices.AsSpan(p.Start, p.Count));
            else
            {
                for (int i = p.Start; i < p.Start + p.Count; i += 3) Split(m.Indices[i], m.Indices[i + 1], m.Indices[i + 2]);
                var bones = Enumerable.Range(0, Wire.Points).Select(i => (uint)Math.Max(0, Array.IndexOf(m.BoneNames, $"cable_{(p.Material.Contains("cable_a") ? 'a' : 'b')}{i:000}"))).ToArray();
                foreach (int i in index.Skip(from).Distinct().ToList())
                {
                    var x = v[i];
                    float t = Math.Clamp((x.Pos.X - WireStart) / (WireLength / (Wire.Points - 1)), 0, Wire.Points - 1);
                    int b = Math.Min((int)t, Wire.Points - 2);
                    uint w = (uint)MathF.Round((t - b) * 255);
                    (x.Bones, x.Weights) = (bones[b] | bones[b + 1] << 8, 255 - w | w << 8);
                    v[i] = x;
                }
            }
            parts.Add(p with { Start = from, Count = index.Count - from });
        }
        var o = new MeshData { Vertices = v.ToArray(), Indices = index.ToArray(), Parts = parts, BoneNames = m.BoneNames };
        o.UpdateBounds();
        return o;
    }

    /// <summary>The meter as an item, looked at from the front: each wire makes a loop around it, one to each side. In the model they are
    /// straight and four feet long.</summary>
    public static MeshData AsItem(MeshData plain)
    {
        const int Steps = 400;
        var m = Fine(plain);
        var o = new MeshData { Vertices = (Vertex[])m.Vertices.Clone(), Indices = m.Indices, Parts = m.Parts, BoneNames = m.BoneNames };
        var done = new bool[o.Vertices.Length];
        for (int k = 0; k < 2; k++)
        {
            float side = k == 0 ? 1 : -1, h = WireLength / Steps;
            var at = new Vector3[Steps + 1];
            var along = new float[Steps + 1];
            var p = new Vector2(WireStart, Beside[k]);
            float turn = 0;
            for (int i = 0; i <= Steps; i++)
            {
                float s = i * h;
                (at[i], along[i]) = (new(p, Level + (k == 0 ? 0 : 0.55f * MathF.Min(1, s / 4))), turn);
                p += h * new Vector2(MathF.Cos(turn), MathF.Sin(turn));
                turn += h * side * LoopBend(s);
            }
            foreach (var part in m.Parts.Where(q => q.Material.Contains(k == 0 ? "cable_a" : "cable_b")))
                for (int n = part.Start; n < part.Start + part.Count; n++)
                {
                    int v = o.Indices[n];
                    if (done[v]) continue;
                    done[v] = true;
                    ref var x = ref o.Vertices[v];
                    float s = Math.Clamp((x.Pos.X - WireStart) / h, 0, Steps);
                    int i = Math.Min((int)s, Steps - 1);
                    var to = Matrix4x4.CreateRotationZ(along[i] + (along[i + 1] - along[i]) * (s - i));
                    var off = new Vector3(0, x.Pos.Y - Beside[k], x.Pos.Z - Level);
                    x.Pos = Vector3.Lerp(at[i], at[i + 1], s - i) + Vector3.TransformNormal(off, to);
                    x.Normal = Vector3.TransformNormal(x.Normal, to);
                    x.Tangent = new(Vector3.TransformNormal(new(x.Tangent.X, x.Tangent.Y, x.Tangent.Z), to), x.Tangent.W);
                }
        }
        // upright, its display to the side that is looked at first
        static Vector3 Up(Vector3 v) => new(v.Y, v.Z, v.X);
        for (int i = 0; i < o.Vertices.Length; i++)
        {
            ref var v = ref o.Vertices[i];
            (v.Pos, v.Normal) = (Up(v.Pos), Up(v.Normal));
            v.Tangent = new(Up(new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z)), v.Tangent.W);
        }
        o.UpdateBounds();
        return o;
    }

    /// <summary>How the loop bends, by the way along the wire: straight out of the plug, quickly aside, then around.</summary>
    static float LoopBend(float s) => s < 0.8f ? 0 : s < 6 ? 1 / 2.6f : 1 / 7.6f;
}
