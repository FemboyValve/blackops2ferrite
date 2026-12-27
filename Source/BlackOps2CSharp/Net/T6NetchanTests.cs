using System.Diagnostics;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the datagram layer and the retail netchan port (Net/T6Datagram.cs, Net/T6Netchan.cs): no game install.
//   BlackOps2CSharpTests net-chan [--seed N]
// Sections: conditioner determinism, zero allocation per datagram, small-message round trip with qport (in-process and UDP
// loopback), a 64 KB message fragmented / retransmitted / reassembled at 0% and 10% loss, the Huffman step, out-of-order and
// duplicate sequences, out-of-band packets, a 10k-packet fuzz that must never throw. The UDP part binds loopback ports chosen by
// the OS and closes its sockets; the whole run is capped at 60 seconds.
// ============================================================================

public static class T6NetchanTests
{
    sealed class Link : IDisposable
    {
        public IT6Datagram TA = null!, TB = null!;
        public T6NetAddress AddrA, AddrB;
        public bool Udp;
        T6UdpDatagram? ua, ub;

        public static Link Create(bool udp, int seed, double lossPercent)
        {
            var l = new Link { Udp = udp };
            IT6Datagram a, b;
            if (udp)
            {
                l.ua = T6UdpDatagram.BindLoopback();
                l.ub = T6UdpDatagram.BindLoopback();
                a = l.ua;
                b = l.ub;
                l.AddrA = l.ua.LocalAddress;
                l.AddrB = l.ub.LocalAddress;
            }
            else
            {
                var pair = new T6InProcessDatagramPair(1024, 2048);
                a = pair.A;
                b = pair.B;
                l.AddrA = pair.A.LocalAddress;
                l.AddrB = pair.B.LocalAddress;
            }
            if (lossPercent > 0)
            {
                a = new T6ConditionedDatagram(a, seed, new T6NetConditions { LossPercent = lossPercent }, () => 0);
                b = new T6ConditionedDatagram(b, seed + 1, new T6NetConditions { LossPercent = lossPercent }, () => 0);
            }
            l.TA = a;
            l.TB = b;
            return l;
        }

        public void Dispose()
        {
            ua?.Dispose();
            ub?.Dispose();
        }
    }

    sealed class Capture : IT6Datagram
    {
        public readonly List<byte[]> Sent = new();
        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
        {
            Sent.Add(data.ToArray());
            return true;
        }
        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
        {
            length = 0;
            from = default;
            return false;
        }
    }

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    const long BudgetMs = 55_000;

    static bool Poll(IT6Datagram t, bool udp, T6NetMessage msg)
    {
        long t0 = Stopwatch.GetTimestamp();
        for (;;)
        {
            if (t.TryReceive(msg.Data, out int n, out _))
            {
                msg.CurSize = n;
                msg.ReadCount = 0;
                msg.Overflowed = false;
                return true;
            }
            if (!udp || (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency >= 1)
                return false;
            Thread.Yield();
        }
    }

    static byte[] RandomBytes(Random rng, int n)
    {
        var b = new byte[n];
        rng.NextBytes(b);
        return b;
    }

    public static int Run(string[] args)
    {
        int seed = 20241202;
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--seed")
                seed = int.Parse(args[i + 1]);
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, int> Run)[]
        {
            ("conditioner determinism", Conditioner),
            ("zero allocation per datagram", Allocations),
            ("small round trip + qport", SmallRoundTrip),
            ("64 KB fragmentation", BigMessages),
            ("huffman step", HuffmanStep),
            ("order, duplicates, stale", OrderAndDuplicates),
            ("out of band", OutOfBand),
            ("fuzz 10k packets", Fuzz),
        };
        foreach (var (name, run) in steps)
        {
            long t0 = Clock.ElapsedMilliseconds;
            int before = rig.Failures;
            try
            {
                run(rig, seed);
            }
            catch (Exception e)
            {
                rig.Check(false, name + ": exception " + e);
            }
            Console.WriteLine("net-chan: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED") + " (" + (Clock.ElapsedMilliseconds - t0) + " ms)");
        }
        rig.Check(Clock.ElapsedMilliseconds < 60_000, "the whole run must end within 60 s");
        Console.WriteLine("net-chan: " + rig.Checks + " checks, " + rig.Failures + " failures, seed " + seed);
        return rig.Failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ conditioner

    static (ulong Trace, ulong Order, int Lost, int Duplicated, int Received, int Inversions) RunConditioner(int seed)
    {
        long now = 0;
        var pair = new T6InProcessDatagramPair(8192, 64);
        var cond = new T6ConditionedDatagram(pair.A, seed,
            new T6NetConditions { LossPercent = 15, LagMs = 20, JitterMs = 30, DuplicatePercent = 10, ReorderPercent = 20 },
            () => now, 1024, 64);
        var data = new byte[8];
        var buf = new byte[64];
        ulong order = 14695981039346656037UL;
        int received = 0, inversions = 0, last = -1;
        T6NetAddress to = pair.B.LocalAddress;
        for (int i = 0; i < 3000 + 400; ++i)
        {
            if (i < 3000)
            {
                BitConverter.TryWriteBytes(data, i);
                cond.Send(in to, data);
            }
            now += 3;
            cond.Pump();
            while (pair.B.TryReceive(buf, out int n, out _))
            {
                int id = BitConverter.ToInt32(buf, 0);
                order = (order ^ (ulong)id) * 1099511628211UL;
                if (id < last)
                    ++inversions;
                last = id;
                ++received;
            }
        }
        return (cond.Trace, order, cond.Lost, cond.Duplicated, received, inversions);
    }

    static void Conditioner(T6MsgDeltaTests.Rig rig, int seed)
    {
        var a = RunConditioner(seed);
        var b = RunConditioner(seed);
        var c = RunConditioner(seed + 1);
        rig.Check(a.Trace == b.Trace && a.Order == b.Order, "same seed gives the same drop / delay trace and the same receive order");
        rig.Check(a.Trace != c.Trace || a.Order != c.Order, "another seed gives another trace");
        rig.Check(a.Lost > 300 && a.Lost < 600, "loss near 15% of 3000, got " + a.Lost);
        rig.Check(a.Duplicated > 100, "duplicates happen, got " + a.Duplicated);
        rig.Check(a.Inversions > 0, "reordering happens");
        rig.Check(a.Received == 3000 - a.Lost + a.Duplicated, "every kept datagram arrives exactly once more per duplicate: " + a.Received);
    }

    // ------------------------------------------------------------------ allocations

    static void Allocations(T6MsgDeltaTests.Rig rig, int seed)
    {
        const int Count = 20000;
        var data = new byte[200];
        var buf = new byte[2048];
        new Random(seed).NextBytes(data);

        // in-process pair
        {
            var pair = new T6InProcessDatagramPair(64, 2048);
            T6NetAddress to = pair.B.LocalAddress;
            for (int i = 0; i < 2000; ++i) { pair.A.Send(in to, data); pair.B.TryReceive(buf, out _, out _); }
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            int got = 0;
            for (int i = 0; i < Count; ++i)
            {
                pair.A.Send(in to, data);
                if (pair.B.TryReceive(buf, out int n, out _) && n == data.Length)
                    ++got;
            }
            long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
            rig.Check(got == Count, "in-process delivered all");
            rig.Check(used == 0, "in-process allocated " + used + " bytes over " + Count + " datagrams");
        }

        // conditioned (immediate, then delayed through the pool)
        foreach (double lag in new[] { 0.0, 5.0 })
        {
            long now = 0;
            var pair = new T6InProcessDatagramPair(256, 2048);
            var cond = new T6ConditionedDatagram(pair.A, seed, new T6NetConditions { LossPercent = 5, LagMs = lag, DuplicatePercent = 5 }, () => now);
            T6NetAddress to = pair.B.LocalAddress;
            for (int i = 0; i < 2000; ++i) { cond.Send(in to, data); now += 1; pair.B.TryReceive(buf, out _, out _); }
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Count; ++i)
            {
                cond.Send(in to, data);
                now += 1;
                while (pair.B.TryReceive(buf, out _, out _)) { }
            }
            long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
            rig.Check(used == 0, "conditioned (lag " + lag + ") allocated " + used + " bytes over " + Count + " datagrams");
        }

        // netchan small messages over the pair
        {
            var link = Link.Create(false, seed, 0);
            var c = new T6Netchan();
            var s = new T6Netchan();
            c.Setup(T6NetSrc.Client1, link.TA, link.AddrB, 77);
            s.Setup(T6NetSrc.Server, link.TB, link.AddrA, 77);
            var msg = new T6NetMessage(70000);
            var payload = new byte[300];
            for (int i = 0; i < 2000; ++i) { c.Transmit(payload, false); link.TB.TryReceive(msg.Data, out msg.CurSize, out _); s.Process(msg); }
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            int ok = 0;
            for (int i = 0; i < Count; ++i)
            {
                c.Transmit(payload, false);
                if (link.TB.TryReceive(msg.Data, out msg.CurSize, out _) && s.Process(msg))
                    ++ok;
            }
            long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
            rig.Check(ok == Count, "netchan delivered all small messages");
            rig.Check(used == 0, "netchan Transmit + Process allocated " + used + " bytes over " + Count + " messages");
        }

        // UDP loopback (the socket stack decides; reported, tolerance 8 bytes per datagram)
        using (var link = Link.Create(true, seed, 0))
        {
            T6NetAddress to = link.AddrB;
            for (int i = 0; i < 500; ++i) { link.TA.Send(in to, data); WaitReceive(link.TB, buf); }
            const int UdpCount = 5000;
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            int got = 0;
            for (int i = 0; i < UdpCount; ++i)
            {
                link.TA.Send(in to, data);
                if (WaitReceive(link.TB, buf))
                    ++got;
            }
            long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
            rig.Check(got >= UdpCount * 99 / 100, "udp loopback delivered " + got + "/" + UdpCount);
            rig.Check(used <= 8L * UdpCount, "udp allocated " + used + " bytes over " + UdpCount + " datagrams");
            Console.WriteLine("net-chan:   udp allocation " + used + " bytes over " + UdpCount + " datagrams");
        }
    }

    static bool WaitReceive(IT6Datagram t, byte[] buf)
    {
        long t0 = Stopwatch.GetTimestamp();
        while (!t.TryReceive(buf, out _, out _))
            if ((Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency > 50)
                return false;
        return true;
    }

    // ------------------------------------------------------------------ small messages

    static void SmallRoundTrip(T6MsgDeltaTests.Rig rig, int seed)
    {
        foreach (bool udp in new[] { false, true })
        {
            string tag = udp ? "udp" : "inproc";
            using var link = Link.Create(udp, seed, 0);
            var rng = new Random(seed);
            var client = new T6Netchan();
            var server = new T6Netchan();
            client.Setup(T6NetSrc.Client1, link.TA, link.AddrB, 0x1234);
            server.Setup(T6NetSrc.Server, link.TB, link.AddrA, 0x1234);
            var msg = new T6NetMessage(70000);
            int ok = 0;
            for (int i = 0; i < 50; ++i)
            {
                byte[] up = RandomBytes(rng, 1 + rng.Next(1100));
                rig.Check(client.Transmit(up, false), tag + ": client transmit");
                if (!Poll(link.TB, udp, msg))
                {
                    rig.Check(false, tag + ": uplink datagram arrived");
                    continue;
                }
                rig.Check(msg.CurSize == 6 + up.Length, tag + ": client packet = sequence + qport + payload, got " + msg.CurSize);
                rig.Check(T6Netchan.PeekQPort(msg.Data.AsSpan(0, msg.CurSize), out int qport) && qport == 0x1234, tag + ": qport carried");
                rig.Check(server.Process(msg) && msg.Payload.SequenceEqual(up), tag + ": server processes the uplink");

                byte[] down = RandomBytes(rng, 1 + rng.Next(1100));
                rig.Check(server.Transmit(down, false), tag + ": server transmit");
                if (!Poll(link.TA, udp, msg))
                {
                    rig.Check(false, tag + ": downlink datagram arrived");
                    continue;
                }
                rig.Check(msg.CurSize == 4 + down.Length, tag + ": server packet has no qport, got " + msg.CurSize);
                rig.Check(client.Process(msg) && msg.Payload.SequenceEqual(down), tag + ": client processes the downlink");
                ++ok;
            }
            rig.Check(ok == 50, tag + ": 50 round trips");
            rig.Check(client.OutgoingSequence == 51 && server.IncomingSequence == 50 && server.Dropped == 0 && client.Dropped == 0, tag + ": sequences");
        }
    }

    // ------------------------------------------------------------------ big messages

    static bool Transfer(T6MsgDeltaTests.Rig rig, string tag, bool udp, int seed, double loss, bool reliable, byte[] payload, out int rounds, out T6Netchan sender, out T6Netchan receiver)
    {
        using var link = Link.Create(udp, seed, loss);
        sender = new T6Netchan();
        receiver = new T6Netchan();
        sender.Setup(T6NetSrc.Server, link.TB, link.AddrA, 99);
        receiver.Setup(T6NetSrc.Client1, link.TA, link.AddrB, 99);
        var msg = new T6NetMessage(0x10000 + 64);
        byte[]? received = null;
        rig.Check(sender.Transmit(payload, reliable), tag + ": Transmit");
        rounds = 0;
        while ((sender.UnsentFragments || (received == null && reliable)) && rounds < 20000 && Clock.ElapsedMilliseconds < BudgetMs)
        {
            ++rounds;
            while (Poll(link.TA, udp, msg))
                if (receiver.Process(msg))
                    received ??= msg.Payload.ToArray();
            while (Poll(link.TB, udp, msg))
                sender.Process(msg);
            if (sender.UnsentFragments)
                sender.TransmitNextFragment();
        }
        // the receiver may still hold datagrams of the last round
        while (Poll(link.TA, udp, msg))
            if (receiver.Process(msg))
                received ??= msg.Payload.ToArray();
        bool good = received != null && received.AsSpan().SequenceEqual(payload);
        rig.Check(good, tag + ": the reassembled message equals the sent one (rounds " + rounds + ")");
        if (reliable)
            rig.Check(!sender.UnsentFragments, tag + ": the reliable transmission finished");
        return good;
    }

    static void BigMessages(T6MsgDeltaTests.Rig rig, int seed)
    {
        var rng = new Random(seed);
        byte[] payload = RandomBytes(rng, 65536);
        foreach (bool udp in new[] { false, true })
        {
            string net = udp ? "udp" : "inproc";
            Transfer(rig, net + " 0% unreliable", udp, seed, 0, false, payload, out int r0, out var s0, out var c0);
            rig.Check(s0.FragmentsSent == 54 && r0 <= 60, net + " 0% unreliable sends 54 fragments once each, sent " + s0.FragmentsSent);
            Transfer(rig, net + " 0% reliable", udp, seed, 0, true, payload, out int r1, out var s1, out _);
            Transfer(rig, net + " 10% loss reliable", udp, seed, 10, true, payload, out int r2, out var s2, out var c2);
            rig.Check(s2.FragmentsSent >= 54, net + " 10% loss retransmits (" + s2.FragmentsSent + " fragments, " + c2.AcksSent + " acks, " + r2 + " rounds)");
            Console.WriteLine("net-chan:   " + net + " rounds 0%/unrel " + r0 + ", 0%/rel " + r1 + " (" + s1.FragmentsSent + " fragments), 10%/rel " + r2 + " (" + s2.FragmentsSent + " fragments)");
        }
        // 2 fragments exactly at the boundary and the smallest fragmented message
        foreach (int size in new[] { T6Netchan.FragmentSize, T6Netchan.FragmentSize + 1, 2 * T6Netchan.FragmentSize })
            Transfer(rig, "size " + size, false, seed, 0, true, RandomBytes(rng, size), out _, out _, out _);
        // too big / too many
        var chan = new T6Netchan();
        chan.Setup(T6NetSrc.Server, new Capture(), T6NetAddress.InProcess(1), 1);
        rig.Check(!chan.Transmit(new byte[T6Netchan.MaxTransmit + 1], true) && chan.Rejected == 1, "over 0x10000 bytes is refused");
    }

    static void HuffmanStep(T6MsgDeltaTests.Rig rig, int seed)
    {
        var rng = new Random(seed);
        var raw = new byte[60000];
        raw[0] = 1; raw[1] = 2; raw[2] = 3; raw[3] = 4;
        for (int i = 4; i < raw.Length; ++i)
            raw[i] = rng.Next(4) == 0 ? (byte)rng.Next(256) : (byte)0;
        var wire = new byte[raw.Length + 5];
        int packed = T6Netchan.PackMessage(raw, wire);
        rig.Check(packed > 0 && packed <= raw.Length + 1, "the test message packs: " + packed);
        // same compressor as T6SnapshotWire.Roundtrip
        var viaWire = new byte[T6SnapshotWire.MaxMessage + 8];
        var receivedWire = new byte[T6SnapshotWire.MaxMessage + 32];
        int packed2 = T6SnapshotWire.Roundtrip(raw, viaWire, receivedWire, out _);
        rig.Check(packed2 == packed && viaWire.AsSpan(0, packed).SequenceEqual(wire.AsSpan(0, packed)), "PackMessage = the Huffman pass of T6SnapshotWire.Roundtrip");

        foreach (double loss in new[] { 0.0, 10.0 })
        {
            if (!Transfer(rig, "huffman loss " + loss, false, seed, loss, true, wire.AsSpan(0, packed).ToArray(), out _, out _, out _))
                continue;
        }
        // end to end through one channel pair
        using var link = Link.Create(false, seed, 0);
        var s = new T6Netchan();
        var c = new T6Netchan();
        s.Setup(T6NetSrc.Server, link.TB, link.AddrA, 5);
        c.Setup(T6NetSrc.Client1, link.TA, link.AddrB, 5);
        var msg = new T6NetMessage(0x10000 + 64);
        s.Transmit(wire.AsSpan(0, packed), true);
        bool done = false;
        for (int round = 0; round < 500 && !done; ++round)
        {
            while (Poll(link.TA, false, msg))
                if (c.Process(msg))
                {
                    var back = new byte[raw.Length + 32];
                    int n = T6Netchan.UnpackMessage(msg.Payload, back);
                    rig.Check(n >= raw.Length && back.AsSpan(0, raw.Length).SequenceEqual(raw), "UnpackMessage returns the message");
                    done = true;
                }
            while (Poll(link.TB, false, msg))
                s.Process(msg);
            if (s.UnsentFragments)
                s.TransmitNextFragment();
        }
        rig.Check(done, "compressed message arrived (" + packed + " bytes, " + (packed + T6Netchan.FragmentSize - 1) / T6Netchan.FragmentSize + " fragments)");
    }

    // ------------------------------------------------------------------ order / duplicates

    static void OrderAndDuplicates(T6MsgDeltaTests.Rig rig, int seed)
    {
        var rng = new Random(seed);
        var cap = new Capture();
        var s = new T6Netchan();
        s.Setup(T6NetSrc.Server, cap, T6NetAddress.InProcess(1), 3);
        var bodies = new byte[5][];
        for (int i = 0; i < 5; ++i)
        {
            bodies[i] = RandomBytes(rng, 20 + i);
            s.Transmit(bodies[i], false);
        }
        var c = new T6Netchan();
        c.Setup(T6NetSrc.Client1, new Capture(), T6NetAddress.InProcess(0), 3);
        var msg = new T6NetMessage(70000);
        bool Feed(byte[] p)
        {
            p.CopyTo(msg.Data, 0);
            msg.CurSize = p.Length;
            return c.Process(msg);
        }
        rig.Check(Feed(cap.Sent[0]) && c.IncomingSequence == 1, "sequence 1 accepted");
        rig.Check(Feed(cap.Sent[2]) && c.IncomingSequence == 3 && c.Dropped == 1 && c.TotalDropped == 1, "sequence 3 accepted, one dropped counted");
        rig.Check(!Feed(cap.Sent[1]) && c.IncomingSequence == 3 && c.Stale == 1, "late sequence 2 rejected");
        rig.Check(!Feed(cap.Sent[2]) && c.Stale == 2, "duplicate sequence 3 rejected");
        rig.Check(Feed(cap.Sent[3]) && c.Dropped == 0 && msg.Payload.SequenceEqual(bodies[3]), "sequence 4 accepted, no gap");
        rig.Check(Feed(cap.Sent[4]) && c.IncomingSequence == 5, "sequence 5 accepted");

        // fragments of one unreliable message: 2, 0, 0 (duplicate), 1; then a late fragment after completion
        var cap2 = new Capture();
        var s2 = new T6Netchan();
        s2.Setup(T6NetSrc.Server, cap2, T6NetAddress.InProcess(1), 3);
        byte[] big = RandomBytes(rng, 3 * T6Netchan.FragmentSize - 100);
        s2.Transmit(big, false);
        while (s2.UnsentFragments)
            s2.TransmitNextFragment();
        rig.Check(cap2.Sent.Count == 3, "three fragments sent");
        var c2 = new T6Netchan();
        c2.Setup(T6NetSrc.Client1, new Capture(), T6NetAddress.InProcess(0), 3);
        bool Feed2(byte[] p)
        {
            p.CopyTo(msg.Data, 0);
            msg.CurSize = p.Length;
            return c2.Process(msg);
        }
        rig.Check(!Feed2(cap2.Sent[2]) && !Feed2(cap2.Sent[0]) && !Feed2(cap2.Sent[0]), "partial fragments do not complete");
        rig.Check(Feed2(cap2.Sent[1]) && msg.Payload.SequenceEqual(big) && c2.IncomingSequence == 1, "the last missing fragment completes the message exactly once");
        rig.Check(!Feed2(cap2.Sent[1]) && !Feed2(cap2.Sent[0]), "fragments of a completed unreliable message are dropped");
    }

    // ------------------------------------------------------------------ out of band

    static void OutOfBand(T6MsgDeltaTests.Rig rig, int seed)
    {
        foreach (bool udp in new[] { false, true })
        {
            string tag = udp ? "udp" : "inproc";
            using var link = Link.Create(udp, seed, 0);
            var msg = new T6NetMessage(70000);
            rig.Check(T6NetOob.Print(link.TA, link.AddrB, "getchallenge 12345 BO2"), tag + ": print sent");
            rig.Check(Poll(link.TB, udp, msg), tag + ": print received");
            var datagram = msg.Data.AsSpan(0, msg.CurSize);
            rig.Check(msg.CurSize == 4 + "getchallenge 12345 BO2".Length && T6NetOob.IsConnectionless(datagram), tag + ": marker and no NUL");
            rig.Check(T6NetOob.TryGetPayload(datagram, out var payload) && T6NetOob.ReadText(payload) == "getchallenge 12345 BO2", tag + ": text");
            byte[] bin = { 1, 2, 3, 0, 255, 254 };
            rig.Check(T6NetOob.Data(link.TB, link.AddrA, bin) && Poll(link.TA, udp, msg), tag + ": data round trip");
            rig.Check(T6NetOob.TryGetPayload(msg.Data.AsSpan(0, msg.CurSize), out payload) && payload.SequenceEqual(bin), tag + ": data payload");

            var chan = new T6Netchan();
            chan.Setup(T6NetSrc.Client1, link.TA, link.AddrB, 1);
            chan.Transmit(new byte[] { 9, 9, 9 }, false);
            rig.Check(Poll(link.TB, udp, msg) && !T6NetOob.IsConnectionless(msg.Data.AsSpan(0, msg.CurSize)), tag + ": a netchan packet is not connectionless");
            rig.Check(!T6NetOob.Print(link.TA, link.AddrB, new string('x', T6NetOob.MaxText)), tag + ": an oversized text is refused");
            rig.Check(!T6NetOob.IsConnectionless(new byte[] { 0xff, 0xff, 0xff }) && !T6NetOob.IsConnectionless(default), tag + ": short packets are not connectionless");
        }
    }

    // ------------------------------------------------------------------ fuzz

    static void Fuzz(T6MsgDeltaTests.Rig rig, int seed)
    {
        var rng = new Random(seed);
        // valid templates: small packets, fragments (reliable and not), acks
        var templates = new List<byte[]>();
        foreach (T6NetSrc src in new[] { T6NetSrc.Server, T6NetSrc.Client1 })
        {
            foreach (int size in new[] { 10, 1000, 3000, 65536 })
            {
                foreach (bool reliable in new[] { false, true })
                {
                    var cap = new Capture();
                    var tx = new T6Netchan();
                    tx.Setup(src, cap, T6NetAddress.InProcess(1), 42);
                    tx.Transmit(RandomBytes(rng, size), reliable);
                    for (int k = 0; k < 6 && tx.UnsentFragments; ++k)
                        tx.TransmitNextFragment();
                    templates.AddRange(cap.Sent);
                    // the acks of a receiver
                    if (size > T6Netchan.FragmentSize && cap.Sent.Count > 0)
                    {
                        var capRx = new Capture();
                        var rx = new T6Netchan();
                        rx.Setup(src == T6NetSrc.Server ? T6NetSrc.Client1 : T6NetSrc.Server, capRx, T6NetAddress.InProcess(0), 42);
                        var m = new T6NetMessage(70000);
                        cap.Sent[0].CopyTo(m.Data, 0);
                        m.CurSize = cap.Sent[0].Length;
                        rx.Process(m);
                        templates.AddRange(capRx.Sent);
                    }
                }
            }
        }
        rig.Check(templates.Count > 20, "fuzz templates built: " + templates.Count);

        T6Netchan[] chans = new T6Netchan[3];
        int totalFaults = 0, totalMalformed = 0, totalStale = 0;
        void Reset()
        {
            // the counters of the channels being replaced belong to the totals (they are reset by Setup / new)
            foreach (T6Netchan old in chans)
                if (old != null)
                {
                    totalFaults += old.InternalFaults;
                    totalMalformed += old.Malformed;
                    totalStale += old.Stale;
                }
            chans[0] = new T6Netchan();
            chans[0].Setup(T6NetSrc.Server, new Capture(), T6NetAddress.InProcess(1), 42);
            chans[1] = new T6Netchan();
            chans[1].Setup(T6NetSrc.Client1, new Capture(), T6NetAddress.InProcess(0), 42);
            chans[2] = new T6Netchan();
            chans[2].Setup(T6NetSrc.Server, new Capture(), T6NetAddress.InProcess(1), 42, new byte[2048], new byte[4096]);
        }
        Reset();
        var msg = new T6NetMessage(70000);
        int accepted = 0, thrown = 0, evals = 0, rewoundFragmented = 0, expectedMalformed = 0;
        for (int i = 0; i < 10000; ++i)
        {
            if (i % 997 == 0)
                Reset();
            byte[] p;
            int kind = rng.Next(4);
            switch (kind)
            {
                case 0:
                    p = RandomBytes(rng, rng.Next(0, 1600));
                    break;
                case 1:
                    p = RandomBytes(rng, rng.Next(0, 1600));
                    if (p.Length >= 4) { p[0] = p[1] = p[2] = p[3] = 0xff; }
                    break;
                default:
                    p = (byte[])templates[rng.Next(templates.Count)].Clone();
                    int flips = rng.Next(0, 5);
                    for (int f = 0; f < flips && p.Length > 0; ++f)
                        p[rng.Next(p.Length)] = (byte)rng.Next(256);
                    int cut = rng.Next(5);
                    if (cut == 0 && p.Length > 0)
                        p = p.AsSpan(0, rng.Next(p.Length)).ToArray();
                    else if (cut == 1)
                        p = [.. p, .. RandomBytes(rng, rng.Next(0, 64))];
                    // keep the sequence moving so packets are not all stale
                    if (p.Length >= 4 && rng.Next(2) == 0)
                    {
                        p[0] = (byte)rng.Next(256);
                        p[1] = (byte)rng.Next(4);
                        p[2] = 0;
                    }
                    break;
            }
            // Process checks the sequence (stale / duplicate) before it validates the fragment fields, as retail does, so a channel
            // whose incomingSequence ratcheted up on random accepted packets would only ever count them as stale. Half of the
            // packets therefore see a channel whose sequence state is rewound.
            bool rewind = rng.Next(2) == 0;
            foreach (T6Netchan chan in chans)
            {
                if (rewind)
                {
                    chan.IncomingSequence = 0;
                    chan.FragmentSequence = 0;
                    // A random packet with the fragment bit set, the ack bit clear and a non-zero sequence passes the stale check and must
                    // fail the field validation: the probability that a random fragmentSize equals 1232 is 2^-16.
                    if (p.Length >= 4 && (p[3] & 0x80) != 0)
                    {
                        ++rewoundFragmented;
                        if (kind == 0 && (p[3] & 0x20) == 0 && (BitConverter.ToUInt32(p, 0) & 0x1fffffffu) != 0)
                            ++expectedMalformed;
                    }
                }
                p.CopyTo(msg.Data, 0);
                msg.CurSize = p.Length;
                ++evals;
                try
                {
                    if (chan.Process(msg))
                        ++accepted;
                }
                catch (Exception e)
                {
                    ++thrown;
                    if (thrown <= 3)
                        Console.Error.WriteLine("fuzz: Process threw " + e);
                }
            }
        }
        int faults = totalFaults, malformed = totalMalformed, stale = totalStale;
        foreach (T6Netchan chan in chans)
        {
            faults += chan.InternalFaults;
            malformed += chan.Malformed;
            stale += chan.Stale;
        }
        rig.Check(thrown == 0, "no exception escaped Netchan_Process (" + thrown + ")");
        rig.Check(faults == 0, "no internal bounds fault was caught inside Process (" + faults + ")");
        // Derived, not tuned: every rewound random fragment (fragment bit, no ack bit, sequence != 0) reaches the field validation and
        // fails it unless fragmentSize happens to be 1232 (2^-16), so Malformed is at least that count (short packets and bad
        // templates add more).
        rig.Check(expectedMalformed > 100, "the generator produced rewound random fragments (" + expectedMalformed + ")");
        rig.Check(malformed >= expectedMalformed * 95 / 100, "malformed packets are counted: " + malformed + " >= 95% of " + expectedMalformed);
        Console.WriteLine("net-chan:   fuzz evaluations " + evals + ", accepted " + accepted + ", stale/duplicate " + stale + ", malformed " + malformed
            + ", rewound packets with the fragment bit " + rewoundFragmented + " (random non-ack with sequence: " + expectedMalformed + "), internal faults " + faults + ", thrown " + thrown);
    }
}
