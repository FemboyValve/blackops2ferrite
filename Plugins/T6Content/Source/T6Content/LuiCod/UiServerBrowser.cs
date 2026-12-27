using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The UI server browser behind SYSTEM LINK > JOIN GAME (the ServerBrowser popup, ui/t6/serverlist.lua): the LAN
// server table of clientStatic (cls.localServers 011c7f18), the LAN_* accessors over it, the Info-string helpers and
// sharedUiInfo.serverStatus (0296f2a4..) with the refresh / display-list builders the Engine.ServerList* bindings
// call. Transcribed from the decrypted t6mp image; the layouts are the reference's ghidra_types.h serverInfo_t /
// serverStatus_s, which match every offset t6mp uses here.
//
// What retail PC does with it (verified in t6mp, not assumed): the browser only ever lists cls.localServers
// (LAN_GetServerCount 0069cc40 returns cls.numlocalservers for source 0 and 0 for every other source), and nothing in
// t6mp writes cls.numlocalservers (its one code reference is that read). ui_netSource is registered with default 1
// (no config, zone or LUI script sets it; its only writers are legacy menu scripts and ownerdraws), so the refresh
// never runs the "localservers\n" text, which is not a registered console command either (see LuiCodCmd.Table.g.cs).
// The retail list is therefore always empty; there is no LAN discovery for a networking seam to carry. The paths a
// filled table would take (UI_BinaryServerInsertion, the address formatting of an IP entry, the password popup) are
// loud traps.
//
// The class shares LuiCodParty's dvar and engine helpers.
// ============================================================================

/// <summary>serverInfo_t (t6mp stride 0x110, cls.localServers[0] at 011c7f18): the fields t6mp's LAN code reads.</summary>
internal sealed class UiLocalServer
{
    // +0x00 xnaddr, +0x24 xnkey, +0x34 xnkid, +0x40 slots, +0x50 nonce: never read by the browser.
    public uint adrIp;                                  // +0x58 netadr_t: ip
    public ushort adrPort;                              // +0x5c port
    public int adrType;                                 // +0x60 type (2 loopback, 4 IP)
    public int adrLocalNetId;                           // +0x64 localNetID
    public ushort adrServerId;                          // +0x68 serverID
    public byte allowAnonymous;                         // +0x6c
    public byte bPassword;                              // +0x6d
    public byte pure;                                   // +0x6e
    public sbyte consoleDisabled;                       // +0x6f
    public byte netType;                                // +0x70
    public byte clients;                                // +0x71
    public byte maxClients;                             // +0x72
    public byte dirty;                                  // +0x73: the browser's visible flag
    public sbyte friendlyfire;                          // +0x74
    public sbyte killcam;                               // +0x75
    public sbyte hardcore;                              // +0x76
    public byte hardware;                               // +0x77
    public byte mod;                                    // +0x78
    public byte voice;                                  // +0x79
    public short minPing;                               // +0x7c
    public short maxPing;                               // +0x7e
    public short ping;                                  // +0x80
    public int pingedTime;                              // +0x84
    public readonly byte[] hostName = new byte[32];     // +0x88
    public readonly byte[] mapName = new byte[32];      // +0xa8
    public readonly byte[] game = new byte[24];         // +0xc8
    public readonly byte[] gameType = new byte[16];     // +0xe0
    public byte isInGame;                               // +0xf0
    public ulong friendsBits;                           // +0xf8
}

internal sealed partial class LuiCodEngine
{
    // ---- clientStatic (cls) -------------------------------------------------------------------------------------
    public int clsNumLocalServers;                                          // 011c7f10: never written in t6mp
    public readonly UiLocalServer[] clsLocalServers = NewLocalServers();    // 011c7f18, 128 x 0x110
    public int clsPingedServerCount;                                        // 011d071c

    // ---- sharedUiInfo.serverStatus (serverStatus_s) ---------------------------------------------------------------
    public int serverStatusRefreshTime;                                     // 0296f2a4
    public int serverStatusSortKey;                                         // 0296f2ac
    public int serverStatusSortDir;                                         // 0296f2b0
    public int serverStatusRefreshActive;                                   // 0296f2b8
    public int serverStatusCurrentServer;                                   // 0296f2bc
    public readonly int[] serverStatusDisplayServers = new int[20000];      // 0296f2c0
    public int serverStatusNumDisplayServers;                               // 02982b40
    public int serverStatusServerCount;                                     // 02982b44
    public int serverStatusNumPlayersOnServers;                             // 02982b48
    public int serverStatusNextDisplayRefresh;                              // 02982b4c
    public int serverStatusMotdLen;                                         // 02982b58
    public int serverStatusMotdWidth;                                       // 02982b5c
    public readonly byte[] serverStatusMotd = new byte[0x400];              // 02982b70
    public readonly byte[] serverStatusFriendNameInd = new byte[300];       // 02982f70: displayServersFriendNameInd
    public int serverStatusNumHiddenAfterInsert_desc;                       // 029d476c: counted by the display build
    public int uiPeerRefreshPending_desc;                                   // 029859d4: cleared by ServerListStopRefresh

    // ---- the browser's static buffers ------------------------------------------------------------------------------
    public readonly byte[] serverListInfo = new byte[0x400];                // 029d4798 (Engine.ServerListGetServers)
    public readonly byte[] serverListHostName = new byte[0x26];             // 029d4770
    public readonly byte[] serverJoinInfo = new byte[0x400];                // 02986820 (Engine.ServerListJoinServer)
    public readonly byte[] serverFeederInfo = new byte[0x400];              // 0294cfe0 (the servers feeder selection)

    /// <summary>uiInfo.uiDC.realTime (02956230): cls.realtime, set by UI_UpdateTime (00533a20) at each
    /// SCR_DrawScreenField.</summary>
    public int uiDcRealTime;

    /// <summary>The two rotating Info_ValueForKey results of the main thread (02b12078, 0x2000 each; index 02b31778).</summary>
    public readonly byte[][] infoValueBuffers = [new byte[0x2000], new byte[0x2000]];
    public int infoValueIndex;

    static UiLocalServer[] NewLocalServers()
    {
        var servers = new UiLocalServer[128];
        for (int i = 0; i < servers.Length; ++i)
            servers[i] = new UiLocalServer();
        return servers;
    }
}

internal static partial class LuiCodParty
{
    const int AS_LOCAL = 0;
    const int AS_FAVORITES = 2;
    const int FEEDER_SERVERS = 2;

    // =================================================================================================================
    // Info strings
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00508710: Info_ValueForKey(s, key): NULL s or key -> "" (00c18f98). The main thread's result buffer index
    // (02b31778) advances mod 2 before the walk. A leading '\' is skipped; then pairs: the key (up to '\' or the end)
    // into a 0x2000 stack buffer, the value into the result buffer; a component of 0x2000 bytes or more is
    // Com_Error(ERR_DROP, "Info_ValueForKey: oversize infostring") (00c203d0; left a loud error here). A key ending
    // the string -> "". I_strnicmp(key, pkey, 0x7fffffff) == 0 -> the value; else the next pair, "" at the end.
    // ---------------------------------------------------------------------------------------------------------------
    internal static ReadOnlySpan<byte> Info_ValueForKey(ReadOnlySpan<byte> s, ReadOnlySpan<byte> key)
    {
        var e = E;
        e.infoValueIndex = (e.infoValueIndex + 1) & 1;
        byte[] value = e.infoValueBuffers[e.infoValueIndex];
        int p = 0;
        if (At(s, p) == '\\')
            ++p;
        while (true)
        {
            int keyStart = p;
            while (At(s, p) != '\\')
            {
                if (At(s, p) == 0)
                    return ""u8;
                ++p;
                if (p - keyStart >= 0x2000)
                    Lui.Lui.Com_Error(1, "Info_ValueForKey: oversize infostring");
            }
            ReadOnlySpan<byte> pkey = s[keyStart..p];
            ++p;
            int n = 0;
            while (At(s, p) != '\\' && At(s, p) != 0)
            {
                value[n++] = s[p++];
                if (n >= 0x2000)
                    Lui.Lui.Com_Error(1, "Info_ValueForKey: oversize infostring");
            }
            value[n] = 0;
            if (CRuntime.StrnICmp(key, pkey, 0x7fffffff) == 0)
                return value.AsSpan(0, n);
            if (At(s, p) == 0)
                return ""u8;
            ++p;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004e5ed0: Info_RemoveKey(s, key): strlen(s) >= 0x400 -> Com_Error(ERR_DROP, "Info_RemoveKey: oversize
    // infostring") (00c6860c); a key containing '\' -> nothing. Pairs from the start: the key copied, the value
    // skipped; an equal key (strcmp) -> the rest of the string moves over the pair; the end -> nothing.
    // ---------------------------------------------------------------------------------------------------------------
    static void Info_RemoveKey(byte[] s, ReadOnlySpan<byte> key)
    {
        if (CStrLen(s) >= 0x400)
            Lui.Lui.Com_Error(1, "Info_RemoveKey: oversize infostring");
        if (key.IndexOf((byte)'\\') >= 0)
            return;
        int p = 0;
        while (true)
        {
            int start = p;
            if (s[p] == '\\')
                ++p;
            int keyStart = p;
            while (s[p] != '\\')
            {
                if (s[p] == 0)
                    return;
                ++p;
            }
            ReadOnlySpan<byte> pkey = s.AsSpan(keyStart, p - keyStart);
            ++p;
            while (s[p] != '\\' && s[p] != 0)
                ++p;
            if (key.SequenceEqual(pkey))
            {
                int n = CStrLen(s, p);
                Array.Copy(s, p, s, start, n + 1);
                return;
            }
            if (s[p] == 0)
                return;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00406830: Info_SetValueForKey(s, key, value): strlen(s) >= 0x400 -> nothing. The value is cleaned into a
    // 0x400 buffer (at most 0x3ff source bytes, dropping '\', ';' and '"'). A key containing '\', ';' or '"' ->
    // nothing. Info_RemoveKey(s, key); an empty cleaned value -> done. Com_sprintf(0x400, "\%s\%s", key, value)
    // (0041aa60) <= 0 -> nothing; strlen(new) + strlen(s) > 0x400 -> nothing; else appended.
    // ---------------------------------------------------------------------------------------------------------------
    static void Info_SetValueForKey(byte[] s, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (CStrLen(s) >= 0x400)
            return;
        byte[] clean = new byte[0x400];
        int n = 0;
        for (int i = 0; i < 0x3ff && At(value, i) != 0; ++i)
        {
            byte c = value[i];
            if (c != '\\' && c != ';' && c != '"')
                clean[n++] = c;
        }
        clean[n] = 0;
        if (key.IndexOf((byte)'\\') >= 0 || key.IndexOf((byte)';') >= 0 || key.IndexOf((byte)'"') >= 0)
            return;
        Info_RemoveKey(s, key);
        if (clean[0] == 0)
            return;
        byte[] pair = new byte[0x400];
        if (LuiCodSeam.Com_sprintf(pair, 0x400, "\\%s\\%s"u8, HksPrintfArg.Str(key), HksPrintfArg.Str(clean.AsSpan(0, n))) <= 0)
            return;
        int pairLen = CStrLen(pair);
        int len = CStrLen(s);
        if (pairLen + len > 0x400)
            return;
        Array.Copy(pair, 0, s, len, pairLen + 1);
    }

    // =================================================================================================================
    // LAN (cls.localServers)
    // =================================================================================================================

    // t6mp 0069cc40: LAN_GetServerCount(source): cls.numlocalservers for AS_LOCAL, else 0.
    internal static int LAN_GetServerCount(int source) => source == AS_LOCAL ? E.clsNumLocalServers : 0;

    // t6mp 00968300: the LAN wait-for-response query: `xor eax, eax; ret` (the address is shared with other folded
    // empty functions).
    static int LAN_WaitServerResponse_desc(int source) => 0;

    // t6mp 005c1a40: LAN_ResetPings(source): AS_LOCAL only: cls.pingedServerCount = 0; every local server's ping = -1
    // and pingedTime = 0.
    static void LAN_ResetPings(int source)
    {
        if (source != AS_LOCAL)
            return;
        var e = E;
        e.clsPingedServerCount = 0;
        foreach (var server in e.clsLocalServers)
        {
            server.ping = -1;
            server.pingedTime = 0;
        }
    }

    // t6mp 004b6c00: LAN_MarkServerVisible(source, n, visible): AS_LOCAL only; n == -1 -> every local server, else
    // n in [0, 0x7f] (unsigned compare) -> that one; the dirty byte (+0x73) = visible.
    static void LAN_MarkServerVisible(int source, int n, bool visible)
    {
        if (source != AS_LOCAL)
            return;
        var servers = E.clsLocalServers;
        if (n == -1)
        {
            foreach (var server in servers)
                server.dirty = (byte)(visible ? 1 : 0);
        }
        else if ((uint)n <= 0x7f)
        {
            servers[n].dirty = (byte)(visible ? 1 : 0);
        }
    }

    // t6mp 005cafb0: LAN_ServerIsVisible(source, n): AS_LOCAL and n in [0, 0x7f]: the dirty byte; else 0.
    static int LAN_ServerIsVisible(int source, int n) =>
        source == AS_LOCAL && (uint)n <= 0x7f ? E.clsLocalServers[n].dirty : 0;

    // t6mp 00556270: LAN_GetServerPing(source, n): AS_LOCAL and n in [0, 0x7f]: the ping; else -1.
    static int LAN_GetServerPing(int source, int n) =>
        source == AS_LOCAL && (uint)n <= 0x7f ? E.clsLocalServers[n].ping : -1;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00476720: LAN_GetServerInfo(source, n, buf, buflen): AS_LOCAL with n in [0, 0x7f]: a 0x400 info string
    // from an empty stack buffer, Info_SetValueForKey in this order: hostname, mapname, isInGame, clients,
    // com_maxclients, ping, minping, maxping, game, gametype, nettype, addr (NET_AdrToString), pswrd, con_disabled,
    // pure, sv_allowAnonymous, ff, kc, hc, hw, mod, voice, friends (va("%i") of the low word of the 64-bit bits);
    // then I_strncpyz(buf, info, buflen) (a NULL buf skips everything). Otherwise buf[0] = 0 when buf is set.
    // ---------------------------------------------------------------------------------------------------------------
    static void LAN_GetServerInfo(int source, int n, byte[] buf, int buflen)
    {
        if (source != AS_LOCAL || (uint)n > 0x7f)
        {
            buf[0] = 0;
            return;
        }
        var server = E.clsLocalServers[n];
        byte[] info = new byte[0x400];
        Info_SetValueForKey(info, "hostname"u8, CStrOf(server.hostName));
        Info_SetValueForKey(info, "mapname"u8, CStrOf(server.mapName));
        Info_SetValueForKey(info, "isInGame"u8, VaInt(server.isInGame));
        Info_SetValueForKey(info, "clients"u8, VaInt(server.clients));
        Info_SetValueForKey(info, "com_maxclients"u8, VaInt(server.maxClients));
        Info_SetValueForKey(info, "ping"u8, VaInt(server.ping));
        Info_SetValueForKey(info, "minping"u8, VaInt(server.minPing));
        Info_SetValueForKey(info, "maxping"u8, VaInt(server.maxPing));
        Info_SetValueForKey(info, "game"u8, CStrOf(server.game));
        Info_SetValueForKey(info, "gametype"u8, CStrOf(server.gameType));
        Info_SetValueForKey(info, "nettype"u8, VaInt(server.netType));
        Info_SetValueForKey(info, "addr"u8, NET_AdrToString(server));
        Info_SetValueForKey(info, "pswrd"u8, VaInt(server.bPassword));
        Info_SetValueForKey(info, "con_disabled"u8, VaInt(server.consoleDisabled));
        Info_SetValueForKey(info, "pure"u8, VaInt(server.pure));
        Info_SetValueForKey(info, "sv_allowAnonymous"u8, VaInt(server.allowAnonymous));
        Info_SetValueForKey(info, "ff"u8, VaInt(server.friendlyfire));
        Info_SetValueForKey(info, "kc"u8, VaInt(server.killcam));
        Info_SetValueForKey(info, "hc"u8, VaInt(server.hardcore));
        Info_SetValueForKey(info, "hw"u8, VaInt(server.hardware));
        Info_SetValueForKey(info, "mod"u8, VaInt(server.mod));
        Info_SetValueForKey(info, "voice"u8, VaInt(server.voice));
        Info_SetValueForKey(info, "friends"u8, VaInt((int)(uint)server.friendsBits));
        LuiCodSeam.I_strncpyz(buf, LuiCStr.At(info), buflen);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006d9d20: NET_AdrToString(adr) into its static 0x40 buffer (027ecc30): "unknown"; type 2 -> "loopback";
    // type 4 -> "%i.%i.%i.%i:%i:%i (%d)" of the address bytes, the port through 004ce920 and the local net id. No
    // local server is ever filled (the table is only zero-initialised), so every entry has type 0; the IP form is a
    // loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static ReadOnlySpan<byte> NET_AdrToString(UiLocalServer server) => server.adrType switch
    {
        2 => "loopback"u8,
        4 => throw new HksTrapException(0x006d9d57, "NET_AdrToString of an IP address (a filled cls.localServers entry; t6mp never fills one)"),
        _ => "unknown"u8,
    };

    // =================================================================================================================
    // sharedUiInfo.serverStatus
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00576ae0: UI_StartServerRefresh(localClientNum, full): the UI context (00667bd0(006678c0(lcn))), the
    // controller (00534d70), source = ui_netSource. Com_RealTime(&q, local) (00455ff0); ui_lastServerRefresh_<source>
    // (0294e1e8[source]) = va("%s %i, %i   %i:%02i", UI_SafeTranslateString(the month's EXE_MONTH_ABV_* key
    // (004b2170, table 00d604d0)), mday, 1900 + year, hour, min). Not full: UI_UpdatePendingPings (006c8bd0). Full:
    // refreshActive = 1, numDisplayServers = numPlayersOnServers = 0, nextDisplayRefresh = realTime + 1000,
    // serverCount = LAN_GetServerCount(ui_netSource), displayServersFriendNameInd cleared (300 bytes),
    // LAN_MarkServerVisible(source, -1, 1), LAN_ResetPings(source); AS_LOCAL: Cmd_ExecuteSingleCommand(lcn,
    // controller, "localservers\n", 0) (0064b3b0; not a registered command) and refreshtime = realTime + 1000; other
    // sources: refreshtime = realTime + 5000.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void UI_StartServerRefresh(int localClientNum, bool full)
    {
        var e = E;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        int source = DvarInt("ui_netSource"u8);
        DateTime q = DateTime.Now;
        LuiCStr month = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(s_monthAbbreviations[q.Month - 1]));
        LuiCStr text = LuiCodSeam.va("%s %i, %i   %i:%02i"u8, HksPrintfArg.Str(month.Bytes), q.Day, q.Year, q.Hour, q.Minute);
        SetString(LastServerRefreshDvar(source), text.Bytes);
        if (!full)
        {
            UI_UpdatePendingPings();
            return;
        }
        e.serverStatusRefreshActive = 1;
        e.serverStatusNumDisplayServers = 0;
        e.serverStatusNumPlayersOnServers = 0;
        e.serverStatusNextDisplayRefresh = e.uiDcRealTime + 1000;
        e.serverStatusServerCount = LAN_GetServerCount(DvarInt("ui_netSource"u8));
        Array.Clear(e.serverStatusFriendNameInd);
        LAN_MarkServerVisible(source, -1, true);
        LAN_ResetPings(source);
        if (source == AS_LOCAL)
        {
            e.Cmd.Cmd_ExecuteSingleCommandInternal(localClientNum, controller, 0, "localservers\n\0"u8.ToArray(), false);
            e.serverStatusRefreshTime = e.uiDcRealTime + 1000;
        }
        else
        {
            e.serverStatusRefreshTime = e.uiDcRealTime + 5000;
        }
    }

    static readonly byte[][] s_monthAbbreviations =
    [
        "EXE_MONTH_ABV_JANUARY"u8.ToArray(), "EXE_MONTH_ABV_FEBRUARY"u8.ToArray(), "EXE_MONTH_ABV_MARCH"u8.ToArray(),
        "EXE_MONTH_ABV_APRIL"u8.ToArray(), "EXE_MONTH_ABV_MAY"u8.ToArray(), "EXE_MONTH_ABV_JUN"u8.ToArray(),
        "EXE_MONTH_ABV_JULY"u8.ToArray(), "EXE_MONTH_ABV_AUGUST"u8.ToArray(), "EXE_MONTH_ABV_SEPTEMBER"u8.ToArray(),
        "EXE_MONTH_ABV_OCTOBER"u8.ToArray(), "EXE_MONTH_ABV_NOVEMBER"u8.ToArray(), "EXE_MONTH_ABV_DECEMBER"u8.ToArray(),
    ];

    // The ui_lastServerRefresh_<n> dvar pointers (0294e1e8[n]).
    static ReadOnlySpan<byte> LastServerRefreshDvar(int source) => source switch
    {
        0 => "ui_lastServerRefresh_0"u8,
        1 => "ui_lastServerRefresh_1"u8,
        2 => "ui_lastServerRefresh_2"u8,
        3 => "ui_lastServerRefresh_3"u8,
        _ => throw new HksTrapException(0x00576b55, $"ui_lastServerRefresh_{source}: ui_netSource out of its 0..3 domain"),
    };

    // t6mp 006c8bd0: UI_UpdatePendingPings: LAN_ResetPings(ui_netSource), refreshActive = 1, refreshtime =
    // realTime + 1000.
    static void UI_UpdatePendingPings()
    {
        var e = E;
        LAN_ResetPings(DvarInt("ui_netSource"u8));
        e.serverStatusRefreshActive = 1;
        e.serverStatusRefreshTime = e.uiDcRealTime + 1000;
    }

    // t6mp 00462820: UI_StopServerRefresh: with refreshActive set: refreshActive = 0 and
    // LAN_GetServerCount(ui_netSource) (the result is unused).
    internal static void UI_StopServerRefresh()
    {
        var e = E;
        if (e.serverStatusRefreshActive == 0)
            return;
        e.serverStatusRefreshActive = 0;
        LAN_GetServerCount(DvarInt("ui_netSource"u8));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00599cf0: UI_BuildServerDisplayList(localClientNum, uiInfo, force). force 0: nothing until realTime passes
    // nextDisplayRefresh; force 2 continues as 0. motd = I_strncpyz(cl_motdString, 0x400); empty -> va("%s - %s",
    // UI_SafeTranslateString("EXE_COD_MULTIPLAYER"), "COD_T6_S MP" (00503e80)); a new length -> motdLen, motdWidth =
    // -1. source = ui_netSource. force: the hidden count (029d476c), numDisplayServers and numPlayersOnServers = 0,
    // serverCount = LAN_GetServerCount(ui_netSource), displayServersFriendNameInd cleared, then with currentServer >= 0
    // Menu_SetFeederSelection(lcn, uiInfo, NULL, FEEDER_SERVERS, 0, NULL) (0047dc60), LAN_MarkServerVisible(source,
    // -1, 1). count = LAN_GetServerCount(source); the wait query (00968300) or AS_LOCAL with no servers: the same
    // reset, nextDisplayRefresh = realTime + 500, done. Each visible server with a ping > 0 (or AS_FAVORITES): its
    // info, numPlayersOnServers += atoi(clients); an "addr" of "000.000.000.000" (15-char I_strnicmp) is hidden,
    // else UI_BinaryServerInsertion (0089fb50) and, with a ping, hidden and counted. refreshtime = realTime.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void UI_BuildServerDisplayList(int localClientNum, int force)
    {
        var e = E;
        if (force == 0)
        {
            if (e.uiDcRealTime <= e.serverStatusNextDisplayRefresh)
                return;
        }
        else if (force == 2)
        {
            force = 0;
        }
        LuiCodSeam.I_strncpyz(e.serverStatusMotd, LuiCStr.Copy(Dvars.Dvar_GetString(Dv("cl_motdString"u8))), 0x400);
        int len = CStrLen(e.serverStatusMotd);
        if (len == 0)
        {
            LuiCStr product = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_COD_MULTIPLAYER"u8));
            LuiCStr motd = LuiCodSeam.va("%s - %s"u8, HksPrintfArg.Str(product.Bytes), HksPrintfArg.Str("COD_T6_S MP"u8));
            ReadOnlySpan<byte> m = motd.Bytes;
            m.CopyTo(e.serverStatusMotd);
            e.serverStatusMotd[m.Length] = 0;
            len = m.Length;
        }
        if (len != e.serverStatusMotdLen)
        {
            e.serverStatusMotdLen = len;
            e.serverStatusMotdWidth = -1;
        }
        int source = DvarInt("ui_netSource"u8);
        if (force != 0)
        {
            e.serverStatusNumHiddenAfterInsert_desc = 0;
            ResetDisplay_desc();
            if (e.serverStatusCurrentServer >= 0)
                Menu_SetFeederSelection_desc(localClientNum, FEEDER_SERVERS, 0);
            LAN_MarkServerVisible(source, -1, true);
        }
        int count = LAN_GetServerCount(source);
        if (LAN_WaitServerResponse_desc(source) != 0 || (source == AS_LOCAL && count == 0))
        {
            ResetDisplay_desc();
            e.serverStatusNextDisplayRefresh = e.uiDcRealTime + 500;
            return;
        }
        byte[] info = new byte[0x400];
        for (int i = 0; i < count; ++i)
        {
            if (LAN_ServerIsVisible(source, i) == 0)
                continue;
            int ping = LAN_GetServerPing(source, i);
            if (ping <= 0 && source != AS_FAVORITES)
                continue;
            LAN_GetServerInfo(source, i, info, 0x400);
            e.serverStatusNumPlayersOnServers += LuiCodSeam.atoi(LuiCStr.Copy(Info_ValueForKey(info, "clients"u8)));
            if (CRuntime.StrnICmp(Info_ValueForKey(info, "addr"u8), "000.000.000.000"u8, 15) == 0)
            {
                LAN_MarkServerVisible(source, i, false);
                continue;
            }
            throw new HksTrapException(0x0089fb50,
                "UI_BinaryServerInsertion of a listed LAN server (a filled cls.localServers entry; t6mp never fills one)");
        }
        e.serverStatusRefreshTime = e.uiDcRealTime;
    }

    // 00599e58..00599e86 / 00599dd3..00599e00: numDisplayServers = numPlayersOnServers = 0, serverCount =
    // LAN_GetServerCount(ui_netSource), memset(displayServersFriendNameInd, 0, 300).
    static void ResetDisplay_desc()
    {
        var e = E;
        e.serverStatusNumDisplayServers = 0;
        e.serverStatusNumPlayersOnServers = 0;
        e.serverStatusServerCount = LAN_GetServerCount(DvarInt("ui_netSource"u8));
        Array.Clear(e.serverStatusFriendNameInd);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0047dc60: Menu_SetFeederSelection(localClientNum, dc, menu, feeder, index, name): with neither menu nor
    // name, menu = Menu_GetFocused(dc) (00683930); NULL -> nothing; else the menu's listbox items of that feeder take
    // the index. The port loads no legacy menuDefs (UI_LoadMenus never runs; LuiCodHost.Input's UI_KeyEvent), so
    // Menu_GetFocused is NULL and the call does nothing, as retail's front end does with no legacy menu open.
    // ---------------------------------------------------------------------------------------------------------------
    static void Menu_SetFeederSelection_desc(int localClientNum, int feeder, int index)
    {
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00547110 (descriptive): the server count check the list reads go through: count =
    // LAN_GetServerCount(ui_netSource); a change -> serverCount = count and, with a non-empty display list,
    // currentServer = -1 and UI_BuildServerDisplayList(lcn, uiInfo, 1).
    // ---------------------------------------------------------------------------------------------------------------
    internal static void UI_CheckServerCount_desc(int localClientNum)
    {
        var e = E;
        int count = LAN_GetServerCount(DvarInt("ui_netSource"u8));
        if (e.serverStatusServerCount == count)
            return;
        e.serverStatusServerCount = count;
        if (e.serverStatusNumDisplayServers == 0)
            return;
        e.serverStatusCurrentServer = -1;
        UI_BuildServerDisplayList(localClientNum, 1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005e8980: UI_FeederSelection(localClientNum, uiContext, feederID, index) for FEEDER_SERVERS (2.0f, jump
    // table 005e8a20 -> 00899750): with a non-empty display list currentServer = index; the info of
    // displayServers[index] (read even when the list is empty) into 0294cfe0; va("levelshots/%s", its mapname) is
    // lower-cased in place (tolower 00a73d5d; the preview material it named is not registered in t6mp). The other
    // feeders are not reached by the server browser.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void UI_FeederSelection(int localClientNum, float feederID, int index)
    {
        if ((int)feederID != FEEDER_SERVERS)
            throw new HksTrapException(0x005e8980, $"UI_FeederSelection feeder {feederID} (only the servers feeder is transcribed)");
        var e = E;
        if (e.serverStatusNumDisplayServers > 0)
            e.serverStatusCurrentServer = index;
        LAN_GetServerInfo(DvarInt("ui_netSource"u8), e.serverStatusDisplayServers[index], e.serverFeederInfo, 0x400);
        byte[] buffer = e.vaBuffers[e.vaIndex];   // the va buffer the next call formats into
        LuiCodSeam.va("levelshots/%s"u8, HksPrintfArg.Str(Info_ValueForKey(e.serverFeederInfo, "mapname"u8)));
        for (int i = 0; buffer[i] != 0; ++i)
            buffer[i] = (byte)(buffer[i] is >= (byte)'A' and <= (byte)'Z' ? buffer[i] + 0x20 : buffer[i]);
    }

    // t6mp 00584080's per-row reads (the Lua side is LuiCodFunctions.ServerList.cs): the info of displayed server i
    // (029d4798) and its hostname I_strncpyz'd to 0x26 (029d4770).
    internal static void UI_ServerList_ReadRow_desc(int source, int i)
    {
        var e = E;
        LAN_GetServerInfo(source, e.serverStatusDisplayServers[i], e.serverListInfo, 0x400);
        LuiCodSeam.I_strncpyz(e.serverListHostName, LuiCStr.Copy(Info_ValueForKey(e.serverListInfo, "hostname"u8)), 0x26);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00402ef0: UI_JoinServer_desc(localClientNum, uiContext, index): CG_SetThirdPersonForAllLocalClients(0)
    // (00539f00); 00547110; the info of displayServers[index] (02986820); a password server ("pswrd" != 0) with an
    // empty `password` dvar opens the legacy "join_password_popmenu" (006a4010) and returns. index in [0,
    // numDisplayServers): AS_LOCAL runs 00909e90 (the shared empty function) on the local server; ui_mapname = the
    // server's mapName (+0xa8).
    // ---------------------------------------------------------------------------------------------------------------
    internal static void UI_JoinServer_desc(int localClientNum, int index)
    {
        var e = E;
        CG_SetThirdPersonForAllLocalClients_desc(false);
        UI_CheckServerCount_desc(localClientNum);
        int source = DvarInt("ui_netSource"u8);
        LAN_GetServerInfo(source, e.serverStatusDisplayServers[index], e.serverJoinInfo, 0x400);
        if (LuiCodSeam.atoi(LuiCStr.Copy(Info_ValueForKey(e.serverJoinInfo, "pswrd"u8))) != 0 &&
            Dvars.Dvar_GetString(Dv("password"u8)).Length == 0)
            throw new HksTrapException(0x00402f7b, "the legacy join_password_popmenu (a password LAN server; t6mp never lists one)");
        if (index < 0 || index >= e.serverStatusNumDisplayServers)
            return;
        var server = e.clsLocalServers[e.serverStatusDisplayServers[index]];
        SetString("ui_mapname"u8, CStrOf(server.mapName));
    }

    // =================================================================================================================
    // Names
    // =================================================================================================================

    // t6mp 00530160: UI_GetMapDisplayName(map): the entry of sharedUiInfo's map list whose mapLoadName matches
    // (I_strnicmp, 0x7fffffff): its mapName through UI_SafeTranslateString; else the map itself.
    internal static LuiCStr UI_GetMapDisplayName(ReadOnlySpan<byte> map)
    {
        var e = E;
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            if (CRuntime.StrnICmp(map, CStrOf(e.uiMapList[i].mapLoadName), 0x7fffffff) == 0)
                return LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStrOf(e.uiMapList[i].mapName)));
        }
        return LuiCStr.Copy(map);
    }

    // t6mp 0044c300: the display name of a gametype (with a NULL second argument): the gametype list entry's name
    // (+0xc) through UI_SafeTranslateString; else the gametype itself.
    internal static LuiCStr UI_GetGameTypeDisplayName(ReadOnlySpan<byte> gametype)
    {
        var e = E;
        for (int i = 0; i < e.uiNumGameTypes; ++i)
        {
            if (CRuntime.StrnICmp(gametype, CStrOf(e.uiGameTypes[i].gameType), 0x7fffffff) == 0)
                return LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStrOf(e.uiGameTypes[i].gameTypeName)));
        }
        return LuiCStr.Copy(gametype);
    }

    // =================================================================================================================
    // Helpers
    // =================================================================================================================

    static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;

    static int CStrLen(byte[] s, int start = 0)
    {
        int n = start;
        while (s[n] != 0)
            ++n;
        return n - start;
    }


    // va("%i", v) (00539660 with 00c3a7f4).
    static ReadOnlySpan<byte> VaInt(int v) => LuiCodSeam.va("%i"u8, v).Bytes;
}
