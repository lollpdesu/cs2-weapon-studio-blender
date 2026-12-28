using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>Where a weapon shows stickers on its second UV map. A sticker moved by hand stops where too little of it would be left to
/// see and to grab.</summary>
public sealed class StickerSurface
{
    const int Size = 512, Points = 13;
    readonly bool[] _there = new bool[Size * Size];

    /// <summary>mask: how much of the sticker the weapon lets through at a place of its first UV map (0..1).</summary>
    public StickerSurface(DrawData d, Func<MaterialData, Func<Vector2, float>?> mask)
    {
        var vs = d.Mesh.Vertices;
        var ix = d.Mesh.Indices;
        for (int p = 0; p < d.Mesh.Parts.Count; p++)
        {
            var m = d.Materials[p];
            if (!m.TakesStickers || m.Hidden) continue;
            var part = d.Mesh.Parts[p];
            var show = mask(m);
            for (int t = part.Start; t < part.Start + part.Count; t += 3)
            {
                var (a, b, c) = (vs[ix[t]], vs[ix[t + 1]], vs[ix[t + 2]]);
                var lo = Vector2.Min(a.Uv1, Vector2.Min(b.Uv1, c.Uv1)) * Size;
                var hi = Vector2.Max(a.Uv1, Vector2.Max(b.Uv1, c.Uv1)) * Size;
                var (e1, e2) = (b.Uv1 - a.Uv1, c.Uv1 - a.Uv1);
                float det = e1.X * e2.Y - e2.X * e1.Y;
                if (MathF.Abs(det) < 1e-12f) continue;
                for (int y = Math.Max(0, (int)lo.Y); y <= Math.Min(Size - 1, (int)hi.Y); y++)
                    for (int x = Math.Max(0, (int)lo.X); x <= Math.Min(Size - 1, (int)hi.X); x++)
                    {
                        if (_there[y * Size + x]) continue;
                        var q = new Vector2((x + 0.5f) / Size, (y + 0.5f) / Size) - a.Uv1;
                        float u = (q.X * e2.Y - e2.X * q.Y) / det, w = (e1.X * q.Y - q.X * e1.Y) / det;
                        if (u < 0 || w < 0 || u + w > 1) continue;
                        if (show == null || show(a.Uv0 + (b.Uv0 - a.Uv0) * u + (c.Uv0 - a.Uv0) * w) > 0.3f) _there[y * Size + x] = true;
                    }
            }
        }
    }

    bool At(Vector2 uv) => uv.X >= 0 && uv.Y >= 0 && uv.X < 1 && uv.Y < 1 && _there[(int)(uv.Y * Size) * Size + (int)(uv.X * Size)];

    /// <summary>How much of the sticker's middle lies on the weapon, 0 to 1.</summary>
    public float Visible(in StickerPlace s)
    {
        float r = s.Rotation * MathF.PI / 180, c = MathF.Cos(r), n = MathF.Sin(r);
        int all = 0, on = 0;
        for (int i = 0; i < Points; i++)
            for (int j = 0; j < Points; j++)
            {
                // a disc: most stickers are empty in their corners
                var l = new Vector2((i + 0.5f) / Points - 0.5f, (j + 0.5f) / Points - 0.5f) * 0.8f;
                if (l.Length() > 0.4f) continue;
                all++;
                l /= s.Scale;
                if (At(new Vector2(s.X + l.X * c + l.Y * n, s.Y + l.Y * c - l.X * n))) on++;
            }
        return on / (float)all;
    }

    /// <summary>The centre a sticker gets when it is moved from one place to another: it slides along the edge of the weapon
    /// instead of leaving it. least: the share that has to stay on the weapon.</summary>
    public Vector2 Move(in StickerPlace from, Vector2 to, float least)
    {
        var s = from;
        bool Ok(Vector2 c) => Visible(s with { X = c.X, Y = c.Y }) >= least;
        if (Ok(to)) return to;
        var at = new Vector2(from.X, from.Y);
        if (!Ok(at)) return Nearest(Ok, to) ?? Nearest(Ok, at) ?? to;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var goal in new[] { to, new Vector2(to.X, at.Y), new Vector2(at.X, to.Y) })
            {
                // in small steps: a far jump must not skip a gap between two parts
                float far = (goal - at).Length();
                if (far < 1e-5f) continue;
                int steps = Math.Clamp((int)(far * Size), 1, 64);
                var good = at;
                for (int i = 1; i <= steps; i++)
                {
                    var c = Vector2.Lerp(at, goal, i / (float)steps);
                    if (!Ok(c)) break;
                    good = c;
                }
                at = good;
            }
        }
        return at;
    }

    static Vector2? Nearest(Func<Vector2, bool> ok, Vector2 to)
    {
        for (float r = 0.01f; r < 1; r += 0.01f)
        {
            int n = Math.Min(48, 8 + (int)(r * 160));
            for (int i = 0; i < n; i++)
            {
                var c = to + new Vector2(MathF.Cos(i * MathF.Tau / n), MathF.Sin(i * MathF.Tau / n)) * r;
                if (ok(c)) return c;
            }
        }
        return null;
    }

    /// <summary>A point of the weapon that the sticker covers, the one nearest to its middle.</summary>
    public Vector2? Seen(in StickerPlace s)
    {
        float best = float.MaxValue;
        Vector2? at = null;
        float r = s.Rotation * MathF.PI / 180, c = MathF.Cos(r), n = MathF.Sin(r);
        for (int i = 0; i < 25; i++)
            for (int j = 0; j < 25; j++)
            {
                var l = new Vector2(i / 24f - 0.5f, j / 24f - 0.5f);
                if (l.LengthSquared() >= best) continue;
                var g = l / s.Scale;
                var uv = new Vector2(s.X + g.X * c + g.Y * n, s.Y + g.Y * c - g.X * n);
                if (At(uv)) (best, at) = (l.LengthSquared(), uv);
            }
        return at;
    }
}
