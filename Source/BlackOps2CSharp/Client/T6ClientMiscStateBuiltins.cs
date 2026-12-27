using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// Client script methods that store one word of centity / cg state.
internal static class T6ClientMiscStateBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c97c0 (body 0048afb0): CScr_SetMaterialOverride =====
        // centity.footstepSurfaceOverride = Com_SurfaceTypeFromName(name), an unknown name storing 0.
        GscNatives.Register(0x007c97c0, (GscBuiltinMethod)((instance, reference) =>
        {
            var state = Footsteps(instance, reference, 0x007c97c0);
            int type = SurfaceTypeFromName(Text(instance, 0));
            state.SurfaceOverride = (byte)(type == -1 ? 0 : type);
        }));
        // ===== t6mp 007c9820 (body 0048b020): CScr_ClearMaterialOverride =====
        GscNatives.Register(0x007c9820, (GscBuiltinMethod)((instance, reference) =>
            Footsteps(instance, reference, 0x007c9820).SurfaceOverride = 0));
        // ===== t6mp 007c9860 (body 0048b050): CScr_SetStepTriggerSound =====
        // centity.stepSound = SND_HashName(name).
        GscNatives.Register(0x007c9860, (GscBuiltinMethod)((instance, reference) =>
        {
            var state = Footsteps(instance, reference, 0x007c9860);
            state.StepSound = unchecked((int)T6SndEmitterCommands.HashName(System.Text.Encoding.Latin1.GetBytes(Text(instance, 0))));
        }));
        // ===== t6mp 007bed60 (body 00478b80): CScr_SetSoundContext(type, value) =====
        // SND_SetContext(type, value) with both const strings (0 = NULL, hash 0). An unknown context prints and changes nothing.
        GscNatives.Register(0x007bed60, (GscBuiltinFunction)(instance =>
        {
            uint valueString = GscVm.Scr_GetConstString(instance, 1), typeString = GscVm.Scr_GetConstString(instance, 0);
            byte[] value = valueString == 0 ? [] : instance.sl.SL_ConvertToString(valueString).ToArray();
            byte[] type = typeString == 0 ? [] : instance.sl.SL_ConvertToString(typeString).ToArray();
            if (instance.host is not T6ClientScriptHost host || host.Runtime.World is not T6ClientScriptWorld world ||
                !T6SndDatabaseSession.TryGet(world.Game.Database, out var session) || session is null) return;
            if (!session.SetContext(T6SndEmitterCommands.HashName(type), T6SndEmitterCommands.HashName(value)))
                host.Com_PrintMessage(0xe, $"SOUND: Unknown sound context {System.Text.Encoding.Latin1.GetString(value).TrimEnd('\0')}\n", 3);
        }));
        // ===== t6mp 007c98c0 (body 0048b0c0): CScr_ClearStepTriggerSound =====
        GscNatives.Register(0x007c98c0, (GscBuiltinMethod)((instance, reference) =>
            Footsteps(instance, reference, 0x007c98c0).StepSound = 0));
        // ===== t6mp 007ceb60 (body 00492db0): CScr_SetEnemyGlobalScrambler =====
        // cg.globalScramblerActive = parameter 0 (the compass reads it, CG_IsRadarJammed 004cff80).
        GscNatives.Register(0x007ceb60, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ceb60);
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007ceb60, "setenemyglobalscrambler has no cgame owner");
            cg.globalScramblerActive = GscVm.Scr_GetInt(instance, 0);
        }));
        // ===== t6mp 004d1040 (body 0047fa60): CScr_IsSplitScreenHost =====
        // The primary local client (0 on this client); INVALID_LOCAL_CLIENT (-1) reads 0.
        GscNatives.Register(0x004d1040, (GscBuiltinFunction)(instance =>
        {
            int client = GscVm.Scr_GetInt(instance, 0);
            GscVm.Scr_AddInt(instance, client != -1 && instance.host!.primaryLocalClient == client ? 1 : 0);
        }));
        // ===== t6mp 007c6bc0 (body 004881a0): CScrCmd_IsSplitScreenHost =====
        // The entity of the primary local client: an active client whose next snapshot has otherFlags & 6 and this
        // client number.
        GscNatives.Register(0x007c6bc0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c6bc0);
            var snap = world.Engine.cgArray?.nextSnap;
            GscVm.Scr_AddInt(instance, world.LocalClientUiActive && snap != null && instance.host!.primaryLocalClient == 0 &&
                (snap.ps.otherFlags & 6) != 0 && reference.entnum == snap.ps.clientNum ? 1 : 0);
        }));
    }

    // cg_entities[entnum].stepSound / footstepSurfaceOverride. The cgame keeps the footstep words for its client
    // centities (LuiCodEntityFootstepState); the audio triggers set them on players.
    static LuiCodEntityFootstepState.State Footsteps(GscInstance instance, scr_entref_t reference, uint address)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        if (reference.client != 0) throw new GscTrapException(address, "Client footstep state has no local-client owner.");
        var cg = world.Engine.cgArray ?? throw new GscTrapException(address, "Client footstep state has no cgame owner.");
        if (reference.entnum >= cg.clientEntities.Length)
            throw new GscTrapException(address, $"Footstep state of entity {reference.entnum}: only client centities have a footstep owner");
        return LuiCodEntityFootstepState.For(cg.clientEntities[reference.entnum]);
    }

    // ===== Com_SurfaceTypeFromName (t6mp infoParms 00d64520; reference 00708ab0) =====
    // "default" is 0; one of the 31 surface names (case-insensitive) its surface type (infoParms[i].surfaceFlags >> 20,
    // which is i + 1 for each of them); anything else -1.
    internal static int SurfaceTypeFromName(string name)
    {
        if (name.Equals("default", StringComparison.OrdinalIgnoreCase)) return 0;
        for (int type = 1; type <= 31; ++type)
            if (name.Equals(T6BulletTables.SurfaceTypeNames[type], StringComparison.OrdinalIgnoreCase)) return type;
        return -1;
    }

    static string Text(GscInstance instance, uint index) =>
        System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, index))).TrimEnd('\0');
}
