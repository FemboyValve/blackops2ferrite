using System.Buffers.Binary;

namespace T6.Game;

internal static class GSnapshotArchiveTests
{
    static T6SnapshotArchive.Frame Frame(int time, int marker = 7, int blobSize = 64)
    {
        byte[] ps = new byte[GL.playerState_s.Size], cs = new byte[GL.clientState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.stats), marker);
        return new(time, new byte[GL.MatchState.Size], [new(3, 4, cs, ps)],
            new Dictionary<int, IReadOnlyDictionary<string, byte[]>> { [3] = new Dictionary<string, byte[]> { ["world"] = new byte[blobSize] } });
    }
    [HudSuite("snapshot-archive")]
    static void Retention(T6HudRig rig)
    {
        var archive = new T6SnapshotArchive();
        var original = Frame(100);
        rig.Check(archive.Add(original), "archive admits exact source images");
        original.Clients[0].PlayerState![0] = 123;
        int delay = 49;
        rig.Check(archive.Select(ref delay) is null && delay == 0, "subframe request follows source live fallback");
        delay = 10000;
        var decoded = archive.Select(ref delay)!;
        rig.Check(decoded.Time == 100 && delay == 50 && decoded.Clients[0].PlayerState![0] == 0, "startup clamp and input isolation");
        decoded.Clients[0].PlayerState![0] = 99;
        ((Dictionary<string, byte[]>)decoded.Extensions[3])["world"][0] = 99;
        delay = 50;
        decoded = archive.Select(ref delay)!;
        rig.Check(decoded.Clients[0].PlayerState![0] == 0 && decoded.Extensions[3]["world"][0] == 0, "decoded consumers cannot mutate retained history");
        for (int i = 1; i <= 1200; ++i) rig.Check(archive.Add(Frame(100 + i * 50)), $"frame {i} admitted");
        delay = 90000;
        decoded = archive.Select(ref delay)!;
        rig.Check(decoded.Time == 150 && delay == 60000 && archive.EarliestDelay == 60000, "1200-frame history eviction and source 60-second clamp");
        archive.Reset(); delay = 50;
        rig.Check(archive.Next == 0 && archive.RetainedBytes == 0 && archive.Select(ref delay) is null && delay == 0, "generation reset releases every retained frame");
        var small = new T6SnapshotArchive(256);
        for (int i = 0; i < 20; ++i) rig.Check(small.Add(Frame(i * 50)), "bounded byte arena admits compressible frame");
        delay = 1000; decoded = small.Select(ref delay)!;
        rig.Check(small.RetainedBytes <= 256 && decoded.Time > 0 && delay < 1000, "byte eviction forward-search adjusts actual delay");
        long next = small.Next; int retained = small.RetainedBytes;
        var tooLarge = Frame(1000, blobSize: T6SnapshotArchive.FrameByteLimit);
        rig.Check(!small.Add(tooLarge) && small.Next == next && small.RetainedBytes == retained, "oversized archive write is failure atomic");
        rig.Check(!small.Add(Frame(1000) with { MatchState = [] }) && small.Next == next, "invalid source match image rejected atomically");
        var duplicate = Frame(1000);
        rig.Check(!small.Add(duplicate with { Clients = [duplicate.Clients[0], duplicate.Clients[0]] }) && small.Next == next, "duplicate client identity rejected atomically");
        archive.Dispose();
        small.Dispose();
    }
    [HudSuite("snapshot-archive")]
    static void AsyncCompressionRoundTrip(T6HudRig rig)
    {
        using var archive = new T6SnapshotArchive();
        var expectedFrames = new T6SnapshotArchive.Frame[32];
        for (int i = 0; i < expectedFrames.Length; ++i)
        {
            var f = Frame(500 + i * 50, marker: 100 + i, blobSize: 128);
            f.MatchState[i % f.MatchState.Length] = (byte)(i + 1);
            ((Dictionary<string, byte[]>)f.Extensions[3])["world"][0] = (byte)(i * 3 + 5);
            expectedFrames[i] = f;
            rig.Check(archive.Add(f), $"async frame {i} enqueued");
            // Mutate caller buffers immediately after Add to verify synchronous serialization isolation.
            f.MatchState[i % f.MatchState.Length] = 0xEE;
            f.Clients[0].PlayerState![0] = 0xDD;
        }
        archive.FlushPending();
        rig.Check(archive.Next == expectedFrames.Length && archive.RetainedBytes > 0, "FlushPending publishes all async frames with accurate RetainedBytes");
        for (int i = 0; i < expectedFrames.Length; ++i)
        {
            int delay = (expectedFrames.Length - i) * 50;
            var decoded = archive.Select(ref delay);
            rig.Check(decoded is not null && decoded.Time == 500 + i * 50 &&
                decoded.MatchState[i % decoded.MatchState.Length] == (byte)(i + 1) &&
                BinaryPrimitives.ReadInt32LittleEndian(decoded.Clients[0].PlayerState.AsSpan(GL.playerState_s.stats)) == 100 + i &&
                decoded.Clients[0].PlayerState![0] == 0 &&
                decoded.Extensions[3]["world"][0] == (byte)(i * 3 + 5),
                $"async frame {i} round-trips bit-identically");
        }
        archive.Reset();
        rig.Check(archive.Next == 0 && archive.RetainedBytes == 0, "Reset drains async worker and clears retained bytes");
        rig.Check(archive.Add(Frame(9000, marker: 77)), "archive remains usable after Reset");
        archive.Dispose();
        rig.Check(!archive.Add(Frame(9050, marker: 78)), "Add after Dispose cleanly returns false");
    }
    [HudSuite("snapshot-archive")]
    static void TimestampRetiming(T6HudRig rig)
    {
        byte[] ps = new byte[GL.playerState_s.Size];
        int[] clocks = [GL.playerState_s.commandTime, GL.playerState_s.pm_time, GL.playerState_s.foliageSoundTime,
            GL.playerState_s.jumpTime, GL.playerState_s.viewHeightLerpTime, GL.playerState_s.shellshockTime];
        foreach (int field in clocks) BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(field), 40);
        ps[0x1b00 + 0x70] = 1;
        foreach (int field in new[] { 0x34, 0x20, 0x24, 0x30, 0x14 }) BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(0x1b00 + field), 40);
        BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(0x1b00 + 0x7c + 0x34), 9);
        T6SnapshotArchive.RetimePlayerState(ps, 500);
        foreach (int field in clocks) rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(field)), 540, "source PS clock retimed");
        foreach (int field in new[] { 0x34, 0x20, 0x24, 0x30, 0x14 }) rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(0x1b00 + field)), 540, "actual HUD clock retimed");
        rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(0x1b00 + 0x7c + 0x34)), 9, "HUD type-zero sentinel terminates retiming");
        rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.deltaTime)), 500, "delta always receives offset");
        Array.Clear(ps); T6SnapshotArchive.RetimePlayerState(ps, 500);
        foreach (int field in clocks) rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(field)), 0, "zero PS clock preserved");
    }
}

internal sealed partial class T6ServerGame
{
    sealed class ArchiveOrderingTransport(Action duringSend) : ISnapshotTransport
    {
        internal int Sent;
        public void SendGamestate(int slot, IReadOnlyList<string> configstrings, int sequence,
            int transportSequence, T6ClientFieldLayout clientFields) { }
        public void SendServerCommand(int slot, string text) { }
        public void SendSnapshot(int slot, ServerSnapshot snapshot) { duringSend(); ++Sent; }
    }
    [HudSuite("snapshot-archive")]
    static void ServerArchiveIntegration(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        const int slot = 17;
        uint client = T6GameMemory.Client(slot), scratch = g.SpectatorScratchPs;
        byte[] savedClient = g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
        int oldState = g.svs_clients[slot].state, oldTime = g.svs_time, oldClients = g.level_maxclients;
        int oldNext = g.svs_clients[slot].nextSnapshotTime, oldSequence = g.svs_clients[slot].reliableSequence;
        var oldTransport = g.Transport;
        int oldLast = g.svs_clients[slot].lastSnapshotTime;
        int[] oldSnapshotTimes = g.svs_clients.Select(c => c.nextSnapshotTime).ToArray();
        string[] oldCommands = g.svs_clients[slot].reliableCommands.ToArray();
        long oldGeneration = g.archiveClientGenerations[slot];
        var extensionId = "archive-fixture-membership";
        byte[] world = [7, 8, 9];
        try
        {
            g.ResetSnapshotArchive();
            g.level_maxclients = Math.Max(g.level_maxclients, slot + 1);
            g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).Clear();
            g.svs_clients[slot].state = CS_ACTIVE;
            g.mem.U32(client + GL.playerState_s.otherFlags) = OtherFlagLivePlayer;
            g.mem.I32(client + GL.playerState_s.clientNum) = slot;
            g.mem.I32(client + GL.playerState_s.stats) = 85;
            g.mem.I32(client + GL.playerState_s.commandTime) = 100;
            g.mem.I32(client + GC.sess_cs + GL.clientState_s.clientIndex) = slot;
            g.RegisterSnapshotExtension(extensionId, _ => world);
            g.Transport = null; g.svs_time = 100;
            g.SV_SendClientMessages();
            rig.CheckEqual(g.snapshotArchive.Next, 1L, "one server record published after send phase even without transport");
            world = []; g.svs_time = 150;
            g.mem.I32(client + GL.playerState_s.stats) = 12;
            g.mem.I32(client + GC.sess_archiveTime) = 50;
            bool found = g.SV_GetArchivedClientInfo(slot, false, client + GC.sess_archiveTime, scratch, 0, out int health, out _);
            rig.Check(found && health == 85 && g.mem.I32(scratch + GL.playerState_s.commandTime) == 150 && g.mem.I32(scratch + GL.playerState_s.deltaTime) == 50,
                "server reads recorded health and retimes source PS without live substitution");
            g.mem.Bytes(scratch, GL.playerState_s.Size).CopyTo(g.mem.Bytes(client, GL.playerState_s.Size));
            g.svs_clients[slot].reliableSequence += 1;
            ServerSnapshot replay = g.SV_BuildClientSnapshot(slot);
            rig.Check(replay.ServerTime == 150 && replay.TimeDelta == 50 && replay.PresentationTime == 100 &&
                replay.ServerCommandSequence == g.svs_clients[slot].reliableSequence && replay.Extensions[extensionId].SequenceEqual(new byte[] {7,8,9}),
                "historical world membership coexists with current PS/reliable sequence");
            g.ArchiveClientConnected(slot);
            g.mem.I32(client + GC.sess_archiveTime) = 50;
            found = g.SV_GetArchivedClientInfo(slot, true, client + GC.sess_archiveTime, scratch, 0, out _, out _);
            rig.Check(!found, "new occupant cannot inherit predecessor archived PS");
            replay = g.SV_BuildClientSnapshot(slot);
            rig.Check(replay.TimeDelta == 0 && replay.Extensions[extensionId].Length == 0 && g.mem.I32(client + GC.sess_archiveTime) == 0,
                "new occupant falls back to live world including entity absence");
            // A replaying spectator records last-active PS, not its retimed replay copy.
            g.mem.Bytes(client, GL.playerState_s.Size).CopyTo(g.mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size));
            g.mem.I32(client + GL.gclient_t.lastPlayerPS + GL.playerState_s.stats) = 77;
            g.mem.U32(client + GL.playerState_s.otherFlags) = OtherFlagFollowing;
            g.mem.I32(client + GL.playerState_s.stats) = 999;
            g.mem.I32(client + GL.playerState_s.deltaTime) = 12345;
            g.svs_time = 200;
            var send = new ArchiveOrderingTransport(() => rig.CheckEqual(g.snapshotArchive.Next, 1L, "archive not published before recipient send"));
            g.Transport = send;
            foreach (var cl in g.svs_clients) cl.nextSnapshotTime = int.MaxValue;
            g.svs_clients[slot].nextSnapshotTime = 0;
            g.SV_SendClientMessages();
            rig.Check(send.Sent == 1 && g.snapshotArchive.Next == 2, "one source archive published after all sends");
            g.mem.I32(client + GC.sess_archiveTime) = 50;
            int savedScratch = g.mem.I32(scratch);
            found = g.SV_GetArchivedClientInfo(slot, false, client + GC.sess_archiveTime, 0, 0, out health, out _);
            rig.Check(found && health == 77 && g.mem.I32(scratch) == savedScratch, "last-active archive and null PS destination preserve source behavior");
            g.ResetSnapshotArchive(); g.mem.I32(client + GC.sess_archiveTime) = 600;
            replay = g.SV_BuildClientSnapshot(slot);
            rig.Check(replay.TimeDelta == 0 && g.mem.I32(client + GC.sess_archiveTime) == 0, "missing historical world clears delay and retries live");
        }
        finally
        {
            g.ResetSnapshotArchive(); g.snapshotExtensions.Remove(extensionId);
            savedClient.CopyTo(g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE));
            g.svs_clients[slot].state = oldState; g.svs_clients[slot].nextSnapshotTime = oldNext;
            for (int i = 0; i < oldSnapshotTimes.Length; ++i) g.svs_clients[i].nextSnapshotTime = oldSnapshotTimes[i];
            g.svs_clients[slot].lastSnapshotTime = oldLast;
            g.svs_clients[slot].reliableCommands.Clear(); g.svs_clients[slot].reliableCommands.AddRange(oldCommands);
            g.svs_clients[slot].reliableSequence = oldSequence;
            g.archiveClientGenerations[slot] = oldGeneration;
            g.svs_time = oldTime; g.level_maxclients = oldClients; g.Transport = oldTransport;
        }
    }

    [HudSuite("snapshot-archive")]
    static void KillcamArchiveAndDiscontinuity(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);

        // (a) MatchState.unarchivedState live merge preserves final_killcam / round_end_killcam during archived replay,
        // and (b) archived snapshots include the local player's own entity (victim) in t6.player-models (self-contained) and t6.movement-entities.
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint ent0 = T6GameMemory.Ent(0), client0 = T6GameMemory.Client(0);
        g.svs_clients[0].state = CS_ACTIVE;
        g.svs_clients[1].state = CS_ACTIVE;
        g.mem.U8(ent0 + GE.r_inuse) = 1;
        g.mem.I32(ent0 + GE.s_number) = 0;
        g.mem.I16(ent0 + GE.s_eType) = 1;
        g.mem.U32(ent0 + GE.client) = client0;
        g.mem.U32(client0 + GL.playerState_s.otherFlags) = OtherFlagLivePlayer;
        g.mem.I32(client0 + GL.playerState_s.clientNum) = 0;
        uint fragModel = g.WeaponDefs.Def(g.G_GetWeaponForFullName("frag_grenade_mp")).projectileModel;
        g.Com_ServerDObjCreate(0, [fragModel], [(byte)0xff]);
        g.Com_GetServerDObj(0)!.Playback = [new T6PlayerPoseSampler.Playback { Legs = 1, Torso = 1, LastTime = 0, LocalPose = g.PoseSampler.BaseLocals(fragModel) }];

        bool addedModels = !g.snapshotExtensions.ContainsKey(PlayerPresentationExtension);
        bool addedMov = !g.snapshotExtensions.ContainsKey(MovementEntityStateExtension);
        if (addedModels) g.RegisterSnapshotExtension(PlayerPresentationExtension, g.BuildPlayerPresentation);
        if (addedMov) g.RegisterSnapshotExtension(MovementEntityStateExtension, g.BuildMovementEntityStates);
        int savedTime = g.svs_time;
        var savedTransport = g.Transport;
        try
        {
            g.ResetSnapshotArchive();
            g.Transport = null;
            uint matchStateAddr = T6GameMemory.Level(GL.level_locals_t.matchState);
            g.mem.U32(matchStateAddr + GL.MatchState.archivedState) = 0x10u;
            g.mem.U32(matchStateAddr + GL.MatchState.unarchivedState + 0x24) = 0u;
            g.svs_time = 1000;
            g.SV_SendClientMessages();

            // Live match state advances to final_killcam | round_end_killcam (bits 0 and 1) and live archived bits change.
            g.mem.U32(matchStateAddr + GL.MatchState.archivedState) = 0x20u;
            g.mem.U32(matchStateAddr + GL.MatchState.unarchivedState + 0x24) = 3u;
            g.mem.I32(client0 + GC.sess_archiveTime) = 50;
            g.svs_time = 1050;
            ServerSnapshot replay = g.SV_BuildClientSnapshot(0);
            uint replayArchived = BinaryPrimitives.ReadUInt32LittleEndian(replay.MatchState.AsSpan(GL.MatchState.archivedState));
            uint replayUnarchived = BinaryPrimitives.ReadUInt32LittleEndian(replay.MatchState.AsSpan(GL.MatchState.unarchivedState + 0x24));
            rig.Check(replayArchived == 0x10u && replayUnarchived == 3u,
                "killcam snapshot merges archived MatchState[0..unarchivedState] with live unarchivedState (final_killcam/round_end_killcam)");

            var movEntities = T6MovementEntitySnapshot.Decode(replay.Extensions[MovementEntityStateExtension]);
            rig.Check(movEntities.Any(e => e.Slot == 0),
                "archived movement entities include local player (victim) for killcam look-at");

            var freshWire = new T6PresentationWireReader();
            using var reader = new BinaryReader(new MemoryStream(replay.Extensions[PlayerPresentationExtension], writable: false));
            rig.Check(freshWire.ReadPreamble(reader), "archived t6.player-models preamble decodes on a fresh reader");
            int entityCount = reader.ReadInt32();
            bool victimKnown = false;
            for (int i = 0; i < entityCount; ++i)
            {
                int slot = reader.ReadInt32(); _ = reader.ReadInt32();
                for (int n = 0; n < 10; ++n) _ = reader.ReadSingle();
                _ = reader.ReadUInt32(); _ = reader.ReadInt32();
                for (int w = 0; w < 5; ++w) _ = reader.ReadUInt32();
                int models = reader.ReadInt32();
                bool known = freshWire.ReadModels(reader, models);
                if (slot == 0 && known && models == 1) victimKnown = true;
            }
            rig.Check(victimKnown, "archived t6.player-models includes local player (victim) with self-contained model definitions");
        }
        finally
        {
            g.ResetSnapshotArchive();
            if (addedModels) g.snapshotExtensions.Remove(PlayerPresentationExtension);
            if (addedMov) g.snapshotExtensions.Remove(MovementEntityStateExtension);
            g.svs_time = savedTime;
            g.Transport = savedTransport;
        }

        // (c) T6PredictionClient snaps previousImage and sets pendingViewErrorTeleported on killcam entry & exit.
        using var prediction = new T6PredictionClient(new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])), () => []);
        static ServerSnapshot MakePsSnapshot(int serverTime, int clientNum, int deltaTime, uint otherFlags, float x)
        {
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), clientNum);
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.deltaTime), deltaTime);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), otherFlags);
            BinaryPrimitives.WriteSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin), x);
            return new ServerSnapshot { ServerTime = serverTime, PlayerState = ps, MatchState = [], ClientStates = [] };
        }
        prediction.OnSnapshot(MakePsSnapshot(1000, clientNum: 0, deltaTime: 0, otherFlags: 4, x: 100f), currentClientTime: 1000);
        prediction.ConsumePendingViewError(out _, out _);

        // Enter killcam (killer is client 1 at x=900, deltaTime=5000, otherFlags=2): must snap, not lerp, and mark teleported.
        prediction.OnSnapshot(MakePsSnapshot(1050, clientNum: 1, deltaTime: 5000, otherFlags: 2, x: 900f), currentClientTime: 1025);
        bool entryHasError = prediction.ConsumePendingViewError(out var entryDelta, out bool entryTeleported);
        rig.Check(entryHasError && entryTeleported && entryDelta == System.Numerics.Vector3.Zero &&
            prediction.Predicted is not null && MathF.Abs(prediction.Predicted.Origin.X - 900f) < 0.01f,
            "T6PredictionClient snaps previousImage and marks teleported on killcam entry");

        // Exit killcam back to local player (client 0 at x=120, deltaTime=0, otherFlags=4): must mark teleported even within 256u.
        prediction.OnSnapshot(MakePsSnapshot(1100, clientNum: 1, deltaTime: 5000, otherFlags: 2, x: 150f), currentClientTime: 1100);
        prediction.ConsumePendingViewError(out _, out _);
        prediction.OnSnapshot(MakePsSnapshot(1150, clientNum: 0, deltaTime: 0, otherFlags: 4, x: 120f), currentClientTime: 1125);
        bool exitHasError = prediction.ConsumePendingViewError(out var exitDelta, out bool exitTeleported);
        rig.Check(exitHasError && exitTeleported && exitDelta == System.Numerics.Vector3.Zero,
            "T6PredictionClient snaps previousImage and marks teleported on killcam exit");
    }
}
