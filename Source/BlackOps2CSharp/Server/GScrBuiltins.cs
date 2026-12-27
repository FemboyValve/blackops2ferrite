using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// The server game's builtins (G2): the entity / player / level builtins of the t6mp tables (GscBuiltins.g.cs) the TDM
// flow reaches, registered under their t6mp handler addresses into the plugin's GscNatives. Lane E owns the common
// builtins (GscBuiltinsCommon*.cs); HUD / objectives / iprintln belong to G4 and weapons to G5 (their handlers stay
// loud traps until those lanes land).
//
// Retail handlers read their instance from the code; GscNatives passes the instance and the handler reaches the
// server game through it (one server game per process, as retail's globals).
// ============================================================================

internal sealed partial class T6ServerGame
{
    static readonly object s_builtinGate = new();
    static bool s_builtinsRegistered;

    /// <summary>The server game whose script instance runs (retail's globals: one server per process).</summary>
    static T6ServerGame? s_current;

    static T6ServerGame G(GscInstance inst) =>
        s_current is { } g && g.inst == inst ? g : throw new GscTrapException(0, "a server builtin ran outside the server game");

    static void Fn(uint address, Action<T6ServerGame> body) =>
        GscNatives.Register(address, (GscBuiltinFunction)(inst => body(G(inst))));

    static void Method(uint address, Action<T6ServerGame, scr_entref_t> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((inst, entref) => body(G(inst), entref)));

    void RegisterServerBuiltins()
    {
        s_current = this;
        lock (s_builtinGate)
        {
            if (s_builtinsRegistered)
                return;
            s_builtinsRegistered = true;
            RegisterPrecache();
            RegisterMatch();
            RegisterGame();
            RegisterEntities();
            RegisterActorSpawnMethods();
            RegisterActorEnumerationBuiltins();
            RegisterActorGoalMethods();
            RegisterServerScriptedAnimationMethods();
            RegisterZombieActorAsdMethods();                                                // GActorAsdMethods.cs
            RegisterZombieActorQueryMethods();                                              // GActorQueryMethods.cs
            RegisterActorCustomAnimMethods();                                               // GActorCustomAnim.cs
            RegisterActorDeathMethods();                                                    // GActorDeath.cs
            RegisterActorMeleeMethods();                                                    // GActorMelee.cs
            RegisterDogScorestreakBuiltins();                                               // GDogScorestreak.cs (0x00909b90)
            RegisterFakeDamageFromMethod();                                                 // GClientDamageFeedback.cs
            RegisterZBarrierMethods();
            RegisterHud();                                                                  // G4 (GHud.cs)
            RegisterWeaponBuiltins();                                                       // G5a (T6ServerGameWeapons.cs)
            RegisterVehicleBuiltins();                                                      // vehicle defs (GVehicle.cs)
            RegisterVehiclePlayerBuiltins();                                                // GVehiclePlayer.cs (0x005efd10)
            RegisterZombieAfterlifeMethods();                                               // GZombieAfterlife.cs
            RegisterVehiclePlacementBuiltins();                                             // GVehiclePlacement.cs (0x00829c40)
            RegisterVehicleLaunchBuiltins();                                                // GVehicleLaunch.cs (0x005394f0)
            RegisterLaunchBombBuiltins();                                                   // GLaunchBomb.cs (0x00855970)
            RegisterGlassRadiusDamageBuiltins();                                            // GGlassRadiusDamage.cs (0x0084f870)
            RegisterRemoteMissileBuiltins();                                                // GMissileRemote.cs (0x005f4860)
            RegisterPathNodes();                                                            // GPathNodes.cs
            RegisterVisionSets();                                                           // GVisionSet.cs
            RegisterEntityVisibility();                                                     // GEntityVisibility.cs
            RegisterEntityModel();                                                          // GEntityModel.cs
            RegisterEntityTagBuiltins();                                                    // GEntityTagBuiltins.cs
            RegisterEntityMethods();                                                        // GEntityMethods.cs
            RegisterPlayerBuiltins();                                                       // GPlayerBuiltins.cs
            RegisterEntityStateMethods();                                                   // GEntityStateMethods.cs
            RegisterTraceBuiltins();                                                        // GTraceBuiltins.cs
            RegisterTraceResultBuiltins();                                                  // GTraceResultBuiltins.cs
            RegisterTouchMethods();                                                         // GTouchMethods.cs
            RegisterTriggerMethods();                                                       // GTriggerMethods.cs
            RegisterDamageMethods();                                                        // GDamageMethods.cs
            RegisterFinishPlayerDamage();                                                   // GFinishPlayerDamage.cs
            RegisterRadiusDamage();                                                         // GRadiusDamage.cs
            RegisterMissileAttractors();
            RegisterScriptMoverMethods();                                                   // GScrMover.cs
            RegisterSoundFxBuiltins();                                                      // GSoundBuiltins.cs
        }
    }

    // ---- parameters ----

    /// <summary>Scr_GetString(index) as text (t6mp 0054e990: Scr_GetConstString, then the string's bytes).</summary>
    string ParamString(uint index) => S(GscVm.Scr_GetString(inst, index));

    // ---- the precache family (t6mp 0084f420..0084f5c0, 0084cca0..0084e0c0) ----

    // Every precache builtin first tests level.initializing (t6mp 02366bc0): outside the level / gametype load it is the
    // script error "<name> must be called before any wait statements in the gametype or level script\n".
    void PrecacheAllowed(string name, string where = "the gametype or level script")
    {
        if (level_initializing == 0)
            GscVm.Scr_Error(inst, $"{name} must be called before any wait statements in {where}\n", false);
    }

    void RegisterPrecache()
    {
        Fn(0x008583c0, g => g.GScr_PrecacheZombieAnimStateDef()); // paired ZM00857060
        Fn(0x00858ab0, g => g.GScr_ZombieScriptModelsUseAnimTree()); // paired ZM00857750
        // 0084f420 precachemodel: "Model name string is empty" (Scr_ParamError), then G_ModelIndex (0051e6b0).
        Fn(0x0084f420, g =>
        {
            g.PrecacheAllowed("precacheModel");
            string name = g.ParamString(0);
            if (name.Length == 0)
                GscVm.Scr_ParamError(g.inst, 0, "Model name string is empty");
            g.G_ModelIndex(name);
        });
        // 0084f530 precacheshader: "Shader name string is empty", then G_MaterialIndex (005acf10).
        Fn(0x0084f530, g =>
        {
            g.PrecacheAllowed("precacheShader");
            string name = g.ParamString(0);
            if (name.Length == 0)
                GscVm.Scr_ParamError(g.inst, 0, "Shader name string is empty");
            g.G_MaterialIndex(name);
        });
        // 0084f580 precachestring: the localized string through G_LocalizedStringIndex (0060feb0).
        Fn(0x0084f580, g =>
        {
            g.PrecacheAllowed("precacheString");
            string text = S(GscVm.Scr_GetIString(g.inst, 0));
            if (text.Length != 0)
                g.G_LocalizedStringIndex(text);
        });
        // 0084f470 precacheshellshock: the shellshock configstrings 0x7fb.. and bg_misc's .shock loader (GShellShock.cs).
        Fn(0x0084f470, g => g.GScr_PrecacheShellShock());
        // 0084f5c0 precacherumble: G_RumbleIndex (00444ba0).
        Fn(0x0084f5c0, g =>
        {
            g.PrecacheAllowed("precacheRumble", "the level script");
            g.G_RumbleIndex(g.ParamString(0));
        });
        // 0084cca0 / 0084cd50 / 0084ce00 / 0084e0c0: the table precaches (menu 0x80a x32, status icon 0xa2a x8, head
        // icon 0xa32 x15, location selector 0x427 x15).
        Fn(0x0084cca0, g => g.PrecacheTable(0x80a, 0x20, "Too many menus precached. Max allowed menus is 32"));
        Fn(0x0084cd50, g => g.PrecacheTable(0xa2a, 8, "Too many player status icons precached. Max allowed is 8"));
        Fn(0x0084ce00, g => g.PrecacheTable(0xa32, 0xf, "Too many player head icons precached. Max allowed is 15"));
        Fn(0x0084e0c0, g => g.PrecacheTable(0x427, 0xf, "Too many location selectors precached. Max allowed is 15"));
    }

    // GScr_PrecacheMenu / StatusIcon / HeadIcon / LocationSelector (server 005d7630 / 005d79e0 / 005d7d20 / 005d9380):
    // the constant string's first slot of the table that is empty or already holds it (case-insensitive); a full table
    // is the script error; the slot takes the string.
    void PrecacheTable(int baseIndex, int max, string tooMany)
    {
        uint s = GscVm.Scr_GetConstString(inst, 0);
        string name = s == 0 ? "" : S(sl.SL_ConvertToString(s));
        int i = 0;
        for (; i < max; ++i)
        {
            string existing = SV_GetConfigstring(baseIndex + i);
            if (existing.Length == 0 || string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
                break;
        }
        if (i == max)
            GscVm.Scr_Error(inst, tooMany, false);
        SV_SetConfigstring(baseIndex + i, name);
    }

    // ===== t6mp 005acf10: G_MaterialIndex(name) (server 005ffcb0) =====
    // The name lowercased (0x40 bytes); "" is 0; its index among configstrings 0x82b.. (255 slots, stopping at the empty
    // one); after the load an unknown material is the script error "material "%s" not precached"; 0x100 is the overflow
    // Com_Error; else the slot takes it.
    public int G_MaterialIndex(string name)
    {
        if (name.Length > 0x3f)
            name = name[..0x3f];
        name = name.ToLowerInvariant();
        if (name.Length == 0)
            return 0;
        uint s = sl.SL_FindLowercaseString(Z(name));
        int i = 1;
        for (; i < 0x100; ++i)
        {
            if (sv_configstrings[i + 0x82a] == scr_const["_"])
                break;
            if (sv_configstrings[i + 0x82a] == s)
                return i;
        }
        if (level_initializing == 0)
        {
            GscVm.Scr_Error(inst, $"material \"{name}\" not precached", false);
            return 0;
        }
        if (i == 0x100)
            throw Com_Error(1, $"G_FindConfigstringIndex: overflow ({0x82a}): '{name}'");
        SV_SetConfigstring(i + 0x82a, name);
        return i;
    }

    // ===== t6mp ?: G_FindConfigstringIndex(name, base, count, create, errorName) (server 005ffa40) =====
    int G_FindConfigstringIndex(string name, int baseIndex, int count, bool create, string? errorName)
    {
        if (name.Length == 0)
            return 0;
        uint s = baseIndex < 0x3f1 ? sl.SL_FindStringOfSize(Z(name), (uint)name.Length + 1)
                                   : sl.SL_FindLowercaseString(Z(name));
        int i = 1;
        for (; i < count; ++i)
        {
            if (sv_configstrings[baseIndex + i] == scr_const["_"])
                break;
            if (sv_configstrings[baseIndex + i] == s)
                return i;
        }
        if (create)
        {
            if (i == count)
                throw Com_Error(1, $"G_FindConfigstringIndex: overflow ({baseIndex}): '{name}'");
            SV_SetConfigstring(i + baseIndex, name);
            return i;
        }
        if (errorName != null)
            GscVm.Scr_Error(inst, $"{errorName} \"{name}\" not precached", false);
        return 0;
    }

    // ===== t6mp 0060feb0: G_LocalizedStringIndex(name) (server 005ffbb0) =====
    // Configstrings 0x1e8.. (0x200 slots) through G_FindConfigstringIndex; loc_warnings / loc_warningsAsErrors decide
    // whether an unknown string is created, an error or a warning.
    public int G_LocalizedStringIndex(string name)
    {
        if (name.Length == 0)
            return 0;
        bool create = level_initializing != 0;
        bool warn = DvarBool("loc_warnings");
        bool asErrors = DvarBool("loc_warningsAsErrors");
        string? errorName = "localized string";
        if (level_initializing == 0)
        {
            if (!warn)
                create = true;
            else if (!asErrors)
                errorName = null;
        }
        int index = G_FindConfigstringIndex(name, 0x1e8, 0x200, create, errorName);
        if (index == 0 && level_initializing == 0 && warn && !asErrors)
        {
            index = G_FindConfigstringIndex(name, 0x1e8, 0x200, true, "localized string");
            if (index != 0)
                Com_Printf(0x15, $"WARNING: localized string \"{name}\" not precached\n");
        }
        return index;
    }

    // ===== t6mp 00444ba0: G_RumbleIndex(name) (server 00600d10) =====
    public int G_RumbleIndex(string name)
    {
        if (name.Length == 0)
            return 0;
        uint s = sl.SL_FindLowercaseString(Z(name));
        int i = 1;
        for (; i < 0x30; ++i)
        {
            if (sv_configstrings[i + 0x3f2] == scr_const["_"])
                break;
            if (sv_configstrings[i + 0x3f2] == s)
                return i;
        }
        if (i == 0x30)
            throw Com_Error(1, $"G_FindConfigstringIndex: overflow ({0x3f2}): '{name}'");
        SV_SetConfigstring(i + 0x3f2, name);
        return i;
    }

    // ---- match state (t6mp 0085xxxx; level.matchState at level + 0x2f80) ----

    /// <summary>level.matchState archivedState.matchUIVisibilityFlags (t6mp 02369b04) and
    /// unarchivedState.matchUIVisibilityFlags (02369b58).</summary>
    /// <summary>g_scoreboardColumnNames (t6mp 00d4ce7c): the scoreboardColumnType_t names.</summary>
    static readonly string[] s_scoreboardColumnNames =
    [
        "_invalid", "none", "score", "kills", "deaths", "assists", "defends", "plants", "defuses", "returns", "captures",
        "destructions", "kdratio", "survived", "stabs", "tomahawks", "humiliated", "x2score", "headshots", "downs",
        "revives", "agrkills", "hacks", "pointstowin", "killsconfirmed", "killsdenied",
    ];

    /// <summary>level.matchState.unarchivedState.scoreboardColumnTypes[5] (level + 0x2fdc).</summary>
    const int LevelScoreboardColumnTypes = 0x2fdc;

    const int LevelArchivedUiFlags = 0x2f84, LevelUnarchivedUiFlags = 0x2fd8;

    // ===== t6mp ?: Scr_GetTeam(inst, index) (server 0077aea0) =====
    // The constant string against scr_const: axis 2, allies 1, team3..team8 3..8, neutral / none / free 0, spectator 9;
    // anything else the script error "'%s' is an illegal team string. Must be allies, axis, team3, ... or spectator."
    int Scr_GetTeam(uint index)
    {
        uint v = GscVm.Scr_GetConstString(inst, index);
        ushort u = (ushort)v;
        if (u == scr_const["axis"]) return 2;
        if (u == scr_const["allies"]) return 1;
        for (int t = 3; t <= 8; ++t)
            if (u == scr_const[$"team{t}"]) return t;
        if (u == scr_const["neutral"]) return 0;
        if (u == scr_const["spectator"]) return 9;
        if (u != scr_const["none"] && u != scr_const["free"])
            GscVm.Scr_Error(inst, $"'{S(sl.SL_ConvertToString(u))}' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", false);
        return 0;
    }

    void RegisterMatch()
    {
        // 00853830 setmatchflag(name, value) (server GScr_SetMatchFlag 005e2250): archived flags for radar_allies 6,
        // radar_axis 7, bomb_timer 9, bomb_timer_a 10, bomb_timer_b 11, ammocounterhide 12, overtime 0x12; unarchived
        // for enable_popups 8, hud_hardcore 0xd, pregame 0xe, final_killcam 4, round_end_killcam 5,
        // cg_drawSpectatorMessages 0xf, disableIngameMenu 0x10, hud_zombie 0x36, game_ended 0x11. Each is bit
        // (1 << n) >> 4 of the flag word (t6mp shifts; bits below 4 vanish).
        Fn(0x00853830, g =>
        {
            string name = g.ParamString(0);
            int value = GscVm.Scr_GetInt(g.inst, 1);
            (string flag, int bit, bool archived)[] table =
            [
                ("radar_allies", 6, true), ("radar_axis", 7, true), ("bomb_timer", 9, true), ("bomb_timer_a", 10, true),
                ("bomb_timer_b", 11, true), ("ammocounterhide", 12, true), ("enable_popups", 8, false),
                ("hud_hardcore", 0xd, false), ("pregame", 0xe, false), ("final_killcam", 4, false),
                ("round_end_killcam", 5, false), ("cg_drawSpectatorMessages", 0xf, false),
                ("disableIngameMenu", 0x10, false), ("hud_zombie", 0x36, false), ("game_ended", 0x11, false),
                ("overtime", 0x12, true),
            ];
            foreach (var (flag, bit, archived) in table)
            {
                if (!string.Equals(flag, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                int offset = archived ? LevelArchivedUiFlags : LevelUnarchivedUiFlags;
                int mask = (1 << (bit & 0x1f)) >> 4;
                if (value != 0)
                    g.LevelI32(offset) |= mask;
                else
                    g.LevelI32(offset) &= ~mask;
                return;
            }
            GscVm.Scr_Error(g.inst, $"GScr_SetMatchFlag: Couldn't find a matching bit for flag name : {name} ", false);
        });
        // 00855360 setgameendtime(time) -> SV_SetGameEndTime (004758b0).
        Fn(0x00855360, g => g.SV_SetGameEndTime(GscVm.Scr_GetInt(g.inst, 0)));
        // 00852300 setteamscore(team, score) (server 005dffa0): level.teamScores[team] = score, the server command
        // "i <team> <score>" to every client, bUpdateScoresForIntermission = 1.
        Fn(0x00852300, g =>
        {
            int team = g.Scr_GetTeam(0);
            int score = GscVm.Scr_GetInt(g.inst, 1);
            g.LevelI32(GL.level_locals_t.teamScores + team * 4) = score;
            g.SV_SendServerCommand(null, 0, $"i {team} {score}");
            g.LevelI32(GL.level_locals_t.bUpdateScoresForIntermission) = 1;
        });
        // 0084c840 logprint(...) (server GScr_LogPrint 005d6e90): every parameter cast to a string and appended (the whole
        // kept under 1024 characters), then G_LogPrintf.
        Fn(0x0084c840, g =>
        {
            var sb = new System.Text.StringBuilder();
            uint count = g.inst.gScrVmPub.outparamcount;
            for (uint i = 0; i < count; ++i)
            {
                ref VariableValue value = ref g.inst.vmValues[g.inst.gScrVmPub.top - (int)i];
                if (!GscVariable.Scr_CastString(g.inst, ref value))
                {
                    g.inst.gScrVarPub.error_index = (int)i + 1;
                    GscVm.Scr_Error(g.inst, "", false);
                }
                string piece = value.u == 0 ? "" : S(g.sl.SL_ConvertToString(value.u));
                if (sb.Length + piece.Length > 0x3ff)
                    break;
                sb.Append(piece);
            }
            g.G_LogPrintf(sb.ToString());
        });
    }

    // ===== t6mp 004758b0: SV_SetGameEndTime(gameEndTime) (server 0068c1c0) =====
    // configstring 0xc holds the end time: it is rewritten when the new time differs by more than 500 ms.
    void SV_SetGameEndTime(int gameEndTime)
    {
        string current = SV_GetConfigstring(0xc);
        if (current.Length > 0xb)
            current = current[..0xb];
        int old = Atoi(current);
        if (Math.Abs(old - gameEndTime) > 500)
            SV_SetConfigstring(0xc, gameEndTime.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    void RegisterGame()
    {
        // ===== t6zm 00857730 (canonical t6mp 00858a90): getutc() =====
        // Scr_AddInt(the low 32 bits of _time64(NULL) (00436260 -> CRT 00a6db4d) plus the Live server-time offset at
        // 02faed68). That offset is written only by the online time sync (006bd430: server time - _time64); a session without
        // it (the port has no Live services) keeps the .bss zero.
        Fn(0x00858a90, g => GscVm.Scr_AddInt(g.inst, unchecked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
        // ===== t6zm 0083bac0 (canonical t6mp 0083d330): bbpostdemostreamstatsforround(round) =====
        // A non-integer parameter 0 is Scr_ParamError(0, "GScr_BBPostDemoStreamStatsForRound: Invalid round number, must be an
        // integer") (004f2730); then Scr_GetInt(0) goes to the demo-stream stats poster, which the shipped t6zm compiles to a
        // bare ret (00591560).
        Fn(0x0083d330, g =>
        {
            if (GscVm.Scr_GetType(g.inst, 0) != VAR_INTEGER)                                    // 0083bac4 00614290
                GscVm.Scr_ParamError(g.inst, 0, "GScr_BBPostDemoStreamStatsForRound: Invalid round number, must be an integer");
            GscVm.Scr_GetInt(g.inst, 0);                                                        // 0083bae6 -> 00591560 (ret)
        });
        // Canonical006546e0 -> actual ZM00628670. Frontend residency
        // selects connected server slots; otherwise use the real game lobby.
        // Native Scr_AddBool takes an int here and does not normalize counts.
        Fn(0x006546e0, g =>
        {
            int count = 0;
            if (g.Database.IsZoneTypeLoaded(0x02000000))
            {
                for (int slot = 0; slot < g.DvarInt("com_maxclients"); ++slot)
                    if (g.svs_clients[slot].state > 1) ++count;
            }
            else count = Math.Max(g.env_.GameLobbyMemberCount(), 1);
            GscVm.Scr_AddInt(g.inst, count);
        });
        // 008507e0 loadfx(name) (server GScr_LoadFX): a name that starts with "fx/" is the script parameter error
        // "effect name should start after the 'fx' folder."; G_EffectIndex (00646840); 0 outside the load is the error
        // "loadFx must be called before any wait statements in the level script, or on an already loaded effect"; the
        // index is returned.
        Fn(0x008507e0, g =>
        {
            string name = g.ParamString(0);
            if (name.StartsWith("fx/", StringComparison.OrdinalIgnoreCase))
                GscVm.Scr_ParamError(g.inst, 0, "effect name should start after the 'fx' folder.");
            int index = g.G_EffectIndex(name);
            if (index == 0 && g.level_initializing == 0)
                GscVm.Scr_Error(g.inst, "loadFx must be called before any wait statements in the level script, or on an already loaded effect\n", false);
            GscVm.Scr_AddInt(g.inst, index);
        });
        // 00851f60 visionsetnaked and the other vision sets: GVisionSet.cs
        // 00855eb0 clientsysregister(name) (server GScr_ClientSysRegister): the first of the 8 client-system
        // configstrings 0x3e8.. that is empty or whose "n" key equals the name takes "\n\<name>"; the slot index is
        // returned, -1 when all 8 hold other names.
        Fn(0x00855eb0, g =>
        {
            string name = g.ParamString(0);
            for (int i = 0; i < 8; ++i)
            {
                string cs = g.SV_GetConfigstring(0x3e8 + i);
                if (cs.Length != 0)
                {
                    string value = Info_ValueForKey(cs, "n");
                    if (!string.Equals(value, name, StringComparison.Ordinal))
                        continue;
                }
                g.SV_SetConfigstring(0x3e8 + i, Info_SetValueForKey(cs, "n", name));
                GscVm.Scr_AddInt(g.inst, i);
                return;
            }
            GscVm.Scr_AddInt(g.inst, -1);
        });
        // 00855f70 clientsyssetstate(index, state) (server GScr_ClientSysSetState): an index above 8 is the script
        // error "ClientSysSetState - state index (%i) out of bounds (0 - 8)", an empty slot "... unregistered.  Use
        // ClientSysRegister first."; the state's spaces become '!', the slot's info string gets the "s" key and the
        // reliable server command "0 <index> <info>" goes to every client (the command: GPlayerLink.cs ClientSysSetStateCommand).
        Fn(0x00855f70, g => g.SV_SendServerCommand(null, 1, g.ClientSysSetStateCommand()));       // GPlayerLink.cs
        // 00856220 getaitriggerflags() (server GScr_GetAITriggerFlags 005e7cc0): the constant 7.
        Fn(0x00856220, g => GscVm.Scr_AddInt(g.inst, 7));
        // 00856280 getmaxvehicles() / getvehicletriggerflags(): the constant 16 (one handler for both).
        Fn(0x00856280, g => GscVm.Scr_AddInt(g.inst, 16));
        // 008582a0 setscoreboardcolumns(...) (server GScr_SetScoreboardColumns 005eb300): five column names, each cast to a
        // string and looked up in g_scoreboardColumnNames (t6mp 00d4ce7c, 26 names, strcmp) into
        // level.matchState.unarchivedState.scoreboardColumnTypes; an unknown name prints "Invalid param: %s is not a valid
        // column type.\n" (channel 10) and stores 0.
        Fn(0x008582a0, g =>
        {
            for (uint index = 0; index < 5; ++index)
            {
                string name = "";
                if (index < g.inst.gScrVmPub.outparamcount)
                {
                    ref VariableValue value = ref g.inst.vmValues[g.inst.gScrVmPub.top - (int)(index)];
                    if (!GscVariable.Scr_CastString(g.inst, ref value))
                    {
                        g.inst.gScrVarPub.error_index = (int)index + 1;
                        GscVm.Scr_Error(g.inst, "", false);
                    }
                    name = value.u == 0 ? "" : S(g.sl.SL_ConvertToString(value.u));
                }
                else
                    GscVm.Scr_Error(g.inst, $"parameter {index + 1} does not exist", false);
                int type = Array.IndexOf(s_scoreboardColumnNames, name);
                if (type < 0)
                    type = 0;
                g.LevelI32(LevelScoreboardColumnTypes + (int)index * 4) = type;
                if (type == 0)
                    g.Com_Printf(10, $"Invalid param: {name} is not a valid column type.\n");
            }
        });
        // 00854110 getcustomteamname(team) (server GScr_GetCustomTeamName 005e31f0): a league match's team name
        // (sGameModeState & 0x40: the lobby's leagueTeamData, 00411a90); otherwise undefined.
        Fn(0x00854110, g =>
        {
            GscVm.Scr_GetInt(g.inst, 0);
            if ((g.env_.GameModeState() & 0x40) != 0)
                throw Trap(0x00411a90, "getcustomteamname: league team data (league play is not ported)");
            GscVm.Scr_AddUndefined(g.inst);
        });
    }

    // ===== t6mp 00646840: G_EffectIndex(name) (server 00600b10) =====
    // Configstrings 0x637.. (0xc3 slots); after the load an unknown effect is the script error "effect "%s" not
    // precached" (0 returned); during it the slot takes the name (0xc4 is the overflow Com_Error).
    public int G_EffectIndex(string name)
    {
        if (name.Length == 0)
            return 0;
        uint s = sl.SL_FindLowercaseString(Z(name));
        int i = 1;
        for (; i < 0xc4; ++i)
        {
            if (sv_configstrings[i + 0x636] == scr_const["_"])
                break;
            if (sv_configstrings[i + 0x636] == s)
                return i;
        }
        if (level_initializing == 0)
        {
            GscVm.Scr_Error(inst, $"effect \"{name}\" not precached", false);
            return 0;
        }
        if (i == 0xc4)
            throw Com_Error(1, $"G_FindConfigstringIndex: overflow ({0x636}): '{name}'");
        SV_SetConfigstring(i + 0x636, name);
        return i;
    }

    // ===== t6mp 00508710: Info_ValueForKey(s, key) =====
    // The value of the first "\key\value" pair whose key matches ignoring case; "" when absent.
    static string Info_ValueForKey(string s, string key)
    {
        int i = 0;
        if (s.Length > 0 && s[0] == (char)92)
            ++i;
        while (i < s.Length)
        {
            int k = i;
            while (i < s.Length && s[i] != (char)92)
                ++i;
            string pkey = s[k..i];
            if (i >= s.Length)
                return "";
            ++i;
            int v = i;
            while (i < s.Length && s[i] != (char)92)
                ++i;
            if (string.Equals(pkey, key, StringComparison.OrdinalIgnoreCase))
                return s[v..i];
            if (i < s.Length)
                ++i;
        }
        return "";
    }
}
