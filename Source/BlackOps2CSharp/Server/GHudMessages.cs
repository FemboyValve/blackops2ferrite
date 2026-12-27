using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: game messages and client HUD builtins -- iprintln*, announcement, allclientsprint / clientprint, the setclient*
// family, LUI notify events, menus, the winner / vote / round state the HUD reads. Each builtin is transcribed from t6mp
// (address in its banner; the dedicated server's reference named it and is the guide). Server commands go out through
// SV_GameSendServerCommand (t6mp 006b2920) with the retail command letters; Docs/T6HudPort.md "Server commands" lists
// every command format (the contract the client parses).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 006b2920: SV_GameSendServerCommand(clientNum, type, text) (server 00691ab0) =====
    // clientNum -1: every client (SV_SendServerCommand(NULL, type, "%s", text)); 0 <= n < level.maxclients: that client;
    // anything else: nothing.
    public void SV_GameSendServerCommand(int clientNum, int type, string text)
    {
        if (clientNum == -1)
        {
            SV_SendServerCommand(null, type, text);
            return;
        }
        if (clientNum >= 0 && clientNum < level_maxclients)
            SV_SendServerCommand(svs_clients[clientNum], type, text);
    }

    // ===== t6mp 0057df30: the method's entity (server 005e2f20) =====
    // A class other than 0 is the object error "not an entity" (error_index -1); else g_entities[entnum].
    uint EntityOfEntref(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");
            return 0;
        }
        return T6GameMemory.Ent(entref.entnum);
    }

    // The player-method prologue every PlayerCmd_* repeats (t6mp e.g. 00826536..0082657a): a class other than 0 is "not
    // an entity"; an entity without a client is the object error "entity %i is not a player".
    uint PlayerOfEntref(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");
            return 0;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_ObjectError(inst, $"entity {entref.entnum} is not a player");
        return ent;
    }

    static string CommandChar(int c) => ((char)c).ToString();

    /// <summary>The hud text of the builtin's parameters 0..count-1 (Scr_ConstructMessageString into a 0x400 buffer).</summary>
    string MessageOfAllParams(string context)
    {
        int last = (int)GscVm.Scr_GetNumParam(inst) - 1;
        return Scr_ConstructMessageString(0, last, context, 0x400);
    }

    // A sanitised value of a client command (t6mp 008273a0): the buffer cleared, at most 0x3ff characters copied up to the
    // first NUL; 0x92 (the right single quote) becomes ' (5a9510) and '"' becomes '.
    static string SanitizeCommandValue(string value)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < value.Length && i < 0x3ff; ++i)
        {
            char c = value[i];
            if (c == '\0')
                break;
            if (c == (char)0x92)
                c = '\'';
            if (c == '"')
                c = '\'';
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ===== t6mp 008273f0: the shared PlayerCmd_SetClientDvar body of the setclient* methods =====
    // Player prologue; the value is parameter 0: an istring goes through Scr_ConstructMessageString (context "Client Dvar
    // Value", parameters 0..count-1), any other type is Scr_GetString(0); sanitised; the server command
    // `^ <index> "<value>"` (type 1) to the client. The index selects the client-side setting: 0 aimlockonpitchstrength,
    // 1 ammocounterhide, 2 cgobjectivetext, 3 compass, 4 drawtalk, 5 fov, 6 hudhardcore, 7 playersprinttime,
    // 8 miniscoreboardhide, 9 numlives, 10 playerpushamount, 12 scriptmainmenu, 14 thirdpersonangle.
    void ClientSettingCommand(scr_entref_t entref, int index)
    {
        PlayerOfEntref(entref);
        string value;
        if (GscVm.Scr_GetType(inst, 0) == 3)
            value = MessageOfAllParams("Client Dvar Value");
        else
            value = S(GscVm.Scr_GetString(inst, 0));
        SV_GameSendServerCommand(entref.entnum, 1, $"{CommandChar(0x5e)} {index} \"{SanitizeCommandValue(value)}\"");
    }

    // ---- level / matchState members (t6mp level 02366b80) ----

    const int MatchArchived = GL.level_locals_t.matchState + GL.MatchState.archivedState;
    const int MatchBombTimerA = GL.level_locals_t.matchState + 0x8, MatchBombTimerB = GL.level_locals_t.matchState + 0xc;
    const int MatchRoundsPlayed = GL.level_locals_t.matchState + 0x10;
    const int MatchInitialPlayersConnected = GL.level_locals_t.matchState + GL.MatchState.unarchivedState + 0x3d;
    const int MatchTalkFlags = GL.level_locals_t.matchState + GL.MatchState.unarchivedState + 0x40;

    void RegisterHudMessages()
    {
        // ---- iprintln / iprintlnbold ----
        // 0083ccb0 / 0083cd10 iprintln(...) / iprintlnbold(...) (server GScr_IPrintLn 005e?...): the parameters 0..n-1 as
        // the "Game Message" string, the server command `; "<text>"` (bold: `< "<text>"`) to every client (type 0).
        Fn(0x0083ccb0, g => g.SV_GameSendServerCommand(-1, 0, $"{CommandChar(0x3b)} \"{g.MessageOfAllParams("Game Message")}\""));
        Fn(0x0083cd10, g => g.SV_GameSendServerCommand(-1, 0, $"{CommandChar(0x3c)} \"{g.MessageOfAllParams("Game Message")}\""));
        // 00826530 / 008265b0 player.iprintln / iprintlnbold (PlayerCmd_IPrintLn 00587?): the player prologue, then the
        // same command to that client (t6mp 0062aee0).
        Method(0x00826530, (g, e) =>
        {
            g.PlayerOfEntref(e);
            g.SV_GameSendServerCommand(e.entnum, 0, $"{CommandChar(0x3b)} \"{g.MessageOfAllParams("Game Message")}\"");
        });
        Method(0x008265b0, (g, e) =>
        {
            g.PlayerOfEntref(e);
            g.SV_GameSendServerCommand(e.entnum, 0, $"{CommandChar(0x3c)} \"{g.MessageOfAllParams("Game Message")}\"");
        });

        // ---- allclientsprint / clientprint ----
        // 00853a70 allclientsprint(text): `O "<text>"` to every client. 00853c50 clientprint(entity, text): the same to the
        // entity's client number ((ent - g_entities) / 0x31c; no client test).
        Fn(0x00853a70, g => g.SV_GameSendServerCommand(-1, 0, $"{CommandChar(0x4f)} \"{S(GscVm.Scr_GetString(g.inst, 0))}\""));
        Fn(0x00853c50, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            string text = S(GscVm.Scr_GetString(g.inst, 1));
            g.SV_GameSendServerCommand(T6GameMemory.EntNum(ent), 0, $"{CommandChar(0x4f)} \"{text}\"");
        });

        // ---- announcement ----
        // 00852210 announcement(text..., int): the text of parameters 0..n-2 ("Announcement"), the int Scr_GetInt(n-1):
        // `) "<text>" <int>` to every client. 00852270 clientannouncement(entity, text..., int): parameters 1..n-2, to the
        // entity's client.
        Fn(0x00852210, g =>
        {
            int n = (int)GscVm.Scr_GetNumParam(g.inst);
            string text = g.Scr_ConstructMessageString(0, n - 2, "Announcement", 0x400);
            int value = GscVm.Scr_GetInt(g.inst, (uint)(n - 1));
            g.SV_GameSendServerCommand(-1, 0, $"{CommandChar(0x29)} \"{text}\" {value}");
        });
        Fn(0x00852270, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            int n = (int)GscVm.Scr_GetNumParam(g.inst);
            string text = g.Scr_ConstructMessageString(1, n - 2, "Announcement", 0x400);
            int value = GscVm.Scr_GetInt(g.inst, (uint)(n - 1));
            g.SV_GameSendServerCommand(g.mem.I32(ent + GE.s_number), 0, $"{CommandChar(0x29)} \"{text}\" {value}");
        });

        // ---- the winner (configstring 0x15 "winner") ----
        // 00852110 setwinningplayer(player): value = entnum + 1. 00852190 setwinningteam(team): value = -team. Each sets the
        // "winner" key of configstring 0x15 when it differs (case-insensitive) from the current one.
        Fn(0x00852110, g => g.SetWinner(g.mem.I32(g.Scr_GetEntity(0) + GE.s_number) + 1));
        Fn(0x00852190, g => g.SetWinner(-g.Scr_GetTeam(0)));

        // 008522e0 getteamscore(team) (GScr_GetTeamScore 005e?): level.teamScores[team].
        Fn(0x008522e0, g =>
        {
            int team = g.Scr_GetTeam(0);
            GscVm.Scr_AddInt(g.inst, g.LevelI32(GL.level_locals_t.teamScores + team * 4));
        });

        // ---- names ----
        // 00852380 setclientnamemode("auto_change" | "manual_change"): level.manualNameChange = 0 / 1, else "Unknown mode".
        Fn(0x00852380, g =>
        {
            ushort mode = (ushort)GscVm.Scr_GetConstString(g.inst, 0);
            if (mode == g.scr_const["auto_change"])
                g.LevelI32(GL.level_locals_t.manualNameChange) = 0;
            else if (mode == g.scr_const["manual_change"])
                g.LevelI32(GL.level_locals_t.manualNameChange) = 1;
            else
                GscVm.Scr_Error(g.inst, "Unknown mode", false);
        });
        // 008523d0 updateclientnames(): only in manual mode ("Only works in [manual_change] mode"); every connected client
        // whose name differs from sess.newnetname takes it (I_strncpyz 0x20) and ClientUserinfoChanged(i) runs.
        Fn(0x008523d0, g => g.UpdateClientNames());

        // ---- match state the HUD reads ----
        // 00853700 setroundsplayed(n): matchState + 0x10. 00853720 setinitialplayersconnected(): the unarchived byte +0x3d = 1.
        Fn(0x00853700, g => g.LevelI32(MatchRoundsPlayed) = GscVm.Scr_GetInt(g.inst, 0));
        Fn(0x00853720, g => g.mem.U8(T6GameMemory.Level(MatchInitialPlayersConnected)) = 1);
        // 00853670 setbombtimer(name, value): "A" / "primary" -> matchState + 8, "B" / "secondary" -> + 0xc (case-insensitive).
        Fn(0x00853670, g =>
        {
            string name = S(GscVm.Scr_GetString(g.inst, 0));
            int value = GscVm.Scr_GetInt(g.inst, 1);
            if (Same(name, "A") || Same(name, "primary"))
                g.LevelI32(MatchBombTimerA) = value;
            else if (Same(name, "B") || Same(name, "secondary"))
                g.LevelI32(MatchBombTimerB) = value;
            else
                GscVm.Scr_Error(g.inst, $"GScr_SetBombTimer: Unknown bomb timer name {name}", false);
        });
        // 00853730 setmatchtalkflag(name, value): the unarchived talkFlags bit of the name; an unknown name is
        // "GScr_SetMatchTalkFlag: Couldn't find a matching bit for flag name : %s ".
        Fn(0x00853730, g =>
        {
            string name = S(GscVm.Scr_GetString(g.inst, 0));
            int value = GscVm.Scr_GetInt(g.inst, 1);
            (string flag, int bit)[] table =
            [
                ("EveryoneHearsEveryone", 1), ("DeadChatWithDead", 2), ("DeadChatWithTeam", 4), ("DeadHearTeamLiving", 8),
                ("DeadHearAllLiving", 0x10), ("DeadHearKiller", 0x20), ("KillersHearVictim", 0x40),
            ];
            foreach (var (flag, bit) in table)
            {
                if (!Same(name, flag))
                    continue;
                if (value != 0)
                    g.LevelI32(MatchTalkFlags) |= bit;
                else
                    g.LevelI32(MatchTalkFlags) &= ~bit;
                return;
            }
            GscVm.Scr_Error(g.inst, $"GScr_SetMatchTalkFlag: Couldn't find a matching bit for flag name : {name} ", false);
        });
        // 00855650 / 00855680 setteamspyplane / getteamspyplane, 008556a0 / 008556d0 setteamsatellite / getteamsatellite:
        // level.teamHasSpyplane[team] / teamHasSatellite[team].
        Fn(0x00855650, g => g.TeamValueSet(GL.level_locals_t.teamHasSpyplane));
        Fn(0x00855680, g => g.TeamValueGet(GL.level_locals_t.teamHasSpyplane));
        Fn(0x008556a0, g => g.TeamValueSet(GL.level_locals_t.teamHasSatellite));
        Fn(0x008556d0, g => g.TeamValueGet(GL.level_locals_t.teamHasSatellite));

        // ---- votes (configstrings 0xf time, 0x10 text, 0x11 yes, 0x12 no) ----
        // 00853ad0 setvotestring(text): cs 0x10 = text, then 0xf / 0x11 / 0x12 from level.voteTime / voteYes / voteNo.
        // 00853b30 setvotetime(n): cs 0xf = n, then 0x11 / 0x12 from the level. 00853b90 setvoteyescount(n): 0x11 = n, 0x12 from
        // the level. 00853bd0 setvotenocount(n): 0x12 = n.
        Fn(0x00853ad0, g =>
        {
            g.SV_SetConfigstring(0x10, S(GscVm.Scr_GetString(g.inst, 0)));
            g.SV_SetConfigstring(0xf, g.LevelI32(GL.level_locals_t.voteTime).ToString());
            g.SV_SetConfigstring(0x11, g.LevelI32(GL.level_locals_t.voteYes).ToString());
            g.SV_SetConfigstring(0x12, g.LevelI32(GL.level_locals_t.voteNo).ToString());
        });
        Fn(0x00853b30, g =>
        {
            g.SV_SetConfigstring(0xf, GscVm.Scr_GetInt(g.inst, 0).ToString());
            g.SV_SetConfigstring(0x11, g.LevelI32(GL.level_locals_t.voteYes).ToString());
            g.SV_SetConfigstring(0x12, g.LevelI32(GL.level_locals_t.voteNo).ToString());
        });
        Fn(0x00853b90, g =>
        {
            g.SV_SetConfigstring(0x11, GscVm.Scr_GetInt(g.inst, 0).ToString());
            g.SV_SetConfigstring(0x12, g.LevelI32(GL.level_locals_t.voteNo).ToString());
        });
        Fn(0x00853bd0, g => g.SV_SetConfigstring(0x12, GscVm.Scr_GetInt(g.inst, 0).ToString()));

        // ---- the setclient* methods (indices of ClientSettingCommand) ----
        Method(0x008274d0, (g, e) => g.ClientSettingCommand(e, 0));     // setclientaimlockonpitchstrength
        Method(0x008274f0, (g, e) => g.ClientSettingCommand(e, 1));     // setclientammocounterhide
        Method(0x00827510, (g, e) => g.ClientSettingCommand(e, 2));     // setclientcgobjectivetext
        Method(0x00827530, (g, e) => g.ClientSettingCommand(e, 3));     // setclientcompass
        Method(0x00827550, (g, e) => g.ClientSettingCommand(e, 4));     // setclientdrawtalk
        Method(0x00827570, (g, e) => g.ClientSettingCommand(e, 5));     // setclientfov
        Method(0x00827590, (g, e) => g.ClientSettingCommand(e, 6));     // setclienthudhardcore
        Method(0x008275b0, (g, e) => g.ClientSettingCommand(e, 7));     // setclientplayersprinttime
        Method(0x008275d0, (g, e) => g.ClientSettingCommand(e, 8));     // setclientminiscoreboardhide
        Method(0x008275f0, (g, e) => g.ClientSettingCommand(e, 9));     // setclientnumlives
        Method(0x00827610, (g, e) => g.ClientSettingCommand(e, 10));    // setclientplayerpushamount
        Method(0x00827630, (g, e) => g.ClientSettingCommand(e, 12));    // setclientscriptmainmenu
        Method(0x00827650, (g, e) => g.ClientSettingCommand(e, 14));    // setclientthirdpersonangle
        // 00827670 setclientthirdperson(int): the player prologue, then client + 0x84 (a byte of the playerState) =
        // (Scr_GetInt(0) != 0).
        Method(0x00827670, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            uint client = g.mem.U32(ent + GE.client);
            g.mem.U8(client + 0x84) = (byte)(GscVm.Scr_GetInt(g.inst, 0) != 0 ? 1 : 0);
        });
        // 008276e0 setclientprofilevar(name, value): see SetClientProfileVar.
        Method(0x008276e0, (g, e) => g.SetClientProfileVar(e));
        // 00827840 setclientuivisibilityflag(name, value): the clientState's uiVisibilityFlags (client + 0x5604) bit of
        // "hud_visible" 0, "g_compassShowEnemies" 1, "radar_client" 2, "killcam_nemesis" 3; else "PlayerCmd_SetClientFlag:
        // Couldn't find a matching bit for flag name : %s ".
        Method(0x00827840, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            string name = S(GscVm.Scr_GetString(g.inst, 0));
            int value = GscVm.Scr_GetInt(g.inst, 1);
            int bit;
            if (Same(name, "hud_visible")) bit = 0;
            else if (Same(name, "g_compassShowEnemies")) bit = 1;
            else if (Same(name, "radar_client")) bit = 2;
            else if (Same(name, "killcam_nemesis")) bit = 3;
            else
            {
                GscVm.Scr_Error(g.inst, $"PlayerCmd_SetClientFlag: Couldn't find a matching bit for flag name : {name} ", false);
                return;
            }
            uint flags = g.mem.U32(ent + GE.client) + ClientStateUiVisibilityFlags;
            if (value != 0)
                g.mem.U32(flags) |= 1u << bit;
            else
                g.mem.U32(flags) &= ~(1u << bit);
        });

        // ---- LUI notify events ----
        // 00842210 luinotifyevent(event, [count, args...]) to every client; 00653b70 player.luinotifyevent (the entity must
        // be a player: "LUINotifyEvent: entity must be a player entity"); 00858170 player.luinotifyeventtospectators.
        Fn(0x00842210, g => g.LuiNotifyEvent(-1, false));
        Method(0x00653b70, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_Error(g.inst, "LUINotifyEvent: entity must be a player entity", false);
            g.LuiNotifyEvent(g.mem.I32(ent + GE.s_number), false);
        });
        Method(0x00858170, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_Error(g.inst, "LUINotifyEvent: entity must be a player entity", false);
            g.LuiNotifyEvent(g.mem.I32(ent + GE.s_number), true);
        });

        // ---- menus ----
        Method(0x00825b10, (g, e) => g.OpenMenu(e, withMouse: true));
        Method(0x00825c30, (g, e) => g.OpenMenu(e, withMouse: false));
        // 00825cf0 closemenu(): `M` (type 1) to the player. 00825d70 closeingamemenu(): `@` to the player (t6mp first calls
        // 00668d20, an integrity-check stub of the shipped binary: PORT-OMITTED, no game state).
        Method(0x00825cf0, (g, e) =>
        {
            g.PlayerOfEntref(e);
            g.SV_GameSendServerCommand(e.entnum, 1, CommandChar(0x4d));
        });
        Method(0x00825d70, (g, e) =>
        {
            g.PlayerOfEntref(e);
            g.PortOmitted(0x00668d20, "closeingamemenu integrity check", "a tamper-check stub of the shipped binary (no game state)");
            g.SV_GameSendServerCommand(e.entnum, 1, CommandChar(0x40));
        });

        // ---- player state the HUD shows ----
        // 00853640 setplayercurrentstreak(n): client + 0x5600 (clientState/pers streak) = Scr_GetInt(0); the entity is the
        // method's (0057df30: no client test; a client-less entity would fault in retail).
        Method(0x00853640, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            g.mem.I32(g.mem.U32(ent + GE.client) + 0x5600) = GscVm.Scr_GetInt(g.inst, 0);
        });
        // 00909e90 as a method (setplayercurrentobjective): the empty stub.
        if (!GscNatives.IsRegistered(0x00909e90, method: true))
            Method(0x00909e90, (g, e) => { });

        Fn(0x0084c8d0, g => g.ScriptObituary());
        Fn(0x00473d30, g => g.ScriptReviveObituary());

        RegisterHudHints();
        RegisterHudMap();
    }

    // Actual client 0084c8d0 (server 005d6fc0): broadcast EV_OBITUARY.
    // weaponModel selects whether eventParm is a packed weapon or a MOD icon.
    void ScriptObituary()
    {
        uint weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 2)));
        T6WeaponDef def = WeaponDefs.Def(weapon);
        int mod = G_MeansOfDeathFromScriptParam(3);
        uint victim = Scr_GetEntity(0);
        uint temp = G_TempEntity([0f, 0f, 0f], 0x76);
        mem.U16(temp + (uint)GL.entityState_s.otherEntityNum) = (ushort)mem.I32(victim + GE.s_number);
        uint attacker = GscVm.Scr_GetType(inst, 1) == 1 && GscVm.Scr_GetPointerType(inst, 1) == VarEntity
            ? Scr_GetEntity(1) : 0;
        mem.U16(temp + (uint)GL.entityState_s.attackerEntityNum) =
            attacker == 0 ? (ushort)0x3fe : (ushort)mem.I32(attacker + GE.s_number);
        mem.U8(temp + GE.r_svFlags) = 8;
        bool weaponIcon = mod switch
        {
            Mod.Impact => def.impactType == 15,
            Mod.Melee => def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD,
            Mod.HeadShot or Mod.Suicide or Mod.Falling or Mod.Crush => false,
            _ => true,
        };
        mem.U32(temp + (uint)GL.entityState_s.eventParm) = weaponIcon ? weapon : (uint)(mod & 0xffff);
        mem.U8(temp + (uint)GL.entityState_s.weaponModel) = weaponIcon ? (byte)1 : (byte)0;
    }

    // Actual client 00473d30 (server 005d71b0): only the revived player's
    // team receives EV_REVIVE_OBITUARY, using the source client exclusion mask.
    void ScriptReviveObituary()
    {
        uint player = Scr_GetEntity(0);
        if (mem.U16(player + GE.s_eType) != 1)
        {
            GscVm.Scr_Error(inst, "Can only call ReviveObituary on player entities", false);
            return;
        }
        uint client = mem.U32(player + GE.client);
        uint temp = G_TempEntity([0f, 0f, 0f], 0x77);
        mem.U32(temp + (uint)GL.entityState_s.clientMask) = uint.MaxValue;
        mem.U32(temp + (uint)GL.entityState_s.eventParms) = (uint)(mem.I32(client + GL.playerState_s.clientNum) & 0xffff);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        for (int slot = 0; slot < level_num_entities; ++slot)
        {
            uint candidate = T6GameMemory.Ent(slot), otherClient = mem.U32(candidate + GE.client);
            if (otherClient == 0 || mem.I32(otherClient + GC.sess_cs + GL.clientState_s.team) != team) continue;
            int clientNum = mem.I32(otherClient + GL.playerState_s.clientNum);
            mem.U32(temp + (uint)GL.entityState_s.clientMask + (uint)(clientNum >> 5) * 4) &= ~(1u << (clientNum & 31));
        }
    }

    /// <summary>clientState_s.uiVisibilityFlags (cs + 0x114, cs = client + 0x54f0).</summary>
    const uint ClientStateUiVisibilityFlags = 0x54f0 + 0x114;

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void TeamValueSet(int levelArray)
    {
        int value = GscVm.Scr_GetInt(inst, 1);
        int team = Scr_GetTeam(0);
        LevelI32(levelArray + team * 4) = value;
    }

    void TeamValueGet(int levelArray)
    {
        int team = Scr_GetTeam(0);
        GscVm.Scr_AddInt(inst, LevelI32(levelArray + team * 4));
    }

    // ===== t6mp 00852110 / 00852190 tails: the "winner" key of configstring 0x15 =====
    void SetWinner(int value)
    {
        string current = SV_GetConfigstring(0x15);
        string text = value.ToString();
        if (!Same(Info_ValueForKey(current, "winner"), text))
            SV_SetConfigstring(0x15, Info_SetValueForKey(current, "winner", text));
    }

    // ===== t6mp 008523d0: GScr_UpdateClientNames =====
    void UpdateClientNames()
    {
        if (LevelI32(GL.level_locals_t.manualNameChange) == 0)
            GscVm.Scr_Error(inst, "Only works in [manual_change] mode", false);
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Client(i);
            if (mem.I32(client + GC.sess_connected) != 2)
                continue;
            uint name = client + 0x5534, newName = client + (uint)GC.sess_newnetname;
            if (CStringEquals(name, newName))
                continue;
            mem.Bytes(name, 0x20).Clear();
            for (int k = 0; k < 0x1f && mem.U8(newName + (uint)k) != 0; ++k)
                mem.U8(name + (uint)k) = mem.U8(newName + (uint)k);
            ClientUserinfoChanged(i);
        }
    }

    bool CStringEquals(uint a, uint b)
    {
        for (uint i = 0; ; ++i)
        {
            byte x = mem.U8(a + i), y = mem.U8(b + i);
            if (x != y)
                return false;
            if (x == 0)
                return true;
        }
    }

    // ===== t6mp 0063e250: LUINotifyEvent(clientNum, toSpectators) (server 005e?) =====
    // Parameter 0 is the event name (an istring looked up in the localized-string configstrings 0x1e8..: "LUI NOTIFY EVENT
    // ERROR:"; not found: "Error sending LUI notify event: LUI event name (string) is not precached."; an undefined
    // parameter 0 is event 0). With more than one parameter, parameter 1 is the count of the rest ("Argument and parameter
    // count mismatch. args: %d paramters: %d"). The command is `D <event> <count>` followed by each further parameter
    // (an istring: its configstring index; an int: itself; anything else "GScr_LUINotifyEvent: Expected Istrings or
    // integers only.") as " <n>"; sent to the client (type 1), or to every spectator of that client (5e2090).
    void LuiNotifyEvent(int clientNum, bool toSpectators)
    {
        int count = (int)GscVm.Scr_GetNumParam(inst);
        int eventIndex = 0;
        int rest = 0;
        if (count == 0)
        {
            GscVm.Scr_Error(inst, "Error need at least one argument for LUINotifyEvent.", false);
            return;
        }
        if (GscVm.Scr_GetType(inst, 0) != 0)
        {
            eventIndex = G_FindConfigstringIndex(S(GscVm.Scr_GetIString(inst, 0)), 0x1e8, 0x200, false, "LUI NOTIFY EVENT ERROR:");
            if (eventIndex == 0)
            {
                GscVm.Scr_Error(inst, "Error sending LUI notify event: LUI event name (string) is not precached.", false);
                return;
            }
        }
        if (count > 1)
        {
            rest = GscVm.Scr_GetInt(inst, 1);
            if (count != rest + 2)
            {
                GscVm.Scr_Error(inst, $"Argument and parameter count mismatch. args: {count} paramters: {rest + 2}", false);
                return;
            }
        }
        var sb = new StringBuilder($"{CommandChar(0x44)} {eventIndex} {rest}");
        for (int i = 2; count > 2 && i < count; ++i)
        {
            int type = GscVm.Scr_GetType(inst, (uint)i);
            int value;
            if (type == 3)
                value = G_FindConfigstringIndex(S(GscVm.Scr_GetIString(inst, (uint)i)), 0x1e8, 0x200, false, "LUI NOTIFY EVENT ERROR:");
            else if (type == 7)
                value = GscVm.Scr_GetInt(inst, (uint)i);
            else
            {
                GscVm.Scr_Error(inst, "GScr_LUINotifyEvent: Expected Istrings or integers only.", false);
                return;
            }
            sb.Append(' ').Append(value);
        }
        string command = sb.Length > 0xff ? sb.ToString(0, 0xff) : sb.ToString();
        if (toSpectators)
            SendToSpectatorsOf(clientNum, 0, command);
        else
            SV_GameSendServerCommand(clientNum, 1, command);
    }

    // ===== t6mp 005e2090: send a server command to every spectator following a client =====
    // (clientNum -1: nothing.) Every client whose spectator target (client + 0x5680) is clientNum and whose team (0x54f4) is 9.
    void SendToSpectatorsOf(int clientNum, int type, string text)
    {
        if (clientNum == -1)
            return;
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Client(i);
            if (mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.spectatorClient)) == clientNum && mem.I32(client + ClientSessTeam) == 9)
                SV_GameSendServerCommand(i, type, text);
        }
    }

    // ===== t6mp 00454ab0: G_MenuIndex(name) (server 005a?) =====
    // The first of the 32 menu configstrings (0x80a..) that equals the name (case-insensitive); none: the script error
    // "Menu '%s' was not precached\n" and 0.
    int G_MenuIndex(string name)
    {
        for (int i = 0; i < 0x20; ++i)
            if (Same(SV_GetConfigstring(0x80a + i), name))
                return i;
        GscVm.Scr_Error(inst, $"Menu '{name}' was not precached\n", false);
        return 0;
    }

    // ===== t6mp 00825b10 / 00825c30: openmenu / openmenunomouse =====
    // Only for a connected client (sess.connected == 2; else 0 is returned): the menu index, `N <index>` (without a mouse:
    // `N <index> 1`); openmenu then sends the LUI event "open_ingame_menu" (`D <event> 1 <index>`) or fails with "Error
    // sending LUI notify event: LUI event name open_ingame_menu is not precached."; 1 is returned.
    void OpenMenu(scr_entref_t entref, bool withMouse)
    {
        uint ent = PlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + GC.sess_connected) != 2)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        int menu = G_MenuIndex(S(GscVm.Scr_GetString(inst, 0)));
        if (withMouse)
        {
            SV_GameSendServerCommand(entref.entnum, 1, $"{CommandChar(0x4e)} {menu}");
            int eventIndex = G_FindConfigstringIndex("open_ingame_menu", 0x1e8, 0x200, false, "LUI NOTIFY EVENT ERROR:");
            if (eventIndex == 0)
            {
                GscVm.Scr_Error(inst, "Error sending LUI notify event: LUI event name open_ingame_menu is not precached.", false);
                return;
            }
            SV_GameSendServerCommand(entref.entnum, 1, $"{CommandChar(0x44)} {eventIndex} 1 {menu}");
            GscVm.Scr_AddInt(inst, 1);
            return;
        }
        SV_GameSendServerCommand(entref.entnum, 1, $"{CommandChar(0x4e)} {menu} 1");
        GscVm.Scr_AddInt(inst, 1);
    }

    // ===== t6mp 008276e0: PlayerCmd_SetClientProfileVar =====
    // Player prologue; the name Scr_GetString(0), the value an istring (Scr_ConstructMessageString, parameters 1..n-1,
    // context "Client Profile Value") or Scr_GetString(1); the name must be a profile variable (t6mp 0040f410: the
    // gamer-profile setting table lookup -- NOT ported: loud trap when reached); the command `` ` <name> "<value>"``.
    void SetClientProfileVar(scr_entref_t entref)
    {
        PlayerOfEntref(entref);
        throw Trap(0x0040f410, "setclientprofilevar: the profile variable name lookup (gamer profile settings) is not ported");
    }
}
