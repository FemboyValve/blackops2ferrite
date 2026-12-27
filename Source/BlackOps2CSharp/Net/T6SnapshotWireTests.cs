using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the snapshot framing over the retail codec (Net/T6SnapshotWire.cs, Server/SerializingLoopbackTransport.cs):
// no game install, no network.
//   BlackOps2CSharpTests net-snapshot [--seed N] [--rounds N]
// A synthetic world (player state, match state, clients, entities that appear / disappear / change type / change generation,
// actors, the port's lane extensions) produces snapshot sequences; every one is written by the sender, Huffman-compressed,
// expanded and parsed by the receiver, and the parsed snapshot is compared with the written one under the retail criterion
// (T6SnapshotWire.FirstDifference). The equality of the real game's two transports is `server ... --compare-transports`.
// ============================================================================

public static class T6SnapshotWireTests
{
    public static int Run(string[] args)
    {
        int seed = 20241201, rounds = 1;
        for (int i = 0; i < args.Length - 1; ++i)
        {
            if (args[i] == "--seed") seed = int.Parse(args[i + 1]);
            if (args[i] == "--rounds") rounds = int.Parse(args[i + 1]);
        }
        var rig = new T6MsgDeltaTests.Rig();
        var rng = new Random(seed);
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, Random> Run)[]
        {
            ("header", Header),
            ("chain", Chain),
            ("scenario", Scenario),
            ("lost-acks", LostAcks),
            ("restart", Restart),
            ("gamestate", Gamestate),
            ("damaged", Damaged),
            ("transport", Transport),
            ("overflow", MessageOverflow),
            ("overflow-commands-cut", CommandsCutKeepsOverflowState),
            ("lane-room", LaneRoomPolicy),
            ("lane-omitted", PresentationLaneOmitted),
            ("reliable", ReliableLoss),
            ("gamestate-resend", GamestateResend),
            ("snapshot-ring", SnapshotRing),
            ("conditioned", ConditionedChain),
            ("allocations", Allocations),
        };
        foreach (var (name, run) in steps)
        {
            int before = rig.Failures, checksBefore = rig.Checks;
            for (int round = 0; round < rounds; ++round)
                run(rig, rng);
            Console.WriteLine($"net-snapshot {name,-12} {(rig.Failures == before ? "ok" : "FAILED")} ({rig.Checks - checksBefore} checks)");
        }
        Console.WriteLine($"net-snapshot: {rig.Checks} checks, {rig.Failures} failures (seed {seed})");
        return rig.Failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ the synthetic world

    sealed class World(Random rng, int firstSequence)
    {
        int sequence = firstSequence, time = 4000, nextGeneration = 1, commandSequence = 50;
        bool started;
        byte[] ps = new byte[GL.playerState_s.Size], match = new byte[GL.MatchState.Size];
        readonly SortedDictionary<int, byte[]> clients = new();
        readonly SortedDictionary<int, (int Generation, byte[] Image)> entities = new();
        readonly SortedDictionary<int, byte[]> actors = new();
        readonly SortedDictionary<int, (byte[] Image, byte[]? Tag)> missiles = new();
        byte[]? models, glass;

        public int EntityCount => entities.Count;
        public int NextSequence => sequence;

        public ServerSnapshot Step(double churn)
        {
            bool first = !started;
            started = true;
            if (first || churn > 0) Mutate(first ? 1.0 : Math.Clamp(churn, 0, 1), first);
            var extensions = new Dictionary<string, byte[]>
            {
                [T6ServerGame.MovementEntityStateExtension] = EntityBlob(),
                [T6ServerGame.ActorStateExtension] = ActorBlob(),
                [T6ServerGame.MissileStateExtension] = MissileBlob(),
            };
            if (models is not null) extensions[T6ServerGame.PlayerPresentationExtension] = models;
            if (glass is not null) extensions[T6ServerGame.GlassStateExtension] = glass;
            time += 50;
            return new ServerSnapshot
            {
                OwnsArrays = true,
                TransportSequence = sequence++,
                SnapFlags = rng.Next(2) * 4,
                ServerTime = time,
                TimeDelta = rng.Next(3) * 50,
                ServerCommandSequence = commandSequence += rng.Next(2),
                PlayerState = ps,
                MatchState = match,
                ClientStates = [.. clients.Values],
                Extensions = extensions,
            };
        }

        public IReadOnlyCollection<int> EntityNumbers => entities.Keys;

        void Mutate(double c, bool first)
        {
            var newPs = new byte[GL.playerState_s.Size];
            T6MsgDeltaTests.MakePlayerState(rng, newPs, first ? null : ps, first ? 1.0 : 0.05 + 0.3 * c);
            ps = newPs;
            var newMatch = new byte[GL.MatchState.Size];
            T6MsgDeltaTests.Randomize(rng, T6NetFields.MatchState.Fields, newMatch, 0.1 + 0.2 * c, first ? null : match);
            match = newMatch;

            for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
            {
                bool had = clients.TryGetValue(i, out byte[]? old);
                bool wants = first ? rng.Next(3) != 0 : had ? rng.NextDouble() > 0.03 * c : rng.NextDouble() < 0.05 * c;
                if (!wants)
                {
                    clients.Remove(i);
                    continue;
                }
                var image = new byte[GL.clientState_s.Size];
                T6MsgDeltaTests.Randomize(rng, T6NetFields.ClientState.Fields, image, 0.1 * c + 0.01, had ? old : null);
                BinaryPrimitives.WriteInt32LittleEndian(image, i);
                clients[i] = image;
            }

            foreach (int slot in entities.Keys.ToArray())
            {
                double r = rng.NextDouble();
                var (generation, image) = entities[slot];
                if (r < 0.04 * c) entities.Remove(slot);                                                       // gone
                else if (r < 0.06 * c) entities[slot] = (nextGeneration++, MakeEntity(slot, rng.Next(0, 22), null));   // slot reused by another type
                else if (r < 0.08 * c) entities[slot] = (nextGeneration++, image);                              // generation only
                else if (r < 0.5)
                {
                    short eType = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
                    entities[slot] = (generation, MakeEntity(slot, eType, image));
                }
            }
            int add = first ? 40 : rng.Next(0, 1 + (int)(4 * c));
            for (int i = 0; i < add; ++i)
            {
                int slot = rng.Next(1, 1000);
                if (!entities.ContainsKey(slot))
                    entities[slot] = (nextGeneration++, MakeEntity(slot, rng.Next(0, 22), null));
            }

            for (int i = 0; i < 32; ++i)
            {
                bool had = actors.TryGetValue(i, out byte[]? old);
                bool wants = first ? rng.Next(4) == 0 : had ? rng.NextDouble() > 0.05 * c : rng.NextDouble() < 0.03 * c;
                if (!wants)
                {
                    actors.Remove(i);
                    continue;
                }
                var image = new byte[T6MsgDelta.ActorStateSize];
                T6MsgDeltaTests.Randomize(rng, T6NetFields.ActorState.Fields, image, 0.2, had ? old : null);
                BinaryPrimitives.WriteInt32LittleEndian(image, i);
                actors[i] = image;
            }

            models = !first && rng.Next(10) == 0 ? null : MutateBytes(models, c);
            glass = !first && rng.Next(10) == 0 ? null : MutateBytes(glass, c);
            foreach (int slot in missiles.Keys.ToArray())
            {
                double r = rng.NextDouble();
                if (r < 0.1 * c) missiles.Remove(slot);
                else if (r < 0.1 * c + 0.3) missiles[slot] = MakeMissile(missiles[slot]);
            }
            for (int i = 0, n = rng.Next(0, 3); i < n; ++i)
                missiles[rng.Next(1, 1000)] = MakeMissile(default);
        }

        byte[] MakeEntity(int slot, int eType, byte[]? basis)
        {
            var image = new byte[GL.entityState_s.Size];
            T6MsgDeltaTests.Randomize(rng, T6MsgDelta.EntityListForEType(eType).Fields, image, 0.15, basis);
            T6MsgDeltaTests.FixEntity(image, slot, eType, 2);
            return image;
        }

        (byte[] Image, byte[]? Tag) MakeMissile((byte[] Image, byte[]? Tag) previous)
        {
            var image = new byte[GL.entityState_s.Size];
            rng.NextBytes(image);
            if (previous.Image is not null)
                for (int i = 0; i < image.Length; ++i)
                    if (rng.Next(10) != 0) image[i] = previous.Image[i];
            byte[]? tag = null;
            if (rng.Next(2) == 0)
            {
                tag = new byte[32];
                rng.NextBytes(tag);
            }
            return (image, tag);
        }

        byte[] MutateBytes(byte[]? old, double c)
        {
            if (old is null)
            {
                var fresh = new byte[rng.Next(100, 2500)];
                rng.NextBytes(fresh);
                return fresh;
            }
            var list = new List<byte>(old);
            for (int k = 0, n = rng.Next(0, 1 + (int)(8 * c)); k < n && list.Count > 0; ++k)
                list[rng.Next(list.Count)] = (byte)rng.Next(256);
            if (rng.NextDouble() < 0.1 * c)
            {
                var insert = new byte[rng.Next(1, 6)];
                rng.NextBytes(insert);
                list.InsertRange(rng.Next(list.Count + 1), insert);
            }
            if (rng.NextDouble() < 0.1 * c)
            {
                if (rng.Next(2) == 0 && list.Count > 20) list.RemoveRange(list.Count - rng.Next(1, 10), 1);
                else list.Add((byte)rng.Next(256));
            }
            return [.. list];
        }

        byte[] EntityBlob()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1);
            w.Write(entities.Count);
            foreach (var (slot, (generation, image)) in entities)
            {
                w.Write(slot);
                w.Write(generation);
                w.Write(GL.entityState_s.Size);
                w.Write(image);
            }
            return stream.ToArray();
        }

        byte[] ActorBlob()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(actors.Count);
            foreach (byte[] image in actors.Values) w.Write(image);
            return stream.ToArray();
        }

        byte[] MissileBlob()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(2);
            w.Write(missiles.Count);
            foreach (var (slot, (image, tag)) in missiles)
            {
                w.Write(slot);
                w.Write(slot * 7);
                w.Write(GL.entityState_s.Size);
                w.Write(image);
                w.Write(true);
                w.Write(slot * 3);
                w.Write(tag is not null);
                if (tag is not null) w.Write(tag);
            }
            return stream.ToArray();
        }
    }

    // ------------------------------------------------------------------ sender -> huffman -> receiver

    sealed class Link
    {
        public readonly T6WireSender Tx = new();
        public readonly T6WireReceiver Rx = new();
        readonly byte[] wire = new byte[T6SnapshotWire.MaxMessage + 8];
        readonly byte[] received = new byte[T6SnapshotWire.MaxMessage + 32];
        public int LastWireBytes, LastRawBytes;

        public ServerSnapshot Send(ServerSnapshot s, bool ack = true)
        {
            Tx.EncodeSnapshot(s);
            LastRawBytes = Tx.Length;
            LastWireBytes = T6SnapshotWire.Roundtrip(Tx.Buffer.AsSpan(0, Tx.Length), wire, received, out _);
            ServerSnapshot decoded = Rx.DecodeSnapshot(received, Tx.Length);
            if (ack) Tx.Ack = decoded.TransportSequence;
            return decoded;
        }
    }

    static int Le(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));

    // ------------------------------------------------------------------ tests

    static void Header(T6MsgDeltaTests.Rig rig, Random rng)
    {
        // The retail SV_WriteSnapshotToClient header: svc_snapshot (12), serverTime, physicsTime, deltaNum, snapFlags.
        var world = new World(rng, 7);
        ServerSnapshot s = world.Step(1);
        var tx = new T6WireSender();
        tx.EncodeSnapshot(s);
        byte[] b = tx.Buffer;
        rig.Check(Le(b, 0) == 7, "header: netchan sequence");
        rig.Check(b[4] == 12, "header: svc_snapshot");
        rig.Check(Le(b, 5) == s.ServerTime && Le(b, 9) == s.ServerTime, "header: serverTime, physicsTime");
        rig.Check(b[13] == 0, "header: a full snapshot has deltaNum 0");
        rig.Check(b[14] == s.SnapFlags, "header: snapFlags");
        bool endMarker = false;
        for (int i = 15; i + 1 < tx.Length; ++i)
            endMarker |= b[i] == T6SnapshotWire.SvcEof && b[i + 1] == T6SnapshotWire.ExtensionMarker;
        rig.Check(endMarker, "header: svc_EOF then the extension block marker");
        tx.Ack = 7;
        ServerSnapshot s2 = world.Step(0.5);
        tx.EncodeSnapshot(s2);
        rig.Check(Le(b, 0) == 8 && b[13] == 1, "header: the next snapshot is a delta of the acked frame (deltaNum 1)");

        var gs = new T6WireSender();
        gs.EncodeGamestate(["", "a", "bc"], 42, 9, new T6ClientFieldLayout(0x11223344, 5));
        rig.Check(Le(gs.Buffer, 0) == 9 && gs.Buffer[4] == 1 && Le(gs.Buffer, 5) == 42, "gamestate header: svc_gamestate, reliable sequence");
        rig.Check(Le(gs.Buffer, 9) == 0x11223344 && Le(gs.Buffer, 13) == 5 && gs.Buffer[17] == 2, "gamestate header: field layout hash / version, svc_configstring");
        gs.EncodeServerCommand("x");
        rig.Check(gs.Buffer[4] == 10 && Le(gs.Buffer, 5) == 43 && gs.Buffer[9] == (byte)'x' && gs.Buffer[10] == 0, "server command: svc_serverCommand, sequence, string");
    }

    static void Chain(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var world = new World(rng, 5);
        var link = new Link();
        int firstBytes = 0;
        int[] previousDeferred = [];
        long deltaBytes = 0;
        int deltas = 0;
        for (int i = 0; i < 90; ++i)
        {
            ServerSnapshot sent = world.Step(i == 60 ? 0 : 1.0);
            ServerSnapshot got = link.Send(sent);
            string? diff = T6SnapshotWire.FirstDifference(sent, got, null, link.Tx.Deferred);
            rig.Check(diff is null, $"chain {i}: {diff}");
            rig.Check(link.Tx.LastDeltaNum == (i == 0 ? 0 : 1), $"chain {i}: deltaNum {link.Tx.LastDeltaNum}");
            if (i == 0) firstBytes = link.LastWireBytes;
            else
            {
                deltaBytes += link.LastWireBytes;
                ++deltas;
            }
            if (i == 60) UnchangedComposition(rig, link, sent, previousDeferred);
            previousDeferred = link.Tx.Deferred.ToArray();
        }
        rig.Check(deltas > 0 && deltaBytes / deltas < firstBytes, $"chain: deltas ({deltaBytes / Math.Max(deltas, 1)} bytes) are smaller than the full snapshot ({firstBytes})");
        Console.WriteLine($"  chain: full snapshot {firstBytes} bytes, delta average {deltaBytes / Math.Max(deltas, 1)} bytes");
    }

    // The byte composition of an UNCHANGED snapshot (same world, next sequence) and the bound derived from it. Every section has its
    // no-change form; a section that writes more than that form (plus what the port forces on purpose) is a bug.
    //   header          15 bytes: sequence 4, svc 1, serverTime 4, physicsTime 4, deltaNum 1, snapFlags 1
    //   matchState      delta flag + MSG_WriteDeltaMatchState forced no-change (index bit 1, two zero bits): 4 bits
    //   playerState     2 flag bits + the row / mask + the members the port always sends because ClientArchive is false
    //                   (the origin / velocity group hint 3 and the vehicle group hint 6, each coded in full) + 5 "unchanged" bits
    //                   (stats, held weapons, ammo x2, objectives, hud): 160 bits fixed + 64 bits per forced member is the bound
    //   entities        retail writes NOTHING for an unchanged entity: only the terminator: bit 0, bit 1, 10 bits = 12 bits
    //   clients/actors  nothing per unchanged element: the end bit = 1 bit each
    //   svc_EOF         1 byte (+ the unused bits of the last bit byte, up to 7)
    //   extension block marker 1, flags 1, timeDelta 4, serverCommandSequence 4, generation count 2 (no generations), lane count 1,
    //                   then per lane (all unchanged = kind 0): id length 1 + the id + kind 1
    static void UnchangedComposition(T6MsgDeltaTests.Rig rig, Link link, ServerSnapshot sent, int[] returning)
    {
        int[] e = link.Tx.SectionEnds;
        int header = e[0], match = e[1] - e[0], ps = e[2] - e[1], entities = e[3] - e[2], clients = e[4] - e[3], actors = e[5] - e[4];
        int eof = e[6] - e[5], extension = e[7] - e[6];
        int lanes = 0, laneBytes = 0;
        foreach (string id in sent.Extensions.Keys)
        {
            if (id is T6ServerGame.MovementEntityStateExtension or T6ServerGame.ActorStateExtension) continue;
            ++lanes;
            laneBytes += 1 + id.Length + 1;
        }
        int forced = 0;
        foreach (var f in T6NetFields.PlayerState.Fields)
            if (f.Hint is 3 or 6) ++forced;
        int psBound = 160 + 64 * forced;
        // Entities whose in-place eType change the PREVIOUS snapshot held back (DeferTypeChanges) come back now as new entities in an otherwise
        // unchanged world: each costs a baseline delta (at most the 248-byte image) and one generation entry (slot 2 + generation 4) in the
        // extension block. That is the deferral working, not a sender bug; everything else is still the no-change form.
        int n = returning.Length;
        int entityBound = 12 + n * (8 * (GL.entityState_s.Size + 8));
        int extensionExpected = 8 * (1 + 1 + 4 + 4 + 2 + 1 + laneBytes + 6 * n);
        Console.WriteLine($"  unchanged snapshot (raw {link.LastRawBytes} bytes, wire {link.LastWireBytes}): header {header / 8} B, matchState {match} bits, " +
            $"playerState {ps} bits (bound {psBound}, {forced} forced members), entities {entities} bits, clients {clients} bit, actors {actors} bit, " +
            $"svc_EOF {eof} bits, extension block {extension / 8} B ({lanes} lanes), {n} returning deferred entities [{string.Join(",", returning)}]");
        rig.Check(header == 15 * 8, $"unchanged: header is 15 bytes ({header / 8})");
        rig.Check(match <= 8, $"unchanged: matchState no-change form ({match} bits)");
        rig.Check(ps <= psBound, $"unchanged: playerState is the forced groups plus the fixed part ({ps} bits > {psBound})");
        rig.Check(n == 0 ? entities == 12 : entities >= 12 && entities <= entityBound, $"unchanged: entities write only the terminator plus the {n} returning deferred ({string.Join(",", returning)}) ({entities} bits, bound {entityBound})");
        rig.Check(clients == 1 && actors == 1, $"unchanged: clients / actors write only the end bit ({clients}, {actors})");
        rig.Check(eof is >= 8 and <= 15, $"unchanged: svc_EOF is one byte ({eof} bits)");
        rig.Check(extension == extensionExpected, $"unchanged: extension block is {extensionExpected / 8} bytes ({extension / 8})");
        int rawBound = (header + match + psBound + entityBound + 1 + 1 + 15 + extensionExpected + 7) / 8;
        rig.Check(link.LastRawBytes <= rawBound, $"unchanged: raw size {link.LastRawBytes} within the derived bound {rawBound}");
        rig.Check(link.LastWireBytes <= link.LastRawBytes + 1, $"unchanged: the Huffman pass never grows a message by more than its marker ({link.LastWireBytes} vs {link.LastRawBytes})");
    }

    // Deterministic entity scenarios: appearing, disappearing, the empty snapshot, a re-appearing slot, a generation change.
    static void Scenario(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var psImage = new byte[GL.playerState_s.Size];
        T6MsgDeltaTests.MakePlayerState(rng, psImage, null, 1.0);
        var match = new byte[GL.MatchState.Size];
        var images = new Dictionary<int, byte[]>();
        foreach (int slot in new[] { 3, 5, 7, 9, 12, 1000 })
        {
            int eType = slot % 22;
            var image = new byte[GL.entityState_s.Size];
            T6MsgDeltaTests.Randomize(rng, T6MsgDelta.EntityListForEType(eType).Fields, image, 1.0, null);
            T6MsgDeltaTests.FixEntity(image, slot, eType, 2);
            images[slot] = image;
        }
        (int Slot, int Generation)[][] frames =
        [
            [(3, 1), (5, 1), (9, 1)],
            [(5, 1), (9, 1), (12, 1)],
            [],
            [(7, 1)],
            [(7, 2)],
            [(3, 4), (7, 2), (1000, 1)],
            [(3, 4), (7, 2), (1000, 1)],
            [(1000, 1)],
        ];
        var link = new Link();
        for (int i = 0; i < frames.Length; ++i)
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1);
            w.Write(frames[i].Length);
            foreach (var (slot, generation) in frames[i])
            {
                w.Write(slot); w.Write(generation); w.Write(GL.entityState_s.Size); w.Write(images[slot]);
            }
            var sent = new ServerSnapshot
            {
                OwnsArrays = true, TransportSequence = 20 + i, ServerTime = 1000 + 50 * i, ServerCommandSequence = 0,
                PlayerState = psImage, MatchState = match, ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = stream.ToArray() },
            };
            ServerSnapshot got = link.Send(sent);
            string? diff = T6SnapshotWire.FirstDifference(sent, got, null, link.Tx.Deferred);
            rig.Check(diff is null, $"scenario frame {i}: {diff}");
            var seen = T6MovementEntitySnapshot.Decode(got.Extensions[T6ServerGame.MovementEntityStateExtension]);
            rig.Check(seen.Length == frames[i].Length && seen.Select(s => (s.Slot, s.Generation)).SequenceEqual(frames[i]), $"scenario frame {i}: entity set / generations");
        }
    }

    static void LostAcks(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var world = new World(rng, 100);
        var link = new Link();
        int lastAcked = -1;
        int fulls = 0;
        for (int i = 0; i < 130; ++i)
        {
            bool lose = i is >= 10 and < 20 or >= 40 and < 80;     // 40 lost acks in a row: past PACKET_BACKUP the server must send a full snapshot
            int seq = world.NextSequence;
            ServerSnapshot sent = world.Step(1.0);
            ServerSnapshot got = link.Send(sent, ack: false);
            int expected = lastAcked >= 0 && seq - lastAcked < T6SnapshotWire.PacketBackup - 1 ? seq - lastAcked : 0;
            rig.Check(link.Tx.LastDeltaNum == expected, $"lost acks {i}: deltaNum {link.Tx.LastDeltaNum}, expected {expected}");
            if (expected == 0) ++fulls;
            string? diff = T6SnapshotWire.FirstDifference(sent, got, null, link.Tx.Deferred);
            rig.Check(diff is null, $"lost acks {i} (deltaNum {expected}): {diff}");
            if (!lose)
            {
                lastAcked = seq;
                link.Tx.Ack = seq;
            }
        }
        rig.Check(fulls >= 2, $"lost acks: full snapshots after the first ({fulls})");
        // a snapshot whose delta frame the receiver no longer holds is a protocol error, not a silent wrong state
        var fresh = new T6WireReceiver();
        var tx = new T6WireSender();
        var w2 = new World(rng, 1);
        tx.EncodeSnapshot(w2.Step(1));
        tx.Ack = 1;
        tx.EncodeSnapshot(w2.Step(1));
        rig.Check(Throws<InvalidDataException>(() => fresh.DecodeSnapshot(tx.Buffer, tx.Length)), "a delta against a frame the receiver never got is refused");
    }

    static void Restart(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var world = new World(rng, 40);
        var link = new Link();
        for (int i = 0; i < 5; ++i) link.Send(world.Step(1.0));
        // a new gamestate: both ends forget their frames, numbering starts again
        link.Tx.Reset(0);
        link.Rx.Reset(0);
        var again = new World(rng, 1);
        for (int i = 0; i < 5; ++i)
        {
            ServerSnapshot sent = again.Step(1.0);
            ServerSnapshot got = link.Send(sent);
            rig.Check(link.Tx.LastDeltaNum == (i == 0 ? 0 : 1), $"restart {i}: deltaNum {link.Tx.LastDeltaNum}");
            string? diff = T6SnapshotWire.FirstDifference(sent, got, null, link.Tx.Deferred);
            rig.Check(diff is null, $"restart {i}: {diff}");
        }
        // numbering that restarts without a gamestate must not delta against the old stream
        var low = new World(rng, 2);
        ServerSnapshot lowSent = low.Step(1.0);
        ServerSnapshot lowGot = link.Send(lowSent);
        rig.Check(link.Tx.LastDeltaNum == 0, "restart: a sequence below the last sent one starts a full snapshot");
        rig.Check(T6SnapshotWire.FirstDifference(lowSent, lowGot, null, link.Tx.Deferred) is null, "restart: ... which decodes");
    }

    static void Gamestate(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var tx = new T6WireSender();
        var rx = new T6WireReceiver();
        var table = new string[2800];
        Array.Fill(table, "");
        for (int i = 0; i < table.Length; i += rng.Next(1, 7))
            table[i] = new string((char)('a' + rng.Next(26)), rng.Next(1, 40)) + (i % 5 == 0 ? " äö€" : "");
        table[1] = new string('x', 3000);
        var layout = new T6ClientFieldLayout(0xCAFEF00D, 12);
        tx.EncodeGamestate(table, 600, 3, layout);
        T6WireGamestate decoded = rx.DecodeGamestate(tx.Buffer, tx.Length);
        rig.Check(decoded.ServerCommandSequence == 600 && decoded.TransportSequence == 3 && decoded.ClientFields == layout, "gamestate: sequence values and field layout");
        rig.Check(decoded.Configstrings.Length == table.Length && decoded.Configstrings.SequenceEqual(table), "gamestate: configstring table");
        // reliable server commands: numbered from the gamestate's sequence, in order
        string[] commands = ["h 5", "\\ 3", "q \"text; with é and spaces\"", ""];
        foreach (string command in commands)
        {
            tx.EncodeServerCommand(command);
            rig.Check(rx.DecodeServerCommand(tx.Buffer, tx.Length) == command, $"server command '{command}'");
        }
        tx.EncodeServerCommand("next");
        byte[] copy = tx.Buffer.AsSpan(0, tx.Length).ToArray();
        rig.Check(rx.DecodeServerCommand(copy, copy.Length) == "next", "server command: in order");
        rig.Check(Throws<InvalidDataException>(() => rx.DecodeServerCommand(copy, copy.Length)), "server command: a repeated sequence is refused");
        // a new gamestate restarts the numbering
        tx.EncodeGamestate(table, 7, 4, layout);
        rx.DecodeGamestate(tx.Buffer, tx.Length);
        tx.EncodeServerCommand("again");
        rig.Check(Le(tx.Buffer, 5) == 8 && rx.DecodeServerCommand(tx.Buffer, tx.Length) == "again", "server command: numbering restarts after a gamestate");
    }

    static void Damaged(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var world = new World(rng, 1);
        var sender = new T6WireSender();
        sender.EncodeSnapshot(world.Step(1.0));                 // a full snapshot: the receiver needs no frame to start
        byte[] message = sender.Buffer.AsSpan(0, sender.Length).ToArray();
        rig.Check(DecodesFully(message), "damaged: the untouched message decodes");
        // truncated messages: a protocol error, never a hang or a silent partial state
        foreach (int keep in new[] { 3, 10, 14, message.Length / 3, message.Length / 2, message.Length - 5 })
        {
            byte[] cut = message.AsSpan(0, keep).ToArray();
            var rx = new T6WireReceiver();
            bool refused = false;
            try { rx.DecodeSnapshot(cut, cut.Length); }
            catch (Exception) { refused = true; }
            rig.Check(refused, $"truncated message ({keep} of {message.Length} bytes) is refused");
        }
    }

    // ------------------------------------------------------------------ the transport (task A3): one retail message per send over the netchan

    /// <summary>One client slot of a SerializingLoopbackTransport with a perfect, acknowledging in-process client and a fake clock.</summary>
    sealed class Net
    {
        public const int Slot = 2;
        readonly T6MsgDeltaTests.Rig rig;
        public readonly SerializingLoopbackTransport T;
        public long Clock;
        public readonly Dictionary<int, (ServerSnapshot Snapshot, int[] Deferred)> Sent = [];
        public readonly List<string> SentCommands = [], GotCommands = [];
        public readonly List<int> GotSequences = [], DeltaNums = [];
        public int Gamestates, Held;
        public string[]? Table;
        public T6ClientFieldLayout? Layout;
        public int GamestateSequence = -1, GamestateId = -1;
        public bool Verify = true;
        public SerializingLoopbackTransport.Channel Channel => T.ChannelOf(Slot);

        public Net(T6MsgDeltaTests.Rig rig, T6NetConditions? conditions, int seed = 1)
        {
            this.rig = rig;
            T = new SerializingLoopbackTransport(conditions, () => Clock, seed);
        }

        public void SendGamestate(string[] table, int serverCommandSequence, int id, T6ClientFieldLayout layout)
        {
            T.SendGamestate(Slot, table, serverCommandSequence, id, layout);
            SentCommands.Clear();
            GotCommands.Clear();
        }

        public void Command(string text)
        {
            T.SendServerCommand(Slot, text);
            SentCommands.Add(text);
        }

        /// <summary>The server sends a snapshot (50 ms after the previous one); false when the transport held it back (a gamestate still in fragments).</summary>
        public bool Snapshot(ServerSnapshot s)
        {
            Clock += 50;
            int held = Channel.SnapshotsHeldBack;
            T.SendSnapshot(Slot, s);
            if (Channel.SnapshotsHeldBack != held)
            {
                ++Held;
                return false;
            }
            Sent[s.TransportSequence] = (s, T.Sender(Slot).Deferred.ToArray());
            DeltaNums.Add(T.Sender(Slot).LastDeltaNum);
            return true;
        }

        /// <summary>CL_ReadPackets: everything the byte path delivers, checked against what was sent.</summary>
        public void Drain()
        {
            for (bool any = true; any;)
            {
                any = false;
                while (T.TryReceive(Slot, out LoopbackSnapshotTransport.Message? m))
                {
                    any = true;
                    switch (m)
                    {
                        case LoopbackSnapshotTransport.Gamestate g:
                            ++Gamestates;
                            Table = [.. g.Configstrings];
                            Layout = g.ClientFields;
                            GamestateSequence = g.ServerCommandSequence;
                            GamestateId = g.TransportSequence;
                            break;
                        case LoopbackSnapshotTransport.ServerCommand c:
                            GotCommands.Add(c.Text);
                            break;
                        case LoopbackSnapshotTransport.Snapshot s:
                            GotSequences.Add(s.Value.TransportSequence);
                            if (Verify)
                            {
                                bool known = Sent.TryGetValue(s.Value.TransportSequence, out var sent);
                                rig.Check(known, $"net: snapshot {s.Value.TransportSequence} was received but never sent");
                                if (known)
                                {
                                    string? diff = T6SnapshotWire.FirstDifference(sent.Snapshot, s.Value, null, sent.Deferred);
                                    rig.Check(diff is null, $"net: snapshot {s.Value.TransportSequence}: {diff}");
                                }
                            }
                            break;
                    }
                }
            }
        }

        /// <summary>CL_WritePacket's acknowledgement of what the client holds.</summary>
        public void Ack() => T.ClientAcknowledged(Slot, T.ClientAckOf(Slot));

        public void Frame(ServerSnapshot s)
        {
            Snapshot(s);
            Drain();
            Ack();
        }
    }

    static string[] BigTable(Random rng, int count)
    {
        var table = new string[count];
        Array.Fill(table, "");
        for (int i = 0; i < table.Length; i += rng.Next(1, 4))
            table[i] = new string((char)('a' + rng.Next(26)), rng.Next(5, 60)) + i;
        return table;
    }

    static void Transport(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null);
        var world = new World(rng, 2);
        var table = new[] { "", "map mp_raid", "x" };
        var layout = new T6ClientFieldLayout(0xDEADBEEF, 7);
        net.SendGamestate(table, 40, 1, layout);
        net.Command("a 1");
        net.Command("b \"x;y\" ä");
        net.Drain();
        net.Ack();
        rig.Check(net.Gamestates == 1 && net.GamestateSequence == 40 && net.GamestateId == 1 && net.Layout == layout && net.Table!.SequenceEqual(table), "transport: the gamestate arrives once, intact");
        rig.Check(net.GotCommands.SequenceEqual(net.SentCommands), $"transport: the commands queued behind the gamestate arrive in its message, after it ({net.GotCommands.Count})");
        int lastDeltaAfterLostAcks = 0;
        for (int i = 0; i < 40; ++i)
        {
            if (i == 20) net.T.LoseAck = (_, n) => n < 30;      // the acks of the snapshots up to 29 never arrive...
            if (i == 30) net.T.LoseAck = null;                 // ...until here
            ServerSnapshot s = world.Step(1.0);
            net.Snapshot(s);
            net.Drain();
            if (i is >= 21 and < 30) lastDeltaAfterLostAcks = Math.Max(lastDeltaAfterLostAcks, net.DeltaNums[^1]);
            net.Ack();
            rig.Check(net.T.LastWireBytes > 0, "transport: a snapshot has wire bytes");
        }
        rig.Check(net.SentCommands.SequenceEqual(net.GotCommands), $"transport: server commands in order, once ({string.Join("|", net.GotCommands)})");
        rig.Check(net.GotSequences.Count == net.Sent.Count && net.Sent.Count == 40, $"transport: snapshots {net.GotSequences.Count}/{net.Sent.Count}");
        rig.Check(lastDeltaAfterLostAcks > 1, $"transport: lost acknowledgements make the server delta against an older frame (deltaNum {lastDeltaAfterLostAcks})");
        rig.Check(net.T.Sender(Net.Slot).Ack == net.Sent.Keys.Max(), "transport: the acknowledgement of the last snapshot is applied");
        rig.Check(net.Channel.GamestatesInlined == 0, "transport: an acknowledged gamestate is not sent again");
        rig.Check(net.Channel.DecodeFailures == 0 && net.Channel.ClientChan.InternalFaults == 0 && net.Channel.ServerChan.InternalFaults == 0, "transport: no decode failure, no netchan fault");
        // the header long of every message and one message per send: 41 sequences sent (gamestate + 40 snapshots)
        rig.Check(net.Channel.ServerChan.PacketsSent + net.Channel.ServerChan.FragmentsSent >= 41, $"transport: one datagram (or more) per message ({net.Channel.ServerChan.PacketsSent} + {net.Channel.ServerChan.FragmentsSent})");
    }

    // SV_EndClientSnapshot 00698580: a snapshot message that overflows goes out with the pending commands alone, and the
    // snapshot after it decodes.
    static void MessageOverflow(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null);
        var warnings = new List<string>();
        net.T.Warn = warnings.Add;
        var world = new World(rng, 2);
        net.SendGamestate(["", "a"], 40, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        net.Frame(world.Step(1.0));
        ServerSnapshot Oversized()
        {
            ServerSnapshot s = world.Step(0.2);
            ((Dictionary<string, byte[]>)s.Extensions)["t6.test-bulk"] = new byte[T6SnapshotWire.MaxMessage];
            return s;
        }
        int roomBefore = net.T.SnapshotLaneRoom(Net.Slot);
        rig.Check(roomBefore > 0 && roomBefore < T6SnapshotWire.MaxMessage && net.T.SnapshotOverflowStreak(Net.Slot) == 0,
            $"overflow: a serializing transport states the room of the presentation lane ({roomBefore})");
        net.Command("during overflow");
        int received = net.GotSequences.Count;
        net.T.SendSnapshot(Net.Slot, Oversized());
        net.Drain();
        rig.Check(warnings.Count == 1 && net.GotSequences.Count == received && net.GotCommands.SequenceEqual(net.SentCommands),
            "overflow: the recovery message warns, carries the commands and no snapshot");
        int roomAfter = net.T.SnapshotLaneRoom(Net.Slot);
        rig.Check(net.T.SnapshotOverflowStreak(Net.Slot) == 1 && roomAfter == roomBefore / 2 && warnings[0].Contains("sections:"),
            $"overflow: the room halves and the warning carries the size breakdown ({roomBefore} -> {roomAfter})");
        net.Ack();
        net.Frame(world.Step(0.2));
        rig.Check(net.GotSequences.Count == received + 1 && net.DeltaNums[^1] == 0 && net.Channel.DecodeFailures == 0,
            "overflow: acknowledging the recovery message gives a full snapshot that decodes");
        int roomRecovered = net.T.SnapshotLaneRoom(Net.Slot);
        rig.Check(net.T.SnapshotOverflowStreak(Net.Slot) == 0 && roomRecovered > roomAfter && roomRecovered < roomBefore,
            $"overflow: the room recovers slowly, not at once ({roomAfter} -> {roomRecovered} of {roomBefore})");
        // without that acknowledgement the older acknowledged frame stays the delta base
        net.T.SendSnapshot(Net.Slot, Oversized());
        net.Drain();
        net.Frame(world.Step(0.2));
        rig.Check(net.GotSequences.Count == received + 2 && net.DeltaNums[^1] == 2 && net.Channel.DecodeFailures == 0,
            "overflow: an unacknowledged recovery leaves the older delta base valid");
    }

    // A message whose commands were cut by the size guard carries no snapshot: it says nothing about the snapshot size, so it neither resets
    // the overflow streak nor moves the lane room, and it leaves no section sizes behind.
    static void CommandsCutKeepsOverflowState(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null);
        net.T.Warn = _ => { };
        var world = new World(rng, 2);
        net.SendGamestate(["", "a"], 40, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        net.Frame(world.Step(1.0));
        ServerSnapshot oversized = world.Step(0.2);
        ((Dictionary<string, byte[]>)oversized.Extensions)["t6.test-bulk"] = new byte[T6SnapshotWire.MaxMessage];
        net.T.SendSnapshot(Net.Slot, oversized);
        net.Drain();
        int streak = net.T.SnapshotOverflowStreak(Net.Slot), room = net.T.SnapshotLaneRoom(Net.Slot);
        rig.Check(streak == 1, $"commands-cut: the overflow set the streak ({streak})");
        string big = "c \"" + new string('x', 400) + "\"";
        for (int i = 0; i < 100; ++i) net.Command(big);         // 40 KB of pending commands: more than the 24000 byte guard
        int received = net.GotSequences.Count;
        net.Frame(world.Step(0.2));
        rig.Check(net.GotSequences.Count == received, "commands-cut: the message that cut the commands carries no snapshot");
        rig.Check(net.T.SnapshotOverflowStreak(Net.Slot) == streak && net.T.SnapshotLaneRoom(Net.Slot) == room,
            "commands-cut: neither the streak nor the lane room moved");
        rig.Check(net.T.Sender(Net.Slot).SectionEnds.All(end => end == 0) && net.T.Sender(Net.Slot).LaneSizes.Count == 0,
            "commands-cut: no stale section sizes are left for the diagnostics");
    }

    // Issue 1213: what an overflow teaches the presentation lane's room. It halves per overflow and is 0 from the third in a row, regains one
    // step per snapshot that fit, and the measured size of the other sections (OtherPeak) decays slowly. A snapshot that does not go out runs
    // its OnNotSent hook (the game takes the lane's model definitions back with it); one that goes out does not.
    static void LaneRoomPolicy(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null);
        net.T.Warn = _ => { };
        var world = new World(rng, 2);
        net.SendGamestate(["", "a"], 40, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        T6ServerMessageSender snd = net.Channel.Snd;
        net.Frame(world.Step(1.0));
        int peak = snd.OtherPeak;
        rig.Check(snd.LaneScale64 == 64 && peak < 24000 && peak >= 24000 - 512 && snd.LaneRoom == (T6SnapshotWire.MaxMessage - peak - T6ServerMessageSender.LaneMargin),
            $"lane room: a snapshot that fit measures the other sections ({peak}) and leaves the room whole ({snd.LaneRoom})");
        for (int i = 0; i < 4; ++i) net.Frame(world.Step(0.2));
        rig.Check(snd.OtherPeak < peak && peak - snd.OtherPeak <= 4 * 512, $"lane room: the measured peak decays by at most 512 per snapshot ({peak} -> {snd.OtherPeak})");

        int undone = 0;
        ServerSnapshot Oversized(Action? hook)
        {
            ServerSnapshot s = world.Step(0.2);
            ((Dictionary<string, byte[]>)s.Extensions)["t6.test-bulk"] = new byte[T6SnapshotWire.MaxMessage];
            s.OnNotSent = hook;
            return s;
        }
        int[] scales = new int[3];
        for (int i = 0; i < 3; ++i)
        {
            net.T.SendSnapshot(Net.Slot, Oversized(() => ++undone));
            net.Drain();
            scales[i] = snd.LaneScale64;
        }
        rig.Check(scales[0] == 32 && scales[1] == 16 && scales[2] == 0 && snd.SnapshotOverflowStreak == 3 && snd.LaneRoom == 0,
            $"lane room: the scale halves per overflow and is 0 from the third in a row ({string.Join(",", scales)}, room {snd.LaneRoom})");
        rig.Check(undone == 3, $"lane room: every snapshot that overflowed ran its not-sent hook ({undone})");

        int sentUndone = 0;
        ServerSnapshot fits = world.Step(0.2);
        fits.OnNotSent = () => ++sentUndone;
        net.Frame(fits);
        rig.Check(sentUndone == 0 && snd.SnapshotOverflowStreak == 0 && snd.LaneScale64 == 1 && snd.LaneRoom > 0 && snd.LaneRoom < 1024,
            $"lane room: a snapshot that went out does not run the hook, and the room regains one step ({snd.LaneScale64}/64, {snd.LaneRoom} bytes)");
        for (int i = 0; i < 3; ++i) net.Frame(world.Step(0.2));
        rig.Check(snd.LaneScale64 == 4, $"lane room: one step per snapshot that fit ({snd.LaneScale64}/64)");
        rig.Check(net.Channel.DecodeFailures == 0, "lane room: no decode failure");
    }

    // The presentation lane may be left out of a snapshot (the game does so when even its trimmed lane does not fit): a snapshot without the
    // lane decodes without it, and the lane after it decodes in full, against a delta frame that held the lane or not.
    static void PresentationLaneOmitted(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null);
        var world = new World(rng, 2);
        net.SendGamestate(["", "a"], 40, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        ServerSnapshot WithLane(byte[]? lane)
        {
            ServerSnapshot s = world.Step(0.2);
            var extensions = (Dictionary<string, byte[]>)s.Extensions;
            if (lane is null) extensions.Remove(T6ServerGame.PlayerPresentationExtension);
            else extensions[T6ServerGame.PlayerPresentationExtension] = lane;
            return s;
        }
        byte[] first = new byte[3000], second = new byte[3000];
        rng.NextBytes(first);
        rng.NextBytes(second);
        // Net.Drain compares every received snapshot with the one sent (T6SnapshotWire.FirstDifference), a lane present on one side only included
        net.Frame(WithLane(first));
        net.Frame(WithLane(null));
        net.Frame(WithLane(second));
        net.Frame(WithLane(second));
        rig.Check(net.GotSequences.Count == 4 && net.Channel.DecodeFailures == 0,
            "lane omitted: the snapshots before, without and after the lane all decode and equal what was sent");
    }

    // Reliable server commands survive 10% loss: every one arrives, in order, exactly once; the snapshots that arrive are the ones sent.
    static void ReliableLoss(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, new T6NetConditions { LossPercent = 10 }, seed: 11);
        var world = new World(rng, 2);
        net.SendGamestate(["", "a"], 100, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        int number = 0;
        for (int frame = 0; frame < 400; ++frame)
        {
            for (int k = rng.Next(0, 4); k > 0; --k) net.Command($"c {number++} \"q;{frame}\"");
            net.Frame(world.Step(0.5));
        }
        for (int frame = 0; frame < 80; ++frame) net.Frame(world.Step(0.2));       // no new commands: the last ones must still get through
        var ch = net.Channel;
        Console.WriteLine($"  reliable: {net.SentCommands.Count} commands, {net.GotSequences.Count}/{net.Sent.Count} snapshots received, conditioner lost {ch.Conditioned!.Lost} of {ch.Conditioned.Sent} datagrams");
        rig.Check(ch.Conditioned.Lost > 20, $"reliable: the conditioner lost datagrams ({ch.Conditioned.Lost})");
        rig.Check(net.GotCommands.Count == net.SentCommands.Count, $"reliable: {net.GotCommands.Count} of {net.SentCommands.Count} commands arrived");
        rig.Check(net.GotCommands.SequenceEqual(net.SentCommands), "reliable: the commands arrive in order with no duplicate");
        rig.Check(net.Gamestates == 1, $"reliable: the gamestate is delivered once ({net.Gamestates})");
        rig.Check(net.GotSequences.Count < net.Sent.Count && net.GotSequences.Count > net.Sent.Count / 2, $"reliable: some snapshots are lost, most arrive ({net.GotSequences.Count}/{net.Sent.Count})");
        rig.Check(net.GotSequences.Zip(net.GotSequences.Skip(1), (a, b) => a < b).All(x => x), "reliable: snapshots arrive in increasing order");
        rig.Check(ch.DecodeFailures == 0 && ch.ClientChan.InternalFaults == 0, $"reliable: no decode failure ({ch.DecodeFailures})");
        rig.Check(ch.ReliableOverflows == 0, "reliable: the 128-entry ring never wrapped over an unacknowledged command");
    }

    // The gamestate goes into every message until the client acknowledges it, and the client processes it once.
    static void GamestateResend(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, new T6NetConditions { LossPercent = 0.0001 }, seed: 3);      // conditioned in name only (a clean path never resends)
        var world = new World(rng, 2);
        var table = BigTable(rng, 300);
        var layout = new T6ClientFieldLayout(0xABCD, 3);
        var small = BigTable(rng, 12);
        net.SendGamestate(small, 7, 1, layout);
        net.Command("first");
        net.Snapshot(world.Step(1.0));          // the client has read nothing: the gamestate is not acknowledged, so it rides in this message again
        net.Snapshot(world.Step(1.0));          // (held back when the first message went out as reliable fragments, else it carries the gamestate again)
        int inlined = net.Channel.GamestatesInlined;
        rig.Check(inlined >= 1, $"gamestate resend: an unacknowledged gamestate rides in the next message ({inlined})");
        net.Drain();
        rig.Check(net.Gamestates == 1 && net.Table!.SequenceEqual(small) && net.GamestateSequence == 7, $"gamestate resend: processed once, intact ({net.Gamestates})");
        rig.Check(net.GotCommands.SequenceEqual(new[] { "first" }), $"gamestate resend: the command arrives once ({string.Join("|", net.GotCommands)})");
        rig.Check(net.GotSequences.Count == net.Sent.Count && net.Sent.Count >= 1, $"gamestate resend: the snapshots follow ({net.GotSequences.Count}/{net.Sent.Count})");
        net.Ack();
        net.Frame(world.Step(1.0));
        net.Frame(world.Step(1.0));
        rig.Check(net.Channel.GamestatesInlined == inlined && net.Gamestates == 1, "gamestate resend: it stops once the client acknowledged it");

        // a lost first message: the gamestate comes with the next one, and an ack that passes it ends the resend
        var lossy = new Net(rig, new T6NetConditions { LossPercent = 40 }, seed: 5);
        var world2 = new World(rng, 2);
        lossy.SendGamestate(table, 9, 1, layout);
        for (int i = 0; i < 60 && !lossy.Channel.GamestateAcknowledged; ++i) lossy.Frame(world2.Step(0.3));
        rig.Check(lossy.Channel.GamestateAcknowledged && lossy.Gamestates == 1 && lossy.Table!.SequenceEqual(table), $"gamestate resend: arrives once under 40% loss (acknowledged {lossy.Channel.GamestateAcknowledged}, delivered {lossy.Gamestates})");
        int inlinedLossy = lossy.Channel.GamestatesInlined;
        for (int i = 0; i < 20; ++i) lossy.Frame(world2.Step(0.3));
        rig.Check(lossy.Channel.GamestatesInlined == inlinedLossy && lossy.Gamestates == 1, "gamestate resend: not sent again after the acknowledgement");

        // a gamestate larger than one packet is sent as reliable fragments and put together again, whatever the loss
        var big = new Net(rig, new T6NetConditions { LossPercent = 20 }, seed: 9);
        var world3 = new World(rng, 2);
        string[] large = BigTable(rng, 2800);
        big.SendGamestate(large, 55, 1, layout);
        int frames = 0;
        while (big.Gamestates == 0 && frames++ < 400) big.Frame(world3.Step(0.2));
        for (int i = 0; i < 30; ++i) big.Frame(world3.Step(0.2));
        Console.WriteLine($"  gamestate: {large.Length} configstrings, delivered after {frames} frames, {big.Channel.SnapshotsHeldBack} snapshots held back, {big.Channel.ServerChan.FragmentsSent} fragments sent");
        rig.Check(big.Gamestates == 1 && big.Table!.SequenceEqual(large), $"gamestate resend: the large gamestate arrives once and intact under 20% loss ({big.Gamestates} after {frames} frames)");
        rig.Check(big.Channel.GamestateAcknowledged && big.Channel.DecodeFailures == 0, "gamestate resend: acknowledged, no decode failure");
    }

    // The receiver's ring: decoded snapshots are the client's own objects and arrays, reused; nothing is allocated per snapshot once warm.
    static void SnapshotRing(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var net = new Net(rig, null) { Verify = false };
        var world = new World(rng, 2);
        net.SendGamestate(["", "m"], 0, 1, new T6ClientFieldLayout(1, 1));
        net.Drain();
        net.Ack();
        ServerSnapshot? first = null;
        var objects = new HashSet<ServerSnapshot>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < 100; ++i)
        {
            net.Snapshot(world.Step(i == 0 ? 1.0 : 0.0));
            while (net.T.TryReceive(Net.Slot, out LoopbackSnapshotTransport.Message? m))
                if (m is LoopbackSnapshotTransport.Snapshot s)
                {
                    first ??= s.Value;
                    objects.Add(s.Value);
                    rig.Check(s.Value.RingOwned && s.Value.OwnsArrays, "ring: a decoded snapshot belongs to the client's ring");
                }
            net.Ack();
        }
        rig.Check(objects.Count == T6SnapshotWire.PacketBackup, $"ring: the receiver uses {objects.Count} snapshot objects for 100 snapshots (expected {T6SnapshotWire.PacketBackup})");
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        int decoded = 0;
        for (int i = 0; i < 60; ++i)
        {
            net.Snapshot(world.Step(0.0));
            before = System.GC.GetAllocatedBytesForCurrentThread();
            while (net.T.TryReceive(Net.Slot, out LoopbackSnapshotTransport.Message? m))
                if (m is LoopbackSnapshotTransport.Snapshot) ++decoded;
            long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
            if (used != 0) rig.Check(false, $"ring: decoding snapshot {i} allocated {used} bytes after warm-up");
            net.Ack();
        }
        rig.Check(decoded == 60, $"ring: all {decoded}/60 snapshots decoded");
        Console.WriteLine($"  ring: decode allocation after warm-up 0 bytes per snapshot ({net.Channel.Rx.BlobAllocations} blob arrays allocated during the whole run)");
        // with churn the blob lengths vary: the pool serves the lengths it has seen; this only reports
        var churn = new World(rng, 1000);
        var net2 = new Net(rig, null) { Verify = false };
        net2.SendGamestate(["", "m"], 0, 1, new T6ClientFieldLayout(1, 1));
        net2.Drain();
        net2.Ack();
        long allocated = 0;
        int count = 0;
        for (int i = 0; i < 200; ++i)
        {
            net2.Snapshot(churn.Step(0.3));
            long a0 = System.GC.GetAllocatedBytesForCurrentThread();
            while (net2.T.TryReceive(Net.Slot, out LoopbackSnapshotTransport.Message? m))
                if (m is LoopbackSnapshotTransport.Snapshot && i >= 64) ++count;
            if (i >= 64) allocated += System.GC.GetAllocatedBytesForCurrentThread() - a0;
            net2.Ack();
        }
        Console.WriteLine($"  ring: with entity churn the decode allocates {allocated / Math.Max(count, 1)} bytes per snapshot on average ({net2.Channel.Rx.BlobAllocations} blob allocations)");
    }

    // Delta chains survive loss, lag, duplication and reordering: the snapshots that arrive equal the ones sent under the same number.
    static void ConditionedChain(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var conditions = new T6NetConditions { LossPercent = 5, LagMs = 30, JitterMs = 10, DuplicatePercent = 1, ReorderPercent = 1 };
        var net = new Net(rig, conditions, seed: 21);
        var world = new World(rng, 2);
        net.SendGamestate(["", "a", "b"], 10, 1, new T6ClientFieldLayout(2, 2));
        int number = 0;
        for (int frame = 0; frame < 500; ++frame)
        {
            if (frame % 3 == 0) net.Command("n " + number++);
            net.Frame(world.Step(frame % 50 == 0 ? 0 : 1.0));
        }
        for (int frame = 0; frame < 40; ++frame) net.Frame(world.Step(0.5));
        var ch = net.Channel;
        int deltas = net.DeltaNums.Count(d => d > 0), fulls = net.DeltaNums.Count(d => d == 0), older = net.DeltaNums.Count(d => d > 1);
        Console.WriteLine($"  conditioned: {net.GotSequences.Count}/{net.Sent.Count} snapshots received ({deltas} deltas, {older} against an older frame, {fulls} full); conditioner sent {ch.Conditioned!.Sent} lost {ch.Conditioned.Lost} duplicated {ch.Conditioned.Duplicated} delayed {ch.Conditioned.Delayed}; client dropped {ch.ClientChan.TotalDropped}, stale {ch.ClientChan.Stale}");
        rig.Check(ch.DecodeFailures == 0, $"conditioned: a delta never refers to a frame the receiver lacks ({ch.DecodeFailures} decode failures)");
        rig.Check(ch.ClientChan.InternalFaults == 0 && ch.ServerChan.InternalFaults == 0, "conditioned: no netchan fault");
        rig.Check(net.GotSequences.Zip(net.GotSequences.Skip(1), (a, b) => a < b).All(x => x), "conditioned: snapshots arrive in increasing order (old and duplicate packets are dropped)");
        rig.Check(net.GotSequences.Count > net.Sent.Count / 2 && net.GotSequences.Count < net.Sent.Count, $"conditioned: some snapshots lost, most arrive ({net.GotSequences.Count}/{net.Sent.Count})");
        rig.Check(deltas > net.Sent.Count / 2 && older > 0, $"conditioned: deltas dominate and some reach back past one frame ({deltas} deltas, {older} older)");
        rig.Check(net.Gamestates == 1, $"conditioned: one gamestate ({net.Gamestates})");
        rig.Check(net.GotCommands.SequenceEqual(net.SentCommands), $"conditioned: commands in order, once ({net.GotCommands.Count}/{net.SentCommands.Count})");
    }

    static void Allocations(T6MsgDeltaTests.Rig rig, Random rng)
    {
        var world = new World(rng, 1);
        var snapshots = new List<ServerSnapshot>();
        for (int i = 0; i < 160; ++i) snapshots.Add(world.Step(0.3));
        var tx = new T6WireSender();
        for (int i = 0; i < 120; ++i)
        {
            tx.EncodeSnapshot(snapshots[i]);
            tx.Ack = snapshots[i].TransportSequence;
        }
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 120; i < 160; ++i)
        {
            tx.EncodeSnapshot(snapshots[i]);
            tx.Ack = snapshots[i].TransportSequence;
        }
        long perSnapshot = (System.GC.GetAllocatedBytesForCurrentThread() - before) / 40;
        Console.WriteLine($"  encode allocates {perSnapshot} bytes per snapshot in steady state");
        rig.Check(perSnapshot == 0, $"the sender allocates nothing in steady state ({perSnapshot} bytes per snapshot)");
    }

    static bool DecodesFully(byte[] message)
    {
        try { new T6WireReceiver().DecodeSnapshot(message, message.Length); return true; }
        catch (Exception) { return false; }
    }

    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
