using System.Text;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The callbacks of the client field table (t6mp 00c71c18, GameFields.ClientFields): the setters and getters of the player's
// script fields (sessionteam, sessionstate, score, kills, statusicon, ...), t6mp 0081ffe0 .. 00821020. Scr_SetEntityField /
// Scr_GetEntityField (GFields.cs) call them with (client address, table index) and the parameter / result on the script
// stack; a field with no callback is the generic typed accessor (Scr_SetGenericField). The table lookup falls back to
// <see cref="PlayerClientFieldCallback"/> for an address the field system has not registered itself.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The five scoreboard column slots of a client's score (clientState.score.scoreboardColumns, t6mp client + 0x55dc)
    /// and the match's column types they cache (level.matchState.unarchivedState.scoreboardColumnTypes, level + 0x2fdc).</summary>
    const int ScoreboardColumnCount = 5;
    const int ClientScoreboardColumns = GC.sess_cs + GL.clientState_s.score + GL.score_s.scoreboardColumns;

    /// <summary>A score-like client field setter (t6mp 008204c0 .. 00820bc0): the script value is stored in the client's stat
    /// member <see cref="Stat"/> (a gclient_t member after the session), in the clientState.score member
    /// <see cref="ScoreMember"/> when it has one, and cached in the scoreboard column showing its column type;
    /// a change of the first column re-ranks the players.</summary>
    readonly record struct ScoreFieldDef(uint Setter, string Name, int Stat, int ColumnType, int ScoreMember = 0, bool CacheDividedByTen = false);

    // The column type numbers are scoreboardColumnType_t (g_scoreboardColumnNames, GScrBuiltins.cs): kills 3, deaths 4,
    // assists 5, defends 6 ... each a literal of the setter's column search. Stat members: t6mp client + 0x5620 .. 0x5678.
    static readonly ScoreFieldDef[] ScoreFieldDefs =
    [
        new(0x008204c0, "kills", 0x5620, 3, GL.score_s.kills),
        new(0x00820520, "deaths", 0x5624, 4, GL.score_s.deaths),
        new(0x00820580, "assists", 0x5628, 5, GL.score_s.assists),
        new(0x008205e0, "downs", 0x5660, 0x13, GL.score_s.downs),
        new(0x00820640, "revives", 0x5664, 0x14, GL.score_s.revives),
        new(0x008206a0, "defends", 0x562c, 6),
        new(0x008206f0, "plants", 0x5630, 7),
        new(0x00820740, "defuses", 0x5634, 8),
        new(0x00820790, "returns", 0x5638, 9),
        new(0x008207e0, "captures", 0x563c, 0xa),
        new(0x00820830, "destructions", 0x5640, 0xb),
        new(0x00820880, "survived", 0x5648, 0xd),
        new(0x008208d0, "stabs", 0x564c, 0xe),
        new(0x00820920, "tomahawks", 0x5650, 0xf),
        new(0x00820970, "humiliated", 0x5654, 0x10),
        new(0x008209c0, "x2score", 0x5658, 0x11, CacheDividedByTen: true),
        new(0x00820a20, "headshots", 0x565c, 0x12, GL.score_s.headshots),
        new(0x00820a80, "agrkills", 0x5668, 0x15),
        new(0x00820ad0, "hacks", 0x566c, 0x16),
        new(0x00820b20, "pointstowin", 0x5670, 0x17),
        new(0x00820b70, "killsconfirmed", 0x5674, 0x18),
        new(0x00820bc0, "killsdenied", 0x5678, 0x19),
    ];

    /// <summary>sessionState values (clientSession_t.sessionState, t6mp client + 0x5410): playing, dead, spectator, intermission.</summary>
    const int SessionStatePlaying = 0, SessionStateDead = 1, SessionStateSpectator = 2, SessionStateIntermission = 3;

    /// <summary>The configstring bases of the precached status icons (8 slots) and head icons (15 slots), 1-based in the client
    /// (statusicon 004b0ea0 / headicon 00507e50): the client stores index + 1 of the slot.</summary>
    const int StatusIconConfigstring = 0xa2a, StatusIconCount = 8, HeadIconConfigstring = 0xa32, HeadIconCount = 0xf;

    /// <summary>The score setter's clamp (00820487: 0x7530; 0049a: -30000).</summary>
    const int ScoreLimit = 30000;

    /// <summary>The client field callback for a t6mp address, or null.</summary>
    Action<uint, int>? PlayerClientFieldCallback(uint address)
    {
        foreach (ScoreFieldDef def in ScoreFieldDefs)
        {
            if (def.Setter == address)
                return (client, _) => ScoreFieldSetter(client, def);
        }
        return address switch
        {
            0x0081ffe0 => ClientField_ReadOnly,
            0x00820010 => ClientField_SetSessionTeam,
            0x00820200 => (client, _) => Scr_AddTeam(mem.I32(client + GC.sess_cs + GL.clientState_s.team)),
            0x008200a0 => ClientField_SetFfaTeam,
            0x00820140 => ClientField_GetFfaTeam,
            0x008201a0 => ClientField_GetName,
            0x00820380 => ClientField_SetMaxHealth,
            0x00820400 => ClientField_SetScore,
            0x00820220 => ClientField_SetSessionState,
            0x008202f0 => ClientField_GetSessionState,
            0x00820c10 => ClientField_SetSpectatorClient,
            0x00820c60 => (client, _) => GscVm.Scr_AddInt(inst, mem.I32(CF(client, GL.gclient_t.spectatorClient))),
            0x00820c80 => (client, _) => SetCheckedEntityNumber(client, GC.sess_killCamEntity),
            0x00820cd0 => (client, _) => SetCheckedEntityNumber(client, GC.sess_killCamEntity + 4),
            0x00820d20 => (client, _) => mem.I32(client + StatusIconMember) = G_StatusIconIndex(ParamString(0)),
            0x00820d40 => ClientField_GetStatusIcon,
            0x00820da0 => (client, _) => mem.U8(ClientEntity(client) + (uint)GL.entityState_s.iHeadIcon) = (byte)G_HeadIconIndex(ParamString(0)),
            0x00820df0 => ClientField_GetHeadIcon,
            0x00820fe0 => (client, _) => mem.U8(ClientEntity(client) + HeadIconTeamMember) = (byte)Scr_GetTeam(0),
            0x00820e80 => ClientField_GetHeadIconTeam,
            0x00820ee0 => (client, _) => mem.I32(client + (uint)GC.sess_archiveTime) = (int)(GscVm.Scr_GetFloat(inst, 0) * PlayerScriptBits.MillisecondsPerSecond),
            0x00820f10 => (client, _) => GscVm.Scr_AddFloat(inst, mem.I32(client + (uint)GC.sess_archiveTime) * ArchiveTimeToSeconds),
            0x00820f40 => (client, _) => mem.I32(client + GC.sess_psOffsetTime) = GscVm.Scr_GetInt(inst, 0),
            // 00820fc0 (psoffsettime's getter) reads the archive time member, not psOffsetTime: retail's own wiring.
            0x00820fc0 => (client, _) => GscVm.Scr_AddInt(inst, mem.I32(client + (uint)GC.sess_archiveTime)),
            0x00820f60 => ClientField_GetEntityNumber,
            0x008201d0 => ClientField_GetGroundSurfaceType,
            _ => null,
        };
    }

    /// <summary>The members the callbacks name: clientState.score.status_icon (t6mp client + 0x55c0) and entityState + 0x7a
    /// (headiconteam: the low byte of lerp.faction, also the owner's low nibble, SetOwner 0069f8d0).</summary>
    const uint StatusIconMember = GC.sess_cs + GL.clientState_s.score + GL.score_s.status_icon, HeadIconTeamMember = 0x7a;

    /// <summary>__real@3a83126f: 0.001f (archivetime's getter, 00820f20).</summary>
    const float ArchiveTimeToSeconds = 0.001f;

    uint ClientEntity(uint client) => T6GameMemory.Ent(T6GameMemory.ClientNum(client));

    // ===== t6mp 0081ffe0: a read-only field's setter =====
    // "player field %s is read-only" with the field's name (the table entry's name).
    void ClientField_ReadOnly(uint client, int fieldIndex) =>
        GscVm.Scr_Error(inst, $"player field {GameFields.ClientFields[fieldIndex].Name} is read-only", false);

    // ---- teams ----

    // ===== t6mp 005999b0: Scr_AddTeam(team) =====
    // The team's name as a constant string: 0 free, 1 allies, 2 axis, 3..8 team3..team8, 9 spectator; anything else the script
    // error "Unhandled team name %i.\n".
    void Scr_AddTeam(int team)
    {
        string name = team switch
        {
            0 => "free", 1 => "allies", 2 => "axis", 3 => "team3", 4 => "team4", 5 => "team5", 6 => "team6", 7 => "team7",
            8 => "team8", 9 => "spectator", _ => "",
        };
        if (name.Length == 0)
        {
            GscVm.Scr_Error(inst, $"Unhandled team name {team}.\n", false);
            return;
        }
        GscVm.Scr_AddConstString(inst, scr_const[name]);
    }

    // ===== t6mp 00820010: sessionteam's setter =====
    // clientState.team = Scr_GetTeam(0); the client must be in level.clients ("client is not pointing to the level.clients array");
    // the team change reaches the online session (58c710), the client's userinfo is re-applied (ClientUserinfoChanged 004ed7d0) and
    // the players re-ranked (CalculateRanks 00572550).
    void ClientField_SetSessionTeam(uint client, int fieldIndex)
    {
        int team = Scr_GetTeam(0);
        mem.I32(client + GC.sess_cs + GL.clientState_s.team) = team;
        int clientNum = T6GameMemory.ClientNum(client);
        if (clientNum >= LevelI32(GL.level_locals_t.maxclients))
            GscVm.Scr_Error(inst, "client is not pointing to the level.clients array", false);
        Live_SetClientTeam(mem.I32(client + GC.sess_cs + GL.clientState_s.clientIndex), team);
        ClientUserinfoChanged(clientNum);
        CalculateRanks();
    }

    // ===== t6mp 0058c710: the team change as the online session sees it =====
    // Skipped in a game mode that has bit 2 (sGameModeState & 4) and for a test client; otherwise the player's party / session team
    // is updated (6a5b00 + 69aed0): the online services are not part of the port, and a local game mode takes the early return.
    void Live_SetClientTeam(int clientNum, int team)
    {
        const uint GameModeNoSessionTeams = 1u << 2;
        if ((env_.GameModeState() & GameModeNoSessionTeams) != 0 || svs_clients[clientNum].bIsTestClient)
            return;
        PortOmitted(0x0058c710, "online team update (Live party / session)", "the online session services are not ported");
        _ = team;
    }

    // ===== t6mp 008200a0 / 00820140: ffateam =====
    // axis 1, allies 2, team3 3; none and spectator 0; any other name the error "'%s' is an illegal ffateam string. Must be allies or
    // axis." The getter answers 1 axis, 2 allies, 3 team3, else none.
    void ClientField_SetFfaTeam(uint client, int fieldIndex)
    {
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, 0);
        int ffaTeam;
        if (name == scr_const["axis"])
            ffaTeam = 1;
        else if (name == scr_const["allies"])
            ffaTeam = 2;
        else if (name == scr_const["team3"])
            ffaTeam = 3;
        else if (name == scr_const["none"] || name == scr_const["spectator"])
            ffaTeam = 0;
        else
        {
            GscVm.Scr_Error(inst, $"'{S(sl.SL_ConvertToString(name))}' is an illegal ffateam string. Must be allies or axis.", false);
            return;
        }
        mem.I32(client + GC.sess_cs + GL.clientState_s.ffaTeam) = ffaTeam;
    }

    void ClientField_GetFfaTeam(uint client, int fieldIndex)
    {
        string name = mem.I32(client + GC.sess_cs + GL.clientState_s.ffaTeam) switch { 1 => "axis", 2 => "allies", 3 => "team3", _ => "none" };
        GscVm.Scr_AddConstString(inst, scr_const[name]);
    }

    // ===== t6mp 008201a0: name's getter (CS_GetPlayerName 00521e60, mode 3) =====
    // "[clan]name" with a clan abbreviation, else the name.
    void ClientField_GetName(uint client, int fieldIndex)
    {
        uint cs = client + (uint)GC.sess_cs;
        string name = FixedString(cs + GL.clientState_s.name, 32);
        string clan = FixedString(cs + GL.clientState_s.clanAbbrev, 8);
        AddString(clan.Length == 0 ? name : "[" + clan + "]" + name);
    }

    string FixedString(uint address, int capacity)
    {
        ReadOnlySpan<byte> field = mem.Bytes(address, capacity);
        int length = field.IndexOf((byte)0);
        return S(length < 0 ? field : field[..length]);
    }

    // ===== t6mp 00820380: maxhealth's setter =====
    // sess.maxHealth = max(value, 1); the current health (ps.stats[0]) is clamped to it, copied to the entity, and the
    // maxhealth stat (ps.stats[2]) follows.
    void ClientField_SetMaxHealth(uint client, int fieldIndex)
    {
        int value = GscVm.Scr_GetInt(inst, 0);
        mem.I32(client + GC.sess_maxHealth) = value;
        if (value < 1)
            mem.I32(client + GC.sess_maxHealth) = 1;
        int maxHealth = mem.I32(client + GC.sess_maxHealth);
        uint stats = client + GL.playerState_s.stats;
        if (mem.I32(stats) > maxHealth)
            mem.I32(stats) = maxHealth;
        mem.I32(ClientEntity(client) + GE.health) = mem.I32(stats);
        mem.I32(stats + 8) = maxHealth;
    }

    // ===== t6mp 00820400: score's setter =====
    // clientState.score.score = the value clamped to +-30000 (the leading store of the rounded value is overwritten by it), then
    // the players are re-ranked.
    void ClientField_SetScore(uint client, int fieldIndex)
    {
        int value = Math.Clamp(GscVm.Scr_GetInt(inst, 0), -ScoreLimit, ScoreLimit);
        mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score) = value;
        CalculateRanks();
    }

    // ===== t6mp 008204c0 .. 00820bc0: the score-like stat setters =====
    // The scoreboard column showing this stat's column type (the first of the match's five column types that equals it) caches the
    // value; a stat in the first column re-ranks the players (before the clientState member is written when there is one).
    void ScoreFieldSetter(uint client, ScoreFieldDef def)
    {
        int value = GscVm.Scr_GetInt(inst, 0);
        mem.I32(client + (uint)def.Stat) = value;
        int column = -1;
        for (int i = 0; i < ScoreboardColumnCount; ++i)
        {
            if (LevelI32(LevelScoreboardColumnTypes + i * 4) == def.ColumnType)
            {
                column = i;
                break;
            }
        }
        if (column >= 0)
        {
            mem.I32(client + (uint)ClientScoreboardColumns + (uint)column * 4) = def.CacheDividedByTen ? value / 10 : value;
            if (column == 0)
                CalculateRanks();
        }
        if (def.ScoreMember != 0)
            mem.I32(client + GC.sess_cs + GL.clientState_s.score + (uint)def.ScoreMember) = value;
    }

    // ===== t6mp 00820220 / 008202f0: sessionstate =====
    void ClientField_SetSessionState(uint client, int fieldIndex)
    {
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, 0);
        if (name == scr_const["playing"])
            mem.I32(client + GC.sess_sessionState) = SessionStatePlaying;
        else if (name == scr_const["dead"])
            mem.I32(client + GC.sess_sessionState) = SessionStateDead;
        else if (name == scr_const["spectator"])
            mem.I32(client + GC.sess_sessionState) = SessionStateSpectator;
        else if (name == scr_const["intermission"])
        {
            // eFlags ^= 2 (the teleport bit: the clients snap), the state, then the local client's end-of-match processing
            // (63d100 / 6e2210 / 4d48d0 gate 62e130(0)), which belongs to the host's session.
            mem.U32(client + GL.playerState_s.eFlags) ^= EntityFlags.Teleport;
            mem.I32(client + GC.sess_sessionState) = SessionStateIntermission;
            if (mem.I32(client + GC.sess_localClient) != 0)
                PortOmitted(0x0062e130, "local client end-of-match (CL_..., 62e130)", "the host's session end for the local client is not ported");
        }
        else
            GscVm.Scr_Error(inst, $"'{S(sl.SL_ConvertToString(name))}' is an illegal sessionstate string. Must be playing, dead, spectator, or intermission.", false);
    }

    void ClientField_GetSessionState(uint client, int fieldIndex)
    {
        string? name = mem.I32(client + GC.sess_sessionState) switch
        {
            SessionStatePlaying => "playing", SessionStateDead => "dead", SessionStateSpectator => "spectator",
            SessionStateIntermission => "intermission", _ => null,
        };
        if (name != null)
            GscVm.Scr_AddConstString(inst, scr_const[name]);
    }

    // ===== t6mp 00820c10: spectatorclient's setter (sess.forceSpectatorClient) =====
    void ClientField_SetSpectatorClient(uint client, int fieldIndex)
    {
        int value = GscVm.Scr_GetInt(inst, 0);
        if (value < -1 || value >= 0x12)
            GscVm.Scr_Error(inst, "spectatorclient can only be set to -1, or a valid client number", false);
        mem.I32(client + GC.sess_forceSpectatorClient) = value;
    }

    // ===== t6mp 00820c80 / 00820cd0: killcamentity / killcamtargetentity =====
    // -1 or an entity number below 0x400.
    void SetCheckedEntityNumber(uint client, int member)
    {
        int value = GscVm.Scr_GetInt(inst, 0);
        if (value < -1 || value >= 0x400)
            GscVm.Scr_Error(inst, "killcamentity can only be set to -1, or a valid entity number", false);
        mem.I32(client + (uint)member) = value;
    }

    // ===== t6mp 004b0ea0 / 00507e50: G_StatusIconIndex / G_HeadIconIndex =====
    // The 1-based slot of the precached name among the table's configstrings (case-insensitive), 0 for "" and, after the script
    // error "<kind> '%s' was not precached\n", for an unknown name.
    int G_StatusIconIndex(string name) => PrecachedSlot(name, StatusIconConfigstring, StatusIconCount, "Status icon");
    int G_HeadIconIndex(string name) => PrecachedSlot(name, HeadIconConfigstring, HeadIconCount, "Head icon");

    int PrecachedSlot(string name, int baseIndex, int count, string kind)
    {
        if (name.Length == 0)
            return 0;
        for (int i = 0; i < count; ++i)
        {
            if (string.Equals(SV_GetConfigstring(baseIndex + i), name, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        GscVm.Scr_Error(inst, $"{kind} '{name}' was not precached\n", false);
        return 0;
    }

    void ClientField_GetStatusIcon(uint client, int fieldIndex)
    {
        int index = mem.I32(client + StatusIconMember);
        AddString(index == 0 ? "" : SV_GetConfigstring(StatusIconConfigstring - 1 + index));
    }

    void ClientField_GetHeadIcon(uint client, int fieldIndex)
    {
        int index = mem.U8(ClientEntity(client) + (uint)GL.entityState_s.iHeadIcon);
        if (index == 0)
            AddString("");
        else if (index <= HeadIconCount)
            AddString(SV_GetConfigstring(HeadIconConfigstring - 1 + index));
    }

    // ===== t6mp 00820e80: headiconteam's getter =====
    // The entity state's team byte as a team name when it is 1..8, else "none".
    void ClientField_GetHeadIconTeam(uint client, int fieldIndex)
    {
        int team = mem.U8(ClientEntity(client) + HeadIconTeamMember);
        if (team >= 1 && team <= 8)
            Scr_AddTeam(team);
        else
            GscVm.Scr_AddConstString(inst, scr_const["none"]);
    }

    // ===== t6mp 00820f60: groundentity / viewlockedentity getter =====
    // The member (a signed byte, short or int by the field's size) of the client; none (0x3ff) and the world (0x3fe) push nothing,
    // else the entity.
    void ClientField_GetEntityNumber(uint client, int fieldIndex)
    {
        T6FieldEntry field = GameFields.ClientFields[fieldIndex];
        uint address = client + (uint)ClOfs(field);
        int number = field.Words[2] switch
        {
            1 => (sbyte)mem.U8(address),
            2 => mem.I16(address),
            4 => mem.I32(address),
            _ => 0,
        };
        if (number == T6GameMemory.ENTITYNUM_NONE || number == T6GameMemory.ENTITYNUM_WORLD)
            return;
        Scr_AddEntity(T6GameMemory.Ent(number));
    }

    // ===== t6mp 008201d0: groundsurfacetype's getter =====
    // ps.groundType's surface name (Com_SurfaceTypeToName 0064e8f0); no ground type pushes nothing.
    void ClientField_GetGroundSurfaceType(uint client, int fieldIndex)
    {
        int groundType = mem.I32(client + GL.playerState_s.groundType);
        if (groundType != 0)
            AddString(T6SurfaceTypes.SurfaceTypeName(groundType));
    }
}
