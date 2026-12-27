using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_client_mp / g_active_mp: client connection, spawn and think (ClientConnect, ClientBegin, ClientSpawn,
// ClientThink_real with Pmove per usercmd, G_RunClient, ClientEndFrame).
//
// Layouts are t6mp's (gclient_t 0x57f8, level_bgs.clientinfo 0x808 each at 0234b808, svs.clients 0x4e180 each); the
// dedicated server's reference (g_client_common.cpp) names the callees.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // CON_* (sess.connected) and SESS_STATE_* (sess.sessionState).
    const int CON_DISCONNECTED = 0, CON_CONNECTING = 1, CON_CONNECTED = 2;
    const int SESS_STATE_PLAYING = 0, SESS_STATE_DEAD = 1, SESS_STATE_SPECTATOR = 2;
    const int TEAM_SPECTATOR = 9;

    // level_bgs.clientinfo[n] (t6mp 0234b808 + n * 0x808): infoValid +0, nextValid +4, clientNum +8, name +0xc (0x20),
    // team +0x2c, pXAnimTree +0x5c0.
    const int ClientInfoSize = 0x808;
    static uint ClientInfo(int n) => T6GameMemory.ClientInfoAddress + (uint)n * ClientInfoSize;

    // score_s inside sess.cs (gclient_t + 0x54f0 + 0xcc): place (the rank, +8), score +12, kills +16, deaths +24, and
    // scoreboardColumns[0] +32.
    const int CsScore = GC.sess_cs + GL.clientState_s.score;

    /// <summary>The client's client_t userinfo string (svs.clients[n] + 0x730, SV_GetUserinfo 006a56d0).</summary>
    string SV_GetUserinfo(int clientNum)
    {
        if (clientNum < 0 || clientNum >= level_maxclients)
            throw Com_Error(1, $"SV_GetUserinfo: bad index {clientNum}");
        string s = svs_clients[clientNum].userinfo;
        return s.Length > 0x3ff ? s[..0x3ff] : s;
    }

    // ===== t6mp 0049b6a0: Q_strncpyz(dest, src, destsize) =====
    // At most destsize - 1 characters and the NUL ("Q_strncpyz: destsize < 1" is an ERR_DROP).
    void Q_strncpyz(uint dest, string src, int destsize)
    {
        if (destsize < 1)
            throw Com_Error(1, $"Q_strncpyz: destsize < 1");
        Span<byte> d = mem.Bytes(dest, destsize);
        int n = Math.Min(src.Length, destsize - 1);
        for (int i = 0; i < n; ++i)
            d[i] = (byte)src[i];
        d[n] = 0;
    }

    string CStr(uint address, int max)
    {
        ReadOnlySpan<byte> b = mem.Bytes(address, max);
        int n = b.IndexOf((byte)0);
        return S(n < 0 ? b : b[..n]);
    }

    // ===== t6mp 0081fac0: ClientCleanName(in, out, outSize) =====
    // Leading spaces and "^<digit>" colour escapes are dropped, more than three consecutive spaces collapse, the result
    // keeps at most outSize - 1 characters; an empty result is "UnnamedPlayer" (Q_strncpyz with outSize - 1).
    void ClientCleanName(string input, uint output, int outSize)
    {
        Span<byte> o = mem.Bytes(output, outSize);
        int size = outSize - 1;
        int len = 0, spaces = 0;
        o[0] = 0;
        for (int i = 0; i < input.Length; ++i)
        {
            char c = input[i];
            if (len == 0 && c == ' ')
                continue;
            if (c == '^')
            {
                ++i;
                continue;
            }
            if (c == ' ')
            {
                if (++spaces > 3)
                    continue;
            }
            else
                spaces = 0;
            if (len > size - 1)
                break;
            o[len++] = (byte)c;
        }
        o[len] = 0;
        if (o[0] == 0 || len == 0)
            Q_strncpyz(output, "UnnamedPlayer", size);
    }

    // ===== t6mp 004620a0: G_OnlyConnectingPaths (the same g_connectpaths >= 2 test as 0043b6d0) =====
    bool G_OnlyConnectingPaths() => G_ExitAfterConnectPaths();

    // ===== t6mp 0046f850: ClientConnect(clientNum, scriptPersId) (server 00577020) =====
    // Returns null (no refusal string). The path nodes start (G_OnlyConnectingPaths) and the connect-paths exit are the
    // offline path tools. The client slot (0x57f8) and its level_bgs.clientinfo (0x808; the anim tree pointer kept) are
    // reset, the entity re-initialised and linked to it, the sentient and avoid slots allocated, the team assigned, the
    // userinfo applied and CodeCallback_PlayerConnect run on the entity.
    public string? ClientConnect(int clientNum, ushort scriptPersId)
    {
        if (G_OnlyConnectingPaths() && clientNum == 0)
            throw Trap(0x00579b00, "Path_InitPaths from ClientConnect: AI paths are not ported");
        uint client = T6GameMemory.Client(clientNum);
        uint ent = T6GameMemory.Ent(clientNum);
        // 0046f88b / 0046f89e (004b6280 x2): the client's two entity handles (+0x56e4, +0x5740) are released.
        ClientClearFields(client);
        mem.Clear(client, T6GameMemory.GCLIENT_SIZE);
        uint info = ClientInfo(clientNum);
        uint animTree = mem.U32(info + 0x5c0);
        mem.Clear(info, ClientInfoSize);
        mem.U32(info + 0x5c0) = animTree;
        mem.I32(info) = 1;
        mem.I32(info + 4) = 1;
        mem.I32(client + GC.sess_connected) = CON_CONNECTING;
        mem.I32(client + GC.sess) = SESS_STATE_SPECTATOR;
        mem.I32(client + GC.sess_killCamEntity) = -1;
        mem.I32(client + GC.sess_killCamEntity + 4) = -1;                       // killCamTargetEntity
        mem.F32(client + GC.sess_moveSpeedScaleMultiplier) = 1.0f;
        G_InitGentity(ent);
        mem.U8(ent + GE.handler) = 0;
        mem.U32(ent + GE.client) = client;
        mem.U8(ent + GL.entityState_s.clientNum + GL.gentity_t.s) = (byte)clientNum;
        mem.F32(client + GL.playerState_s.moveSpeedScaleMultiplier) = mem.F32(client + GC.sess_moveSpeedScaleMultiplier);
        mem.I32(client + GL.playerState_s.clientNum) = clientNum;
        if (Sentient_Alloc(ent) == 0)
            throw Com_Error(1, "No sentient for player.\n");
        mem.U8(ent + GL.gentity_t.avoidHandle) = AvoidAllocate(clientNum, BotVector(client + GL.playerState_s.origin), 50f, 400f, true);
        int team = SV_GetAssignedTeam(clientNum);
        mem.I32(client + GC.sess_cs + GL.clientState_s.team) = team;
        SetSentientTeam(ent, team);
        mem.I32(client + GL.playerState_s.corpseIndex) = -1;
        mem.U32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = 0x3ff;
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.spectatorClient)) = -1;
        mem.I32(client + GC.sess_forceSpectatorClient) = -1;
        mem.I32(client + GC.sess_cs + GL.clientState_s.clientIndex) = clientNum;
        mem.U32(client + GC.sess_scriptPersId) = scriptPersId;
        ClientUserinfoChanged(clientNum);
        if (!G_ExitAfterConnectPaths())
            ExecEntThreadAndFree(mem.I32(ent + GE.s_number), g_scr_data.gametype_playerconnect);
        CalculateRanks();
        return null;
    }

    // ClientClearFields (server 00576f70); inlined in the paired client at
    // ClientConnect 0046f88b, ClientSpawn 0069630c and ClientDisconnect 0041f3c3.
    // Release through the handle owner before resetting client memory, so the old
    // target's list cannot retain an address belonging to a reused client slot.
    void ClientClearFields(uint client)
    {
        EntHandle_SetEnt(client + (uint)GC.AfterSess(GL.gclient_t.pLookatEnt), 0);
        EntHandle_SetEnt(client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity), 0);
    }

    // ===== t6mp 005f8e40: SV_GetAssignedTeam(clientNum) (server 006948a0) =====
    // A test client is team 0; otherwise the party session's assigned team of the client's xuid (the online party is not
    // ported: no session registers a user, which retail also reaches for a bot).
    int SV_GetAssignedTeam(int clientNum)
    {
        if (svs_clients[clientNum].bIsTestClient)
            return 0;
        PortOmitted(0x00706cc0, "Party_GetAssignedTeam", "no online party session: every client is unassigned (team 0)");
        return 0;
    }

    // ===== t6mp 004ed7d0: ClientUserinfoChanged(clientNum) (server 00576be0) =====
    void ClientUserinfoChanged(int clientNum)
    {
        uint ent = T6GameMemory.Ent(clientNum);
        uint client = mem.U32(ent + GE.client);
        string userinfo = SV_GetUserinfo(clientNum);
        if (userinfo.Contains('"') || userinfo.Contains(';'))
            userinfo = (char)92 + "name" + (char)92 + "badinfo";
        mem.I32(client + GC.sess_localClient) = svs_clients[clientNum].isLocalAddress ? 1 : 0;
        mem.I32(client + GC.sess_localClient + 4) = Atoi(Info_ValueForKey(userinfo, "cg_predictItems")) != 0 ? 1 : 0;
        uint name = client + (uint)(GC.sess_cs + GL.clientState_s.name);
        if (mem.I32(client + GC.sess_connected) == CON_CONNECTED && LevelI32(GL.level_locals_t.manualNameChange) != 0)
        {
            ClientCleanName(Info_ValueForKey(userinfo, "name"), client + GC.sess_newnetname, 0x20);
        }
        else
        {
            ClientCleanName(Info_ValueForKey(userinfo, "name"), name, 0x20);
            Q_strncpyz(client + GC.sess_newnetname, CStr(name, 0x20), 0x20);
            string clan = Info_ValueForKey(userinfo, "clanAbbrev");
            uint clanAddr = client + (uint)(GC.sess_cs + GL.clientState_s.clanAbbrev);
            if (clan.Length == 0)
                mem.U8(clanAddr) = 0;
            else
                Q_strncpyz(clanAddr, clan, 8);
            string clanEv = Info_ValueForKey(userinfo, "clanAbbrevEV");
            if (clanEv.Length != 0)
                mem.I32(client + GC.sess_cs + GL.clientState_s.clanAbbrevEV) = Atoi(clanEv) != 0 ? 1 : 0;
            ulong xuid = Strtoui64Hex(Info_ValueForKey(userinfo, "xuid"));
            if ((xuid & 0xffffffffffffff00UL) == 0xffffffffffffff00UL)
                xuid = (ulong)(long)(int)((uint)clientNum | 0xffffff00u);
            Span<byte> cs = mem.Bytes(client + (uint)GC.sess_cs, GL.clientState_s.Size);
            BitConverter.TryWriteBytes(cs[GL.clientState_s.field15_0x80..], xuid);
            BitConverter.TryWriteBytes(cs[GL.clientState_s.field16_0x88..], Strtoui64Hex(Info_ValueForKey(userinfo, "leagueteamid")));
            BitConverter.TryWriteBytes(cs[GL.clientState_s.leagueDivisionID..], Atoi(Info_ValueForKey(userinfo, "divisionid")));
            BitConverter.TryWriteBytes(cs[GL.clientState_s.field18_0x98..], Strtoui64Hex(Info_ValueForKey(userinfo, "subdivisionid")));
            BitConverter.TryWriteBytes(cs[GL.clientState_s.leagueSubdivisionRank..], Atoi(Info_ValueForKey(userinfo, "subdivisionrank")));
        }
        uint info = ClientInfo(clientNum);
        mem.I32(info + 8) = clientNum;
        Q_strncpyz(info + 0xc, CStr(name, 0x20), 0x20);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        mem.I32(info + 0x2c) = team;
        SetSentientTeam(ent, team);                                              // 004eda34..004eda50
    }

    /// <summary>_strtoui64(s, NULL, 16): optional whitespace, an optional 0x, hex digits; 0 when none.</summary>
    static ulong Strtoui64Hex(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i]))
            ++i;
        if (i + 1 < s.Length && s[i] == '0' && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            i += 2;
        ulong v = 0;
        for (; i < s.Length && Uri.IsHexDigit(s[i]); ++i)
            v = v * 16 + (ulong)Convert.ToInt32(s[i].ToString(), 16);
        return v;
    }

    // ===== t6mp 00572550: CalculateRanks() (server 00576150 area) =====
    // numConnectedClients / numVotingClients recounted over the connected slots (sess.connected != 0; the voting count
    // takes the playing teams of fully connected clients), sortedClients sorted by the CRT qsort with CompareClients,
    // each client's place = its position + 1, bUpdateScoresForIntermission = 1. (The head call 0051afe0 is the
    // retail binary's integrity check and is not a game function.)
    void CalculateRanks()
    {
        LevelI32(GL.level_locals_t.numConnectedClients) = 0;
        LevelI32(GL.level_locals_t.numVotingClients) = 0;
        byte[] sorted = new byte[T6GameMemory.MAX_CLIENTS * 4];
        int count = 0;
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Client(i);
            if (mem.I32(client + GC.sess_connected) == CON_DISCONNECTED)
                continue;
            BitConverter.TryWriteBytes(sorted.AsSpan(count * 4), i);
            ++count;
            if (mem.I32(client + GC.sess_cs + GL.clientState_s.team) != TEAM_SPECTATOR
                && mem.I32(client + GC.sess_connected) == CON_CONNECTED)
                ++LevelI32(GL.level_locals_t.numVotingClients);
        }
        LevelI32(GL.level_locals_t.numConnectedClients) = count;
        T6.Content.LuiCod.BgParse.qsort(sorted, 0, count, 4, (a, b) => CompareClients(BitConverter.ToInt32(sorted, a), BitConverter.ToInt32(sorted, b)));
        for (int i = 0; i < count; ++i)
        {
            int n = BitConverter.ToInt32(sorted, i * 4);
            mem.I32(T6GameMemory.Level(GL.level_locals_t.sortedClients + i * 4)) = n;
            mem.I32(T6GameMemory.Client(n) + CsScore + GL.score_s.place) = i + 1;
        }
        LevelI32(GL.level_locals_t.bUpdateScoresForIntermission) = 1;
    }

    // ===== t6mp 00830690: CompareClients(a, b) =====
    // A client in svs state 2 sorts last, a CON_CONNECTING one after the rest, spectators after the players (by client
    // pointer among themselves); players by the first scoreboard column type: 2 score, 12 kills per death (a zero death
    // count counts as 1), else column 0; the larger first, ties by fewer deaths.
    int CompareClients(int a, int b)
    {
        if (svs_clients[a].state == 2)
            return 1;
        if (svs_clients[b].state == 2)
            return -1;
        uint ca = T6GameMemory.Client(a), cb = T6GameMemory.Client(b);
        if (mem.I32(ca + GC.sess_connected) == CON_CONNECTING)
            return 1;
        if (mem.I32(cb + GC.sess_connected) == CON_CONNECTING)
            return -1;
        int ta = mem.I32(ca + GC.sess_cs + GL.clientState_s.team);
        int tb = mem.I32(cb + GC.sess_cs + GL.clientState_s.team);
        if (ta == TEAM_SPECTATOR)
        {
            if (tb != TEAM_SPECTATOR)
                return 1;
            return cb > ca ? -1 : cb < ca ? 1 : 0;
        }
        if (tb == TEAM_SPECTATOR)
            return -1;
        float fa, fb;
        switch (LevelI32(LevelScoreboardColumnTypes))
        {
            case 2:
                fa = mem.I32(ca + CsScore + GL.score_s.score);
                fb = mem.I32(cb + CsScore + GL.score_s.score);
                break;
            case 12:
            {
                float da = mem.I32(ca + CsScore + GL.score_s.deaths), db = mem.I32(cb + CsScore + GL.score_s.deaths);
                if (da == 0)
                    da = 1.0f;
                if (db == 0)
                    db = 1.0f;
                fa = mem.I32(ca + CsScore + GL.score_s.kills) / da;
                fb = mem.I32(cb + CsScore + GL.score_s.kills) / db;
                break;
            }
            default:
                fa = mem.I32(ca + CsScore + GL.score_s.scoreboardColumns);
                fb = mem.I32(cb + CsScore + GL.score_s.scoreboardColumns);
                break;
        }
        if (fa > fb)
            return -1;
        if (fb > fa)
            return 1;
        int dA = mem.I32(ca + CsScore + GL.score_s.deaths), dB = mem.I32(cb + CsScore + GL.score_s.deaths);
        if (dA < dB)
            return -1;
        return dA > dB ? 1 : 0;
    }

    // ===== t6mp 0069b740: ClientBegin(clientNum) (server 00577210) =====
    // sess.connected = CON_CONNECTED, ps.pm_type = 5 (PM_SPECTATOR... retail's value), CalculateRanks, then the entity
    // is notified "begin".
    public void ClientBegin(int clientNum)
    {
        uint client = T6GameMemory.Client(clientNum);
        mem.I32(client + GC.sess_connected) = CON_CONNECTED;
        mem.I32(client + GL.playerState_s.pm_type) = 5;
        CalculateRanks();
        GscVm.Scr_NotifyNum(inst, mem.I32(T6GameMemory.Ent(clientNum) + GE.s_number), 0, scr_const["begin"], 0);
    }

    // ===== t6mp 006ce270: G_RunClient(ent) (server 00575840) =====
    // g_synchronousClients: the entity's last usercmd runs now (ClientThink_real with serverTime = level.time). A linked
    // entity (tagInfo) without linkFlags bit 2 takes pm_type 11 when dead else 1; otherwise pm_type 1 / 11 drops by one.
    void G_RunClient(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (DvarBool("g_synchronousClients"))
        {
            mem.I32(client + GC.sess_cmd) = level_time;
            throw Trap(0x00574d00, "ClientThink_real: the per-usercmd Pmove is not ported yet");
        }
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0 && (mem.I32(client + GL.playerState_s.linkFlags) & 4) == 0)
        {
            mem.I32(client + GL.playerState_s.pm_type) = mem.I32(client + GC.sess) != SESS_STATE_DEAD ? 1 : 0xb;
            return;
        }
        int pmType = mem.I32(client + GL.playerState_s.pm_type);
        if (pmType == 1 || pmType == 0xb)
            mem.I32(client + GL.playerState_s.pm_type) = pmType - 1;
    }

    /// <summary>playerState_s.otherFlags bit 4: ClientEndFrame (00575ec0) sets it for a playing player; ClientSpawn releases turret / vehicle state when it is set.</summary>
    const uint OtherFlagsInWorld = 0x4;

    // ===== t6mp 00696160: ClientSpawn(ent, spawn_origin, spawn_angles) (server 00577260) =====
    // Called by the script's player spawn() and by ClientEndFrame when a player's ps.clientNum is not its entity.
    // The player is released from turret / vehicle / links, its client state is reset (the session, lastPlayerPS and
    // lastServerTime kept; stats[3] counts spawns, stats[2] = sess.maxHealth), the view height set from
    // player_standingViewHeight, the entity placed at the spawn point with the player hull, the client's cmd rewound to
    // level.time and one ClientEndFrame + ClientThink_real run (level.clientIsSpawning set), then the entity state is
    // rebuilt from the playerState. The spawn point itself is the script's choice (spawn point selection is script and
    // the spawn system's, not ClientSpawn's).
    public void ClientSpawn(uint ent, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        if ((mem.U32(client + GL.playerState_s.otherFlags) & OtherFlagsInWorld) != 0)
        {
            if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.TurretMask) != 0)
                G_ClientStopUsingTurret(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)));   // 006961bf 006d0980 (GTurretPlayer.cs)
            int vehEntNum = mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity);
            if (vehEntNum != 0x3ff)
                EntHandle_SetEnt(T6GameMemory.Ent(vehEntNum) + GE.r_ownerNum, 0);               // 006961cf 004b6280
        }
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            EntUnlink_Internal(ent, false);                                                     // 004c87d0 -> 0086c290 (server 00577260: EntUnlink_Internal(ent, 0))
        if (mem.U8(ent + GE.r_linked) != 0)
            SV_UnlinkEntity(ent);
        mem.I16(ent + GE.s_lerp + GL.LerpEntityState.useCount) = (short)(mem.I16(ent + GE.useCount) + 1);
        // link_viewClamp (client + 0x5700): 5fdb60 sets min.goal / max.goal to -180 / 180, 6b6bf0 copies the goals to
        // current and start and zeroes the times.
        uint clamp = CF(client, GL.gclient_t.link_viewClamp);
        mem.F32(clamp + ViewClampMinGoal0) = -180f; mem.F32(clamp + ViewClampMinGoal1) = -180f;
        mem.F32(clamp + ViewClampMaxGoal0) = 180f; mem.F32(clamp + ViewClampMaxGoal1) = 180f;
        LinkViewClampSnapToGoals(clamp);
        mem.I16(ent + GL.entityState_s.groundEntityNum) = 0x3ff;
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["player"]);
        mem.U8(ent + GE.r_svFlags) |= 1;
        mem.I32(ent + GE.clipmask) = (int)T6PmoveDriver.PlayerClipMask;
        mem.U8(ent + GL.gentity_t.takedamage) = 0;
        mem.U8(ent + GE.handler) = EntityHandler.Player;
        mem.I32(ent + GE.flags) = 0x1000;
        mem.U32(ent + GE.r_contents) = mem.I32(client + GC.sess) != SESS_STATE_DEAD ? PlayerCollision.BodyContents : 0u;     // 0048a6d0
        mem.F32(ent + GE.r_mins) = -15f; mem.F32(ent + GE.r_mins + 4) = -15f; mem.F32(ent + GE.r_mins + 8) = 0f;
        mem.F32(ent + GE.r_maxs) = 15f; mem.F32(ent + GE.r_maxs + 4) = 15f; mem.F32(ent + GE.r_maxs + 8) = 70f;

        // 006962d7..0069639c: the client is cleared; the session (0x270 bytes from client + 0x5410), lastPlayerPS and
        // lastServerTime survive; ps.eFlags keeps bits 0x100002.
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.KeptAcrossSpawn;
        byte[] session = mem.Bytes(client + GC.sess, 0x270).ToArray();
        int lastServerTime = mem.I32(CF(client, GL.gclient_t.lastServerTime));
        int spawnCount = mem.I32(client + GL.playerState_s.stats + 12);
        ClientClearFields(client);
        byte[] lastPlayerPs = mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size).ToArray();
        mem.Clear(client, T6GameMemory.GCLIENT_SIZE);
        lastPlayerPs.CopyTo(mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size));
        session.CopyTo(mem.Bytes(client + GC.sess, 0x270));
        mem.I32(CF(client, GL.gclient_t.lastServerTime)) = lastServerTime;
        mem.I32(client + GL.playerState_s.stats + 12) = spawnCount + 1;
        mem.I32(CF(client, GL.gclient_t.spectatorClient)) = -1;
        mem.I32(client + GC.sess_cs + GL.clientState_s.attachedVehEntNum) = 0x3ff;
        mem.I32(client + GL.playerState_s.stats + 8) = mem.I32(client + GC.sess_maxHealth);
        mem.I32(client + GC.sess_cs + GL.clientState_s.clientIndex) = number;
        mem.I32(client + GL.playerState_s.clientNum) = number;
        mem.U32(client + GL.playerState_s.eFlags) = eFlags;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        // 006963cb..006963f3: sess.cmd = the client's last usercmd (ClientThink's source); ps.eFlags ^= 2 (the teleport bit).
        sessCmd[number] = svs_clients[number].lastCmd.Copy();
        StoreSessCmd(client, sessCmd[number]);
        mem.U32(client + GL.playerState_s.eFlags) ^= EntityFlags.Teleport;
        int standing = DvarInt("player_standingViewHeight");
        mem.F32(client + GL.playerState_s.viewHeightCurrent) = standing;
        mem.I32(client + GL.playerState_s.viewHeightTarget) = standing;
        mem.I32(client + GL.playerState_s.viewHeightLerpTime) = 0;
        mem.F32(client + GL.playerState_s.dofNearBlur) = 6.0f;
        mem.F32(client + GL.playerState_s.dofFarBlur) = 1.8f;
        mem.I32(client + GL.playerState_s.spreadOverride) = 0;
        mem.I32(client + GL.playerState_s.spreadOverrideState) = 0;
        mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) = 0;
        mem.I32(client + GL.playerState_s.throwBackGrenadeOwner) = 0x3ff;
        mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = 0x3ff;
        for (int i = 0; i < 15; ++i)
        {
            uint held = client + GL.playerState_s.heldWeapons + (uint)(i * GL.PlayerHeldWeapon.Size);
            uint heldWeapon = mem.U32(held);
            if (heldWeapon != 0 && (heldWeapon & 0xff) != 0)
                mem.U8(held + GL.PlayerHeldWeapon.quickReload) = (byte)(T6BgWeapons.IsDualMag(WeaponDefs, heldWeapon) ? 1 : 0);
        }
        uint curWeapon = mem.U32(client + GL.playerState_s.weapon);
        if (T6BgWeapons.IsDualWield(WeaponDefs, curWeapon))                                     // 006625b0 (server 00875fb0)
        {
            if (mem.I32(client + GL.playerState_s.pm_type) < 10)
            {
                mem.U32(client + GL.playerState_s.weapAnimLeft) = (~mem.U32(client + GL.playerState_s.weapAnimLeft) & 0x400u) | 1u;
                mem.U32(client + GL.playerState_s.weapAnim) = (~mem.U32(client + GL.playerState_s.weapAnim) & 0x400u) | 1u;
            }
        }
        else if (mem.I32(client + GL.playerState_s.pm_type) < 10)
            mem.U32(client + GL.playerState_s.weapAnim) = (~mem.U32(client + GL.playerState_s.weapAnim) & 0x400u) | 1u;
        // 0069650f..: G_SetOrigin (006c4420), ps.origin, PMF_RESPAWNED, SetClientViewAngle (5633f0).
        G_SetOrigin(ent, [origin[0], origin[1], origin[2]]);
        for (int i = 0; i < 3; ++i)
            mem.F32(client + GL.playerState_s.origin + (uint)i * 4) = origin[i];
        mem.U32(client + GL.playerState_s.pm_flags) |= T6PmFlags.WeaponFrozen;
        SetClientViewAngle(ent, angles[0], angles[1], 0f);
        mem.I32(CF(client, GL.gclient_t.inactivityTime)) = DvarInt("g_inactivity") * 1000 + level_time;
        sessCmd[number].ButtonBits0 &= ~UserButtons.ClearedAtSpawn;
        StoreSessCmd(client, sessCmd[number]);
        uint bb = CF(client, GL.gclient_t.button_bits);
        mem.U32(bb) = mem.U32(client + GC.sess_cmd + GL.usercmd_s.button_bits);
        mem.U32(bb + 4) = mem.U32(client + GC.sess_cmd + GL.usercmd_s.button_bits + 4);
        LevelI32(GL.level_locals_t.clientIsSpawning) = 1;
        mem.I32(CF(client, GL.gclient_t.lastSpawnTime)) = level_time;
        sessCmd[number].ServerTime = level_time;
        StoreSessCmd(client, sessCmd[number]);
        mem.I32(client + GL.playerState_s.commandTime) = level_time - 100;
        ClientEndFrame(ent);
        ClientThink_real(ent, sessCmd[number]);
        LevelI32(GL.level_locals_t.clientIsSpawning) = 0;
        BG_PlayerStateToEntityState(client, ent, 1, 1);
    }

    // ===== t6mp 005633f0 (server 00576890): SetClientViewAngle(ent, angle) =====
    // Prone players not in a vehicle/turret clamp yaw to bg_prone_yawcap around ps.proneDirection and pitch to +-45 deg
    // around ps.proneTorsoPitch. ps.viewangles = angle, currentAngles follows unless linked, and delta_angles are
    // re-derived from the last usercmd (InitClientDeltaAngles).
    void SetClientViewAngle(uint ent, float pitch, float yaw, float roll)
    {
        uint client = mem.U32(ent + GE.client);
        if ((mem.U32(client + GL.playerState_s.pm_flags) & T6PmFlags.Prone) != 0 && (mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.VehicleOrTurret) == 0)
        {
            const float Inv360 = 1f / 360f;
            float deltaYaw = ProneAngleDelta(mem.F32(client + GL.playerState_s.proneDirection), yaw);
            float yawCap = DvarFloat("bg_prone_yawcap");
            if (deltaYaw > yawCap || deltaYaw < -yawCap)
            {
                float excess = deltaYaw > yawCap ? deltaYaw - yawCap : deltaYaw + yawCap;
                mem.F32(client + GL.playerState_s.delta_angles + 4) += excess;
                float proneDir = mem.F32(client + GL.playerState_s.proneDirection);
                yaw = T6Angles.Normalize360(excess <= 0f ? proneDir + yawCap : proneDir - yawCap);
            }
            float deltaPitch = ProneAngleDelta(mem.F32(client + GL.playerState_s.proneTorsoPitch), pitch);
            if (deltaPitch > 45f || deltaPitch < -45f)
            {
                float excess = deltaPitch > 45f ? deltaPitch - 45f : deltaPitch + 45f;
                mem.F32(client + GL.playerState_s.delta_angles) += excess;
                float pronePitch = mem.F32(client + GL.playerState_s.proneTorsoPitch);
                float turns = excess <= 0f ? pronePitch * Inv360 + 0.125f : (pronePitch - 45f) * Inv360;
                pitch = (turns - MathF.Floor(turns + 0.5f)) * 360f;
            }
        }
        mem.F32(client + GL.playerState_s.viewangles) = pitch;
        mem.F32(client + GL.playerState_s.viewangles + 4) = yaw;
        mem.F32(client + GL.playerState_s.viewangles + 8) = roll;
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) == 0)
            for (int i = 0; i < 3; ++i)
                mem.F32(ent + GE.r_currentAngles + (uint)i * 4) = mem.F32(client + GL.playerState_s.viewangles + (uint)i * 4);
        InitClientDeltaAngles(client);
    }

    static float ProneAngleDelta(float a, float b)
    {
        const float Inv360 = 1f / 360f;
        float t = (a - b) * Inv360;
        t = (t - MathF.Floor(t + 0.5f)) * 360f * Inv360;
        return (t - MathF.Floor(t + 0.5f)) * 360f;
    }

    // ===== t6mp 005562b0 (server InitClientDeltaAngles): delta_angles[i] from viewangles and the last usercmd's angles =====
    // delta[i] = (x - floor(x + 0.5)) * 360 where x = (viewangles[i] - angles[i] * (360 / 65536)) / 360.
    void InitClientDeltaAngles(uint client)
    {
        T6UserCmd cmd = sessCmd[T6GameMemory.ClientNum(client)];
        int[] angles = [cmd.AnglesPitch, cmd.AnglesYaw, 0];
        for (int i = 0; i < 3; ++i)
        {
            float x = (mem.F32(client + GL.playerState_s.viewangles + (uint)i * 4) - angles[i] * 0.0054931640625f) * (1f / 360f);
            float r = MathF.Floor(x + 0.5f);
            mem.F32(client + GL.playerState_s.delta_angles + (uint)i * 4) = (x - r) * 360f;
        }
    }
}
