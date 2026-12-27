using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The entity methods solid() / notsolid() (r.contents 1 / 0x2080 / 0, EF 1 cleared / set, relinked) and hide() / show() (g_scr_main_mp ScriptEnt_Hide / ScriptEnt_Show): eFlags 0x20 (EF_NODRAW) on the entity
// (and its client's playerState), the entity's clientMask all set (hidden from every client) or cleared.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint EF_NODRAW = 0x20;

    void RegisterEntityVisibility()
    {
        Method(0x005d0020, (g, entref) => g.ScriptEnt_Hide(entref));
        Method(0x004c7aa0, (g, entref) => g.ScriptEnt_Show(entref));
        Method(0x005223e0, (g, entref) => g.ScriptEnt_Solid(entref));
        Method(0x0065fa90, (g, entref) => g.ScriptEnt_NotSolid(entref));
        Fn(0x00850620, g => g.GScr_GetNorthYaw());
        Fn(0x00848260, g => g.GScr_SpawnCollision());
    }

    // ===== t6mp 00848260: spawncollision(name, targetname, origin, angles) =====
    // A script_model entity of the collision model: classname script_model, model, targetname, currentOrigin, currentAngles
    // (and the angle trajectory base s.lerp.apos.trBase, ent + 0x3c), spawned through G_CallSpawnEntity, eFlags 0x200; pushed.
    void GScr_SpawnCollision()
    {
        string name = ParamString(0);                                                           // 0054e990
        uint targetname = GscVm.Scr_GetConstString(inst, 1);                                    // 004c8ba0
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 2, origin);                                                   // 006be970
        GscVm.Scr_GetVector(inst, 3, angles);
        uint ent = G_Spawn();                                                                   // 00593230
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["script_model"]);           // 0045c740
        G_SetModel(ent, name);                                                                  // 004a8b40
        if (mem.U16(ent + GE.model) == 0)
            GscVm.Scr_ParamError(inst, 0, $"SpawnCollision: Collision model name {name} is not valid.");
        sl.Scr_SetString(ref mem.U16(ent + GE.targetname), targetname);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[(int)i];
            mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
            mem.F32(ent + 0x3c + i * 4) = angles[(int)i];
        }
        G_CallSpawnEntity(ent);                                                                 // 00442c30
        mem.U32(ent + GE.s_eFlags) |= 0x200;
        Scr_AddEntity(ent);                                                                     // 006a4790
    }

    // ===== t6mp 00850620: getnorthyaw() =====
    // The float of configstring 0x422 (the level's "northyaw"; at most 0x1f characters are read), pushed.
    void GScr_GetNorthYaw()
    {
        string text = SV_GetConfigstring(0x422);
        if (text.Length > 0x1f)
            text = text[..0x1f];
        GscVm.Scr_AddFloat(inst, (float)Atof(text));
    }

    // ===== t6mp 005d0020 (server 005d3310): ScriptEnt_Hide(ent) =====
    // s.lerp.eFlags |= 0x20 and the client's ps.eFlags; clientMask = all; a vehicle (eType 0xe) runs G_HideVehicle
    // (t6mp 0046f450, server 006143a0); then G_ClearGroundEntityRefs (00619a70, server 00602bf0).
    void ScriptEnt_Hide(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        uint client = mem.U32(ent + GE.client);
        mem.U32(ent + GE.s_eFlags) |= EF_NODRAW;                                                // 005d003d
        if (client != 0)
            mem.U32(client + (uint)GL.playerState_s.eFlags) |= EF_NODRAW;
        mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) = 0xffffffffu;      // 005d0055
        if (mem.U16(ent + GE.s_eType) == 0xe)
            G_HideVehicle(ent);                                                                 // 0046f450 (server 006143a0)
        EntityHiddenNotifyGroundEnts(ent);                                                      // 005d006b 00619a70
    }

    // ===== t6mp 0046f450 (server 006143a0): G_HideVehicle(ent) =====
    // Stops vehicle think/damage/active/contents, releases lookAtEnt and nitrousVehicle pointer, and unmasks any
    // occupying player clients from s.clientMask so occupants still see the vehicle.
    void G_HideVehicle(uint ent)
    {
        uint veh = VehicleOf(ent);
        mem.I32(ent + GE.nextthink) = 0;
        mem.U8(ent + GE.takedamage) = 0;
        mem.U8(ent + (uint)GL.gentity_t.active) = 0;
        if (veh == 0)
            return;
        EntHandle_SetEnt(veh + GL.vehicle_t.lookAtEnt, 0);
        mem.U32(ent + GE.r_contents) = 0;
        if (mem.U32(veh + GL.vehicle_t.nitrousVehicle) != 0)
            mem.U32(veh + GL.vehicle_t.nitrousVehicle) = 0;
        for (int seat = 0; seat < VehicleSeatCount; ++seat)
        {
            if (!VEH_IsSeatPresent(ent, seat, 0))
                continue;
            int occupant = mem.I32(veh + GL.vehicle_t.seats + (uint)seat * 4);
            if (occupant != VehicleSeatFree && (uint)occupant < 18u)
                mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) &= ~(1u << occupant);
        }
    }

    // ===== t6mp 00619a70 (server 00602bf0): G_ClearGroundEntityRefs(ent) =====
    // An entity with flag 0x100000 clears groundEntityNum on every in-use entity standing on it via G_ClearGroundEntity.
    void EntityHiddenNotifyGroundEnts(uint ent)
    {
        if ((mem.U32(ent + GE.flags) & 0x100000) == 0)
            return;
        int number = mem.I32(ent + GE.s_number);
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint other = T6GameMemory.Ent(i);
            if (mem.U8(other + GE.r_inuse) != 0 && mem.I16(other + GE.s_groundEntityNum) == number)
                G_ClearGroundEntity(other);                                                     // 004693a0 (server 00602b60)
        }
    }

    // ===== t6mp 004693a0 (server 00602b60): G_ClearGroundEntity(ent) =====
    // Stationary missiles (eType 4) and script movers (eType 6) resting on a non-world entity transition to TR_GRAVITY
    // from their current origin; every entity then has s.groundEntityNum reset to ENTITYNUM_NONE (0x3ff).
    void G_ClearGroundEntity(uint ent)
    {
        ushort eType = mem.U16(ent + GE.s_eType);
        uint pos = ent + GE.s_pos;
        if ((eType == 4 || eType == 6) && mem.U8(pos + GL.trajectory_t.trType) == 0)
        {
            if (mem.I16(ent + GE.s_groundEntityNum) != 0x3fe)
            {
                mem.U8(pos + GL.trajectory_t.trType) = 6;
                mem.I32(pos + GL.trajectory_t.trTime) = level_time;
                mem.I32(pos + GL.trajectory_t.trDuration) = 0;
                for (uint c = 0; c < 3; ++c)
                {
                    mem.F32(pos + GL.trajectory_t.trBase + c * 4) = mem.F32(ent + GE.r_currentOrigin + c * 4);
                    mem.F32(pos + GL.trajectory_t.trDelta + c * 4) = 0f;
                }
            }
        }
        mem.I16(ent + GE.s_groundEntityNum) = 0x3ff;
    }

    // ===== t6mp 004c7aa0: ScriptEnt_Show(ent) =====
    void ScriptEnt_Show(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        uint client = mem.U32(ent + GE.client);
        mem.U32(ent + GE.s_eFlags) &= ~EF_NODRAW;
        if (client != 0)
            mem.U32(client + (uint)GL.playerState_s.eFlags) &= ~EF_NODRAW;
        mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) = 0;                // 004c7aca
    }

    const uint EF_SOLID_FLAG = 1;

    // ===== t6mp 005223e0: ScriptEnt_Solid(ent) =====
    // A script_origin is left alone; a script_model or rocket gets contents 0x2080, any other class contents 1; the entity
    // flag 1 is cleared and the entity relinked (SV_LinkEntity 004090a0).
    void ScriptEnt_Solid(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        ushort classname = mem.U16(ent + GE.classname);
        if (classname == scr_const["script_origin"])                                            // 24e565c
            return;
        mem.U32(ent + GE.s_eFlags) &= ~EF_SOLID_FLAG;
        mem.I32(ent + GE.r_contents) = classname == scr_const["script_model"] || classname == scr_const["rocket"] ? 0x2080 : 1;   // 24e565a, 24e5654
        SV_LinkEntity(ent);
    }

    // ===== t6mp 0065fa90: ScriptEnt_NotSolid(ent) =====
    void ScriptEnt_NotSolid(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U16(ent + GE.classname) == scr_const["script_origin"])
            return;
        mem.U32(ent + GE.s_eFlags) |= EF_SOLID_FLAG;
        mem.I32(ent + GE.r_contents) = 0;
        SV_LinkEntity(ent);
    }
}
