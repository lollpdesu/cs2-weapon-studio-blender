using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>Gloves on their own. The model holds them where a standing agent has their hands, 40 inches apart; here the two lie side
/// by side with the fingers up and the backs of the hands to the front, the left one on the left.</summary>
static class GlovePair
{
    const float Gap = 0.7f, Lean = 7;           // inches between them, and how far the fingers lean outwards in degrees

    /// <summary>The number of the glove type behind an item's key ("glove:5030"), or 0.</summary>
    public static int TypeOf(string key) => key.StartsWith("glove:") && int.TryParse(key.AsSpan(6), out var d) ? d : 0;

    /// <summary>What the arms' code needs to know to put the finish on.</summary>
    public static ViewmodelSetup Setup(SceneRequest r) => new("", "")
    {
        GloveDef = TypeOf(r.WeaponKey), GlovePaint = r.PaintIndex, GloveSeed = r.Seed, GloveWear = r.Wear, GlovePerfectWorld = r.PerfectWorld,
    };

    public static MeshData Mesh(GameModel model, MeshData worn)
    {
        var m = worn.Where((material, _) => !material.Contains("/bare_arms/"));
        if (Upright(model, "L") is not { } left || Upright(model, "R") is not { } right) return m;
        var o = new MeshData { Vertices = (Vertex[])m.Vertices.Clone(), Indices = m.Indices, Parts = m.Parts, BoneNames = m.BoneNames };
        // the agent's left is +Y; seen from the front of the view, +X is on the left
        var (l, r) = (Edge(left, true), Edge(right, false));
        left *= Matrix4x4.CreateTranslation(Gap / 2 - l.Side, 0, -l.Low);
        right *= Matrix4x4.CreateTranslation(-Gap / 2 - r.Side, 0, -r.Low);
        for (int i = 0; i < o.Vertices.Length; i++)
        {
            ref var v = ref o.Vertices[i];
            var at = v.Pos.Y > 0 ? left : right;
            v.Pos = Vector3.Transform(v.Pos, at);
            v.Normal = Vector3.TransformNormal(v.Normal, at);
            v.Tangent = new(Vector3.TransformNormal(new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), at), v.Tangent.W);
        }
        o.UpdateBounds();
        return o;

        // where a turned hand ends towards the other one, and at the wrist
        (float Side, float Low) Edge(Matrix4x4 turn, bool isLeft)
        {
            float side = isLeft ? float.MaxValue : float.MinValue, low = float.MaxValue;
            foreach (var i in m.Indices)
            {
                if (m.Vertices[i].Pos.Y > 0 != isLeft) continue;
                var p = Vector3.Transform(m.Vertices[i].Pos, turn);
                side = isLeft ? MathF.Min(side, p.X) : MathF.Max(side, p.X);
                low = MathF.Min(low, p.Z);
            }
            return (side, low);
        }
    }

    /// <summary>Turns a hand upright: fingers up (+Z), its back to the front (+Y), the thumb towards the other hand.</summary>
    static Matrix4x4? Upright(GameModel model, string hand)
    {
        Vector3? At(string bone) => Array.IndexOf(model.BoneNames, $"{bone}_{hand}") is >= 0 and var i ? model.Bind[i].Translation : null;
        if (At("hand") is not { } wrist || At("finger_middle_0") is not { } middle || At("finger_index_0") is not { } index || At("finger_pinky_0") is not { } pinky) return null;
        var up = Vector3.Normalize(middle - wrist);
        var thumb = index - pinky;
        thumb = Vector3.Normalize(thumb - Vector3.Dot(thumb, up) * up);
        float inwards = hand == "L" ? -1 : 1;
        static Matrix4x4 Axes(Vector3 a, Vector3 b)
        {
            var c = Vector3.Cross(a, b);
            return new(a.X, a.Y, a.Z, 0, b.X, b.Y, b.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
        }
        return Matrix4x4.Transpose(Axes(thumb, up)) * Axes(new(inwards, 0, 0), Vector3.UnitZ) * Matrix4x4.CreateRotationY(-inwards * Lean * MathF.PI / 180);
    }
}
