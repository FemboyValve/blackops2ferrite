using System.Numerics;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Original client WeaponFlash0056e560, PlayWeaponContinuousFireFx0042e810,
// CG_EjectWeaponBrass004897f0 and CG_PlayBoltedEffectRelative00509980.
internal sealed class T6WeaponFxEmitter(IT6WeaponDefs defs, T6FxRuntime runtime,
    Func<int, int, string, T6WeaponFxEmitter.CapturedBolt> captureBolt,
    Action<int, int> touchWeaponBones)
{
    internal readonly record struct Snapshot(uint OtherFlags, int Client, int ThirdPerson, int EntityType);
    // Capture the actual owner generation and resolved tag index before play.
    // Missing tags use source bone1ff, while an unavailable DObj is rejected.
    internal readonly record struct CapturedBolt(bool Available, int Bone, int TemporalBit, object Owner);
    internal readonly record struct Selection(uint Effect, int DObj, string Tag, Vector3 Offset, Vector3 Rotation);

    internal static Selection Select(IT6WeaponDefs defs, T6PlayerWeaponFx.Request request, Snapshot snapshot)
    {
        if (request.Kind == T6PlayerWeaponFx.Kind.TouchWeaponBones)
            throw new InvalidOperationException("Touch is a DObj evaluation request, not an FX definition.");
        if (request.Kind == T6PlayerWeaponFx.Kind.Brass &&
            (snapshot.EntityType >= 0x15 || request.Weapon == 0 || (request.Weapon & 0xff) == 0))
            return default;
        if (request.Kind == T6PlayerWeaponFx.Kind.Brass && (request.Weapon & 0xff) >= defs.LastParsedWeaponIndex + 1)
            throw new T6WeaponTrap(0x004897f0, "CG_EjectWeaponBrass: ent->weapon >= BG_GetNumWeapons()");
        var definition = defs.Def(request.Weapon);
        switch (request.Kind)
        {
            case T6PlayerWeaponFx.Kind.Flash:
                return new(T6WeaponEffectSelection.Flash(defs, request.Weapon, request.ViewModel),
                    request.Entity, request.Tag,
                    request.ViewModel ? definition.vViewFlashOffset : definition.vWorldFlashOffset, Vector3.Zero);
            case T6PlayerWeaponFx.Kind.Cooldown:
                return new(definition.barrelCooldownEffect, request.Entity, request.Tag,
                    definition.vViewFlashOffset, Vector3.Zero);
            case T6PlayerWeaponFx.Kind.Brass:
                // The source chooses this from the captured snapshot, not from
                // CG_AddPlayerWeaponFx's bViewModel argument.
                bool view = (snapshot.OtherFlags & 6) != 0 && request.Entity == snapshot.Client && snapshot.ThirdPerson != 1;
                // Source evaluates this dual query but keeps the original def.
                if (request.Left) _ = T6BgWeapons.GetDualWieldWeapon(defs, request.Weapon);
                bool last = request.LastShot && definition.viewLastShotEjectEffect != 0 && definition.worldLastShotEjectEffect != 0;
                return new(view
                    ? last ? definition.viewLastShotEjectEffect : definition.viewShellEjectEffect
                    : last ? definition.worldLastShotEjectEffect : definition.worldShellEjectEffect,
                    view ? request.LocalClient + 0x700 : request.Entity, request.Tag,
                    view ? definition.vViewShellEjectOffset : definition.vWorldShellEjectOffset,
                    view ? definition.vViewShellEjectRotation : definition.vWorldShellEjectRotation);
            default: throw new ArgumentOutOfRangeException(nameof(request));
        }
    }

    internal int Emit(T6PlayerWeaponFx.Request request, Snapshot snapshot, int time)
    {
        if (request.Kind == T6PlayerWeaponFx.Kind.TouchWeaponBones)
        {
            touchWeaponBones(request.LocalClient, request.Entity);
            return 0;
        }
        Selection selected = Select(defs, request, snapshot);
        if (selected.Effect == 0) return 0; // Authored NULL is an ordinary no-op.
        CapturedBolt owner = captureBolt(request.LocalClient, selected.DObj, selected.Tag);
        if (!owner.Available)
            throw new InvalidOperationException("Weapon FX requires the captured evaluated DObj owner.");
        var binding = new T6FxBoltLifecycle.Binding(new(selected.DObj, owner.Bone, 0x3ff),
            T6WeaponBoltPose.OffsetFrame(selected.Offset, selected.Rotation), owner.TemporalBit, owner.Owner);
        // PlayBolted composes the real pose, applies update/root policy, and
        // performs the source transient caller-reference release exactly once.
        return runtime.PlayBolted(selected.Effect, time, binding);
    }
}
