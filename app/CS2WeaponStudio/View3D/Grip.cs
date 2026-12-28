using System.Numerics;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>Keeps weapon and hands together in third person, as the game does after it has played its clips (its "snap weapon" and hand IK).
/// The clips have a marker for each hand on the weapon, wpnHand_R and wpnHand_L: in a finished clip the hands are exactly there. Where clips
/// are laid over each other, or know nothing of the weapon, they aren't: then the weapon goes to the right hand and the left arm reaches for
/// its marker. (The add-on's agent.py does the same.)</summary>
sealed class Grip
{
    readonly ClipSkeleton _arms, _gun;
    readonly int _wpn, _pivot, _markR, _markL, _handR, _handL, _upper, _lower, _shoulder, _gunLeft;
    readonly Matrix4x4[] _world;

    /// <summary>How the weapon lies in the hand: the markers and the fingers of the weapon's own pose.</summary>
    public sealed record Held(Matrix4x4 Right, Matrix4x4 Left, FrameBone[] Pose);

    public Grip(ClipSkeleton arms, ClipSkeleton gun)
    {
        (_arms, _gun) = (arms, gun);
        int B(string n) => Array.IndexOf(arms.Bones, n);
        (_wpn, _pivot, _markR, _markL, _handR, _handL) = (B("wpn"), B("wpnPivot"), B("wpnHand_R"), B("wpnHand_L"), B("hand_R"), B("hand_L"));
        (_upper, _lower, _shoulder) = (B("arm_upper_L"), B("arm_lower_L"), B("clavicle_L"));
        _gunLeft = Array.IndexOf(gun.Bones, "weapon_hand_l");
        _world = new Matrix4x4[arms.Bones.Length];
    }

    static Matrix4x4 M(in FrameBone b)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(b.Angle));
        m.Translation = b.Position;
        return m;
    }

    static Matrix4x4 Inv(in Matrix4x4 m) => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity;
    static Quaternion Q(in Matrix4x4 m) => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    static Matrix4x4 At(Quaternion q, Vector3 p) { var m = Matrix4x4.CreateFromQuaternion(q); m.Translation = p; return m; }
    static void Set(ref FrameBone b, in Matrix4x4 m) => b = new FrameBone { Position = m.Translation, Angle = Q(m), Scale = b.Scale };

    /// <summary>The shortest turn from one direction to another.</summary>
    static Quaternion Between(Vector3 a, Vector3 b)
    {
        (a, b) = (Vector3.Normalize(a), Vector3.Normalize(b));
        float d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f) return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY)), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1 + d));
    }

    public Held Of(FrameBone[] pose) => new(M(pose[_markR]), M(pose[_markL]), pose);

    void World(FrameBone[] f)
    {
        for (int i = 0; i < _world.Length; i++) _world[i] = _arms.Parents[i] >= 0 ? M(f[i]) * _world[_arms.Parents[i]] : M(f[i]);
    }

    /// <summary>One picture of a clip. held: how the weapon is held in its own pose. fingers: the clip doesn't know the weapon, so they
    /// come from that pose too. reach: the left hand belongs on the weapon.</summary>
    public void Apply(FrameBone[] f, FrameBone[]? weapon, Held? held, bool fingers, bool reach)
    {
        if (_wpn < 0 || _markR < 0 || _handR < 0) return;
        Matrix4x4 right = M(f[_markR]), left = M(f[_markL]);
        if (held != null)
        {
            // made for this weapon after all, or for one that lies the same way: its own fingers are better
            bool same = (right.Translation - held.Right.Translation).Length() < 0.35f && MathF.Abs(Quaternion.Dot(Q(right), Q(held.Right))) > 0.998f;
            if (!same && fingers)
                for (int i = 0; i < f.Length; i++)
                    if (_arms.Bones[i].StartsWith("finger_") && (_arms.Bones[i].EndsWith("_R") || _gunLeft >= 0)) f[i] = held.Pose[i];
            (right, left) = (held.Right, held.Left);
            (f[_markR], f[_markL]) = (held.Pose[_markR], held.Pose[_markL]);
        }
        World(f);
        // the weapon: so that its marker is where the right hand is
        var wpn = Inv(right) * _world[_handR];
        Set(ref f[_wpn], wpn * Inv(_world[_pivot]));
        if (_gunLeft >= 0)
        {
            // a part of its own in the left hand (the lighter, the second pistol or dagger) goes with that hand
            if (weapon == null) return;
            var to = Matrix4x4.Identity;                    // the bone it hangs on, seen from the weapon
            for (int p = _gun.Parents[_gunLeft]; p >= 0; p = _gun.Parents[p]) to *= M(weapon[p]);
            var part = M(weapon[_gunLeft]) * to;
            Set(ref weapon[_gunLeft], part * Inv(left) * _world[_handL] * Inv(wpn) * Inv(to));
            return;
        }
        if (reach) Reach(f, left * wpn);
    }

    /// <summary>Some of the menu's clips begin with the weapon far away, where the camera doesn't see it yet: it is in the hand from the start.</summary>
    /// <param name="still">The weapon's own bones at rest, or null.</param>
    public void Catch(FrameBone[][] clip, FrameBone[][] weapon, Held held, FrameBone[]? still)
    {
        // the bone the weapon itself hangs on
        int body = new[] { "weapon_hand_r", "weapon_offset", "weapon" }.Select(b => Array.IndexOf(_gun.Bones, b)).FirstOrDefault(b => b >= 0, 0);
        for (int i = 0; i < clip.Length && i < weapon.Length; i++)
        {
            World(clip[i]);
            var m = M(weapon[i][body]);
            for (int p = _gun.Parents[body]; p >= 0; p = _gun.Parents[p]) m *= M(weapon[i][p]);
            var at = (m * _world[_wpn]).Translation;
            if (Math.Min((at - _world[_handR].Translation).Length(), (at - _world[_handL].Translation).Length()) < 40) continue;
            if (still != null) weapon[i] = (FrameBone[])still.Clone();
            Apply(clip[i], weapon[i], held, true, false);
        }
    }

    /// <summary>A part for the left hand that is nowhere near it in a clip of the weapon's own: the game doesn't show it there.</summary>
    public void HideLost(FrameBone[][] clip, FrameBone[][] weapon)
    {
        if (_gunLeft < 0 || weapon.Length == 0) return;
        for (int i = 0; i < clip.Length; i++)
        {
            World(clip[i]);
            var w = weapon[Math.Min(i, weapon.Length - 1)];
            var at = M(w[_gunLeft]);
            for (int p = _gun.Parents[_gunLeft]; p >= 0; p = _gun.Parents[p]) at *= M(w[p]);
            if (((at * _world[_wpn]).Translation - _world[_handL].Translation).Length() < 12) return;
        }
        foreach (var w in weapon) w[_gunLeft] = new FrameBone { Position = w[_gunLeft].Position, Angle = w[_gunLeft].Angle, Scale = 0 };
    }

    /// <summary>Upper and lower arm turned so that the left hand is at a place; the elbow stays on its side.</summary>
    void Reach(FrameBone[] f, in Matrix4x4 target)
    {
        Vector3 a = _world[_upper].Translation, b = _world[_lower].Translation, c = _world[_handL].Translation, t = target.Translation;
        float one = (b - a).Length(), two = (c - b).Length(), far = (t - a).Length();
        if (one < 1e-3f || two < 1e-3f || far < 1e-3f) return;
        var way = (t - a) / far;
        far = Math.Clamp(far, MathF.Abs(one - two) + 0.01f, one + two - 0.01f);
        var swing = Between(c - a, way);
        var elbow = Vector3.Transform(b - a, swing);
        var side = elbow - way * Vector3.Dot(elbow, way);
        if (side.LengthSquared() < 1e-8f) return;
        float x = (one * one + far * far - two * two) / (2 * far), y = MathF.Sqrt(Math.Max(0, one * one - x * x));
        var bend = way * x + Vector3.Normalize(side) * y;
        var hand = way * far;
        var upper = Quaternion.Concatenate(Quaternion.Concatenate(Q(_world[_upper]), swing), Between(elbow, bend));
        var fore = Vector3.Transform(c - b, swing);
        var lower = Quaternion.Concatenate(Quaternion.Concatenate(Q(_world[_lower]), swing), Between(fore, hand - bend));
        Matrix4x4 u = At(upper, a), l = At(lower, a + bend), h = At(Q(target), a + hand);
        Set(ref f[_upper], u * Inv(_world[_shoulder]));
        Set(ref f[_lower], l * Inv(u));
        Set(ref f[_handL], h * Inv(l));
    }

    /// <summary>Both arms straight out to the sides: the T-Pose. (The models rest with their arms halfway down.)</summary>
    public void Spread(FrameBone[] f)
    {
        foreach (var (side, way) in new[] { ("_L", Vector3.UnitY), ("_R", -Vector3.UnitY) })
        {
            var chain = new[] { "arm_upper", "arm_lower", "hand", "finger_middle_0" }.Select(b => Array.IndexOf(_arms.Bones, b + side)).ToArray();
            if (chain.Any(i => i < 0)) continue;
            for (int k = 0; k < 3; k++)
            {
                World(f);
                var m = _world[chain[k]];
                var turned = At(Quaternion.Concatenate(Q(m), Between(_world[chain[k + 1]].Translation - m.Translation, way)), m.Translation);
                Set(ref f[chain[k]], turned * Inv(_world[_arms.Parents[chain[k]]]));
            }
        }
    }

    static readonly Dictionary<string, float> Blinded = new()
    {
        ["spine_0"] = 0.1f, ["spine_1"] = 0.25f, ["spine_2"] = 0.7f, ["spine_3"] = 0.9f, ["neck_0"] = 1, ["head_0"] = 1, ["clavicle_L"] = 1, ["arm_upper_L"] = 1, ["clavicle_R"] = 0.2f,
    };

    /// <summary>The game's mask "Flashed": how much of the blinded pose each bone takes over; bones without a number do as the one above them.</summary>
    public void Blind(FrameBone[] f, FrameBone[] flashed)
    {
        Span<float> w = stackalloc float[f.Length];
        for (int i = 0; i < f.Length; i++)
        {
            w[i] = Blinded.TryGetValue(_arms.Bones[i], out var own) ? own : _arms.Parents[i] >= 0 ? w[_arms.Parents[i]] : 0;
            if (w[i] > 0) f[i] = new FrameBone { Position = Vector3.Lerp(f[i].Position, flashed[i].Position, w[i]), Angle = Quaternion.Normalize(Quaternion.Slerp(f[i].Angle, flashed[i].Angle, w[i])), Scale = f[i].Scale };
        }
    }
}
