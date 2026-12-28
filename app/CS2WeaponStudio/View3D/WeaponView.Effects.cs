using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>Firing in first person: the flash at the muzzle, its smoke, the casing that flies out and the tracer.</summary>
public sealed partial class WeaponView
{
    EffectStage? _stage;
    SceneData? _stageIn;
    bool _effectsOn = true;

    public bool EffectsOn { get => _effectsOn; set { _effectsOn = value; if (value) CatchUp(); else _stage?.Clear(); Wake(); } }
    public EffectStage? TestStage => _stage;

    Vector3 _seen;                      // from where a whole agent is looked at
    Vector3 HandEye => Whole ? _seen : new(-Eye.Y, Eye.X, -Eye.Z);
    float EffectScale => Whole ? 1 : Fire.ScaleFor(Eye.Fov);

    bool Staged(out Viewmodel vm, out DrawData gun)
    {
        var s = _renderer?.Current;
        (vm, gun) = (s?.Viewmodel!, s?.Draws.FirstOrDefault(d => d.Group == DrawGroup.Weapon)!);
        if (s?.Effects is not { } set || vm == null || gun == null) { (_stage, _stageIn) = (null, null); return false; }
        if (_stageIn != s) (_stage, _stageIn) = (new EffectStage(set), s);
        return true;
    }

    void StepEffects(float seconds)
    {
        if (!Staged(out var vm, out var gun) || !_effectsOn || !vm.Playing || _stage is not { } stage) return;
        if (!stage.Busy && vm.Happened.Count == 0) return;
        var v = new FrameView();
        vm.Pose(ref v);
        float scale = EffectScale;
        stage.Move(seconds * vm.Speed, vm, gun, HandEye, scale);
        foreach (var c in vm.Happened) stage.Happen(c, vm, gun, HandEye, scale);
    }

    /// <summary>After a jump to another moment: what was set off shortly before it is in the air there.</summary>
    void CatchUp()
    {
        if (!Staged(out var vm, out var gun) || _stage is not { } stage) return;
        if (_effectsOn) stage.CatchUp(vm, gun, HandEye, EffectScale);
        else stage.Clear();
    }
}
