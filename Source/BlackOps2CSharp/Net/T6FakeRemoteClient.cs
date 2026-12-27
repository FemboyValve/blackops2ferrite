using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// A cgame-less REMOTE client (task A6's proof client; the full cgame client in its own process is task C1). It is a T6NetClientLink driven by a
// script: it connects, receives the gamestate and the snapshots, answers the team and class menus like a player ("mr <serverId> <menu> <response>",
// the menu index read from the gamestate's menu configstrings), then sends movement usercmds (forward, a slow turn, the player's own weapon) at
// 60 Hz, and reports what it received: snapshots, bytes per second down and up, an application round trip time, the newest server time and its own
// origin from the received playerState.
//
// NOT RETAIL: the round trip time is the delay between adding a reliable client command and the server's header acknowledging it (retail's
// snapshot ping is server computed and not carried by the port's snapshot).
// ============================================================================

internal sealed class T6FakeRemoteClient
{
    readonly T6NetClientLink link;
    readonly Func<int> clock;
    readonly string name;
    readonly Action<string>? report;

    int lastCmdTime = int.MinValue, lastCmdClock = int.MinValue;
    int snapServerTime, snapClock;
    long lastSnapshotCount;
    int joinStep, snapshotsSinceMenu;
    int reportAt, reportSnapshots;
    long reportDown, reportUp;
    int probeSequence, probeClock, probeNumber;
    bool probePending;
    Vector3 firstOrigin;
    bool haveFirstOrigin;

    /// <summary>The client sends the team and class answers once it has snapshots.</summary>
    public bool Join { get; set; } = true;
    /// <summary>The client sends movement usercmds once it has snapshots.</summary>
    public bool Move { get; set; } = true;
    /// <summary>Menu answers: (menu name, response); the class menu follows the team menu.</summary>
    public string TeamMenu = "team_marinesopfor", TeamResponse = "autoassign", ClassMenu = "changeclass", ClassResponse = "class_smg";
    /// <summary>Snapshots between the menu answers.</summary>
    public int MenuDelaySnapshots = 20;
    public bool AutoDisconnect;

    // ---- observations
    public Vector3 Origin { get; private set; }
    public int Health { get; private set; }
    public int PmType { get; private set; }
    public int LastServerTime { get; private set; }
    public int LastCommandTime { get; private set; }
    public double RttMs { get; private set; } = -1;
    public bool Spawned { get; private set; }
    public float MovedDistance { get; private set; }
    public float MaxOriginStep { get; private set; }
    public long CommandsSent;
    public int MenuAnswers => joinStep;
    public long OriginSamples;

    public T6NetClientLink Link => link;

    public T6FakeRemoteClient(IT6Datagram datagram, in T6NetAddress server, Func<int> clock, int qport, ulong xuid, string name, Action<string>? report = null)
    {
        this.clock = clock;
        this.name = name;
        this.report = report;
        link = new T6NetClientLink(datagram, server, clock, qport, new T6ConnectIdentity
        {
            Xuid = xuid,
            SteamId = 76561197960265728UL + (xuid & 0xffffff),
            StatsPacketCount = 1,           // a stats image of one packet: the upload is a few resends, not 41 x 100 ms
            Stats = new byte[T6StatsUplinkClient.BufferSize],
        });
    }

    public void Connect() => link.CL_Connect(0, @"\name\" + name + @"\rate\25000\cg_predictItems\1", null);

    public void Disconnect() => link.CL_Disconnect();

    /// <summary>One client frame: the connection, the new snapshots, the menu answers, one usercmd (at most every 15 ms of the clock).</summary>
    public void Frame()
    {
        int now = clock();
        link.Frame();
        ReadSnapshots(now);
        if (link.State >= T6ClientConnectState.Connected)
            ReportEverySecond(now);
        if (link.SessionEnded || link.State < T6ClientConnectState.Primed)
            return;
        // a primed client sends its first usercmd before any snapshot: the server enters it into the world on that packet (SV_UserMove 0068b0a0)
        if (link.SnapshotsReceived > 0)
        {
            if (Join && joinStep < 2 && snapshotsSinceMenu >= MenuDelaySnapshots)
                AnswerMenu();
            Probe(now);
        }
        if (Move && (lastCmdClock == int.MinValue || now - lastCmdClock >= 15))
            SendCommand(now);
    }

    void ReadSnapshots(int now)
    {
        if (link.SnapshotsReceived == lastSnapshotCount || link.LastSnapshot is not { } snap)
            return;
        snapshotsSinceMenu += (int)(link.SnapshotsReceived - lastSnapshotCount);
        lastSnapshotCount = link.SnapshotsReceived;
        snapServerTime = snap.ServerTime;
        snapClock = now;
        LastServerTime = snap.ServerTime;
        ReadOnlySpan<byte> ps = snap.PlayerState;
        Vector3 origin = new(BinaryPrimitives.ReadSingleLittleEndian(ps[GL.playerState_s.origin..]),
            BinaryPrimitives.ReadSingleLittleEndian(ps[(GL.playerState_s.origin + 4)..]),
            BinaryPrimitives.ReadSingleLittleEndian(ps[(GL.playerState_s.origin + 8)..]));
        Health = BinaryPrimitives.ReadInt32LittleEndian(ps[GL.playerState_s.stats..]);
        PmType = BinaryPrimitives.ReadInt32LittleEndian(ps[GL.playerState_s.pm_type..]);
        LastCommandTime = BinaryPrimitives.ReadInt32LittleEndian(ps[GL.playerState_s.commandTime..]);
        ++OriginSamples;
        if (Health > 0)
        {
            if (!haveFirstOrigin)
            {
                haveFirstOrigin = true;
                firstOrigin = origin;
                Spawned = true;
            }
            MovedDistance = Math.Max(MovedDistance, Vector3.Distance(origin, firstOrigin));
            MaxOriginStep = Math.Max(MaxOriginStep, Vector3.Distance(origin, Origin));
        }
        Origin = origin;
        link.SetPredicted(origin.X, origin.Y, origin.Z, snap.ServerTime);
    }

    void AnswerMenu()
    {
        string menu = joinStep == 0 ? TeamMenu : ClassMenu, response = joinStep == 0 ? TeamResponse : ClassResponse;
        string[] cs = link.GamestateConfigstrings;
        int serverId = cs.Length > 3 ? T6InfoString.Atoi(cs[3]) : 0;
        for (int n = 0; n < 0x20 && 0x80a + n < cs.Length; ++n)
        {
            if (cs[0x80a + n] != menu)
                continue;
            link.CL_AddReliableCommand(0, ["mr", serverId.ToString(CultureInfo.InvariantCulture), n.ToString(CultureInfo.InvariantCulture), response]);
            ++joinStep;
            snapshotsSinceMenu = 0;
            return;
        }
        // the menu is not in the table (a gametype without it): nothing to answer
        joinStep = 2;
    }

    void Probe(int now)
    {
        T6UplinkClient up = link.Endpoint.Uplink;
        if (probePending && up.ReliableAcknowledge >= probeSequence)
        {
            RttMs = now - probeClock;
            probePending = false;
        }
        if (!probePending && now - probeClock >= 1000)
        {
            link.CL_AddReliableCommand(0, ["rtt", (++probeNumber).ToString(CultureInfo.InvariantCulture)]);
            probeSequence = up.ReliableSequence;
            probeClock = now;
            probePending = true;
        }
    }

    void SendCommand(int now)
    {
        int time = 0;                       // before the first snapshot the client does not know the server's time: a command that is entered, not run
        if (link.SnapshotsReceived > 0)
        {
            time = snapServerTime + (now - snapClock);
            if (time <= lastCmdTime)
                time = lastCmdTime + 1;
            lastCmdTime = time;
        }
        lastCmdClock = now;
        var cmd = new T6UserCmd { ServerTime = time };
        cmd.Forwardmove = 127;
        cmd.AnglesYaw = (int)((CommandsSent * 12) & 0xffff);     // a slow turn: 12/65536 of a circle per command
        cmd.WeaponData = link.LastSnapshot is { } snap ? BinaryPrimitives.ReadUInt32LittleEndian(snap.PlayerState.AsSpan(GL.playerState_s.weapon)) : 0;
        link.SetOwnViewAngles(0f, 0f, 0f);
        link.CL_WritePacket(0, cmd);
        ++CommandsSent;
    }

    void ReportEverySecond(int now)
    {
        if (reportAt == 0)
        {
            reportAt = now;
            reportSnapshots = (int)link.SnapshotsReceived;
            reportDown = link.BytesReceived;
            reportUp = link.BytesSent;
            return;
        }
        if (now - reportAt < 1000)
            return;
        double seconds = (now - reportAt) / 1000.0;
        long snaps = link.SnapshotsReceived - reportSnapshots;
        long down = link.BytesReceived - reportDown, up = link.BytesSent - reportUp;
        report?.Invoke(string.Format(CultureInfo.InvariantCulture,
            "remote {0}: snapshots {1} (+{2}), down {3:F0} B/s, up {4:F0} B/s, rtt {5} ms, serverTime {6}, origin ({7:F1} {8:F1} {9:F1}), health {10}, moved {11:F1}",
            name, link.SnapshotsReceived, snaps, down / seconds, up / seconds, RttMs < 0 ? "n/a" : RttMs.ToString("F0", CultureInfo.InvariantCulture),
            LastServerTime, Origin.X, Origin.Y, Origin.Z, Health, MovedDistance));
        reportAt = now;
        reportSnapshots = (int)link.SnapshotsReceived;
        reportDown = link.BytesReceived;
        reportUp = link.BytesSent;
    }
}
