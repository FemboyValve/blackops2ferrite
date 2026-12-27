using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// G4 stats lane (Docs/T6HudPort.md "Stats"): the server-side stat builtins -- getdstat / setdstat / adddstat /
// addplayerstat / addweaponstat ... -- transcribed from t6mp under their handler addresses.
//
// How retail holds the stats (t6mp, measured): there is NO per-client DStat buffer in gclient_t or level. A client's
// stats live in the Demonware-fed LiveStorage buffers (t6mp 0291c0c0 svs.clients[n] + 0x40298 / 0x4c6b8 ... for the
// derived per-client tables, the stats DDL ddl_mp/stats.ddl via g_statsDDL 02f5ef1c, LuiCodEngine.LiveStats_SetupStates);
// every stat builtin therefore starts with the session gates below and does nothing unless the match is an ONLINE
// PUBLIC game (Com_SessionMode: sSessionModeState bit 2 set and bit 3 clear, t6mp 006ec760 -> 0040ca80) or, for the
// bonus-card / weapon / rank paths, an online game (bit 2, t6mp 0043e970) that is not a private online game (0052f750).
// A system-link host (session mode 1) and an offline host never reach a buffer: the builtins return at the gate
// (getdstat / getdstatarraycount answer int 0). The Demonware stat buffers are not modelled by the port
// (LiveStats.cs), so every arm past a gate is a loud trap naming the first untranscribed t6mp call.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- the session gates (t6mp) ----

    /// <summary>Com_SessionMode_IsMode(mode) (t6mp 0064a740): (1 &lt;&lt; mode) &amp; sSessionModeState.</summary>
    bool Com_SessionMode_IsMode(int mode) => (env_.SessionModeState() & (1u << (mode & 0x1f))) != 0;

    /// <summary>Com_GameMode_IsMode(mode) (t6mp 005b44c0): (1 &lt;&lt; mode) &amp; sGameModeState.</summary>
    bool Com_GameMode_IsMode(int mode) => (env_.GameModeState() & (1u << (mode & 0x1f))) != 0;

    /// <summary>Com_SessionMode_IsOnlineGame (t6mp 0043e970): sSessionModeState bit 2.</summary>
    bool Com_SessionMode_IsOnlineGame() => (env_.SessionModeState() & 4) != 0;

    readonly HashSet<uint> onlineGapsLogged_ = [];

    /// <summary>NOT RETAIL: an online-game arm whose only effect is a write into the account stats / match telemetry that the port has no backend for
    /// (the Demonware stats buffer, the match recorder DDL, the uploads). Retail runs it; the port returns, so an online match plays on, and logs
    /// the first call of each site. The effect on the local account stats is a scheduled gap, not an accepted limit.</summary>
    void OnlineGap(uint t6mpAddress, string what)
    {
        if (onlineGapsLogged_.Add(t6mpAddress))
            env_.Print(0, $"online game: {what} is not applied (t6mp {t6mpAddress:x8}, no stats backend)\n", 0);
    }

    /// <summary>Com_SessionMode_IsPrivateOnlineGame (t6mp 0052f750): bit 2 and bit 3.</summary>
    bool Com_SessionMode_IsPrivateOnlineGame()
    {
        uint state = env_.SessionModeState() & 0xff;
        return (state & 4) != 0 && ((state >> 3) & 1) != 0;
    }

    /// <summary>The online public game test (t6mp 006ec760: `bl = 1; return 0040ca80() ? bl : 0`; 0040ca80 =
    /// sSessionModeState byte: bit 2 set and bit 3 clear).</summary>
    bool Com_SessionMode_IsOnlinePublicGame()
    {
        uint state = env_.SessionModeState() & 0xff;
        return (state & 4) != 0 && (state & 8) == 0;
    }

    /// <summary>The stat-tracking dvar tests (t6mp 00478710 on the dvar pointer: NULL false, bool dvars their byte).</summary>
    bool StatDvar(string name) => DvarBool(name);

    // ---- the entity every stat method starts with ----

    // The method's entity: a class other than 0 is the script error "not an entity" (error_index -1, Scr_ObjectError;
    // t6mp 006303e0 with the string at c43d0c); a non-client entity the Scr_Error (the builtin's own text, force 0).
    uint StatEntity(scr_entref_t entref, string notAPlayer)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, notAPlayer, false);
        return ent;
    }

    internal void RegisterStats()
    {
        RegisterStatBuiltins();
        RegisterRankBuiltins();
    }

    void RegisterStatBuiltins()
    {
        // 00845760 getdstat(path...) (GScr_GetDStat): the entity, the gates (session mode 1 / game mode 2: int 0), the path
        // (outparamcount parameters), then by the member's DDL type the value from the client's buffer.
        Method(0x00845760, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "getdstat: entity must be a player entity");
            g.GScr_GetDStat(ent);
        });
        // 00845920 getdstatarraycount(path...): the same gates, then the array member's count.
        Method(0x00845920, (g, entref) =>
        {
            g.StatEntity(entref, "getdstat: entity must be a player entity");
            g.GScr_GetDStatArrayCount();
        });
        // 008459d0 setdstat(path..., value) / 008469b0 adddstat(path..., delta): scr_disableSetDStat or no stats to set: nothing (GStatsDdl.cs).
        Method(0x008459d0, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "setdstat: entity must be a player entity");
            g.GScr_SetDStat(ent);
        });
        Method(0x008469b0, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "AddDStat: entity must be a player entity");
            g.GScr_AddDStat(ent);
        });
        // 008467a0 addplayerstat(name..., delta): scr_disableStatTracking or not an online public game: nothing; the
        // path parameters (all but the last two) must be strings or integers ("AddPlayerStat: Expected strings or
        // integers only."), then AddPlayerStat (008463d0) into the buffer.
        Method(0x008467a0, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "AddPlayerStat: entity must be a player entity");
            if (g.StatDvar("scr_disableStatTracking") || !g.Com_SessionMode_IsOnlinePublicGame())
                return;
            g.AddPlayerStatOnline(ent, "AddPlayerStat", 0x008467a0, 2, true);
        });
        // 00846970 addplayerstatwithgametype / 00846990 addgametypestat: AddPlayerStatWithGameType (00846870) with the
        // second-parameter flag 1 / 0 (the flag only selects the extra AddPlayerStat call).
        Method(0x00846970, (g, entref) => g.AddPlayerStatWithGameType(entref, true));
        Method(0x00846990, (g, entref) => g.AddPlayerStatWithGameType(entref, false));
        // 00846a60 addbonuscardstat(bonuscard, ..., loadoutClass ...): online game and not private online, and the
        // client not excluded by 00607480; then the value checks and the stat update.
        Method(0x00846a60, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "AddBonusCardStat: entity must be a player entity");
            g.GScr_AddBonusCardStat(ent);
        });
        // 00846c00 addweaponstat(weapon, stat, delta ...): the entity (a bare Scr_GetEntity-style read of the method's
        // entref), then the online-game gate; the arm past it (weapon lookup 0083f1f0, 008402a0 / 008461d0 / 0064a260)
        // updates the weapon stats.
        Method(0x00846c00, (g, entref) =>
        {
            uint ent = g.StatEntity(entref, "AddWeaponStat: entity must be a player entity");
            g.GScr_AddWeaponStat(ent);
        });
        // 00846f50 trackweaponfirenative(weapon, ...): a plain function-style method (entref on the stack): not an online
        // game: nothing; else the weapon shot counters.
        Method(0x00846f50, (g, entref) =>
        {
            if (!g.Com_SessionMode_IsOnlineGame())
                return;
            uint ent = g.StatEntity(entref, "trackweaponfirenative: entity must be a player entity");
            if (g.inst.gScrVmPub.outparamcount != 4)
                return;
            g.TrackWeaponFireNative(ent);
        });
        // 00845e40 updatestatratio(ratioName, numerator, denominator): scr_disableStatTracking or not an online public
        // game: nothing; the three parameters (from the end of the list) must be strings or integers ("UpdateStatRatio:
        // Expected strings or integers only."), then the ratio update through 0083eff0 / 0083f150 / 0083f030 / 0083f1a0.
        Method(0x00845e40, (g, entref) =>
        {
            g.StatEntity(entref, "UpdateStatRatio: entity must be a player entity");
            if (g.StatDvar("scr_disableStatTracking") || !g.Com_SessionMode_IsOnlinePublicGame())
                return;
            g.UpdateStatRatioOnline(g.StatEntity(entref, "UpdateStatRatio: entity must be a player entity"));
        });
        // 00826ce0 incrementplayerstat(name, amount): "entity %i is not a player" (Scr_ObjectError) for a non-client; an
        // online game with the dvar 02562bc8 set records the stat (006cbc50: Demonware); else nothing.
        Method(0x00826ce0, (g, entref) =>
        {
            if (entref.classnum != 0)
                GscVm.Scr_ObjectError(g.inst, "not an entity");
            else if (g.mem.U32(T6GameMemory.Ent(entref.entnum) + GE.client) == 0)
                GscVm.Scr_ObjectError(g.inst, $"entity {entref.entnum} is not a player");
            if (g.Com_SessionMode_IsOnlineGame() && g.DvarBool("sv_running"))
                g.OnlineGap(0x006cbc50, "incrementplayerstat: MatchRecorder_IncrementPlayerStat (match telemetry, no stat write)");
        });
    }

    // ===== t6mp 00846870: AddPlayerStatWithGameType(entref, withGameType) =====
    // Gates as addplayerstat (scr_disableStatTracking, online public), the delta (0083ebf0) and the name parameter at
    // outparamcount - 2 must be a string or an integer ("AddPlayerStatWithGameType: Expected strings or integers
    // only."), AddPlayerStat (008463d0) when the flag is set and the gametype stat (0083f7b0).
    void AddPlayerStatWithGameType(scr_entref_t entref, bool withGameType)
    {
        _ = withGameType;
        uint ent = StatEntity(entref, "AddPlayerStatWithGameType: entity must be a player entity");
        if (StatDvar("scr_disableStatTracking") || !Com_SessionMode_IsOnlinePublicGame())
            return;
        AddPlayerStatOnline(ent, "AddPlayerStatWithGameType", 0x00846870, 2, withGameType);
    }

    // The shared online arm of the add*stat methods: 0083ebf0 reads the delta (the last parameter: float 6 or integer
    // 7, else "addweaponstat: Expected floats or integers only." -- the text is the shared helper's), the path element
    // at outparamcount - back must be a string or an integer, then the stat record.
    void AddPlayerStatOnline(uint ent, string who, uint site, int back, bool addPlayerStat)
    {
        int count = (int)inst.gScrVmPub.outparamcount;
        int deltaType = GscVm.Scr_GetType(inst, (uint)(count - 1));
        if (deltaType != VAR_FLOAT && deltaType != VAR_INTEGER)
        {
            GscVm.Scr_Error(inst, "addweaponstat: Expected floats or integers only.", false);
            return;
        }
        int type = GscVm.Scr_GetType(inst, (uint)(count - back));
        if (type != VAR_STRING && type != VAR_INTEGER)
        {
            GscVm.Scr_Error(inst, $"{who}: Expected strings or integers only.", false);
            return;
        }
        // 005c1280 / 00846870: the value (GetStatValueFromParams), the name and GScr_AddPlayerStatInternal (GStatsDdl.cs) on the client's own stats.
        if (addPlayerStat && GetStatValueFromParams(0, out uint add))
        {
            uint name = GscVm.Scr_GetConstString(inst, (uint)(count - back));
            GScr_AddPlayerStatInternal(ent, mem.I32(ent + GE.s_number), name == 0 ? "" : System.Text.Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(name)), add);
        }
        if (site == 0x00846870 && GetStatValueFromParams(0, out uint typedAdd))
        {
            uint typedName = GscVm.Scr_GetConstString(inst, (uint)(count - back));
            string typedText = typedName == 0 ? "" : System.Text.Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(typedName));
            GScr_AddGameTypeStatInternal(ent, mem.I32(ent + GE.s_number), typedText, typedAdd);
            if ((env_.SessionModeState() & 0x10) != 0)
                OnlineGap(0x005c11c0, $"{who}: the gametype group stat of Zombies");
        }
    }

    // The 00845e40 online arm: parameters count-3 and count-2 and count-1 (string or integer, each with its own error).
    void UpdateStatRatioOnline(uint ent)
    {
        int count = (int)inst.gScrVmPub.outparamcount;
        for (int back = 3; back >= 1; --back)
        {
            int type = GscVm.Scr_GetType(inst, (uint)(count - back));
            if (type != VAR_STRING && type != VAR_INTEGER)
            {
                GscVm.Scr_Error(inst, "UpdateStatRatio: Expected strings or integers only.", false);
                return;
            }
        }
        string NameAt(int back) => System.Text.Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(GscVm.Scr_GetConstString(inst, (uint)(count - back))));
        UpdateStatRatioNames(ent, NameAt(3), NameAt(2), NameAt(1));
    }
}
