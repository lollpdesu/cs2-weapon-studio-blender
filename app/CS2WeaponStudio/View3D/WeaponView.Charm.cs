using System.Numerics;
using Avalonia;
using Avalonia.Threading;

namespace CS2WeaponStudio.View3D;

/// <summary>The charm, the StatTrak counter, the name tag and the weather of the view.</summary>
public sealed partial class WeaponView
{
    /// <summary>The charm's code as a selected thing (stickers have the code of their tile).</summary>
    public const int CharmCode = -1;

    ViewCharm? _charm;
    string _charmLoading = "";
    CharmData? _charmShown;                         // the one the swing below belongs to
    CharmSwing? _swing;
    SceneData? _swingScene;
    readonly Matrix4x4[] _charmBones = [Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity];
    Vector3 _charmUp = Vector3.UnitZ;
    (SceneData? Scene, CharmData? Charm, Vector3 At) _settledFor;
    (Vector3 Point, string Bone, Vector3 Out) _hang = (default, "", Vector3.UnitY);
    Avalonia.Vector _charmGrab;
    bool _extras;
    string _tagText = "";

    public float Wet { get; set; }
    public float Frost { get; set; }
    public bool StatTrak { get; set; }
    public bool NameTag { get; set; }
    internal int TestTools => _scene?.Draws.Count(d => d.Group is DrawGroup.Tool or DrawGroup.WireBlue or DrawGroup.WireYellow) ?? 0;
    /// <summary>The agent wears the defuse kit.</summary>
    public bool Kit { get; set; }
    /// <summary>The colours of the wires of the multimeter in the agent's hand.</summary>
    public int Wires { get; set; }
    public int Kills { get; set; }
    /// <summary>How many digits of its code stand on the bomb's display; a clip that types them has its own say.</summary>
    public int BombCode { get; set; }
    /// <summary>The text on the name tag.</summary>
    public string TagText
    {
        get => _tagText;
        set { if (_tagText == value) return; _tagText = value; DrawTag(); }
    }

    /// <summary>The charm was moved: the point it hangs from now, and whether the drag ended.</summary>
    public event Action<double, double, double, bool>? CharmMoved;
    public ViewCharm? Charm => _charm;
    /// <summary>Where the charm hangs, on the weapon's model.</summary>
    public Vector3 CharmPoint => _charm is { AtDefault: false } c ? new((float)c.X, (float)c.Y, (float)c.Z) : _scene?.Charms.Point ?? default;

    /// <summary>What every picture needs once: the raindrops, the frost and the name tag's text.</summary>
    void LoadExtras()
    {
        if (_extras || _loader is not { } loader || _formats == null) return;
        _extras = true;
        DrawTag();
        _ = Worker.Run(() =>
        {
            try { if (loader.WeatherTextures() is ({ } drops, { } frost)) _todo.Enqueue(r => r.SetWeather(drops, frost)); }
            catch (Exception e) when (e is not OutOfMemoryException) { Say("Wet and frost can't be shown: " + e.Message); }
        });
    }

    void DrawTag()
    {
        if (!_extras) return;
        var text = _tagText;
        _ = Worker.Run(() =>
        {
            try { var t = TextDraw.NameTag(text); _todo.Enqueue(r => { if (_tagText == text) r.SetTag(t); }); }
            catch (Exception e) when (e is not OutOfMemoryException) { Say("The name can't be drawn: " + e.Message); }
        });
        Wake();
    }

    public void SetCharm(ViewCharm? c)
    {
        _charm = c;
        if (c == null && _selected == CharmCode) Selected = 0;
        if (_loader is not { } loader || _formats == null || _renderer is not { } card) return;
        var key = c?.Key ?? "";
        if (key == _charmLoading) return;
        _charmLoading = key;
        if (c == null) { _todo.Enqueue(r => r.SetCharm(null)); Wake(); return; }
        Interlocked.Increment(ref _pendingStickers);
        card.BeginReading();
        _ = Worker.Run(() =>
        {
            bool sent = false;
            try
            {
                var d = loader.Charm(c);
                sent = true;
                _todo.Enqueue(r => { if (_charmLoading == key && r == card) r.SetCharm(d); card.EndReading(); });
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Say($"The charm can't be shown: {e.Message}"); }
            finally { Interlocked.Decrement(ref _pendingStickers); if (!sent) card.EndReading(); }
        });
    }

    // ------------------------------------------------------------------ hanging and swinging

    /// <summary>The surface under the charm faces forwards or backwards: there it is moved across the gun instead of along it.</summary>
    public bool CharmAcross => MathF.Abs(_hang.Out.X) > 0.7f;
    /// <summary>Where the surface under the charm faces, on the weapon's model, and the part of the weapon it is on.</summary>
    public Vector3 CharmFacing => _hang.Out;
    public string CharmBone => _hang.Bone;

    /// <summary>The place the charm hangs from on the resting weapon, its mount on the surface, the part of the gun it moves with and where
    /// the surface faces.</summary>
    (Vector3 Point, string Bone, Vector3 Out) Hang(SceneData s, CharmData d)
    {
        var at = _charm is { AtDefault: false } c ? new Vector3((float)c.X, (float)c.Y, (float)c.Z) : s.Charms.Point;
        if (_settledFor == (s, d, at)) return _hang;
        _settledFor = (s, d, at);
        return _hang = Settle(s, d, at, _charm is { AtDefault: false });
    }

    static (Vector3 Point, string Bone, Vector3 Out) Settle(SceneData s, CharmData d, Vector3 at, bool own)
    {
        var (bone, facing) = own ? s.Charms.Nearest(at) is var n ? (n.Bone, n.Out) : default : (s.Charms.Bone, s.Charms.Out);
        if (s.Draws.FirstOrDefault(x => x.Group == DrawGroup.Weapon) is { } gun) at -= facing * Gap(gun, at, facing, d.MountBack, d.MountRadius, own ? 0.157f : 0.472f);
        return (at, bone, facing);
    }

    /// <summary>How far the mount floats beside the gun, or 0: some of the game's points lie off the surface (charms.py in the
    /// add-on). Measured straight in over the mount's disc: its middle touches, and no part of it sinks in by more than a millimetre.</summary>
    internal static float Gap(DrawData gun, Vector3 point, Vector3 facing, float back, float radius, float most)
    {
        var (ax, ay, az) = CharmArea.Axes(facing);
        const float Inch = 0.0254f;
        Span<Vector2> at = stackalloc Vector2[13];
        Span<float> far = stackalloc float[13];
        int n = 0;
        for (int i = -2; i <= 2; i++)
            for (int j = -2; j <= 2; j++)
                if (i * i + j * j <= 4) { at[n] = new(i * radius / 2, j * radius / 2); far[n++] = 1 / Inch; }
        float top = 0.02f / Inch, low = top - 0.05f / Inch;
        var (vs, ix) = (gun.Mesh.Vertices, gun.Mesh.Indices);
        for (int t = 0; t < ix.Length; t += 3)
        {
            // in the mount's axes: X along the surface, Y out of it
            var (p, q0, r) = (vs[ix[t]].Pos - point, vs[ix[t + 1]].Pos - point, vs[ix[t + 2]].Pos - point);
            float x0 = Vector3.Dot(p, ax), x1 = Vector3.Dot(q0, ax), x2 = Vector3.Dot(r, ax);
            if (Math.Max(x0, Math.Max(x1, x2)) < -radius || Math.Min(x0, Math.Min(x1, x2)) > radius) continue;
            var (a, b, c) = (new Vector3(x0, Vector3.Dot(p, ay), Vector3.Dot(p, az)), new Vector3(x1, Vector3.Dot(q0, ay), Vector3.Dot(q0, az)), new Vector3(x2, Vector3.Dot(r, ay), Vector3.Dot(r, az)));
            if (Math.Max(a.Z, Math.Max(b.Z, c.Z)) < -radius || Math.Min(a.Z, Math.Min(b.Z, c.Z)) > radius) continue;
            var (e1, e2) = (new Vector2(b.X - a.X, b.Z - a.Z), new Vector2(c.X - a.X, c.Z - a.Z));
            float det = e1.X * e2.Y - e2.X * e1.Y;
            if (MathF.Abs(det) < 1e-9f) continue;
            for (int i = 0; i < n; i++)
            {
                var q = at[i] - new Vector2(a.X, a.Z);
                float u = (q.X * e2.Y - e2.X * q.Y) / det, w = (e1.X * q.Y - q.X * e1.Y) / det;
                if (u < 0 || w < 0 || u + w > 1) continue;
                float y = a.Y + (b.Y - a.Y) * u + (c.Y - a.Y) * w;
                if (y <= top && y >= low) far[i] = Math.Min(far[i], -y);
            }
        }
        far.Sort();
        float gap = Math.Min(far[n / 2], far[0] + 0.001f / Inch) - back;
        return gap > 0.0003f / Inch && gap <= most ? gap : 0;
    }

    // ------------------------------------------------------------------ the answer in the 8 Ball

    readonly ShakeSense _shake = new();
    float _answer = 0.5f;                           // from 0 to 3, see CharmLook.Answer
    (float Yaw, float Pitch, Vector3 At) _before;
    bool HasAnswers => _charmShown?.Draw.Materials.Any(m => m.Charm is { Shown: not null }) == true;
    /// <summary>Which answer the 8 Ball gives: 0 MID, 1 B, 2 A.</summary>
    public int Answer
    {
        get => (int)_answer;
        set
        {
            if (value == (int)_answer) return;
            _answer = Math.Clamp(value, 0, 2) + 0.5f;
            _shake.Rest();
            Wake();
        }
    }
    /// <summary>It was shaken and has made up its mind.</summary>
    public event Action<int>? Answered;

    void StepAnswer(float seconds)
    {
        var now = (_toYaw, _toPitch, At: CharmPoint);
        var was = _before;
        _before = now;
        if (!HasAnswers) return;
        // the view that is turned to and fro, or the charm itself that is pulled along the gun: 0.2 inches count as a degree
        const float turn = 180 / MathF.PI, pull = 5;
        var moved = _drag == Drag.Charm ? now.At - was.At : default;
        if (!_shake.Feel((now._toYaw - was.Yaw) * turn + (moved.X + moved.Y) * pull, (now._toPitch - was.Pitch) * turn + moved.Z * pull, seconds)) return;
        _answer = Random.Shared.NextSingle() * 3;
        Answered?.Invoke((int)_answer);
    }
    public ShakeSense TestShake => _shake;
    internal bool TestAnswers => HasAnswers;
    /// <summary>Turns the view as a drag does, and lets the time of a picture pass.</summary>
    internal void TestTurn(float degrees, float seconds) { _toYaw += degrees * MathF.PI / 180; StepAnswer(seconds); }

    void StepCharm(float seconds)
    {
        StepAnswer(seconds);
        var d = _renderer?.Charm;
        var s = _renderer?.Current;
        if (d == null || s == null) { (_charmShown, _swing) = (null, null); return; }
        var (point, _, facing) = Hang(s, d);
        var gun = CharmArea.Frame(point, facing);
        if (s.Viewmodel is { } vm && s.Draws.FirstOrDefault(x => x.Group == DrawGroup.Weapon) is { } weapon)
        {
            var v = new FrameView();
            vm.Pose(ref v);
            gun *= vm.Moved(weapon, _hang.Bone);
        }
        // a single item turns on a turntable for its charm: turning the view swings it a little
        var world = s.Viewmodel == null ? gun * Matrix4x4.CreateTranslation(-Middle(s) - _pan) * Matrix4x4.CreateRotationZ(_yaw) : gun;
        if (d.Cloth == null) _swing = null;
        else if (_swing == null || _charmShown?.Model != d.Model || (_swingScene?.Viewmodel == null) != (s.Viewmodel == null))
        {
            // the side of a new gun and how the charm comes to rest there take some milliseconds: worked out beside the pictures, the
            // charm is there one or two of them later
            if (_hung is not { } h || h.For != (d, s))
            {
                var made = new Hung((d, s));
                _hung = made;
                _ = Worker.Run(() =>
                {
                    var w = new CharmSwing(d.Cloth);
                    w.RestOn(s.Side?.Map(point, facing), point);
                    w.Reset(world);
                    made.Swing = w;
                });
                h = made;
            }
            if (h.Swing is not { } ready) { (_charmShown, _swing) = (null, null); return; }
            (_swing, _hung) = (ready, null);
        }
        (_charmShown, _swingScene) = (d, s);            // another pattern of the same charm goes on swinging
        if (_swing is not { } w) { for (int i = 0; i < _charmBones.Length; i++) _charmBones[i] = gun; return; }
        w.RestOn(s.Side?.Map(point, facing, false), point);
        w.Move(world, seconds);
        for (int i = 0; i < _charmBones.Length; i++) _charmBones[i] = w.Bones[i] * gun;
        _charmUp = Vector3.Normalize(Vector3.TransformNormal(w.SurfaceUp, gun));
    }

    /// <summary>A charm that is being hung up.</summary>
    sealed class Hung((CharmData, SceneData) what)
    {
        public readonly (CharmData, SceneData) For = what;
        public volatile CharmSwing? Swing;
    }
    Hung? _hung;

    bool Swinging => _swing is { Speed: > 0.15f } || HasAnswers && _shake.Since < 3.2f || _slosh is { Speed: > 0.02f } || _rag is { Speed: > 0.3f };

    LiquidSwing? _slosh;
    RagSwing? _rag;
    Fire? _fire;
    SceneData? _sloshIn, _fireIn;
    Vector3 _liquidUp = Vector3.UnitZ;

    /// <summary>The molotov's liquid and the cloth in its neck stay behind when the bottle moves, and in first person the cloth burns.</summary>
    void StepLiquid(float seconds)
    {
        var s = _renderer?.Current;
        if (s?.Draws.FirstOrDefault(x => x.Group == DrawGroup.Weapon && x.Materials.Any(m => m.Charm is { Liquid: true })) is not { } bottle)
        {
            (_slosh, _rag, _sloshIn, _liquidUp) = (null, null, null, Vector3.UnitZ);
            (_fire, _fireIn) = (null, null);
            return;
        }
        if (_slosh == null || (_sloshIn?.Viewmodel == null) != (s.Viewmodel == null)) (_slosh, _rag) = (new LiquidSwing(), new RagSwing());
        _sloshIn = s;
        if (s.Viewmodel is { } vm)
        {
            var v = new FrameView();
            vm.Pose(ref v);
            var held = vm.Moved(bottle, "molotov");
            _slosh.Move(Vector3.Transform(LiquidSwing.Hung, held), seconds);
            _liquidUp = _slosh.Up;
            _rag!.Move(held, seconds);
            if (_fireIn != s) (_fire, _fireIn) = (s.Fire is { } f ? new Fire(f.Flames, f.Blue) : null, s);
            if (_fire != null) _fire.Scale = Fire.ScaleFor(Eye.Fov);
            _fire?.Move(Vector3.Transform(RagSwing.Tip, _rag.Turn * held), vm.Value("fire") ?? -1, seconds);
        }
        else
        {
            // a single bottle turns on a turntable, a hand's width beside its middle: so turning the view and pulling it along move it
            var turned = Matrix4x4.CreateRotationZ(_yaw);
            var at = Vector3.Transform(LiquidSwing.Hung - Middle(s) - _pan + new Vector3(0, 7, 0), turned) + new Vector3(0, 0, _pitch * 7);
            _slosh.Move(at, seconds);
            _liquidUp = Vector3.TransformNormal(_slosh.Up, Matrix4x4.CreateRotationZ(-_yaw));
            _rag!.Move(Matrix4x4.CreateTranslation(new Vector3(0, 7, 0) - Middle(s) - _pan) * turned * Matrix4x4.CreateTranslation(0, 0, _pitch * 7), seconds);
            (_fire, _fireIn) = (null, null);
        }
    }

    void CharmFrame(ref FrameView v)
    {
        v.Wet = Wet;
        v.Frost = Frost;
        v.Seconds = (float)(_clock.Elapsed.TotalSeconds % 1000);
        v.StatTrak = StatTrak;
        v.NameTag = NameTag;
        v.Kit = Kit;
        v.Wires = Wires;
        v.Kills = Kills;
        v.CharmBones = _renderer?.Charm != null && _charmShown != null ? _charmBones : null;
        v.CharmUp = _charmUp;
        v.CharmShake = new(_shake.Since, _answer);
        v.LiquidUp = _liquidUp;
        v.Rag = _rag?.Turn;
        v.Fire = _fire;
        v.Effects = _stage;
        v.WorldScale = EffectScale;
        v.HandEye = HandEye;
        v.BombRow = _scene?.Viewmodel?.Value("c4_digits") is { } row ? MathF.Round(row) : BombCode > 0 ? BombCode + 1 : 0;
        v.BombLight = _scene?.Viewmodel?.Value("c4_light") ?? 0;
    }

    // ------------------------------------------------------------------ the mouse

    (Vector3 From, Vector3 Dir)? RayAt(Point p)
    {
        if (_scene == null || Bounds.Width < 1) return null;
        var v = Frame(_scene, (float)(Bounds.Width / Bounds.Height));
        if (!Matrix4x4.Invert(v.View * v.Projection, out var inv)) return null;
        var at = new Vector2((float)(p.X / Bounds.Width * 2 - 1), (float)(1 - p.Y / Bounds.Height * 2));
        var a = Vector4.Transform(new Vector4(at, -1, 1), inv);
        var b = Vector4.Transform(new Vector4(at, 1, 1), inv);
        var o = new Vector3(a.X, a.Y, a.Z) / a.W;
        return (o, Vector3.Normalize(new Vector3(b.X, b.Y, b.Z) / b.W - o));
    }

    /// <summary>How far away the charm is under the pointer, or null.</summary>
    float? CharmAt(Point p)
    {
        if (_charm == null || _charmShown is not { } d || RayAt(p) is not var (o, dir)) return null;
        var mesh = d.Draw.Mesh;
        float best = float.MaxValue;
        Span<Vector3> os = stackalloc Vector3[4], ds = stackalloc Vector3[4];
        for (int i = 0; i < 4; i++)
        {
            if (!Matrix4x4.Invert(_charmBones[i], out var back)) return null;
            (os[i], ds[i]) = (Vector3.Transform(o, back), Vector3.TransformNormal(dir, back));
        }
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            ref var v0 = ref mesh.Vertices[mesh.Indices[t]];
            int bone = (int)(v0.Bones & 255), b = bone < d.Draw.PoseBones.Length ? d.Draw.PoseBones[bone] : 0;
            var e1 = mesh.Vertices[mesh.Indices[t + 1]].Pos - v0.Pos;
            var e2 = mesh.Vertices[mesh.Indices[t + 2]].Pos - v0.Pos;
            var pv = Vector3.Cross(ds[b], e2);
            float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-12f) continue;
            var tv = os[b] - v0.Pos;
            float u = Vector3.Dot(tv, pv) / det;
            if (u < 0 || u > 1) continue;
            var qv = Vector3.Cross(tv, e1);
            float w = Vector3.Dot(ds[b], qv) / det;
            if (w < 0 || u + w > 1) continue;
            float far = Vector3.Dot(e2, qv) / det;
            if (far > 0 && far < best) best = far;
        }
        return best < float.MaxValue ? best : null;
    }

    /// <summary>How the weapon's part on a bone has moved from the resting model.</summary>
    Matrix4x4 PartAt(SceneData s, string bone) =>
        s.Viewmodel is { } vm && s.Draws.FirstOrDefault(x => x.Group == DrawGroup.Weapon) is { } gun ? vm.Moved(gun, bone) : Matrix4x4.Identity;

    /// <summary>Where a point of the resting weapon is on the screen.</summary>
    public Point? OnScreen(Vector3 point, string bone)
    {
        if (_scene is not { } s) return null;
        var v = Frame(s, (float)(Bounds.Width / Bounds.Height));
        var c = Vector4.Transform(Vector4.Transform(new Vector4(point, 1), PartAt(s, bone)), v.View * v.Projection);
        return c.W > 1e-3f ? new Point((c.X / c.W + 1) / 2 * Bounds.Width, (1 - c.Y / c.W) / 2 * Bounds.Height) : null;
    }

    /// <summary>From the pointer to the place the charm hangs from, on the screen: the charm stays in the hand where it was taken.</summary>
    Avalonia.Vector GrabCharm(Point p) => OnScreen(CharmPoint, _hang.Bone) is { } at ? at - p : default;

    /// <summary>Pulls the charm over the gun, to the place the line of sight meets: on every side that can be seen.</summary>
    void DragCharm(Point p)
    {
        if (_scene is not { } s || RayAt(p + _charmGrab) is not var (o, dir)) return;
        var to = s.Charms.Toward(bone => Matrix4x4.Invert(PartAt(s, bone), out var back) ? (Vector3.Transform(o, back), Vector3.Normalize(Vector3.TransformNormal(dir, back))) : null);
        if (to is { } at) MoveCharm(at.Point, false);
    }

    void MoveCharm(Vector3 to, bool final)
    {
        if (_charm is not { } c || _scene is not { } s || s.Charms.Areas.Count == 0) return;
        var p = s.Charms.Nearest(to).Point;
        _charm = c with { X = Math.Round(p.X, 4), Y = Math.Round(p.Y, 4), Z = Math.Round(p.Z, 4) };
        Wake();
        CharmMoved?.Invoke(_charm.X, _charm.Y, _charm.Z, final);
    }

    /// <summary>Hangs the charm at the allowed place next to this one (inches on the weapon's model): along the gun, or across it where the
    /// surface faces backwards, and its height.</summary>
    public void PlaceCharm(double x, double z) => MoveCharm(CharmAcross ? new(CharmPoint.X, (float)x, (float)z) : new((float)x, CharmPoint.Y, (float)z), true);

    /// <summary>Moves it over its surface, to the right and down as it is seen from in front of it.</summary>
    void NudgeCharm(double right, double down)
    {
        var (x, _, z) = CharmArea.Axes(_hang.Out);
        MoveCharm(CharmPoint - x * (float)right - z * (float)down, true);
    }

    /// <summary>For the self-test: a charm hanging still on a scene.</summary>
    public static (Matrix4x4[] Bones, Vector3 Up, string Told) TestHang(SceneData s, CharmData d, ViewCharm c, bool posed)
    {
        var at = c.AtDefault ? s.Charms.Point : new Vector3((float)c.X, (float)c.Y, (float)c.Z);
        var gun = s.Draws.First(x => x.Group == DrawGroup.Weapon);
        var (to, bone, facing) = Settle(s, d, at, !c.AtDefault);
        float gap = (to - at).Length();
        var hang = CharmArea.Frame(to, facing);
        if (posed && s.Viewmodel is { } vm) hang *= vm.Moved(gun, bone);
        if (d.Cloth == null) return ([hang, hang, hang, hang], Vector3.UnitZ, "no cloth");
        var w = new CharmSwing(d.Cloth);
        w.RestOn(s.Side?.Map(to, facing), to);
        w.Reset(hang);
        return (w.Bones.Select(b => b * hang).ToArray(), Vector3.Normalize(Vector3.TransformNormal(w.SurfaceUp, hang)), $"hangs at {to} on {bone}, facing {facing}, moved in by {gap:0.000}; areas {s.Charms.Areas.Count}");
    }

    /// <summary>For the self-test: lets the charm swing on without a screen.</summary>
    public Vector3 TestLiquidUp => _liquidUp;
    public void TestSwing(double seconds) { for (double t = 0; t < seconds; t += 1 / 60.0) StepCharm(1 / 60f); }
    public CharmSwing? TestCharm => _swing;
    public bool TestLiquid => _charmShown?.Draw.Materials.Any(m => m.Charm is { Liquid: true }) == true;
    /// <summary>A place of the view where the charm is under the pointer.</summary>
    public Point? TestCharmAt()
    {
        if (_scene == null || _charmShown == null) return null;
        var v = Frame(_scene, (float)(Bounds.Width / Bounds.Height));
        var c = Vector4.Transform(Vector4.Transform(new Vector4(0, 0.2f, -1.2f, 1), _charmBones[2]), v.View * v.Projection);
        var p = new Point((c.X / c.W + 1) / 2 * Bounds.Width, (1 - c.Y / c.W) / 2 * Bounds.Height);
        return CharmAt(p) != null ? p : null;
    }
}
