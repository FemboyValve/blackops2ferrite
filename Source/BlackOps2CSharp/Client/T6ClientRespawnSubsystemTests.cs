using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientRespawnSubsystemTests
{
    [HudSuite("client-respawn-subsystems")]
    static void Subsystems(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        var savedCg = engine.cgArray;
        var cg = new LuiCodCgame { clientNum = 0, time = 1234, respawnTeam = 1 };
        cg.nextSnap = new(); cg.clientinfo[0].team = 2;
        engine.cgArray = cg;
        var world = new T6ClientScriptWorld(rig.Game, engine, () => {}, () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        // Match GscVmCommand's isolated bytecode fixture address-space owner.
        // Mounted map zones and their allocation ranges remain untouched.
        using var waiterDatabase = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        var previousScriptMemory = instance.scriptMemory;
        instance.scriptMemory = new GscScriptMemory(waiterDatabase, null);
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.ClientFields.FinalizeRegistration();
        var memory = instance.scriptMemory!.Memory;
        const uint code = 0x1000;
        memory.Map(code, 32, "respawn waiter fixture");
        uint teamName = instance.sl.SL_GetString_("team_changed\0"u8, 0);
        uint respawnName = instance.sl.SL_GetString_("respawn\0"u8, 0);
        ushort teamThread = 0, respawnThread = 0;
        var previousListener = instance.gScrVmPub.notifyListeners[0];
        var previousObserver = instance.OpcodeObserver;
        var notifications = new List<(uint Name, int Team, uint Local)>();
        var resumed = new List<(uint Position, int Team)>();
        int serverTop = rig.Inst.gScrVmPub.top;
        var fov = Dvars.Current.Dvar_FindVar("cg_fov")!;
        float priorFov = Dvars.Dvar_GetFloat(fov);
        try
        {
            cg.holdBreathTime = 9; cg.holdBreathInTime = 8; cg.holdBreathDelay = 7; cg.holdBreathFrac = .5f;
            cg.healthOverlayPulseTime = 11; cg.healthOverlayHurt = true; cg.poisonFxAmount = 3;
            cg.screenBurnStartTime = 2; cg.screenBurnEndTime = 3;
            cg.flameFxEnabled = cg.waterSheetingFxEnabled = true;
            var step = LuiCodEntityFootstepState.For(cg.clientEntities[0]); step.StepSound = 99; step.SurfaceOverride = 7;
            var image = new byte[GL.playerState_s.Size];
            T6ClientRespawnSubsystems.Reset(world, image);
            rig.Check(cg.holdBreathTime == -1 && cg.holdBreathInTime == 0 && cg.holdBreathDelay == 0 && cg.holdBreathFrac == 0,
                "respawn resets separate cgame breath owners");
            rig.Check(step.StepSound == 0 && step.SurfaceOverride == 0, "respawn resets actual local centity footstep owners");
            rig.Check(cg.healthOverlayPulseTime == 0 && !cg.healthOverlayHurt && cg.poisonFxAmount == 0 &&
                cg.screenBurnStartTime == 0 && cg.screenBurnEndTime == 0 && !cg.flameFxEnabled && !cg.waterSheetingFxEnabled,
                "respawn clears owned fullscreen stores");
            rig.Check(cg.flameFxStartMSec == 1234 && cg.flameFxCurrentTime == 1234 && cg.flameFxDuration == 500,
                "zero-duration flame fade starts at actual cgame time using registered source duration");
            cg.time = 2345; T6ClientRespawnSubsystems.ResetFullscreen(world);
            rig.Check(cg.flameFxStartMSec == 1234, "nonzero flame duration retains existing fade start");
            image[GL.playerState_s.bThirdPerson] = 1;
            T6ClientRespawnSubsystems.Reset(world, image);
            rig.Check(!cg.bThirdPerson && Dvars.Dvar_GetFloat(fov) == Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar("cg_fov_default_thirdperson")),
                "snapshot third-person byte selects genuine default FOV independently of profile third-person owner");
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) { writer.Write(1); writer.Write(0); }
            var source = new ServerSnapshot { PlayerState = image, MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = stream.ToArray() } };
            bool rejected = false;
            try { T6ClientRespawnSubsystems.Notify(runtime, world, source); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected, "respawn cannot notify before this snapshot's CSC entity admission");
            world.AdmitSnapshot(source, _ => null);
            teamThread = Wait(code, teamName); respawnThread = Wait(code + 16, respawnName);
            rig.Check(Type(teamThread) == VarType.VAR_NOTIFY_THREAD && Type(respawnThread) == VarType.VAR_NOTIFY_THREAD,
                "genuine instance-one VM threads wait on actual level notifications");
            instance.gScrVmPub.notifyListeners[0] = (owner, name) =>
            {
                rig.CheckEqual(owner, instance.gScrVarPub.levelId, "respawn notifies actual client level object");
                notifications.Add((name, cg.respawnTeam, instance.vmValues[instance.gScrVmPub.top].u));
            };
            instance.OpcodeObserver = (_, position, opcode, _) =>
            { if (opcode == GscOp.OP_End) resumed.Add((position, cg.respawnTeam)); };
            T6ClientRespawnSubsystems.Notify(runtime, world, source);
            rig.Check(notifications.SequenceEqual(new[] { (teamName, 1, 0u), (respawnName, 2, 0u) }),
                "team_changed observes prior team, then stored team and respawn; both carry local client zero");
            rig.Check(Type(teamThread) == VarType.VAR_TIME_THREAD && Type(respawnThread) == VarType.VAR_TIME_THREAD,
                "source VM notify schedules both actual waiters for the current client time");
            GscVm.Scr_RunCurrentThreads(instance);
            rig.Check(resumed.Count == 2 && resumed.All(value => value.Team == 2),
                "scheduled client waiters resume after source team store without server VM execution");
            notifications.Clear(); T6ClientRespawnSubsystems.Notify(runtime, world, source);
            rig.Check(notifications.SequenceEqual(new[] { (respawnName, 2, 0u) }), "same-team respawn omits team_changed");
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "respawn leaves server VM stack untouched");
            T6ClientRespawnSubsystems.ClearLevel(cg);
            rig.Check(cg.respawnTeam == 0 && cg.holdBreathTime == 0 && cg.flameFxDuration == 0 && cg.visionNameNaked.Length == 0,
                "level replacement retires only owned respawn stores");
        }
        finally
        {
            instance.gScrVmPub.notifyListeners[0] = previousListener; instance.OpcodeObserver = previousObserver;
            if (teamThread != 0) GscVariable.RemoveRefToObject(instance, teamThread);
            if (respawnThread != 0) GscVariable.RemoveRefToObject(instance, respawnThread);
            world.ClearLevel(); GscVm.Scr_ShutdownSystem(instance, true);
            instance.sl.SL_RemoveRefToString(teamName); instance.sl.SL_RemoveRefToString(respawnName);
            memory.Unmap(code); engine.cgArray = savedCg;
            instance.scriptMemory = previousScriptMemory;
            Dvars.Current.Dvar_SetFloatFromSource(fov, priorFov, DvarSetSource.Internal);
        }
        ushort Wait(uint address, uint name)
        {
            var bytes = memory.Span(address, 7);
            bytes[0] = GscOp.OP_GetString;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[2..], checked((ushort)name));
            bytes[4] = GscOp.OP_GetLevel; bytes[5] = GscOp.OP_WaitTill; bytes[6] = GscOp.OP_End;
            return GscVm.Scr_ExecThread(instance, address, 0);
        }
        uint Type(uint thread) => instance.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK;
    }
}
