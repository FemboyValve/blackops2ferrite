using System.Numerics;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-fx-emitter")]
    static void CheckWeaponFxEmitter(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        uint attached = weapon | (1u << 8) | (2u << 14);
        var selectedDefs = new EffectSelectionDefs(game.WeaponDefs, weapon);
        var def = selectedDefs.Definition;
        def.vViewFlashOffset = new(1, 2, 3); def.vWorldFlashOffset = new(4, 5, 6);
        def.barrelCooldownEffect = 444;
        def.viewShellEjectEffect = 501; def.worldShellEjectEffect = 502;
        def.viewLastShotEjectEffect = 503; def.worldLastShotEjectEffect = 504;
        def.vViewShellEjectOffset = new(7, 8, 9); def.vWorldShellEjectOffset = new(10, 11, 12);
        def.vViewShellEjectRotation = new(13, 14, 15); def.vWorldShellEjectRotation = new(16, 17, 18);
        var request = new T6PlayerWeaponFx.Request(T6PlayerWeaponFx.Kind.Flash, 0, 0x700, attached, "tag_flash", true, false, false);
        var snapshot = new T6WeaponFxEmitter.Snapshot(2, 5, 0, 1);
        var selection = T6WeaponFxEmitter.Select(selectedDefs, request, snapshot);
        rig.Check(selection.Effect == 111 && selection.Offset == def.vViewFlashOffset && selection.Rotation == Vector3.Zero,
            "original client view flash selects real attachment override and identity offset axis");
        selection = T6WeaponFxEmitter.Select(selectedDefs, request with { ViewModel = false, Entity = 5, Tag = "tag_flash_alt" }, snapshot);
        rig.Check(selection.Effect == 222 && selection.Offset == def.vWorldFlashOffset && selection.Tag == "tag_flash_alt",
            "original world flash preserves caller tag and world attachment override");
        selection = T6WeaponFxEmitter.Select(selectedDefs, request with { Kind = T6PlayerWeaponFx.Kind.Cooldown }, snapshot);
        rig.Check(selection.Effect == 444 && selection.Offset == def.vViewFlashOffset && selection.Rotation == Vector3.Zero,
            "original cooldown uses barrel definition and view offset without attachment flash substitution");
        request = request with { Kind = T6PlayerWeaponFx.Kind.Brass, Entity = 5, Tag = "tag_brass", LastShot = true, ViewModel = false };
        selection = T6WeaponFxEmitter.Select(selectedDefs, request, snapshot);
        rig.Check(selection.Effect == 503 && selection.DObj == 0x700 && selection.Offset == def.vViewShellEjectOffset && selection.Rotation == def.vViewShellEjectRotation,
            "original brass uses spectator snapshot rather than request view flag and retains authored shell rotation");
        foreach (var world in new[] { snapshot with { OtherFlags = 0 }, snapshot with { Client = 6 }, snapshot with { ThirdPerson = 1 } })
        {
            selection = T6WeaponFxEmitter.Select(selectedDefs, request with { ViewModel = true }, world);
            rig.Check(selection.Effect == 504 && selection.DObj == 5 && selection.Offset == def.vWorldShellEjectOffset && selection.Rotation == def.vWorldShellEjectRotation,
                "original brass world admission uses captured spectator/client/third-person gates");
        }
        def.worldLastShotEjectEffect = 0;
        rig.Check(T6WeaponFxEmitter.Select(selectedDefs, request, snapshot).Effect == 501,
            "original last-shot both-assets admission falls back to ordinary view brass when world last-shot is NULL");
        rig.Check(T6WeaponFxEmitter.Select(selectedDefs, request, snapshot with { EntityType = 0x15 }).Effect == 0 &&
            T6WeaponFxEmitter.Select(selectedDefs, request with { Weapon = 0 }, snapshot).Effect == 0,
            "original non-player entity and zero weapon brass admission produces no effect");
        var bone = Matrix4x4.CreateRotationZ(MathF.PI / 2); bone.Translation = new(20, 30, 40);
        var composed = T6WeaponBoltPose.Compose(bone, new(1, 2, 3), new(0, 90, 0));
        rig.Check(Vector3.Distance(composed.Origin, new(18, 31, 43)) < 0.00001f &&
            Vector3.Distance(composed.Forward, new(-1, 0, 0)) < 0.00001f &&
            Vector3.Distance(composed.Right, new(0, -1, 0)) < 0.00001f,
            "original brass rotation composes authored local axes with an evaluated rotated bone and preserves translated offset");

        // Actual authored graph and owner, not fabricated particle definitions.
        uint flash = T6WeaponEffectSelection.Flash(game.WeaponDefs, weapon, true);
        var graph = T6FxGraph.Capture(game.Database.Memory, flash);
        var runtime = new T6FxRuntime(graph, () => 17, (input, _) => input.SpawnFrame.Origin);
        object owner = new(); bool available = true; int captured = 0, touched = 0;
        runtime.ResolveBolt = (binding, _) => new(available && ReferenceEquals(binding.OwnerIdentity, owner), 0, Frame.Identity);
        var emitter = new T6WeaponFxEmitter(game.WeaponDefs, runtime,
            (_, _, _) => { ++captured; return new(available, 0x1ff, 0, owner); }, (_, _) => ++touched);
        request = new(T6PlayerWeaponFx.Kind.Flash, 0, 0x700, weapon, "tag_flash", true, false, false);
        selectedDefs.First.viewFlashEffect = 0;
        var suppressed = new T6WeaponFxEmitter(selectedDefs, runtime, (_, _, _) => throw new InvalidOperationException("NULL must not capture a DObj"), (_, _) => { });
        rig.Check(suppressed.Emit(request with { Weapon = attached }, snapshot, 100) == 0,
            "authored selected NULL suppresses emission before resolving a pose or touching the runtime graph");
        int effect = emitter.Emit(request, snapshot, 100);
        rig.Check(effect != 0 && runtime.InspectReplay(effect) is { CallerReleased: true },
            "captured real muzzle graph spawns at valid missing-tag root and releases transient caller exactly once");
        runtime.Update(100); available = false; runtime.Update(101);
        rig.Check(runtime.Inspect(effect) is null || runtime.Inspect(effect) is { Detached: true, Emitting: false },
            "retired captured DObj stops or kills authored effect through actual bolt lifetime policy");
        emitter.Emit(request with { Kind = T6PlayerWeaponFx.Kind.TouchWeaponBones }, snapshot, 102);
        rig.Check(touched == 1, "source world touch dispatch reaches its actual evaluation owner");
        var pending = new T6PlayerWeaponFx.Pending { Flags = 4 };
        bool rejected = false;
        try
        {
            T6PlayerWeaponFx.Consume(new(0, 5, weapon, weapon, true, true, 0, 5, 0, new(6, 6, 0)),
                ref pending, new(), w => T6PlayerWeaponFx.ReadDefinition(game.WeaponDefs, w), r => emitter.Emit(r, snapshot, 103));
        }
        catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected && pending.Flags == 4 && captured == 2,
            "unavailable actual FX owner rejects emission without consuming source pending flags");
        runtime.Clear();
    }
}
