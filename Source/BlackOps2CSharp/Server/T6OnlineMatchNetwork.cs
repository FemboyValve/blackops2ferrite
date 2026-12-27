using System.Globalization;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// O7 (Docs/T6OnlinePlan.md section 17): the game module's half of an online lobby's match start.
//   Host    the party's PartyHost_StartMatch sent the go to its remote members and recorded them (T6OnlineMatch); when the live listen server (T6ListenServerHost.Start)
//           boots, <see cref="TryEnable"/> serves them over the engine's connections (T6ListenServer.EnableNetworkOnPlatform: the game netchan over purpose "game",
//           receive group 6) and admits exactly the go's members (T6PlatformDatagram.AllowUser). The online facade is pumped by the client frame (T6Client.Frame).
//   Client  the go's CL_ConnectFromParty runs `connect <PLATFORM>:<id>` (LuiCodHost.Connect.cs -> T6RemoteClientDriver.ConnectPlatform): the C1 remote client over the
//           platform datagram; T6RemoteClientHost.Start joins it when the level is loaded. Nothing else is needed here.
//   Probes  <see cref="Probe"/> (the scripted player's `until probe`): net.role, net.platform, net.clients, net.active, net.snapshots, net.spawned, net.others.
// NOT RETAIL (whole file): retail's party-hosted match is a listen server reached over the Demonware / Steam transport (XNADDR); the port's is the engine's connections.
// ============================================================================

internal static class T6OnlineMatchNetwork
{
    /// <summary>Serves the go's members over the platform on <paramref name="server"/> (call right after it is created, before its local client connects). False when no
    /// online match was requested or the facade cannot open the game channel (reported).</summary>
    public static bool TryEnable(T6ListenServer server, Action<string> log)
    {
        if (!T6OnlineMatch.TakeHostRequest(out OnlineUserId[] members))
            return false;
        IT6Online? online = T6Online.Current;
        if (online is null)
        {
            log("online match: the party started a match for remote members but no online facade is installed: the match is local only");
            return false;
        }
        try
        {
            server.EnableNetworkOnPlatform(online, new T6SvNetConfig());
            if (server.PlatformDatagram is { } platformDatagram)
                platformDatagram.Log = log;
            if (server.Network is { } endpoint)
                endpoint.Log = log;
            foreach (var user in members)
                server.PlatformDatagram!.AllowUser(user);
            log($"online match: serving {members.Length} remote member(s) over the platform game channel ({string.Join(", ", members.Select(T6OnlineMatch.Endpoint))})");
            return true;
        }
        catch (InvalidOperationException error)
        {
            log("online match: the platform game channel cannot open: " + error.Message);
            return false;
        }
    }

    /// <summary>The scripted player's online-match probes of the current session; null for a key that is not one of them.</summary>
    public static string? Probe(IT6ClientSession? session, string key)
    {
        if (!key.StartsWith("net.", StringComparison.Ordinal))
            return null;
        var inv = CultureInfo.InvariantCulture;
        var host = session as T6ListenServer;
        var remote = session as T6RemoteClientSession;
        switch (key)
        {
            case "net.role":
                return host is not null ? "host" : remote is not null ? "client" : "none";
            case "net.platform":
                return host?.PlatformDatagram is not null ? "yes" : "no";
            case "net.clients":
                // the remote clients past the handshake (connected, primed or active slots of the endpoint)
                return host?.Network is { } endpoint ? endpoint.Clients.Count(c => c.State > 2).ToString(inv) : "0";
            case "net.clients.active":
                // the remote clients that entered the world (CS_ACTIVE): their stats arrived, the level loaded, the first snapshot was acknowledged
                return host?.Network is { } activeEndpoint ? activeEndpoint.Clients.Count(c => c.State >= 5).ToString(inv) : "0";
            case "net.active":
                return (remote?.Link.SnapshotsReceived ?? 0) >= 30 ? "yes" : "no";
            case "net.snapshots":
                return (remote?.Link.SnapshotsReceived ?? 0).ToString(inv);
            case "net.spawned":
                return remote?.Client.Prediction.ServerState is { PmType: 0, WeaponData: not 0 } ? "yes" : "no";
            case "net.others":
                return remote is null ? "0" : CountOtherPlayers(remote).ToString(inv);
        }
        return null;
    }

    // Player entities (eType 1) of the received snapshot other than our own slot (the playerState's clientNum).
    static int CountOtherPlayers(T6RemoteClientSession s)
    {
        if (s.Client.ClientScriptWorld is not { } world || s.Link.LastSnapshot is not { } snapshot)
            return 0;
        int own = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.clientNum));
        int count = 0;
        foreach (var entity in world.PacketEntities)
        {
            int number = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number));
            ushort type = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
            if (type == 1 && number != own)
                ++count;
        }
        return count;
    }
}
