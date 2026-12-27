using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Planes (Docs/T6VehiclePort.md, group 1). t6mp has no plane entity code of its own: spawnplane spawns an entity of the
// given class through G_CallSpawnEntity with the owner's team / client index in s.lerp.faction, so that the cgame can
// put it on the minimap (CG_ProcessEntity's ET_PLANE case, the compass); the scripts move it as a script mover.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>ET_PLANE (t6mp 0085a967: mov edx, 0xd).</summary>
    const int ET_PLANE = 0xd;

    void RegisterPlaneBuiltins()
    {
        Fn(0x0085a890, g => g.GScr_SpawnPlane());
    }

    // ===== t6mp 0085a890: GScr_SpawnPlane(owner, classname, origin [, spawnflags]) (server 005ce970) =====
    // The owner (Scr_GetEntity 00443170, parameter 0) must be a player: else the parameter error "Owner entity is not a
    // player" on parameter 0 (0085a8ac: Scr_ParamError 00645aa0). A new entity (G_Spawn 00593230) with the classname
    // (parameter 1, a const string, +0x176), origin (parameter 2, r.currentOrigin) and spawnflags (parameter 3 when there
    // are more than three, else 0; +0x184); s.lerp.faction.teamAndOwnerIndex (+0x7a) = owner client index << 4 | the
    // owner's sess.cs.team (client + 0x54f4); s.eType = 0xd; then G_CallSpawnEntity (00442c30): spawned -> pushed, else the
    // script error "unable to spawn "%s" entity".
    //
    // The spawn function of the class runs after the eType store: for a script mover class (script_model, script_origin)
    // InitScriptMover (005f06a0) stores eType 6 over it (005f06b7), as in retail; the faction survives.
    void GScr_SpawnPlane()
    {
        uint owner = SpawnScrGetEntity(0);
        uint client = mem.U32(owner + GE.client);
        if (client == 0)
        {
            GscVm.Scr_ParamError(inst, 0, "Owner entity is not a player");
            return;
        }
        ushort classname = (ushort)GscVm.Scr_GetConstString(inst, 1);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 2, origin);
        int spawnflags = inst.gScrVmPub.outparamcount > 3 ? GscVm.Scr_GetInt(inst, 3) : 0;
        uint ent = G_Spawn();
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), classname);
        mem.F32(ent + GE.r_currentOrigin) = origin[0];
        mem.F32(ent + GE.r_currentOrigin + 4) = origin[1];
        mem.F32(ent + GE.r_currentOrigin + 8) = origin[2];
        mem.I32(ent + GE.spawnflags) = spawnflags;
        int team = mem.I32(client + (uint)(GC.sess_cs + GL.clientState_s.team));              // 0085a942: [client + 0x54f4]
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)((T6GameMemory.ClientNum(client) << 4) | team);
        mem.I16(ent + GE.s_eType) = ET_PLANE;
        if (G_CallSpawnEntity(ent))
        {
            Scr_AddEntity(ent);
            return;
        }
        GscVm.Scr_Error(inst, $"unable to spawn \"{S(sl.SL_ConvertToString(classname))}\" entity", false);
    }
}
