using System.Buffers.Binary;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// T6RetailJoin: the retail connect identity of a platform join (task G5 wiring), built ONLY under T6RetailWire.Enabled.
//   * SteamId  = the signed-in user's real Steam id64 (the Identity platform must be STEAM with an 8 byte id; anything else refuses the join).
//   * Xuid     = the Live user's xuid (E.liveXuid: retail s_winUserData xuid, the Steam id on PC); 0 refuses the join.
//   * UserInfo = T6RetailConnectInfo.BuildUserInfo (the userinfo dvars sorted by name + the local player's tail).
//   * RetailStats = T6RetailWire.CurrentStatsImage (a Demonware read); null refuses the join (nothing is sent, critique C2).
//   * SteamConnectBlob = the platform's GameConnection ticket for the server id the server's steamAuthReq names (InitiateGameConnection).
//   * ConnectionTaskComplete = dwGetConnectionTaskStatus: the platform connection to the server is up.
// A refused join returns the reason; the caller throws before any packet leaves.
// ============================================================================

/// <summary>The connection blobs of one retail join: asks the platform once per server id and answers the connect flow's two questions (blob, still pending).</summary>
internal sealed class T6RetailBlobSource
{
    readonly IT6Online online_;
    readonly Dictionary<ulong, T6OnlineOp<byte[]>> ops_ = new();

    public T6RetailBlobSource(IT6Online online) => online_ = online;

    /// <summary>The platform name of the server's id (the server authenticates through Steam).</summary>
    public const string ServerPlatform = "STEAM";

    T6OnlineOp<byte[]> Ensure(ulong serverSteamId)
    {
        if (!ops_.TryGetValue(serverSteamId, out var op))
        {
            Span<byte> raw = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(raw, serverSteamId);
            ops_[serverSteamId] = op = online_.RequestGameConnectionBlob(new OnlineUserId(ServerPlatform, raw, serverSteamId.ToString()));
        }
        return op;
    }

    /// <summary>T6ConnectIdentity.SteamConnectBlob: the blob once the platform made it, else null.</summary>
    public byte[]? Get(ulong serverSteamId)
    {
        var op = Ensure(serverSteamId);
        return op.IsOk ? op.Value : null;
    }

    /// <summary>T6ConnectIdentity.SteamConnectBlobPending: true while the platform is still making it.</summary>
    public bool Pending(ulong serverSteamId) => !Ensure(serverSteamId).IsDone;

    /// <summary>The server ids a blob was asked for (tests).</summary>
    public IReadOnlyCollection<ulong> Requested => ops_.Keys;

    public void Release()
    {
        ops_.Clear();
        online_.ReleaseGameConnectionBlobs();
    }
}

internal static class T6RetailJoin
{
    /// <summary>The userinfo dvars (flag 0x2) in name order, as Dvar_InfoString takes them.</summary>
    public static List<KeyValuePair<string, string>> UserInfoDvars(Dvars dvars)
    {
        const uint UserInfoFlag = 0x2;
        var list = new List<KeyValuePair<string, string>>();
        foreach (Dvar d in dvars.All)
            if ((d.Flags & UserInfoFlag) != 0)
                list.Add(new KeyValuePair<string, string>(d.NameText, System.Text.Encoding.Latin1.GetString(Dvars.Dvar_DisplayableValue(d))));
        list.Sort((a, b) => CompareDvarNames(a.Key, b.Key));
        return list;
    }

    /// <summary>Dvar_Sort's order (recomp Engine/src/Core/DvarRegistry.cpp:40 Less = I_strnicmp, StringOperations.cpp:10/29 CompareInsensitive): each byte folded to LOWER case
    /// (FoldAscii: 'A'..'Z' + 32) and compared as unsigned bytes, a shorter prefix first. NOT StringComparer.OrdinalIgnoreCase, which folds to upper case and orders '_' (0x5f)
    /// after the letters where retail puts it before them, so neighbours such as "cg_x" / "cgX" would swap places in the userinfo.</summary>
    internal static int CompareDvarNames(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; ++i)
        {
            int l = Fold(a[i]), r = Fold(b[i]);
            if (l != r)
                return l < r ? -1 : 1;
        }
        return a.Length == b.Length ? 0 : a.Length < b.Length ? -1 : 1;
    }

    static int Fold(char c) => c is >= 'A' and <= 'Z' ? c + 32 : c;

    /// <summary>The Steam id64 of the signed-in user: the Identity platform must be STEAM with an 8 byte id. 0 otherwise.</summary>
    public static ulong SteamIdOf(IT6Online online, string steamPlatform = "STEAM")
    {
        if (online.UserId is not { IsValid: true } id || !string.Equals(id.Platform, steamPlatform, StringComparison.OrdinalIgnoreCase) || id.Size != 8)
            return 0;
        return BinaryPrimitives.ReadUInt64LittleEndian(id.GetBytes());
    }

    /// <summary>Builds the identity for a join to <paramref name="serverAddress"/> over <paramref name="datagram"/>. False with the reason when the join must not start.
    /// <paramref name="tail"/> carries name / rank / prestige / mode; its xuid and steam id are set here from the platform.</summary>
    public static bool TryBuildIdentity(IT6Online online, ulong liveXuid, IEnumerable<KeyValuePair<string, string>> userInfoDvarsSortedByName, T6RetailUserInfoTail tail,
        T6PlatformDatagram datagram, T6NetAddress serverAddress, T6RetailBlobSource blobs, out T6ConnectIdentity identity, out string error, string steamPlatform = "STEAM")
    {
        identity = new T6ConnectIdentity();
        if (online.SignInState != SignInState.SignedIn)
        {
            error = "the local user is not signed in to the platform";
            return false;
        }
        ulong steamId = SteamIdOf(online, steamPlatform);
        if (steamId == 0)
        {
            error = "the retail connect needs the signed-in user's real Steam id (the identity platform is not STEAM)";
            return false;
        }
        if (liveXuid == 0)
        {
            error = "the retail connect needs the Live user's xuid";
            return false;
        }
        if (T6RetailWire.CurrentStatsImage is not { } image)
        {
            error = "no stats image was read from the platform's online storage (T6RetailStats" + (T6RetailStats.LastError.Length != 0 ? ": " + T6RetailStats.LastError : "") + "); nothing is sent";
            return false;
        }
        tail.Xuid = liveXuid;
        tail.SteamId = steamId;
        identity = new T6ConnectIdentity
        {
            Xuid = liveXuid,
            SteamId = steamId,
            UserInfo = T6RetailConnectInfo.BuildUserInfo(userInfoDvarsSortedByName, tail),
            // "sessionmode" is (sSessionModeState >> 4) & 1 = the ZOMBIES mode bit (recomp cl_main.cpp:253; Dvar_InfoString dvar_cmds.cpp:292 reads the same bit 0x10 for prestige vs
            // lastdaysplayed), 0 in a multiplayer join (t6mp 00552e3e pushes the constant 0). The server refuses a mismatch with EXE_SERVER_IS_DIFFERENT_VER (sv_client_mp.cpp:472).
            OnlineSession = tail.Zombies,
            RetailStats = image,
            StatsPacketCount = T6StatsUplinkClient.MaxPackets,
            SteamConnectBlob = blobs.Get,
            SteamConnectBlobPending = blobs.Pending,
            ConnectionTaskComplete = () => datagram.IsConnectionUp(serverAddress),
        };
        error = "";
        return true;
    }
}
