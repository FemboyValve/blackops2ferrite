using System.Numerics;

namespace T6.Game;

internal static class GAntiLagTests
{
    // The position archive and the clocks are server state outside the rig's isolated memory: a suite leaves it empty.
    sealed class ArchiveReset(T6ServerGame game) : IDisposable
    {
        readonly int levelTime = game.level_time, svsTime = game.svs_time;
        public void Dispose()
        {
            game.SV_ClearClientsPositionArchive();
            game.level_time = levelTime; game.svs_time = svsTime;
        }
    }

    static void Frame(T6ServerGame g, int index, int time, params (int Client, Vector3 Position, float Yaw)[] clients)
    {
        var frame = g.sv_clientsPositionArchive[index];
        frame.Clear();
        frame.time = time;
        foreach (var (client, position, yaw) in clients)
        {
            frame.valid[client] = true;
            frame.positions[client] = position;
            frame.angles[client] = new Vector3(11.0f, yaw, 7.0f);
        }
    }

    [HudSuite("antilag-position-archive")]
    static void PositionArchive(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        using var archive = new ArchiveReset(rig.Game);
        T6ServerGame g = rig.Game;
        g.SV_ClearClientsPositionArchive();
        // Four frames 50 ms apart; next is 4, so the newest is 3 and the oldest (never written) frames have time 0.
        Frame(g, 0, 1000, (0, new(0, 0, 0), 170.0f), (1, new(5, 5, 5), 0.0f));
        Frame(g, 1, 1050, (0, new(100, 0, 0), -170.0f));
        Frame(g, 2, 1100, (0, new(200, 10, 0), -150.0f), (2, new(9, 9, 9), 90.0f));
        Frame(g, 3, 1150, (0, new(300, 20, 0), -130.0f), (2, new(19, 9, 9), 100.0f));
        g.sv_nextClientsPositionArchive = 4;
        var pos = new Vector3[T6GameMemory.MAX_CLIENTS];
        var angles = new Vector3[T6GameMemory.MAX_CLIENTS];
        var success = new bool[T6GameMemory.MAX_CLIENTS];
        var flags = new int[T6GameMemory.MAX_CLIENTS];

        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(1025, pos, angles, success, flags),
            "a time inside the archive finds its frame pair");
        rig.Check(success[0] && pos[0] == new Vector3(50, 0, 0), "a client valid in both frames is interpolated");
        // 170 -> -170 is +20 the short way: half way is 180, normalized to -180.
        rig.Check(angles[0] == new Vector3(0.0f, -180.0f, 0.0f), "the yaw takes the shortest way and is normalized; pitch and roll are zeroed");
        rig.Check((flags[0] & 0x70000) == 0x10000, "the interpolated client's flag is 0x10000");
        rig.Check(success[1] && pos[1] == new Vector3(5, 5, 5) && (flags[1] & 0x70000) == 0x20000,
            "a client valid only in the earlier frame takes that frame (0x20000)");
        rig.Check(!success[3] && (flags[3] & 0x70000) == 0x40000, "a client valid in neither frame fails (0x40000)");

        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(1075, pos, angles, success, flags) && success[2] &&
            pos[2] == new Vector3(9, 9, 9) && (flags[2] & 0x70000) == 0x30000,
            "a client valid only in the later frame takes that frame (0x30000)");

        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(1050, pos, angles, success, flags) && pos[0] == new Vector3(100, 0, 0),
            "a frame's own time belongs to the pair that ends at it (earlier.time < t <= later.time)");

        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(1200, pos, angles, success, flags) && success[0] &&
            pos[0] == new Vector3(300, 20, 0) && angles[0] == new Vector3(0.0f, -130.0f, 0.0f) && (flags[0] & 0x70000) == 0x50000 &&
            !success[1] && (flags[1] & 0x70000) == 0x60000,
            "a time after the newest frame takes the newest frame alone (0x50000 / 0x60000)");

        // A full ring: the oldest frame is the one at next.
        for (int i = 0; i < T6ServerGame.ClientsPositionArchiveCount; ++i)
            Frame(g, i, 5000 + i * 50, (0, new(i, 0, 0), 0.0f));
        g.sv_nextClientsPositionArchive = 0;
        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(4000, pos, angles, success, flags) && pos[0] == new Vector3(0, 0, 0),
            "a time before the oldest frame takes the oldest frame alone");
        rig.Check(g.SV_GetClientPositionsAtTimeFromClientPositionArchive(5000 + 99 * 50 - 25, pos, angles, success, flags) &&
            pos[0] == new Vector3(98.5f, 0, 0), "the search walks back from the newest frame of a full ring");
        rig.Check(!g.SV_GetClientPositionsAtTimeFromClientPositionArchive(5000, pos, angles, success, flags),
            "the oldest frame's own time has no earlier frame: the search fails after 100 steps (retail falls back to the cached snapshots)");
        rig.Check(!g.SV_GetClientPositionsAtTime(5000, pos, angles, success),
            "cached-snapshot fallback returns false cleanly when no cached snapshots exist");
    }

    [HudSuite("antilag-rewind")]
    static void Rewind(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        using var archive = new ArchiveReset(rig.Game);
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 2);
        g.mem.I32(T6GameMemory.Client(2) + GC.sess_sessionState) = 2;      // a spectator is not rewound
        Vector3 Origin(int n) => new(g.mem.F32(T6GameMemory.Ent(n) + GE.r_currentOrigin), g.mem.F32(T6GameMemory.Ent(n) + GE.r_currentOrigin + 4),
            g.mem.F32(T6GameMemory.Ent(n) + GE.r_currentOrigin + 8));
        float Yaw(int n) => g.mem.F32(T6GameMemory.Ent(n) + GE.r_currentAngles + 4);
        void Place(int n, Vector3 origin, float yaw)
        {
            uint ent = T6GameMemory.Ent(n);
            g.mem.F32(ent + GE.r_currentOrigin) = origin.X; g.mem.F32(ent + GE.r_currentOrigin + 4) = origin.Y;
            g.mem.F32(ent + GE.r_currentOrigin + 8) = origin.Z;
            g.mem.F32(ent + GE.r_currentAngles) = 3.0f; g.mem.F32(ent + GE.r_currentAngles + 4) = yaw;
            g.mem.F32(ent + GE.r_currentAngles + 8) = 0.0f;
        }
        g.SV_ClearClientsPositionArchive();
        g.level_time = 10000;
        Frame(g, 0, 9700, (0, new(0, 0, 64), 10.0f), (1, new(500, 0, 64), 20.0f), (2, new(900, 0, 64), 30.0f));
        Frame(g, 1, 9800, (0, new(100, 0, 64), 10.0f), (1, new(600, 0, 64), 40.0f), (2, new(950, 0, 64), 30.0f));
        Frame(g, 2, 10000, (0, new(300, 0, 64), 10.0f), (1, new(800, 0, 64), 80.0f), (2, new(990, 0, 64), 30.0f));
        g.sv_nextClientsPositionArchive = 3;
        Place(0, new(300, 0, 64), 10.0f); Place(1, new(800, 0, 64), 80.0f); Place(2, new(990, 0, 64), 30.0f);
        var store = new T6ServerGame.AntilagClientStore();

        g.G_AntiLagRewindClientPos(9950, store);
        rig.Check(!store.clientMoved[0] && !store.clientMoved[1] && Origin(1) == new Vector3(800, 0, 64),
            "a shot 50 ms old or newer rewinds nobody (005f5310)");

        g.G_AntiLagRewindClientPos(9900, store);
        rig.Check(store.clientMoved[0] && store.clientMoved[1] && Origin(1) == new Vector3(700, 0, 64) && Yaw(1) == 60.0f,
            "a shot 100 ms old moves the playing clients to their interpolated archive pose");
        rig.Check(g.mem.F32(T6GameMemory.Ent(1) + GE.r_currentAngles) == 0.0f, "the rewound pitch is zero: only the yaw is archived");
        rig.Check(!store.clientMoved[2] && Origin(2) == new Vector3(990, 0, 64), "a client that is not playing (sessionState != 0) stays");
        rig.Check(store.realClientPositions[1] == new Vector3(800, 0, 64) && store.realClientAngles[1] == new Vector3(3.0f, 80.0f, 0.0f),
            "the store keeps the real pose");
        g.G_AntiLag_RestoreClientPos(store);
        rig.Check(Origin(1) == new Vector3(800, 0, 64) && Yaw(1) == 80.0f && g.mem.F32(T6GameMemory.Ent(1) + GE.r_currentAngles) == 3.0f &&
            !store.clientMoved[1], "the restore puts the real pose back and clears the moved flag");

        g.G_AntiLagRewindClientPos(9000, store);
        rig.Check(store.clientMoved[1] && Origin(1) == new Vector3(500, 0, 64),
            "a shot older than 400 ms is rewound 400 ms (here: before the first written frame, which is taken alone)");
        g.G_AntiLag_RestoreClientPos(store);

        // The producer: one frame per SV_SendClientMessages, at svs.time, from the entity's lerp origin / angles.
        g.SV_ClearClientsPositionArchive();
        uint ent0 = T6GameMemory.Ent(0);
        g.mem.U8(ent0 + GE.r_linked) = 1;
        g.svs_clients[0].gameEntity = ent0;
        g.mem.F32(ent0 + GE.s_pos + GL.trajectory_t.trBase) = 12.0f;
        g.mem.F32(ent0 + GE.s_apos + GL.trajectory_t.trBase + 4) = 33.0f;
        g.svs_time = 20000;
        g.SV_ArchiveClientsPositions();
        var written = g.sv_clientsPositionArchive[0];
        rig.Check(g.sv_nextClientsPositionArchive == 1 && written.time == 20000 && written.valid[0] && written.positions[0].X == 12.0f &&
            written.angles[0].Y == 33.0f, "SV_SendClientMessages archives a linked, connected client's lerp origin and angles");
        rig.Check(!written.valid[1] && (written.flags[1] & 0xf0) == 0x20, "a client without a game entity is flagged 0x20");
        g.mem.U8(ent0 + GE.r_svFlags) = 1;
        g.SV_ArchiveClientsPositions();
        rig.Check(!g.sv_clientsPositionArchive[1].valid[0] && (g.sv_clientsPositionArchive[1].flags[0] & 0xf0) == 0x40,
            "an SVF_NOCLIENT entity that is not broadcast is not archived (0x40)");
        g.mem.I32(ent0 + (uint)(GL.gentity_t.r + GL.entityShared_t.broadcastTime)) = 1;
        g.SV_ArchiveClientsPositions();
        rig.Check(g.sv_clientsPositionArchive[2].valid[0], "a broadcast entity is archived whatever its svFlags");
        g.sv_nextClientsPositionArchive = 99;
        g.SV_ArchiveClientsPositions();
        rig.Check(g.sv_nextClientsPositionArchive == 0, "the archive wraps after 100 frames");
    }
}
