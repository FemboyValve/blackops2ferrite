using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Small entity script methods that set one piece of entity state (flags, health, visibility mask) or read bounds: each
// transcribed from its t6mp handler (the address is in the registration). WorldObject variants trap: actors are not ported.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint EntityFlagForceNoCull = 0x4000000;                                               // s.eFlags bit set by setforcenocull
    const uint ScriptMoverFlagsOffset = 0x70;                                                   // the byte setscriptmoverflag sets bits of

    void RegisterEntityStateMethods()
    {
        Method(0x008492a0, (g, e) => g.mem.U32(g.EntityOfEntref(e) + GE.s_eFlags) |= EntityFlagForceNoCull);   // setforcenocull
        Method(0x008529a0, (g, e) => GscVm.Scr_AddInt(g.inst, e.entnum));                        // getentnum: the entref's entity number
        Method(0x00849390, (g, e) => g.ScriptEnt_SetVisibleToAllExceptTeam(e));
        Method(0x00844b40, (g, e) => g.ScriptEnt_SetScriptMoverFlag(e));
        Method(0x0084a820, (g, e) => g.ScriptEnt_SetMaxHealth(e));
        Method(0x0084a730, (g, e) => g.ScriptEnt_SetNormalHealth(e));
        Method(0x00849190, (g, e) => g.ScriptEnt_GetCentroid(e));
        Method(0x00849680, (g, e) => g.ScriptEnt_GetPointInBounds(e));
        Method(0x0090b2a0, (g, e) => g.ScriptEnt_ActorOwner(e, 0x0090b2a0));                      // clearentityowner
        Method(0x0090b300, (g, e) => g.ScriptEnt_ActorOwner(e, 0x0090b300));                      // setentityowner
        Method(0x00858b40, (g, e) => g.ScriptEnt_ClientFlag(e, ClientFlagOp.Set));
        Method(0x00858bd0, (g, e) => g.ScriptEnt_ClientFlag(e, ClientFlagOp.Get));
        Method(0x00858c60, (g, e) => g.ScriptEnt_ClientFlag(e, ClientFlagOp.Clear));
        Method(0x0055a6d0, (g, e) => g.ScriptEnt_SetTeam(e));
        Method(0x0064f000, (g, e) => g.ScriptEnt_MakeUsable(e, usable: true));
        Method(0x00589d20, (g, e) => g.ScriptEnt_MakeUsable(e, usable: false));
        Method(0x008497e0, (g, e) => g.ScriptEnt_UseBy(e));
        Method(0x00851430, (g, e) => g.ScriptEnt_PredictSpawnPoint(e));
    }

    // ===== t6mp 00851430: predictspawnpoint(origin [, angles]) =====
    // Tells the entity's client where it is about to spawn: the server command "c x y z" (the origin truncated to whole units).
    // The angles are read (their type is checked) and ignored.
    void ScriptEnt_PredictSpawnPoint(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0085143e 0057df30
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 0085144e 006be970
        if (GscVm.Scr_GetNumParam(inst) >= 2)
            GscVm.Scr_GetVector(inst, 1, angles);                                               // 0085146b
        SV_GameSendServerCommand(mem.I32(ent + GE.s_number), 0, $"{CommandChar(0x63)} {(int)origin[0]} {(int)origin[1]} {(int)origin[2]}");   // 0085148f 00539660, 00851498 006b2920
    }

    const uint ContentsUsable = 0x200000;                                                       // r.contents bit of a usable entity

    // ===== t6mp 0064f000 / 00589d20: makeusable([team]) / makeunusable() =====
    // A vehicle (eType 0xe) goes through 006b50c0 (trap); anything else gets the usable bit of r.contents. A script mover
    // (eType 6) given a team parameter stores it in the byte at +0x90 (makeusable only).
    void ScriptEnt_MakeUsable(scr_entref_t entref, bool usable)
    {
        uint ent = EntityOfEntref(entref);
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType == 0xe)
            G_MakeVehicleUsable(ent, usable);                                                   // 0064f022 / 00589d3f 006b50c0 (GVehicleMethodsMisc.cs)
        else if (usable)
            mem.U32(ent + GE.r_contents) |= ContentsUsable;
        else
            mem.U32(ent + GE.r_contents) &= ~ContentsUsable;
        if (usable && eType == 6 && GscVm.Scr_GetNumParam(inst) >= 1)
            mem.U8(ent + 0x90) = (byte)Scr_GetTeam(0);                                          // 0064f053 00617b30
    }

    /// <summary>entityHandlers[handler].use (the column at t6mp 00d4d310, stride 0x30): 5 / 6 toggle between them (00434f40),
    /// 22 is an empty stub, 7: 00575740, 17 / 18: 004085a0, 25 / 26: 004ca470, the others have none.</summary>
    static uint EntityUseHandler(byte handler) => handler switch
    {
        5 or 6 => 0x00434f40,
        7 => 0x00575740,
        17 or 18 => 0x004085a0,
        22 => 0x00909e90,
        25 or 26 => 0x004ca470,
        _ when handler <= 32 => 0,
        _ => throw Trap(0x00d4d300, $"entityHandlers[{handler}]: no such handler"),
    };

    // ===== t6mp 008497e0: useby(user) =====
    // The user is pushed and notified on the entity as "trigger", then the handler's use callback (self, user, user) runs.
    void ScriptEnt_UseBy(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint user = SpawnScrGetEntity(0);                                                       // 008497f5 00443170
        Scr_AddEntity(user);                                                                    // 008497ff 006a4790
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["trigger"], 1);      // 0084980f 00415b40
        G_CallEntityUse(ent, user, user);
    }

    /// <summary>entityHandlers[ent->handler].use (self, other, activator), when the handler has one (useby, Player_UseEntity).</summary>
    void G_CallEntityUse(uint ent, uint other, uint activator)
    {
        byte handler = mem.U8(ent + GE.handler);
        switch (EntityUseHandler(handler))
        {
            case 0:
            case 0x00909e90:
                break;
            case 0x00434f40:
                mem.U8(ent + GE.handler) = (byte)((handler != 6 ? 1 : 0) + 5);                  // 00434f40
                break;
            case TriggerDamageUseAddress:
                Use_trigger_damage(ent);                                                        // entityHandlers[7].use (GTriggerDamage.cs)
                break;
            case 0x004085a0:
                turret_use(ent, other, activator);                                              // entityHandlers[0x11 / 0x12].use (GTurretPlayer.cs)
                break;
            case var use:
                throw Trap(use, $"entityHandlers use {use:x8} is not ported (entity {mem.I32(ent + GE.s_number)})");
        }
    }

    enum ClientFlagOp { Set, Get, Clear }

    // ===== t6mp 00858b40 / 00858bd0 / 00858c60: setclientflag(i) / getclientflag(i) / clearclientflag(i) =====
    // Bit i (0..15) of a client's ps.eFlags2, or of any other entity's s.eFlags; an index above 15 is the parameter error
    // "SetClientFlag: Index %i out of range (0 - %i)" (getclientflag says "SetClientFlag" too, clear says "ClearClientFlag").
    void ScriptEnt_ClientFlag(scr_entref_t entref, ClientFlagOp op)
    {
        uint ent = EntityOfEntref(entref);
        uint index = (uint)GscVm.Scr_GetInt(inst, 0);                                           // 004e5920
        if (index > 0xf)
        {
            string name = op == ClientFlagOp.Clear ? "ClearClientFlag" : "SetClientFlag";
            GscVm.Scr_ParamError(inst, 0, $"{name}: Index {(int)index} out of range (0 - {15})" + (char)10);
            return;
        }
        uint client = mem.U32(ent + GE.client);
        uint word = client != 0 ? client + GL.playerState_s.eFlags2 : ent + GE.s_eFlags;
        uint bit = 1u << (int)index;
        switch (op)
        {
            case ClientFlagOp.Set: mem.U32(word) |= bit; break;
            case ClientFlagOp.Clear: mem.U32(word) &= ~bit; break;
            default: GscVm.Scr_AddInt(inst, (mem.U32(word) & bit) != 0 ? 1 : 0); break;
        }
    }

    // ===== t6mp 0055a6d0: setteam(team) =====
    // Not for players or actors (eType 1 / 0x10); the team goes into the low 4 bits of the word at +0x7a.
    void ScriptEnt_SetTeam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType is 1 or 0x10)
            GscVm.Scr_Error(inst, "SetTeam can not be used for players or actors", false);      // 0055a6fa
        int team = Scr_GetTeam(0);                                                              // 0055a70d 00617b30
        mem.U16(ent + 0x7a) = (ushort)((mem.U16(ent + 0x7a) & 0xfff0) | (ushort)team);
    }

    // ===== t6mp 00849390: setvisibletoallexceptteam(team) =====
    // clientMask[0] = 0xffffffff, then the bit of every in-use entity whose client's team is not `team` is cleared (only
    // that first word, whatever the client number).
    void ScriptEnt_SetVisibleToAllExceptTeam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int team = Scr_GetTeam(0);                                                              // 00617b30
        uint maskBase = ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);
        mem.U32(maskBase) = 0xffffffffu;                                                        // 008493ad
        for (int i = 0; i < level_maxclients; ++i)                                              // 00441060 of level.maxclients
        {
            uint other = T6GameMemory.Ent(i);
            if (mem.U8(other + GE.r_inuse) == 0)
                continue;
            uint client = mem.U32(other + GE.client);
            if (client == 0)
                throw Trap(0x008493dd, "setvisibletoallexceptteam: an in-use entity without a client (retail reads through a null client)");
            if (mem.I32(client + GC.sess_cs + GL.clientState_s.team) == team)
                continue;
            int number = mem.I32(other + GE.s_number);
            mem.U32(maskBase + (uint)((number >> 5) * 4)) &= ~(1u << (number & 0x1f));
        }
    }

    // ===== t6mp 00844b40: setscriptmoverflag(index) =====
    // Only index 0 passes (the test is `index != 0`): a bit of the byte at +0x70; otherwise the parameter error
    // "SetScriptMoverFlag: Index %i out of range (0 - %i)" with the limit 15.
    void ScriptEnt_SetScriptMoverFlag(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int index = GscVm.Scr_GetInt(inst, 0);                                                  // 00844b74 004e5920
        if (index != 0)
        {
            GscVm.Scr_ParamError(inst, 0, $"SetScriptMoverFlag: Index {index} out of range (0 - {15})\n");   // 00844b9d
            return;
        }
        mem.U8(ent + ScriptMoverFlagsOffset) |= (byte)(1 << index);
    }

    // ===== t6mp 0084a820: setmaxhealth(value) =====
    void ScriptEnt_SetMaxHealth(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int value = GscVm.Scr_GetInt(inst, 0);
        mem.I32(ent + GE.health) = value;                                                       // 0084a844
        mem.I32(ent + GE.maxHealth) = value;
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
        {
            mem.I32(client + GC.sess_maxHealth) = value;                                        // 0084a854
            mem.I32(client + GL.playerState_s.stats + 8) = value;                               // 0084a860: ps.stats[2]
        }
    }

    // ===== t6mp 0084a730: setnormalhealth(fraction) =====
    // The fraction is capped at 1. A client: round(maxHealth * fraction + 2^-30) is sent as the "?" server command (the
    // client's health display); anything else: maxHealth * fraction truncated (the fraction alone without a max health). A
    // result above 0 becomes the entity's health.
    void ScriptEnt_SetNormalHealth(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        float fraction = (float)GscVm.Scr_GetFloat(inst, 0);
        if (fraction > 1.0f)
            fraction = 1.0f;                                                                    // 0084a75e: jbe keeps it otherwise
        uint client = mem.U32(ent + GE.client);
        int health;
        if (client != 0)
        {
            float scaled = (float)mem.I32(client + GC.sess_maxHealth) * fraction;              // 0084a77a
            health = (int)Math.Round((double)scaled + 9.313225746154785e-10, MidpointRounding.ToEven);   // 0084a7a1 fadd c085f8, fistp
            SV_GameSendServerCommand(mem.I32(ent + GE.s_number), 0, $"{CommandChar(0x3f)} \"{health}\"");   // 0084a7d8 006b2920
        }
        else
        {
            int max = mem.I32(ent + GE.maxHealth);
            health = max != 0 ? (int)((float)max * fraction) : (int)fraction;                   // 0084a7e2
        }
        if (health > 0)
            mem.I32(ent + GE.health) = health;
    }

    // ===== t6mp 005b0280 / 005142e0: a box-local point rotated by the entity's angles and placed at its origin =====
    void EntityBoxPoint(uint ent, float px, float py, float pz, Span<float> result)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)], axis);
        float x = (axis[3] * py + axis[0] * px) + axis[6] * pz;
        float y = (axis[4] * py + axis[1] * px) + axis[7] * pz;
        float z = (axis[5] * py + axis[2] * px) + axis[8] * pz;
        result[0] = x + mem.F32(ent + GE.r_currentOrigin);
        result[1] = y + mem.F32(ent + GE.r_currentOrigin + 4);
        result[2] = z + mem.F32(ent + GE.r_currentOrigin + 8);
    }

    // ===== t6mp 00849190: getcentroid() -> 005b0280 =====
    void ScriptEnt_GetCentroid(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint mins = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.mins), maxs = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.maxs);
        Span<float> p = stackalloc float[3], r = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            p[i] = (mem.F32(mins + (uint)i * 4) + mem.F32(maxs + (uint)i * 4)) * 0.5f;          // 005b02a1..005b02c1, 0.5 at bd2234
        EntityBoxPoint(ent, p[0], p[1], p[2], r);
        GscVm.Scr_AddVector(inst, [r[0], r[1], r[2]]);                                          // 008491b4 0052c450
    }

    // ===== t6mp 00849680: getpointinbounds(fx, fy, fz) -> 005142e0 =====
    // The point of the entity's box at the fractions (0 = middle, +-1 = a face) along each axis, in world space.
    void ScriptEnt_GetPointInBounds(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        float fx = (float)GscVm.Scr_GetFloat(inst, 0), fy = (float)GscVm.Scr_GetFloat(inst, 1), fz = (float)GscVm.Scr_GetFloat(inst, 2);
        uint mins = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.mins), maxs = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.maxs);
        Span<float> f = [fx, fy, fz];
        Span<float> p = stackalloc float[3], r = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float a = mem.F32(mins + (uint)i * 4);
            float half = (mem.F32(maxs + (uint)i * 4) - a) * 0.5f;
            p[i] = (a + half) + half * f[i];                                                    // 00514335..00514371
        }
        EntityBoxPoint(ent, p[0], p[1], p[2], r);
        GscVm.Scr_AddVector(inst, [r[0], r[1], r[2]]);                                          // 008496f7 0052c450
    }

    // ===== t6mp 0090b2a0 / 0090b300 (t6zm 00909670 / 009096d0): clearentityowner() / setentityowner(entity) on an actor =====
    // The actor's sentient scriptOwner handle (+8) is cleared / set, and the entity state's owner word (+7a, above the low
    // team nibble) becomes 18 (none) / the owner's entity number.
    void ScriptEnt_ActorOwner(scr_entref_t entref, uint address)
    {
        uint actor = entref.classnum == 0 ? mem.U32(T6GameMemory.Ent(entref.entnum) + (uint)GL.gentity_t.actor) : 0;
        if (actor == 0)
        {
            GscVm.Scr_ObjectError(inst, "not an actor");
            return;
        }
        uint ent = mem.U32(actor + 4);
        if (address == 0x0090b2a0)
        {
            EntHandle_SetEnt(mem.U32(actor + 8) + 8, 0);                                        // 009096aa 005ab590
            mem.U16(ent + 0x7a) = (ushort)((mem.U16(ent + 0x7a) & 0xf) | 0x120);
            return;
        }
        uint owner = Scr_GetEntity(0);                                                          // 00909705 0069ae80
        EntHandle_SetEnt(mem.U32(actor + 8) + 8, owner);
        mem.U16(ent + 0x7a) = (ushort)((mem.U16(ent + 0x7a) & 0xf) | (ushort)(mem.U16(owner + GE.s_number) << 4));
    }
}
