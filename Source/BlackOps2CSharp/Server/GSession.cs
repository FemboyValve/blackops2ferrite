using System.Globalization;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4 (Docs/T6HudPort.md "R2: session"): the session / host / identity / level-flow builtins of the server game -- ban, kick,
// exitlevel, map_restart, endlobby, starthostmigration, sethostmigrationstatus, changeadvertisedstatus, getlocalprofileint,
// precacheleaderboards, giveachievement and the player methods getguid, getxuid, ishost, getleagueteamid, getpregameclass --
// transcribed from t6mp's handlers (0084xxxx / 0085xxxx / 0082xxxx). The offline / system-link listen server path is modelled
// exactly as the disassembly gates it (sSessionModeState 02562ac4, sGameModeState 02560890, the `dedicated` dvar 02562bc0);
// the Live / Demonware globals the online arms read are lane-owned state objects that stay at their .bss zero until a Live
// layer fills them (SessionLiveState), and an arm that needs an unported system is a loud trap.
// ============================================================================

/// <summary>What the session builtins need from the host's client side: the console command buffer (Cbuf_AddText 005bdf70),
/// the primary controller (Com_ControllerIndexes_GetPrimary 00576cc0) and the gamer profile (GamerProfile_GetInt by name,
/// 0054cb60). The plugin's <see cref="LuiCodServerSessionServices"/> implements it over the client engine.</summary>
internal interface IServerSessionServices
{
    void Cbuf_AddText(int localClientNum, string text);
    int Com_ControllerIndexes_GetPrimary();
    int GamerProfile_GetIntByName(string name, int controllerIndex);
}

/// <summary>The services over the client engine of the LUI host (LuiCodCmd, LuiCodGamerProfile).</summary>
internal sealed class LuiCodServerSessionServices(LuiCodEngine engine) : IServerSessionServices
{
    public void Cbuf_AddText(int localClientNum, string text) =>
        engine.Cmd.Cbuf_AddText(localClientNum, System.Text.Encoding.Latin1.GetBytes(text));

    public int Com_ControllerIndexes_GetPrimary() => LuiCodSeam.Com_ControllerIndexes_GetPrimary();

    public int GamerProfile_GetIntByName(string name, int controllerIndex) =>
        engine.GamerProfile.GamerProfile_GetIntByName(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(name)), controllerIndex);
}

/// <summary>The Live session globals the host query reads (t6mp .bss, zero while no online session exists): the party
/// session pointer slot 012a7000 with its "connected" flag 012b058c and host index 012b04a0, and the two lobby session
/// slots 012b2308 / 012b230c with flag 012bb894 and host index 012bb7a8, plus the connection's advertisement
/// (304f790 + 0x140 / 0x170).</summary>
internal sealed class SessionLiveState
{
    public uint PartySessionSlot, PartyConnected, PartyHostIndex;
    public uint LobbySessionSlotA, LobbySessionSlotB, LobbyConnected, LobbyHostIndex;
    public int AdvertisedStatus;
    public int AdvertisementDirty;
}

internal sealed partial class T6ServerGame
{
    /// <summary>primaryLocalClient (t6mp [00d52b40], 006b40f0): the listen server's local client.</summary>
    const int SessionPrimaryLocalClient = 0;

    /// <summary>The party session object the host query compares the Live slots with (t6mp 02f5d830).</summary>
    const uint PartySessionAddress = 0x02f5d830;

    /// <summary>com_maxclients bound of the per-client tables (t6mp 025e456c): the table size, MAX_CLIENTS.</summary>
    const int SessionClientTableSize = T6GameMemory.MAX_CLIENTS;

    /// <summary>The host's console / profile services (set by the host; absent: the builtins that need them trap).</summary>
    public IServerSessionServices? SessionServices { get; set; }

    /// <summary>The Live globals (see <see cref="SessionLiveState"/>).</summary>
    public SessionLiveState SessionLive { get; } = new();

    /// <summary>svs.clients[n] + 0x40280 (the GUID SV_DirectConnect stores; zero until set): G2 sets it on connect.</summary>
    public int[] ClientGuid { get; } = new int[SessionClientTableSize];

    /// <summary>The per-client-slot xuid table (t6mp 029287b0, 8 bytes each): SV_SetXUIDConfigStrings fills it from the party
    /// session; zero .bss otherwise.</summary>
    public ulong[] PartyXuid { get; } = new ulong[SessionClientTableSize];

    /// <summary>The server shutdown request (t6mp 028efebc / 028efec0): set by the exit-level path, consumed by the frame's
    /// kill check (004d98f0: SV_Shutdown with the reason, EXE_SERVERKILLED when empty).</summary>
    public bool ShutdownRequested { get; set; }
    public string ShutdownReason { get; set; } = "";

    /// <summary>The leaderboard name list precacheleaderboards builds (t6mp 0247a6e0, 0x400 bytes).</summary>
    public string LeaderboardList { get; private set; } = "";

    IServerSessionServices Services(uint address, string why) =>
        SessionServices ?? throw Trap(address, $"{why}: the host has not supplied IServerSessionServices");

    /// <summary>Cbuf_AddText(primaryLocalClient, text) (t6mp 006b40f0 + 005bdf70).</summary>
    void SessionCbuf(string text) => Services(0x005bdf70, "Cbuf_AddText").Cbuf_AddText(SessionPrimaryLocalClient, text);

    // Session mode / game mode bits the builtins test (t6mp 0043e970: sSessionModeState bit 2 = online; 005b44c0(n):
    // sGameModeState bit n).
    bool SessionIsOnline() => (env_.SessionModeState() & 4) != 0;
    bool GameModeBit(int bit) => (env_.GameModeState() & (1u << bit)) != 0;

    // ---- the entity / player checks the methods start with ----

    // The player entity of a method call: a class other than the entity class is the script error "not an entity"
    // (t6mp 006303e0 with 00c43d0c); an entity without a client is "entity %i is not a player" (00bdd3d4).
    uint SessionPlayerEntity(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");
            return 0;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_ObjectError(inst, string.Create(CultureInfo.InvariantCulture, $"entity {entref.entnum} is not a player"));
        return ent;
    }

    void RegisterSession()
    {
        // Paired MP005b30f0 / shipped ZM006d1d00: offline returns zero; online/system-link
        // counts the actual game lobby and excludes its first member. The
        // minimum of one applies before subtraction, not to the result.
        Fn(0x005b30f0, g => GscVm.Scr_AddInt(g.inst,
            (g.env_.SessionModeState() & 6) == 0 ? 0 : Math.Max(g.env_.GameLobbyMemberCount(), 1) - 1));
        // 00853c20 ban(clientNum) / 00853bf0 kick(clientNum): the console commands "banClient %i\n" / "tempBanClient %i\n".
        Fn(0x00853c20, g => g.SessionCbuf(string.Create(CultureInfo.InvariantCulture, $"banClient {GscVm.Scr_GetInt(g.inst, 0)}\n")));
        Fn(0x00853bf0, g => g.SessionCbuf(string.Create(CultureInfo.InvariantCulture, $"tempBanClient {GscVm.Scr_GetInt(g.inst, 0)}\n")));
        // 00853590 exitlevel([persist]) / 00853430 map_restart([persist]).
        Fn(0x00853590, g => g.GScr_ExitLevel());
        Fn(0x00853430, g => g.GScr_MapRestart());
        // 00855870 endlobby(): "xpartydisbandafterround\n". 008583a0 starthostmigration(): "hostmigration_start\n".
        Fn(0x00855870, g => g.SessionCbuf("xpartydisbandafterround\n"));
        Fn(0x008583a0, g => g.SessionCbuf("hostmigration_start\n"));
        // 00858370 sethostmigrationstatus(int): 0 clears level.hostMigrationActive; else sets it and
        // level.hostMigrationStart = level.time.
        Fn(0x00858370, g =>
        {
            if (GscVm.Scr_GetInt(g.inst, 0) == 0)
            {
                g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) = 0;
                return;
            }
            int time = g.level_time;
            g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) = 1;
            g.LevelI32(GL.level_locals_t.hostMigrationStart) = time;
        });
        // 008581d0 changeadvertisedstatus(int) -> 005cb390(status != 0, false): the advertisement changes when the flag differs
        // (the forced argument is always false here); changing marks it dirty.
        Fn(0x008581d0, g =>
        {
            int status = GscVm.Scr_GetInt(g.inst, 0) != 0 ? 1 : 0;
            if (status == g.SessionLive.AdvertisedStatus)
                return;
            g.SessionLive.AdvertisedStatus = status;
            g.SessionLive.AdvertisementDirty = 1;
        });
        // 00841350 getlocalprofileint(name): GamerProfile_GetInt(name, the primary controller) as an int.
        Fn(0x00841350, g =>
        {
            IServerSessionServices services = g.Services(0x0054cb60, "getlocalprofileint");
            int controller = services.Com_ControllerIndexes_GetPrimary();
            GscVm.Scr_AddInt(g.inst, services.GamerProfile_GetIntByName(g.ParamString(0), controller));
        });
        // Shipped ZM 00840660/00840670: the only write is level.disable_grenade_suicide = 1/0.
        // CookedGrenadeExplosionEvent consumes this real level policy.
        Fn(0x00842300, g => g.LevelI32(GL.level_locals_t.disable_grenade_suicide) = 1);
        Fn(0x00842310, g => g.LevelI32(GL.level_locals_t.disable_grenade_suicide) = 0);
        // 00842320 precacheleaderboards(name): the name list, space separated.
        Fn(0x00842320, g => g.GScr_PrecacheLeaderboards());
        // 00855d30 giveachievement (method).
        Method(0x00855d30, (g, entref) => g.GScr_GiveAchievement(entref));
        // 00828680 getguid / 008286e0 getxuid / 008287d0 ishost / 00828860 ishostforbots / 0082a0e0 getleagueteamid / 00858090 getpregameclass.
        Method(0x00828680, (g, entref) => g.PlayerGetGuid(entref));
        Method(0x008286e0, (g, entref) => g.PlayerGetXuid(entref));
        Method(0x008287d0, (g, entref) => g.PlayerIsHost(entref));
        // 00828860 ishostforbots (method, `_utility::gethostplayerforbots`): the same two player checks (006303e0 object errors, 00828860..00828893),
        // then a tail call of ishost 008287d0 with the unchanged entref (00828897..008288a8; 008288a9 is the not-an-entity branch of the same prologue).
        Method(0x00828860, (g, entref) => g.PlayerIsHost(entref));
        Method(0x0082a0e0, (g, entref) => g.PlayerGetLeagueTeamId(entref));
        Method(0x00858090, (g, entref) => GscVm.Scr_AddUndefined(g.inst));
    }

    // ===== t6mp 00853590: GScr_ExitLevel (server 005e....) =====
    // level.finished (t6mp 02369690) must be 0 (else the script error "map_restart already called" for 1, "exitlevel already
    // called"); finished = 3, savepersist = 0 (02367db4), then the parameter count: any parameter sets savepersist =
    // Scr_GetInt(0). Then 00597ca0 (G_ExitLevel below) and the tail 005ca660 (connected clients to connecting, the log line).
    void GScr_ExitLevel()
    {
        SessionLevelFlowGate();
        LevelI32(GL.level_locals_t.finished) = 3;
        LevelI32(GL.level_locals_t.savepersist) = 0;
        if (GscVm.Scr_GetNumParam(inst) != 0)
            LevelI32(GL.level_locals_t.savepersist) = GscVm.Scr_GetInt(inst, 0);
        G_ExitLevelPrepare();
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Client(i);
            if (mem.I32(client + GC.sess_connected) == 2)
                mem.I32(client + GC.sess_connected) = 1;
        }
        G_LogPrintf("ExitLevel: executed\n");
    }

    // ===== t6mp 00853430: GScr_MapRestart =====
    // The same gate; finished = 1, savepersist as above; then the console command "fast_restart\n" (the host's command system
    // runs the server restart: G2's map restart machinery is the consumer of that command).
    void GScr_MapRestart()
    {
        SessionLevelFlowGate();
        LevelI32(GL.level_locals_t.finished) = 1;
        LevelI32(GL.level_locals_t.savepersist) = 0;
        if (GscVm.Scr_GetNumParam(inst) != 0)
            LevelI32(GL.level_locals_t.savepersist) = GscVm.Scr_GetInt(inst, 0);
        SessionCbuf("fast_restart\n");
    }

    void SessionLevelFlowGate()
    {
        int finished = LevelI32(GL.level_locals_t.finished);
        if (finished != 0)
            GscVm.Scr_Error(inst, finished == 1 ? "map_restart already called" : "exitlevel already called", false);
    }

    // ===== t6mp 00597ca0: the exit-level preparation =====
    // A dedicated server in the state 030f4404 == 1 runs 0062e130(0) (the dedicated shutdown pass: not ported, loud). An
    // online session (sSessionModeState bit 2) walks the active clients (state 5) and updates the Live session's members
    // (00673f60 / 00418260 / 0050b830: Live is not ported, loud for any active client). Then svs shutdown is requested
    // (028efebc = 1) with the reason "EXE_MATCHENDED" when a Live session is connected or the session is offline, else
    // "hostquit".
    void G_ExitLevelPrepare()
    {
        if (DvarInt("dedicated") != 0)
            throw Trap(0x0062e130, "exitlevel on a dedicated server: the dedicated shutdown pass is not ported");
        bool online = SessionIsOnline();
        if (online)
        {
            for (int i = 0; i < level_maxclients; ++i)
            {
                if (svs_clients[i].state == CS_ACTIVE_SESSION)
                    throw Trap(0x00673f60, "exitlevel in an online session: the Live session member update is not ported");
            }
        }
        ShutdownRequested = true;
        ShutdownReason = SessionLive.PartyConnected != 0 || !online ? "EXE_MATCHENDED" : "hostquit";
    }

    /// <summary>clientConnectState_t CS_ACTIVE (t6mp: client_t.header.state == 5).</summary>
    const int CS_ACTIVE_SESSION = 5;

    // ===== t6mp 00842320: GScr_PrecacheLeaderboards =====
    // level.bRegisterLeaderboards (02367dd4) = 1; outside the level / gametype load the script error "precacheLeaderboards must
    // be called before any wait statements in the gametype or level script\n". The name joins the list (0247a6e0): the first
    // replaces the empty list, later ones append " name" (retail strcat has no bound; the list is 0x400 bytes: a longer one
    // is a loud trap rather than an overflow).
    void GScr_PrecacheLeaderboards()
    {
        LevelI32(GL.level_locals_t.bRegisterLeaderboards) = 1;
        if (level_initializing == 0)
            GscVm.Scr_Error(inst, "precacheLeaderboards must be called before any wait statements in the gametype or level script\n", false);
        string name = ParamString(0);
        string joined = LeaderboardList.Length == 0 ? name : LeaderboardList + " " + name;
        if (joined.Length >= 0x400)
            throw Trap(0x00842320, "precacheleaderboards: the leaderboard list outgrew its 0x400-byte buffer (retail overflows it)");
        LeaderboardList = joined;
    }

    // ===== t6mp 00855d30: GScr_GiveAchievement (method) =====
    // The achievement name must not be empty ("giveachievement: achievement must be named"); the entity must be a player
    // entity ("giveachievement: entity must be a player entity"; a non-entity reference is "not an entity"); then the server
    // command "# <name>" (type 1) goes to that client.
    void GScr_GiveAchievement(scr_entref_t entref)
    {
        string name = ParamString(0);
        if (name.Length == 0)
            GscVm.Scr_Error(inst, "giveachievement: achievement must be named", false);
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, "giveachievement: entity must be a player entity", false);
        SV_GameSendServerCommand(mem.I32(ent + GE.s_number), 1, $"{(char)0x23} {name}");
    }

    // ===== t6mp 00828680: getguid (method) =====
    // The player check, then Scr_AddInt of the client's GUID (004b5250(entnum): 0 outside [0, com_maxclients)).
    void PlayerGetGuid(scr_entref_t entref)
    {
        SessionPlayerEntity(entref);
        int clientNum = entref.entnum;
        int guid = clientNum >= 0 && clientNum < DvarInt("com_maxclients") ? ClientGuidOf(clientNum) : 0;
        GscVm.Scr_AddInt(inst, guid);
    }

    int ClientGuidOf(int clientNum) =>
        clientNum < ClientGuid.Length ? ClientGuid[clientNum] : throw Trap(0x004b5250, $"getguid: client {clientNum} is outside the port's client table");

    // ===== t6mp 008286e0: getxuid (method) =====
    // The player check; more than one parameter is the script error "USAGE: self getXuid()\n"; the client's xuid
    // (029287b0[clientState.clientIndex], 8 bytes) as Scr_AddString("%llx").
    void PlayerGetXuid(scr_entref_t entref)
    {
        uint ent = SessionPlayerEntity(entref);
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count != 0 && count != 1)
            GscVm.Scr_Error(inst, "USAGE: self getXuid()\n", false);
        uint client = mem.U32(ent + GE.client);
        int index = mem.I32(client + (uint)GC.sess_cs);
        if ((uint)index >= PartyXuid.Length)
            throw Trap(0x004b6be0, $"getxuid: clientIndex {index} is outside the port's xuid table");
        GscVm.Scr_AddString(inst, B(PartyXuid[index].ToString("x", CultureInfo.InvariantCulture)));
    }

    // ===== t6mp 008287d0 / 0046a710: ishost (method) =====
    // The player check, then Scr_AddInt of the session host query on the party session for the client's clientIndex.
    void PlayerIsHost(scr_entref_t entref)
    {
        uint ent = SessionPlayerEntity(entref);
        int index = mem.I32(mem.U32(ent + GE.client) + (uint)GC.sess_cs);
        GscVm.Scr_AddInt(inst, Session_IsHost(PartySessionAddress, index) ? 1 : 0);
    }

    // ===== t6mp 0046a710: Session_IsHost(session, clientIndex) =====
    // A dedicated server answers false. The party slot (012a7000 == session) with its connected flag answers its host index
    // equals clientIndex; the lobby slots (012b2308 / 012b230c == session) likewise with their flag and index; otherwise
    // clientIndex == 0 (the local player of an offline / system-link game hosts).
    bool Session_IsHost(uint session, int clientIndex)
    {
        if (DvarInt("dedicated") != 0)
            return false;
        SessionLiveState live = SessionLive;
        if (live.PartySessionSlot == session && live.PartyConnected != 0)
            return live.PartyHostIndex == (uint)clientIndex;
        if ((live.LobbySessionSlotA == session || live.LobbySessionSlotB == session) && live.LobbyConnected != 0)
            return live.LobbyHostIndex == (uint)clientIndex;
        return clientIndex == 0;
    }

    // ===== t6mp 0082a0e0: getleagueteamid (method) =====
    // The player check; in a league game (sGameModeState bit 6) Scr_AddString("%lld" of the client's 64-bit league team id at
    // client + 0x5578), else the empty string.
    void PlayerGetLeagueTeamId(scr_entref_t entref)
    {
        uint ent = SessionPlayerEntity(entref);
        if (!GameModeBit(6))
        {
            GscVm.Scr_AddString(inst, Z(""));
            return;
        }
        long id = mem.R<long>(mem.U32(ent + GE.client) + (uint)GCH.LeagueTeamId);
        GscVm.Scr_AddString(inst, B(id.ToString(CultureInfo.InvariantCulture)));
    }
}
