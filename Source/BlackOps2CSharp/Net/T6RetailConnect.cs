using System.Globalization;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The retail client connect handshake pieces (task G5), used only under T6RetailWire.Enabled (the Ferrite-to-Ferrite path keeps T6NetConnect.cs's
// own strings). Everything here cites the recomp (I:\github\BlackOps2) and the retail address of the function it ports.
//
//   connect info string   recomp Game/Client/src/ClientCore/cl_main.cpp:224..282 (CL_CheckForResend 004ddb10, CA_CHALLENGING arm)
//   userinfo tail         recomp Engine/src/Core/dvar_cmds.cpp:243..361 (Dvar_InfoString 0066f740, bit 2)
//   Int64ToString         recomp Engine/src/Network/net_chan.cpp:26 (00678890): "%08x%08x" of (low dword, high dword)
//   xuidString            recomp Game/Client/src/PC/cl_ui_pc/cl_live_signin.cpp:590: _ui64toa(xuid, dest, 16)
//   netfieldchk           recomp Engine/src/Network/msg_crc.cpp:60 (MSG_CRCNetFields 00673a40) = Party_CRCPartyFields (004f1bb0) of the field chain
//   LiveStats_CompressStats recomp Engine/src/live_stats/source_part01.cpp:656 (007dfd30), Com_CompressWithZLib common.cpp:186 (00667d70)
//
// DEPENDENCY (agent G3): msg_NetFieldChecksum = T6RetailChecksums.RetailNetFieldChecksum() (Net/T6Huffman.cs); not duplicated.
// ============================================================================

/// <summary>msg_NetFieldChecksum as the retail connect string carries it: <see cref="T6RetailChecksums.RetailNetFieldChecksum"/> (Net/T6Huffman.cs, agent G3: Party_CRCPartyFields 004f1bb0
/// chained after the 22 table CRC; Com_BlockChecksumKey32 = T6RetailCrc32). Not duplicated here.</summary>
internal static class T6RetailNetFieldChecksum
{
    public static bool TryGet(out int value)
    {
        value = T6RetailChecksums.RetailNetFieldChecksum();
        return true;
    }
}

/// <summary>The values of the local player that Dvar_InfoString(bit 2) appends after the userinfo dvars (dvar_cmds.cpp:292..361).</summary>
internal sealed class T6RetailUserInfoTail
{
    public string Name = "", ClanAbbrev = "";
    /// <summary>s_winUserData[].xuid (written as _ui64toa base 16).</summary>
    public ulong Xuid;
    /// <summary>LiveSteam_GetUserSteamIDAsXUID.</summary>
    public ulong SteamId;
    public int NatType, Rank;
    /// <summary>Prestige in MP; LiveStats_GetZombieLastDaysPlayed in Zombies (sSessionModeState bit 4).</summary>
    public int PrestigeOrLastDaysPlayed;
    public bool Zombies;
    /// <summary>s_elite eliteClanData: the team id when exactly one team, else 0.</summary>
    public ulong TeamId;
    /// <summary>clanAbbrev_NeedsValidating == false and clanAbbrev_Validated.</summary>
    public bool ClanAbbrevValidated;
    /// <summary>Live_DoubleXPGetGroupMaskForController.</summary>
    public int XpGroupMask;
    /// <summary>Content_GetAvailableContentPacks.</summary>
    public int AvailableContentPacks;
    /// <summary>The dvar tu11_AddMapPackFlagsUserInfo (default true); not in a demo older than version 12.</summary>
    public bool AddMapPackFlags = true;
}

/// <summary>The connect info string and its userinfo, byte exact with retail.</summary>
internal static class T6RetailConnectInfo
{
    /// <summary>Info_SetValueForKey's limit for the userinfo and connect buffers (the 0x400 byte local_cc00).</summary>
    public const int InfoLimit = 0x400;

    /// <summary>Int64ToString (00678890): <c>_snprintf(str, 0x11, "%08x%08x", low32, high32)</c>: the LOW dword first, 16 hex digits.</summary>
    public static string Int64ToString(ulong value) =>
        ((uint)value).ToString("x8", CultureInfo.InvariantCulture) + ((uint)(value >> 32)).ToString("x8", CultureInfo.InvariantCulture);

    /// <summary>_ui64toa(value, dest, 16): lower case hex, no padding ("0" for 0).</summary>
    public static string UInt64ToHex(ulong value) => value.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>Com_sprintf(dest, size, "%i", value): at most size - 1 characters.</summary>
    static string Sprintf(int size, int value)
    {
        string s = value.ToString(CultureInfo.InvariantCulture);
        return s.Length >= size ? s[..(size - 1)] : s;
    }

    static string Set(string info, string key, string value) => T6InfoString.SetValueForKey(info, key, value, InfoLimit);

    /// <summary>
    /// Dvar_InfoString(localClientNum, 2): every dvar with the userinfo flag, in the caller's order (retail Dvar_Sort order = sorted by name; the caller
    /// passes the sorted list), each through Info_SetValueForKey; then, unless G_ExitAfterConnectPaths, the tail of the local player.
    /// (The league keys of a league game are NOT PORTED: retail drops the connect with "Attempting to join league game but league data is not available"
    /// when the data is missing; a Ferrite client never joins league.)
    /// </summary>
    public static string BuildUserInfo(IEnumerable<KeyValuePair<string, string>> userInfoDvarsSortedByName, T6RetailUserInfoTail t)
    {
        string info = "";
        foreach (var kv in userInfoDvarsSortedByName)
            info = Set(info, kv.Key, kv.Value);
        info = Set(info, "name", t.Name);
        info = Set(info, "clanAbbrev", t.ClanAbbrev);
        info = Set(info, "xuid", UInt64ToHex(t.Xuid));
        info = Set(info, "natType", Sprintf(2, t.NatType));
        string rank = Sprintf(4, t.Rank);
        string prestige = Sprintf(4, t.PrestigeOrLastDaysPlayed);
        info = Set(info, "rank", rank);
        info = Set(info, t.Zombies ? "lastdaysplayed" : "prestige", prestige);
        info = Set(info, "teamid", UInt64ToHex(t.TeamId));
        info = Set(info, "clanAbbrevEV", t.ClanAbbrevValidated ? "1" : "0");
        info = Set(info, "secondScreenClient", "0");
        info = Set(info, "xPGroupMask", Sprintf(0x15, t.XpGroupMask));
        if (t.AddMapPackFlags)
            info = Set(info, "availableMapPackFlags", Sprintf(0x15, t.AvailableContentPacks));
        if (t.Zombies)
            info = Set(info, "contentAvailable", Sprintf(6, t.AvailableContentPacks));
        info = Set(info, "steamid", Int64ToString(t.SteamId));   // _snprintf(clientSteamIDStr, 0x11, "%08x%08x", low, high)
        return info;
    }

    /// <summary>
    /// The CA_CHALLENGING arm of CL_CheckForResend (cl_main.cpp:224..282): the userinfo copied with I_strncpyz(.., 0x400), then Info_SetValueForKey of
    /// protocol "%i" 0x82b, netfieldchk "%i", sessionmode "%i" (sSessionModeState bit 4), challenge "%i", invited "%i" (clientUIActive flags bit 2),
    /// xuid (xuidString), steamid (Int64ToString), qport "%i", migrating ("1" unless the migration state is inactive). The result is
    /// <c>connect "&lt;info&gt;"</c> (8 + 1 + len + 1 bytes, no NUL, NET_OutOfBandData).
    /// </summary>
    public static string BuildConnectText(string userInfo, int protocol, int netFieldChecksum, bool onlineSession, int challenge, bool invited,
        ulong xuid, ulong steamId, int qport, bool migrating)
    {
        string info = userInfo.Length > InfoLimit - 1 ? userInfo[..(InfoLimit - 1)] : userInfo;
        info = Set(info, "protocol", protocol.ToString(CultureInfo.InvariantCulture));
        info = Set(info, "netfieldchk", netFieldChecksum.ToString(CultureInfo.InvariantCulture));
        info = Set(info, "sessionmode", onlineSession ? "1" : "0");
        info = Set(info, "challenge", challenge.ToString(CultureInfo.InvariantCulture));
        info = Set(info, "invited", invited ? "1" : "0");
        info = Set(info, "xuid", UInt64ToHex(xuid));
        info = Set(info, "steamid", Int64ToString(steamId));
        info = Set(info, "qport", qport.ToString(CultureInfo.InvariantCulture));
        info = Set(info, "migrating", migrating ? "1" : "0");
        return "connect \"" + info + "\"";
    }
}

/// <summary>
/// LiveStats_CompressStats (007dfd30) / LiveStats_DecompressStats (007dfdb0) for the connect flow.
///
/// Retail: from = the STABLE stats buffer (LiveStorage_GetStatsBufferWithCaller(.., STATS_LOCATION_STABLE), the 0xc400 bytes copied by
/// LiveStats_MakeStableStatsBuffer at the moment the client enters CA_SENDINGSTATS) when neither sSessionModeState bit 1 nor sGameModeState bit 2 is set; the
/// result is Com_CompressWithZLib(from, 0xc400, out, 0xc400) = raw deflate (zlib 1.2.3, level 1, windowBits -13, memLevel 1: <see cref="T6Zlib123"/>)
/// and the return value is the packet count (len + 0x4c8) / 0x4c8. The in-memory stats START as the Demonware download (the stored mpstatsCompressed
/// blob inflated by LiveStats_DecompressStats), which is why a T6RetailStatsImage is the only way to make this input.
///
/// NOT PORTED (needs the DDL stats layout, which this project does not have): between the download and the first upload retail changes the in-memory stats in
/// LiveStats_PreGame (007dc710: DDL_ZeroState of "AfterActionReportStats") and LiveStats_MakeStableStatsBuffer / LiveStats_CheckXUIDAndReport (the xuid
/// written to the stats when tu6_writeStatsXUIDOnGameStart). Until the DDL offsets are ported the uploaded bytes differ from retail's in those members.
/// </summary>
internal static class T6LiveStats
{
    public const int StatsSize = 0xc400, PacketSize = 0x4c8;

    /// <summary>LiveStats_CompressStats for the stable buffer: <paramref name="compressed"/> (0xc400 bytes) receives the deflate stream, <paramref name="length"/> its
    /// byte count (0 when it did not fit, as retail), the return value is (length + 0x4c8) / 0x4c8.</summary>
    public static int CompressStats(ReadOnlySpan<byte> stable, Span<byte> compressed, out int length)
    {
        length = T6Zlib123.Compress(stable[..Math.Min(stable.Length, StatsSize)], compressed[..Math.Min(compressed.Length, StatsSize)]);
        return (length + PacketSize) / PacketSize;
    }

    /// <summary>LiveStats_DecompressStats on a Demonware download: the 0xc400 byte buffer holds the deflate stream. Retail FinishStatsDownload + CheckStatsImage
    /// (recomp cl_online_storage.cpp:266 / 127; T6RetailStats.TryDecode): inflated into 0x20000 (a real MP account: 49410 stats bytes + trailer = 50968, stats DDL 244),
    /// the optional parity trailer 0x11292012 gives the stats size, which must be 9..0xc400, carry the right product flag and pass LiveStats_ValidateChecksum;
    /// <paramref name="memory"/> then holds the stats size bytes and zeros after them (it is cleared first). The DDL header check is NOT PORTED. False when the
    /// buffer is not such a stats image.</summary>
    public static bool TryDecompressDownload(ReadOnlySpan<byte> download, Span<byte> memory, bool zombies = false)
    {
        if (download.Length > StatsSize || memory.Length < StatsSize)
            return false;
        return T6RetailStats.TryDecode(download, zombies, memory, out _, out _);
    }

    /// <summary>The upload for a connect: the stats seeded from the Demonware image (<see cref="T6LiveStats.TryDecompressDownload"/>), the stable copy of them, and
    /// LiveStats_CompressStats of that copy. Never a local profile, never zeros: only a <see cref="T6RetailStatsImage"/> reaches this.</summary>
    public static bool TryBuildUpload(T6RetailStatsImage download, out byte[] compressed, out int length, out int packets, out string error)
    {
        compressed = new byte[StatsSize];
        length = 0;
        packets = 0;
        byte[] memory = new byte[StatsSize];
        if (!TryDecompressDownload(download.Bytes.Span[..download.CompressedLength], memory, T6RetailStats.ZombiesRead))
        {
            error = "the Demonware stats image failed the stats checks (inflate, size trailer, product flag, checksum)";
            return false;
        }
        byte[] stable = (byte[])memory.Clone();   // LiveStats_MakeStableStatsBuffer: memcpy(stable, stats, 0xc400)
        packets = CompressStats(stable, compressed, out length);
        if (length <= 0)
        {
            error = "LiveStats_CompressStats produced no data";
            return false;
        }
        error = "";
        return true;
    }
}
