using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// The turret entity methods that do not touch the target (Docs/T6VehiclePort.md, group 2), under their t6mp handler
// addresses and transcribed from the t6mp bodies (the dedicated server's GScr_* in g_scr_main_mp name them). startfiring /
// stopfiring (0084ae70 / 0084aed0) are in GPlayerBuiltins.cs, precacheturret and isturretfiring in
// T6WeaponPlayerBuiltins3.cs; the target methods are in GTurretTargeting.cs and the player's in GTurretPlayer.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TurretInfo.flags the methods name: 0x2000 ignore goals, 0x20000 "microwave", 0x40000 "tow", 0x400000 "sentry".</summary>
    const int TURRET_FLAG_IGNORE_GOALS = 0x2000, TURRET_FLAG_MICROWAVE = 0x20000;

    // The prologue of the turret methods (e.g. t6mp 0084af30..0084af76): the entity of the reference (0057df30); an entity
    // without turret info is the script error "entity type '%s' is not a turret" with its classname.
    uint TurretOfEntref(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (TurretInfoOf(ent) == 0)
            GscVm.Scr_Error(inst, $"entity type '{ScriptStringForFormat(mem.U16(ent + GE.classname))}' is not a turret", false);
        return ent;
    }

    void RegisterTurretMethods()
    {
        // 0084af30 shootturret(): turret_shoot (004ab2a0).
        Method(0x0084af30, (g, e) => g.turret_shoot(g.TurretOfEntref(e)));
        // 005f4730 stopshootturret(): s.lerp.eFlags bit 0x40 cleared.
        Method(0x005f4730, (g, e) => g.mem.I32(g.TurretOfEntref(e) + GE.s_eFlags) &= ~0x40);
        Method(0x0084af90, (g, e) => g.ScrCmd_SetMode(e));
        Method(0x0084b050, (g, e) => g.ScrCmd_GetTurretOwner(e));
        Method(0x0084b150, (g, e) => g.ScrCmd_GetTurretArcLimits(e));
        // 0084b2b0 setplayerspread(spread) / 0084b250 setaispread(spread): the float parameter (00581e50) as it is.
        Method(0x0084b2b0, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            g.mem.F32(g.TurretInfoOf(ent) + TI.playerSpread) = (float)GscVm.Scr_GetFloat(g.inst, 0);
        });
        Method(0x0084b250, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            g.mem.F32(g.TurretInfoOf(ent) + TI.aiSpread) = (float)GscVm.Scr_GetFloat(g.inst, 0);
        });
        Method(0x0084b310, (g, e) => g.ScrCmd_SetConvergenceTime(e));
        // 0084b420 setsuppressiontime(seconds): (int)(seconds * 1000) (the x87 product truncated, 00a74ee0).
        Method(0x0084b420, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            g.mem.I32(g.TurretInfoOf(ent) + TI.suppressTime) = (int)(GscVm.Scr_GetFloat(g.inst, 0) * 1000.0);
        });
        Method(0x0085a9d0, (g, e) => g.ScrCmd_SetTurretTeam(e));
        // 0084b560 maketurretusable() / 0084b5c0 maketurretunusable(): TurretInfo.flags bit 0x1000.
        Method(0x0084b560, (g, e) => g.mem.I32(g.TurretInfoOf(g.TurretOfEntref(e)) + TI.flags) |= TURRET_FLAG_USABLE);
        Method(0x0084b5c0, (g, e) => g.mem.I32(g.TurretInfoOf(g.TurretOfEntref(e)) + TI.flags) &= ~TURRET_FLAG_USABLE);
        // 0084b4f0 setturretignoregoals(bool): TurretInfo.flags bit 0x2000.
        Method(0x0084b4f0, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            int ignore = GscVm.Scr_GetInt(g.inst, 0);
            if (ignore != 0)
                g.mem.I32(g.TurretInfoOf(ent) + TI.flags) |= TURRET_FLAG_IGNORE_GOALS;
            else
                g.mem.I32(g.TurretInfoOf(ent) + TI.flags) &= ~TURRET_FLAG_IGNORE_GOALS;
        });
        // 0084f230 isfiringturret(): TurretInfo.state != 0 (006eb780), pushed as a bool (00523b50).
        Method(0x0084f230, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            GscVm.Scr_AddBool(g.inst, g.mem.I32(g.TurretInfoOf(ent) + TI.state) != 0);
        });
        Method(0x006f8470, (g, e) => g.ScrCmd_SetTurretOwner(e));
        Method(0x0046b4c0, (g, e) => g.ScrCmd_SetTurretType(e));
        // 008488b0 setturretcarried(bool) (0058c6f0): s.lerp.u.turret.flags |= 8 when carried; else bit 8 cleared and 0x20 set.
        Method(0x008488b0, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.I32(ent + TurretLerpFlags) |= 8;
            else
                g.mem.I32(ent + TurretLerpFlags) = (g.mem.I32(ent + TurretLerpFlags) & ~8) | 0x20;
        });
        // 00848910 setturretminimapvisible(bool) (006032e0): s.lerp.eFlags bit 0x400000.
        Method(0x00848910, (g, e) =>
        {
            uint ent = g.TurretOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.I32(ent + GE.s_eFlags) |= 0x400000;
            else
                g.mem.I32(ent + GE.s_eFlags) &= ~0x400000;
        });
        // 00852eb0 setrightarc / 00852f10 setleftarc / 00852f60 settoparc / 00852fc0 setbottomarc (degrees): arcmin[1] =
        // -right and arcmin[0] = -top, never positive; arcmax[1] = left and arcmax[0] = bottom, never negative.
        Method(0x00852eb0, (g, e) => g.ScrCmd_SetTurretArc(e, TI.arcmin + 4, true));
        Method(0x00852f10, (g, e) => g.ScrCmd_SetTurretArc(e, TI.arcmax + 4, false));
        Method(0x00852f60, (g, e) => g.ScrCmd_SetTurretArc(e, TI.arcmin, true));
        Method(0x00852fc0, (g, e) => g.ScrCmd_SetTurretArc(e, TI.arcmax, false));
        Method(0x00844ab0, (g, e) => g.ScrCmd_SetTurretSpinning(e));
    }

    // ===== t6mp 0084af90: setmode(mode) =====
    // The const string parameter: "auto_ai" sets flags 1 | 2, "manual" clears both, "manual_ai" is 1 without 2, "auto_nonai" 2
    // without 1; anything else is the script error "Error setting the mode of a turret.\n".
    void ScrCmd_SetMode(scr_entref_t entref)
    {
        uint info = TurretInfoOf(TurretOfEntref(entref));
        ushort mode = (ushort)GscVm.Scr_GetConstString(inst, 0);
        if (mode == scr_const["auto_ai"])
            mem.I32(info + TI.flags) |= TURRET_FLAG_AI | TURRET_FLAG_AUTO;
        else if (mode == scr_const["manual"])
            mem.I32(info + TI.flags) &= ~(TURRET_FLAG_AI | TURRET_FLAG_AUTO);
        else if (mode == scr_const["manual_ai"])
            mem.I32(info + TI.flags) = (mem.I32(info + TI.flags) & ~TURRET_FLAG_AUTO) | TURRET_FLAG_AI;
        else if (mode == scr_const["auto_nonai"])
            mem.I32(info + TI.flags) = (mem.I32(info + TI.flags) & ~TURRET_FLAG_AI) | TURRET_FLAG_AUTO;
        else
            GscVm.Scr_Error(inst, "Error setting the mode of a turret.\n", false);
    }

    // ===== t6mp 0084b050: getturretowner() =====
    // Nothing for a turret that is not active (gentity.active, +0x170); else the owner entity (r.ownerNum), the none entity
    // when it has none.
    void ScrCmd_GetTurretOwner(scr_entref_t entref)
    {
        uint ent = TurretOfEntref(entref);
        if (mem.U8(ent + (uint)GL.gentity_t.active) == 0)
            return;
        ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
        Scr_AddEntity(T6GameMemory.Ent(ownerNum == 0 ? T6GameMemory.ENTITYNUM_NONE : ownerNum - 1));   // 0084b0ba 006a4790
    }

    // ===== t6mp 0084b150: getturretarclimits() =====
    // An array keyed "arc_min_pitch" (arcmin[0]), "arc_min_yaw" (arcmin[1]), "arc_max_pitch" (arcmax[0]), "arc_max_yaw"
    // (arcmax[1]), added in that order.
    void ScrCmd_GetTurretArcLimits(scr_entref_t entref)
    {
        uint ent = TurretOfEntref(entref);
        GscVm.Scr_MakeArray(inst);                                                              // 0084b198 0049e5e0
        GscVm.Scr_AddFloat(inst, mem.F32(TurretInfoOf(ent) + TI.arcmin));
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["arc_min_pitch"]);                      // 0084b1be 006b3090
        GscVm.Scr_AddFloat(inst, mem.F32(TurretInfoOf(ent) + TI.arcmin + 4));
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["arc_min_yaw"]);
        GscVm.Scr_AddFloat(inst, mem.F32(TurretInfoOf(ent) + TI.arcmax));
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["arc_max_pitch"]);
        GscVm.Scr_AddFloat(inst, mem.F32(TurretInfoOf(ent) + TI.arcmax + 4));
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["arc_max_yaw"]);
    }

    // ===== t6mp 0084b310: setconvergencetime(seconds [, "pitch" | "yaw"]) =====
    // The axis is yaw (convergenceTime[1]) unless a second parameter says "pitch" (case sensitive); a second parameter that
    // is neither is the script error "Convergence type should be either 'pitch' or 'yaw'". (int)(seconds * 1000).
    void ScrCmd_SetConvergenceTime(scr_entref_t entref)
    {
        uint ent = TurretOfEntref(entref);
        int axis = 1;
        if (GscVm.Scr_GetNumParam(inst) > 1)                                                    // 0084b35e 006bc560
        {
            string type = ParamString(1);
            if (type != "yaw")
            {
                if (type == "pitch")
                    axis = 0;
                else
                    GscVm.Scr_Error(inst, "Convergence type should be either 'pitch' or 'yaw'", false);
            }
        }
        mem.I32(TurretInfoOf(ent) + TI.convergenceTime + (uint)axis * 4) = (int)(GscVm.Scr_GetFloat(inst, 0) * 1000.0);
    }

    // ===== t6mp 0085a9d0: setturretteam(team) =====
    // The team of the string (00617b30: the Scr_GetTeam table and its error) is the turret's eTeam and the low nibble of
    // s.lerp.faction; the owner index above it stays.
    void ScrCmd_SetTurretTeam(scr_entref_t entref)
    {
        uint ent = TurretOfEntref(entref);
        int ownerBits = (short)mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) & ~0xf;
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)ownerBits;              // 0085aa22
        int team = Scr_GetTeam(0);
        mem.I32(TurretInfoOf(ent) + TI.eTeam) = team;
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)((ushort)team | ownerBits);
    }

    // ===== t6mp 006f8470: setturretowner(owner) =====
    // Not for a player (eType 1) or an actor (0x10): "SetOwner can not be used for players or actors". The owner entity's
    // client index ((client - level.clients) / 0x57f8, whatever the entity is) goes above the team nibble of s.lerp.faction
    // and into s.lerp.u.turret.ownerNum (+0x60); s.otherEntityNum is the owner's entity number (00584750).
    void ScrCmd_SetTurretOwner(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int eType = mem.U16(ent + GE.s_eType);
        if (eType == 1 || eType == 0x10)
            GscVm.Scr_Error(inst, "SetOwner can not be used for players or actors", false);
        uint owner = SpawnScrGetEntity(0);                                                      // 006f84ac 00443170
        int clientIndex = (int)(mem.U32(owner + GE.client) - T6GameMemory.ClientsAddress) / T6GameMemory.GCLIENT_SIZE;   // 006f84b3..006f84d0
        int faction = (mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) & 0xf) | (clientIndex << 4);
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)faction;
        mem.I32(ent + TurretLerp + GL.LerpEntityStateTurret.ownerNum) = clientIndex;
        mem.U16(ent + GL.gentity_t.s + GL.entityState_s.otherEntityNum) = owner != 0 ? (ushort)mem.I32(owner + GE.s_number) : (ushort)0x3ff;
    }

    // ===== t6mp 0046b4c0: setturrettype(type) =====
    // The three type flags and the two type bits of s.lerp.u.turret.flags are cleared; "sentry" (I_stricmp 005b9a00) sets
    // 0x400000 and lerp bit 1, "tow" 0x40000 and bit 2, "microwave" 0x20000 and bit 0x80; any other name is the script error
    // "%s, Unknown turret type.". (No turret check: retail reads the turret info of whatever entity it is.)
    void ScrCmd_SetTurretType(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        string type = ParamString(0);
        uint info = TurretInfoOf(ent);
        if (info == 0)
            throw Trap(0x0046b4de, "setturrettype on an entity that is not a turret (retail writes through a null turret info)");
        mem.I32(info + TI.flags) &= ~(TURRET_FLAG_MICROWAVE | TURRET_FLAG_TOW | TURRET_FLAG_SENTRY);
        mem.I32(ent + TurretLerpFlags) &= ~3;
        if (string.Equals(type, "sentry", StringComparison.OrdinalIgnoreCase))
        {
            mem.I32(info + TI.flags) |= TURRET_FLAG_SENTRY;
            mem.I32(ent + TurretLerpFlags) |= 1;
        }
        else if (string.Equals(type, "tow", StringComparison.OrdinalIgnoreCase))
        {
            mem.I32(info + TI.flags) |= TURRET_FLAG_TOW;
            mem.I32(ent + TurretLerpFlags) |= 2;
        }
        else if (string.Equals(type, "microwave", StringComparison.OrdinalIgnoreCase))
        {
            mem.I32(info + TI.flags) |= TURRET_FLAG_MICROWAVE;
            mem.I32(ent + TurretLerpFlags) |= 0x80;
        }
        else
            GscVm.Scr_Error(inst, $"{type}, Unknown turret type.", false);
    }

    // ===== t6mp 00852eb0 / 00852f10 / 00852f60 / 00852fc0: the arc setters =====
    // An entity without turret info is the script error "entity is not a turret". A minimum is the negated parameter, zeroed
    // when that is positive; a maximum the parameter, zeroed when it is negative (the x87 compares of the double value).
    void ScrCmd_SetTurretArc(scr_entref_t entref, int member, bool minimum)
    {
        uint info = TurretInfoOf(EntityOfEntref(entref));
        if (info == 0)
            GscVm.Scr_Error(inst, "entity is not a turret", false);
        double value = GscVm.Scr_GetFloat(inst, 0);
        if (minimum)
        {
            value = -value;
            mem.F32(info + (uint)member) = (float)value;
            if (value > 0.0)
                mem.F32(info + (uint)member) = 0.0f;
        }
        else
        {
            mem.F32(info + (uint)member) = (float)value;
            if (0.0 > value)
                mem.F32(info + (uint)member) = 0.0f;
        }
    }

    // ===== t6mp 00844ab0: setturretspinning(bool) =====
    // The entity of the reference (a reference of another class is the object error "not an entity"); it must be a turret or
    // a vehicle ("entity type '%s' is not a turret or vehicle"); s.lerp.eFlags2 bit 0x400000.
    void ScrCmd_SetTurretSpinning(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");                                       // 00844ad6 006303e0
            return;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        int spinning = GscVm.Scr_GetInt(inst, 0);
        if (TurretInfoOf(ent) == 0 && mem.U32(ent + (uint)GL.gentity_t.vehicle) == 0)
        {
            GscVm.Scr_Error(inst, $"entity type '{ScriptStringForFormat(mem.U16(ent + GE.classname))}' is not a turret or vehicle", false);
            return;
        }
        if (spinning != 0)
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x400000;
        else
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x400000u;
    }
}
