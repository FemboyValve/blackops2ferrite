using System.Buffers.Binary;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-script-fx-lifecycle")]
    static void CheckClientScriptFxLifecycle(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, flash);
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        var pool = new T6ClientFakeEntities();
        var owner = new T6ClientScriptFx(pool, ordinal => ordinal == 1 ? flash : 0, () => 50);
        int admitted = 0;
        owner.Bind(runtime, header => { rig.Check(header == flash, "script FX preflights the captured definition"); ++admitted; },
            (_, _) => throw new InvalidOperationException("Fixture does not provide an evaluated DObj"));
        int entity = owner.Spawn(owner.Definition(1), Frame.Identity);
        rig.Check(entity == 1024 && pool.Count == 1 && runtime.ActiveEffects == 0,
            "spawnfx admits a distinct cgame entity and does not emit before triggerfx");
        rig.Check(BinaryPrimitives.ReadUInt16LittleEndian(pool.FindEntity(entity)!.Image.AsSpan(GL.entityState_s.eType)) == 8,
            "spawnfx owns ET_FX, not server entity or ET_LOOP_FX");
        rig.Check(owner.Trigger(entity, 50), "triggerfx admits its actual fake entity");
        rig.Check(!owner.HasPendingTriggers(49) && owner.HasPendingTriggers(50),
            "empty or future-only CSC owner cannot force view capture");
        owner.Frame(49); rig.Check(runtime.ActiveEffects == 0, "future trigger retains its source begin time");
        owner.Frame(50); rig.Check(runtime.ActiveEffects == 1 && admitted != 0, "trigger creates real authored runtime effect");
        pool.Delete(0); owner.Frame(51);
        rig.Check(runtime.ActiveEffects == 0, "fake entity retirement releases the actual effect owner");
        int handle = owner.Play(flash, Frame.Identity, 50);
        rig.Check(owner.IsPlaying(handle) && runtime.Inspect(handle)!.Value.CallerReleased,
            "playfx returns a live runtime handle with retail caller release");
        owner.Delete(handle, false);
        rig.Check(runtime.Inspect(handle) is { } stopped && !stopped.Emitting,
            "stopfx stops emission while retaining live particles");
        owner.Delete(handle, true);
        rig.Check(!owner.IsPlaying(handle), "deletefx kills elements and retires the real handle");
        owner.Spawn(flash, Frame.Identity); owner.Clear();
        rig.Check(pool.Count == 0, "CSC cleanup retires its own admitted fake entities");
        rig.Check(!owner.Trigger(entity, 52), "retired entity cannot trigger another incarnation");
        owner.Unbind();
        bool retiredRejected = false;
        try { owner.Play(flash, Frame.Identity, 52); }
        catch (InvalidOperationException) { retiredRejected = true; }
        rig.Check(retiredRejected, "retired scene cannot receive script FX allocations");
        owner.Bind(runtime, _ => {}, (_, _) => default);
        int rebound = owner.Play(flash, Frame.Identity, 52);
        rig.Check(owner.IsPlaying(rebound), "script FX owner can bind a replacement scene after retirement");
        int before = runtime.ActiveEffects;
        rig.Check(owner.PlayOnTag(flash, 40, "tag_origin") == 0 && runtime.ActiveEffects == before,
            "a DObj owner that cannot capture a bolt yields handle 0 and no effect, not an exception");
        owner.Delete(rebound, true); owner.Unbind();
        // A definition the FX scene has no owner for: no effect, handle 0, one report; never an exception.
        int reports = 0;
        owner.Blocked = _ => ++reports;
        owner.Bind(runtime, _ => throw new NotSupportedException("element needs its collision owner"), (_, _) => default);
        before = runtime.ActiveEffects;
        rig.Check(owner.Play(flash, Frame.Identity, 53) == 0 && owner.Play(flash, Frame.Identity, 54) == 0 &&
            owner.PlayOnTag(flash, 40, "tag_origin") == 0 && runtime.ActiveEffects == before && reports == 1,
            "an effect the scene cannot play is not started and is reported once");
        int refused = owner.Spawn(flash, Frame.Identity);
        owner.Trigger(refused, 55); owner.Frame(55);
        rig.Check(runtime.ActiveEffects == before && !owner.HasPendingTriggers(60), "a triggered effect the scene cannot play is dropped");
        owner.Unbind();
    }
}
