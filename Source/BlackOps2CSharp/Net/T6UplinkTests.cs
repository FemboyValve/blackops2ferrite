using System.Buffers.Binary;
using System.Diagnostics;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail uplink (Net/T6Uplink.cs = CL_WritePacket + the stats upload, Server/SvClientMessage.cs =
// SV_ExecuteClientMessage and friends): no game install, no network.
//   BlackOps2CSharpTests net-uplink [--seed N]
// Sections: usercmd streams round trip bit-exact through CL_WritePacket -> SV_ExecuteClientMessage (no loss, isolated loss, bursts,
// reordering, duplicates, the 32 command cap); reliable client commands in order, once, under loss; the key (a wrong checksum feed or
// server command decodes garbage, as retail has no check); header / serverId / state rules; sv_floodprotect; the lost clientCommands drop;
// predicted origin / vehicle and the delta flag; the stats upload under loss; a fuzz of 10k malformed clc packets and 10k stats packets
// that must never throw; zero allocation per packet after warm-up. Capped at 60 seconds.
// ============================================================================

public static class T6UplinkTests
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    // ------------------------------------------------------------------ the server host of the tests

    sealed class Host : IT6SvClientMessageHost
    {
        public int Time = 100000, ServerIdValue = 0x35, Feed, Flood, LastParsed = 0xff, LastCmdTime;
        public bool Loopback, Record;
        public readonly string?[] Ring = new string?[128];
        public readonly List<byte[]> Executed = [];
        public readonly List<(string Line, bool Ok, bool Old)> Commands = [];
        public int Thinks, EnterWorlds, Resends, Acks, CommandCalls;
        public T6SvClientUplinkState? Cl;

        public int ServerTimeMs => Time;
        public int ServerId => ServerIdValue;
        public int ChecksumFeed => Feed;
        public int FloodProtect => Flood;
        public int LastParsedWeaponIndex => LastParsed;
        public bool IsLoopback(int slot) => Loopback;
        public string? ServerReliableCommand(int slot, int sequence) => Ring[sequence & 0x7f];
        public int LastUsercmdServerTime(int slot) => LastCmdTime;
        public void GetDefaultUsercmd(int slot, Span<byte> cmd) => cmd[..T6UsercmdWire.Size].Clear();
        public bool PlayerHasWeapon(int slot, uint weaponData) => true;
        public uint PlayerWeapon(int slot) => 0;
        public uint PlayerOffHandWeapon(int slot) => 0;

        public void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer)
        {
            ++CommandCalls;
            if (Record)
                Commands.Add((line, clientOk, fromOldServer));
        }

        public void ClientThink(int slot, T6UserCmd cmd)
        {
            LastCmdTime = cmd.ServerTime; // SV_ClientThink sets lastUsercmd
            ++Thinks;
            if (Record)
            {
                var b = new byte[T6UsercmdWire.Size];
                T6UsercmdWire.ToBytes(cmd, b);
                Executed.Add(b);
            }
        }

        public void ClientEnterWorld(int slot, T6UserCmd firstCmd)
        {
            ++EnterWorlds;
            if (Cl is not null)
                Cl.State = 5; // SV_ClientEnterWorld
        }

        public void ResendGameState(int slot) => ++Resends;
        public void MessageAcknowledged(int slot, int messageAcknowledge) => ++Acks;
    }

    sealed class Sink : IT6UplinkPredictionSink
    {
        public int Players, Vehicles;
        public bool Stale = true;
        public void SavePredictedPlayer(int serverTime) => ++Players;
        public bool VehicleArchiveIsStale(int serverTime) => Stale;
        public void SavePredictedVehicle() => ++Vehicles;
    }

    /// <summary>One client / server pair with the same secrets.</summary>
    sealed class Link
    {
        public readonly Host Host = new();
        public readonly T6SvClientMessage Exec;
        public readonly T6SvClientUplinkState Cl = new();
        public readonly T6UplinkClient Client = new();
        public readonly byte[] Wire = new byte[4096];
        int serverSeq;

        public Link(Random r)
        {
            Host.Feed = r.Next();
            Host.ServerIdValue = (r.Next(1, 16) << 4) | r.Next(1, 16);
            Host.Cl = Cl;
            Cl.State = 5;
            Exec = new T6SvClientMessage(Host);
            Client.ServerId = Host.ServerIdValue;
            Client.ChecksumFeed = Host.Feed;
            Client.ServerMessageSequence = r.Next(1000, 100000);
            PushServerCommand("cs 12 something");
        }

        public void PushServerCommand(string text)
        {
            ++serverSeq;
            Host.Ring[serverSeq & 0x7f] = text;
            Client.SetServerCommand(serverSeq, text);
            Client.ServerCommandSequence = serverSeq;
            Cl.ReliableSequence = serverSeq;
        }

        public int Write(int outSeq, int time) => Client.WritePacket(outSeq, time, Wire);

        public T6SvClientMessageResult Deliver(int length) => Exec.Execute(0, Cl, Wire.AsSpan(0, length));

        public T6SvClientMessageResult Send(int outSeq, int time) => Deliver(Write(outSeq, time));
    }

    // ------------------------------------------------------------------ command generator

    static T6UserCmd Gen(Random r, T6UserCmd prev, int time)
    {
        T6UserCmd c = prev.Copy();
        c.ServerTime = time;
        if (r.Next(100) < 70) c.AnglesPitch = r.Next(0x10000);
        if (r.Next(100) < 70) c.AnglesYaw = r.Next(0x10000);
        if (r.Next(100) < 50) c.Forwardmove = (sbyte)r.Next(-127, 128);
        if (r.Next(100) < 50) c.Rightmove = (sbyte)r.Next(-127, 128);
        if (r.Next(100) < 20)
        {
            // the conditional-member buttons are sticky: a member that is not on the wire keeps the decoder's previous value, so the sender's delta base
            // only matches when the member is zero until its button is set and never reverts (a property of the retail format, not of the codec)
            c.ButtonBits0 = ((uint)r.NextInt64() & ~(0x8000u | 0x20000000u)) | (prev.ButtonBits0 & (0x8000u | 0x20000000u));
            c.ButtonBits1 = ((uint)r.Next() & ~0x1000u) | (prev.ButtonBits1 & 0x1000u);
        }
        if (r.Next(100) < 10) c.WeaponData = (uint)r.Next(1 << 26);
        if (r.Next(100) < 8) c.OffHandWeapon = (uint)r.Next(1 << 26);
        // lastWeaponAltModeSwitch stays 0 in the random stream: retail's compact form (UserCommandCodec::Write compactEligible, MSG_WriteDeltaUsercmdKey 00674060)
        // does not compare or carry it, so a change next to an otherwise unchanged command is lost on the wire (checked in WireImage).
        if (r.Next(100) < 15) c.LastInput = r.Next(0x10000);
        if (r.Next(100) < 10)
        {
            c.DamageKickPitch = (short)r.Next(-32768, 32768);
            c.DamageKickRoll = (short)r.Next(-32768, 32768);
        }
        // forceSendAngles's identical (1-bit) form of MSG_WriteDeltaUsercmdKey carries nothing but the time: a changed lastInput / damage kick next to unchanged
        // angles and moves is lost by design (the reader copies `from`). The random stream therefore changes the yaw with them, and never uses yaw 0 (the default).
        if (c.AnglesYaw == 0) c.AnglesYaw = 1;
        if (c.LastInput != prev.LastInput || c.DamageKickPitch != prev.DamageKickPitch || c.DamageKickRoll != prev.DamageKickRoll)
            c.AnglesYaw = (c.AnglesYaw + 1 + r.Next(1000)) & 0xffff;
        if (r.Next(100) < 12)
        {
            // the conditional members (location / melee charge / airburst) are on the wire only when their button is set; the compact form
            // does not carry them, so a command that sets them also changes angles[2] (retail's own limit, see the header of T6MsgDelta.cs)
            if (r.Next(2) == 0) c.ButtonBits0 |= 0x8000;
            if (r.Next(2) == 0) c.ButtonBits0 |= 0x20000000;
            if (r.Next(2) == 0) c.ButtonBits1 |= 0x1000;
            c.AnglesRoll = (c.AnglesRoll + 1 + r.Next(100)) & 0xffff;
            if ((c.ButtonBits0 & 0x8000) != 0)
            {
                c.SelectedLocationX = (sbyte)r.Next(-128, 128);
                c.SelectedLocationY = (sbyte)r.Next(-128, 128);
                c.SelectedYaw = (byte)r.Next(256);
            }
            if ((c.ButtonBits0 & 0x20000000) != 0)
            {
                c.MeleeChargeEnt = r.Next(1024);
                c.MeleeChargeDist = r.Next(256);
            }
            if ((c.ButtonBits1 & 0x1000) != 0)
                c.AirburstMarkDistance = r.Next(0x10000);
        }
        // a member whose button was never set is zero (the decoder's default), not the T6UserCmd constructor's 0x3ff
        if ((c.ButtonBits0 & 0x8000) == 0) { c.SelectedLocationX = 0; c.SelectedLocationY = 0; c.SelectedYaw = 0; }
        if ((c.ButtonBits0 & 0x20000000) == 0) { c.MeleeChargeEnt = 0; c.MeleeChargeDist = 0; }
        if ((c.ButtonBits1 & 0x1000) == 0) c.AirburstMarkDistance = 0;
        return c;
    }

    static int NextTime(Random r, int t) => t + (r.Next(100) < 5 ? r.Next(256, 2000) : r.Next(1, 60));

    /// <summary>Equal on the wire: the conditional members count only when their button is set.</summary>
    static bool SameCmd(byte[] sent, byte[] got)
    {
        byte[] a = (byte[])sent.Clone(), b = (byte[])got.Clone();
        uint b0 = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(GL.usercmd_s.button_bits));
        uint b1 = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(GL.usercmd_s.button_bits + 4));
        foreach (byte[] x in new[] { a, b })
        {
            if ((b0 & 0x8000) == 0)
                x.AsSpan(GL.usercmd_s.selectedLocation, 3).Clear();
            if ((b0 & 0x20000000) == 0)
                x.AsSpan(GL.usercmd_s.meleeChargeEnt, 3).Clear();
            if ((b1 & 0x1000) == 0)
                x.AsSpan(GL.usercmd_s.airburstMarkDistance, 2).Clear();
        }
        return a.AsSpan().SequenceEqual(b);
    }

    /// <summary>A wire command field by field (for the first mismatch of a failing run).</summary>
    static string Describe(byte[] c)
    {
        ReadOnlySpan<byte> s = c;
        return "time " + BinaryPrimitives.ReadInt32LittleEndian(s) + " buttons " + BinaryPrimitives.ReadUInt32LittleEndian(s[GL.usercmd_s.button_bits..]).ToString("x8")
            + "/" + BinaryPrimitives.ReadUInt32LittleEndian(s[(GL.usercmd_s.button_bits + 4)..]).ToString("x8")
            + " angles " + BinaryPrimitives.ReadInt32LittleEndian(s[GL.usercmd_s.angles..]) + "," + BinaryPrimitives.ReadInt32LittleEndian(s[(GL.usercmd_s.angles + 4)..]) + "," + BinaryPrimitives.ReadInt32LittleEndian(s[(GL.usercmd_s.angles + 8)..])
            + " move " + (sbyte)s[GL.usercmd_s.forwardmove] + "," + (sbyte)s[GL.usercmd_s.rightmove]
            + " weapon " + BinaryPrimitives.ReadUInt32LittleEndian(s[GL.usercmd_s.weapon..]).ToString("x") + "/" + BinaryPrimitives.ReadUInt32LittleEndian(s[GL.usercmd_s.offHandWeapon..]).ToString("x")
            + "/" + BinaryPrimitives.ReadUInt32LittleEndian(s[GL.usercmd_s.lastWeaponAltModeSwitch..]).ToString("x")
            + " lastInput " + BinaryPrimitives.ReadUInt16LittleEndian(s[GL.usercmd_s.lastInput..]) + " kick " + BinaryPrimitives.ReadInt16LittleEndian(s[GL.usercmd_s.field18_0x38..]) + "," + BinaryPrimitives.ReadInt16LittleEndian(s[(GL.usercmd_s.field18_0x38 + 2)..])
            + " loc " + (sbyte)s[GL.usercmd_s.selectedLocation] + "," + (sbyte)s[GL.usercmd_s.selectedLocation + 1] + "," + s[GL.usercmd_s.selectedYaw]
            + " melee " + BinaryPrimitives.ReadUInt16LittleEndian(s[GL.usercmd_s.meleeChargeEnt..]) + "," + s[GL.usercmd_s.meleeChargeDist]
            + " airburst " + BinaryPrimitives.ReadInt16LittleEndian(s[GL.usercmd_s.airburstMarkDistance..]);
    }

    static int TimeOf(byte[] cmd) => BinaryPrimitives.ReadInt32LittleEndian(cmd);

    // ------------------------------------------------------------------ entry

    public static int Run(string[] args)
    {
        int seed = 20241203;
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--seed")
                seed = int.Parse(args[i + 1]);
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, int> Run)[]
        {
            ("wire image + hash", WireImage),
            ("usercmd streams", UsercmdStreams),
            ("reordering, duplicates, 32 cap", OrderAndCap),
            ("reliable client commands under loss", ReliableCommands),
            ("lost commands drop, dedupe, long string", ReliableEdges),
            ("sv_floodprotect", Flood),
            ("key", Key),
            ("header, serverId, state", HeaderRules),
            ("predicted origin, vehicle, delta flag", Prediction),
            ("stats upload", Stats),
            ("fuzz 10k clc + 10k stats", Fuzz),
            ("zero allocation", Allocations),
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
            Console.WriteLine("net-uplink: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED") + " (" + (Clock.ElapsedMilliseconds - t0) + " ms)");
        }
        rig.Check(Clock.ElapsedMilliseconds < 60_000, "the whole run must end within 60 s");
        Console.WriteLine("net-uplink: " + rig.Checks + " checks, " + rig.Failures + " failures, seed " + seed);
        return rig.Failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ sections

    static void WireImage(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed);
        rig.Check(T6ComHash.HashKey(null, 0x20) == 0 && T6ComHash.HashKey("", 0x20) == 0, "HashKey of nothing is 0");
        rig.Check(T6ComHash.HashKey("abc", 0x20) != T6ComHash.HashKey("abd", 0x20), "HashKey separates strings");
        rig.Check(T6ComHash.HashKey(new string('x', 100), 0x20) == T6ComHash.HashKey(new string('x', 32), 0x20), "HashKey stops at maxlen");
        // Com_HashKey("a", 0x20): h = 0x77 * 0x61 = 0x2e37; ((h >> 10) ^ h) >> 10 ^ h
        int h = 0x77 * 0x61;
        rig.Check(T6ComHash.HashKey("a", 0x20) == ((((h >> 10) ^ h) >> 10) ^ h), "HashKey of one character");
        var bytes = new byte[T6UsercmdWire.Size];
        T6UserCmd prev = new();
        for (int i = 0; i < 200; ++i)
        {
            T6UserCmd c = Gen(r, prev, i * 50);
            T6UsercmdWire.ToBytes(c, bytes);
            var back = new T6UserCmd();
            T6UsercmdWire.FromBytes(bytes, back);
            var again = new byte[T6UsercmdWire.Size];
            T6UsercmdWire.ToBytes(back, again);
            rig.Check(again.AsSpan().SequenceEqual(bytes), "T6UserCmd <-> wire image round trip " + i);
            prev = c;
        }
        var ps = new T6UsercmdDefaultInputs { Weapon = 0x1234, OffHandWeapon = 0x55, MeleeChargeEnt = 0x3ff, ViewAnglesYaw = 90f, OtherFlags = 4, EFlags = 8, Leanf = 1f };
        T6UsercmdWire.SetDefault(in ps, bytes);
        rig.Check(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(GL.usercmd_s.weapon)) == 0x1234, "default cmd weapon");
        rig.Check(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(GL.usercmd_s.angles + 4)) == (int)(90f * T6MsgMath.Angle16Scale), "default cmd yaw");
        rig.Check((BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(GL.usercmd_s.button_bits)) & 0x01800000) == 0x01800000, "default cmd stance + lean buttons");

        // negative check, a retail property: the compact form does not carry lastWeaponAltModeSwitch; the full form does
        for (int full = 0; full < 2; ++full)
        {
            var link = new Link(r);
            link.Host.Record = true;
            var c = new T6UserCmd { ServerTime = 3000, MeleeChargeEnt = 0, LastWeaponAltModeSwitch = 5 };
            if (full == 1) c.AnglesRoll = 7; // angles[2] differs from the default: not compact eligible
            link.Client.AddUserCmd(c);
            link.Send(1, 0);
            uint alt = link.Host.Executed.Count == 1 ? BinaryPrimitives.ReadUInt32LittleEndian(link.Host.Executed[0].AsSpan(GL.usercmd_s.lastWeaponAltModeSwitch)) : 99;
            rig.Check(alt == (full == 1 ? 5u : 0u), "lastWeaponAltModeSwitch: compact form loses it, full form carries it (full=" + full + ", got " + alt + ")");
        }

        // negative check: forceSendAngles' identical form writes one bit; lastInput / damage kick are not carried (the reader keeps `from`), unlike the compact form
        for (int force = 0; force < 2; ++force)
        {
            var link = new Link(r);
            link.Host.Record = true;
            link.Client.ForceSendAngles = force == 1;
            var c = new T6UserCmd { ServerTime = 3000, MeleeChargeEnt = 0, LastInput = 9, DamageKickPitch = 4 };
            link.Client.AddUserCmd(c);
            link.Send(1, 0);
            var g = link.Host.Executed;
            int li = g.Count == 1 ? BinaryPrimitives.ReadUInt16LittleEndian(g[0].AsSpan(GL.usercmd_s.lastInput)) : -1;
            rig.Check(li == (force == 1 ? 0 : 9), "forceSendAngles identical form drops lastInput, the compact form carries it (force=" + force + ", got " + li + ")");
        }
    }

    static void UsercmdStreams(T6MsgDeltaTests.Rig rig, int seed)
    {
        for (int mode = 0; mode < 4; ++mode)
        {
            var r = new Random(seed + mode * 101);
            var link = new Link(r) { };
            link.Host.Record = true;
            link.Client.ForceSendAngles = mode == 3;
            var sent = new List<byte[]>();
            T6UserCmd prev = new();
            int t = 1000, outSeq = 1;
            bool prevDropped = false;
            int ok = 0;
            var pattern = new System.Text.StringBuilder();
            for (int frame = 0; frame < 500; ++frame)
            {
                t = NextTime(r, t);
                T6UserCmd c = Gen(r, prev, t);
                prev = c;
                var b = new byte[T6UsercmdWire.Size];
                T6UsercmdWire.ToBytes(c, b);
                sent.Add(b);
                link.Client.AddUserCmd(c);
                int n = link.Write(outSeq++, frame * 20);
                rig.Check(n > 0, "packet written");
                bool drop = mode switch
                {
                    1 or 3 => frame < 499 && !prevDropped && r.Next(100) < 30, // isolated loss: cl_packetdup 2 recovers it; the LAST packet is never dropped (nothing after it would carry its command)
                    2 => r.Next(100) < 45,                      // bursts: some commands are lost for good
                    _ => false,
                };
                prevDropped = drop;
                pattern.Append(drop ? (char)46 : (char)68); // . lost, D delivered
                if (drop)
                    continue;
                var res = link.Deliver(n);
                if (res.Status == T6SvClientMessageStatus.Ok) ++ok;
                rig.Check(res.Status == T6SvClientMessageStatus.Ok, "mode " + mode + " frame " + frame + ": " + res.Status + " " + res.Detail);
            }
            var got = link.Host.Executed;
            bool increasing = true, exact = true;
            var byTime = new Dictionary<int, byte[]>();
            foreach (byte[] s in sent) byTime[TimeOf(s)] = s;
            for (int i = 0; i < got.Count; ++i)
            {
                if (i > 0 && TimeOf(got[i]) <= TimeOf(got[i - 1])) increasing = false;
                if (!byTime.TryGetValue(TimeOf(got[i]), out byte[]? s) || !SameCmd(s, got[i]))
                {
                    if (exact) Console.Error.WriteLine("net-uplink: mode " + mode + " first mismatch at executed #" + i + (s is null ? ": unknown time" : ": sent " + Describe(s) + " | got " + Describe(got[i])));
                    exact = false;
                }
            }
            rig.Check(increasing, "mode " + mode + ": commands run once, in order, none older than the last executed");
            rig.Check(exact, "mode " + mode + ": every executed command is bit-exact the sent one");
            if (mode != 2 && got.Count != sent.Count)
            {
                var have = new HashSet<int>(got.Select(TimeOf));
                for (int i = 0; i < sent.Count; ++i)
                    if (!have.Contains(TimeOf(sent[i])))
                        Console.Error.WriteLine("net-uplink: mode " + mode + " missing command #" + i + " serverTime " + TimeOf(sent[i]) + ", packets " + Math.Max(0, i - 3) + ".." + Math.Min(sent.Count - 1, i + 3)
                            + " = " + pattern.ToString(Math.Max(0, i - 3), Math.Min(sent.Count, i + 4) - Math.Max(0, i - 3)));
            }
            if (mode != 2)
                rig.Check(got.Count == sent.Count, "mode " + mode + ": every command arrived exactly once (" + got.Count + " of " + sent.Count + ")");
            else
                rig.Check(got.Count < sent.Count && got.Count > sent.Count / 2, "mode 2: bursts lose some commands, not most (" + got.Count + " of " + sent.Count + ")");
            rig.Check(link.Exec.InternalFaults == 0, "mode " + mode + ": no internal fault");
        }
    }

    static void OrderAndCap(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 7);
        var link = new Link(r);
        link.Host.Record = true;
        T6UserCmd prev = new();
        int t = 5000;
        var packets = new List<byte[]>();
        for (int i = 0; i < 6; ++i)
        {
            t = NextTime(r, t);
            prev = Gen(r, prev, t);
            link.Client.AddUserCmd(prev);
            int n = link.Write(i + 1, 0);
            packets.Add(link.Wire.AsSpan(0, n).ToArray());
        }
        // 4, 5, then 3 (older), then 4 again (duplicate)
        T6SvClientMessageResult R(int i) => link.Exec.Execute(0, link.Cl, packets[i]);
        var a = R(3);
        var b = R(4);
        int after = link.Host.Executed.Count;
        var c = R(2);
        var d = R(3);
        var e = R(4);
        rig.Check(a.UsercmdsExecuted >= 1 && b.UsercmdsExecuted == 1, "newer packets execute their new commands");
        rig.Check(c.UsercmdsExecuted == 0 && d.UsercmdsExecuted == 0 && e.UsercmdsExecuted == 0, "an older packet and duplicates execute nothing");
        rig.Check(link.Host.Executed.Count == after, "no command ran twice");
        rig.Check(link.Exec.UsercmdsStale > 0, "stale commands counted");

        // 40 commands without a packet: the packet carries the newest 32
        var link2 = new Link(new Random(seed + 8));
        link2.Host.Record = true;
        var all = new List<byte[]>();
        T6UserCmd p2 = new();
        for (int i = 0; i < 40; ++i)
        {
            t = NextTime(r, t);
            p2 = Gen(r, p2, t);
            link2.Client.AddUserCmd(p2);
            var bb = new byte[T6UsercmdWire.Size];
            T6UsercmdWire.ToBytes(p2, bb);
            all.Add(bb);
        }
        var res = link2.Send(1, 0);
        rig.Check(res.UsercmdsDecoded == 32 && link2.Host.Executed.Count == 32, "32 commands per packet (MAX_PACKET_USERCMDS)");
        bool tail = link2.Host.Executed.Count == 32;
        for (int i = 0; tail && i < 32; ++i)
            tail = SameCmd(all[8 + i], link2.Host.Executed[i]);
        rig.Check(tail, "the newest 32 commands arrive");
    }

    static void ReliableCommands(T6MsgDeltaTests.Rig rig, int seed)
    {
        for (int round = 0; round < 3; ++round)
        {
            var r = new Random(seed + 31 * round);
            var link = new Link(r);
            link.Host.Record = true;
            var sent = new List<string>();
            var acks = new Queue<(int Frame, int Ack)>();
            T6UserCmd prev = new();
            int t = 100, outSeq = 1;
            int lossPercent = round == 0 ? 0 : round == 1 ? 30 : 55;
            int overflow = 0;
            for (int frame = 0; frame < 1500; ++frame)
            {
                bool sending = frame < 400;
                if (sending && r.Next(100) < 30)
                {
                    string text = "say " + sent.Count + " " + new string('x', r.Next(0, 40));
                    if (link.Client.AddReliableCommand(text)) sent.Add(text); else ++overflow;
                }
                if (!sending && link.Client.ReliableAcknowledge == link.Client.ReliableSequence)
                    break;
                t = NextTime(r, t);
                prev = Gen(r, prev, t);
                link.Client.AddUserCmd(prev);
                int n = link.Write(outSeq++, frame * 20);
                if (n < 0)
                {
                    rig.Check(false, "round " + round + " frame " + frame + ": the packet overflowed");
                    continue;
                }
                if (r.Next(100) >= lossPercent)
                {
                    var res = link.Deliver(n);
                    rig.Check(!res.ShouldDrop, "round " + round + " frame " + frame + ": no drop " + res.Detail);
                    acks.Enqueue((frame + 3, link.Cl.LastClientCommand)); // the server's next messages carry the acknowledge
                }
                while (acks.Count > 0 && acks.Peek().Frame <= frame)
                {
                    var (_, ack) = acks.Dequeue();
                    if (r.Next(100) >= lossPercent && ack > link.Client.ReliableAcknowledge)
                        link.Client.ReliableAcknowledge = ack;
                }
            }
            var got = link.Host.Commands;
            bool same = got.Count == sent.Count;
            for (int i = 0; same && i < got.Count; ++i)
                same = got[i].Line == sent[i] && got[i].Ok && !got[i].Old;
            rig.Check(same, "round " + round + ": " + sent.Count + " client commands arrived once, in order (got " + got.Count + ")");
            rig.Check(link.Cl.LastClientCommand == sent.Count, "round " + round + ": lastClientCommand follows");
            rig.Check(link.Client.ReliableAcknowledge == link.Client.ReliableSequence, "round " + round + ": all acknowledged");
            rig.Check(link.Exec.Dropped == 0 && link.Exec.InternalFaults == 0, "round " + round + ": no drop, no fault");
        }
    }

    static void ReliableEdges(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 77);
        // a gap in the sequence: "lost clientCommands" drops the client
        var link = new Link(r);
        for (int i = 1; i <= 8; ++i) link.Client.AddReliableCommand("cmd " + i);
        link.Client.ReliableAcknowledge = 4; // as if the server had acknowledged 4 of them
        var res = link.Send(1, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Dropped && res.DropReason == T6SvDrop.LostReliableCommands, "a gap drops with EXE_LOSTRELIABLECOMMANDS: " + res.Status + " " + res.DropReason);

        // the same packet twice: once
        var l2 = new Link(r);
        l2.Host.Record = true;
        l2.Client.AddReliableCommand("one");
        l2.Client.AddReliableCommand("two");
        int n = l2.Write(1, 0);
        l2.Deliver(n);
        var dup = l2.Deliver(n);
        rig.Check(l2.Host.Commands.Count == 2 && dup.CommandsRun == 0 && l2.Exec.CommandsDuplicate == 2, "a repeated packet runs its commands once");

        // too long: an empty string goes out (MSG_WriteString), the sequence still advances; 0x92 reads as an apostrophe
        var l3 = new Link(r);
        l3.Host.Record = true;
        l3.Client.AddReliableCommand(new string('a', 1030));
        l3.Client.AddReliableCommand("it\u0092s");
        l3.Send(1, 0);
        rig.Check(l3.Host.Commands.Count == 2 && l3.Host.Commands[0].Line == "" && l3.Host.Commands[1].Line == "it's", "long string -> empty, 0x92 -> apostrophe");

        // 128 unacknowledged commands fill the ring
        var l4 = new Link(r);
        int accepted = 0;
        for (int i = 0; i < 200; ++i)
            if (l4.Client.AddReliableCommand("c")) ++accepted;
        rig.Check(accepted == 128, "the client command ring holds 128");

        // the dispatcher: the ucmds table first, the game's ClientCommand second, no diagnostics reachable
        var disp = new T6SvClientCommandDispatcher();
        var seen = new List<string>();
        disp.Register("userinfo", (slot, a) => seen.Add("ucmd:" + a[1]), allowFromOldServer: true);
        disp.Register("vdr", (slot, a) => seen.Add("vdr"), allowFromOldServer: false);
        disp.GameClientCommand = (slot, a) => seen.Add("game:" + a[0]);
        disp.Execute(0, "userinfo \"\\name\\x\"", true, false);
        disp.Execute(0, "vdr", true, true);
        disp.Execute(0, "give all", true, false);
        disp.Execute(0, "give all", false, false);
        disp.GameRunning = () => false;
        disp.Execute(0, "give all", true, false);
        rig.Check(string.Join("|", seen) == "ucmd:\\name\\x|game:give", "dispatcher order: " + string.Join("|", seen));
        string[] tok = T6SvClientCommandDispatcher.Tokenize("a  \"b c\" d // e\n");
        rig.Check(tok.Length == 3 && tok[1] == "b c" && tok[2] == "d", "tokenizer quotes and comments");
    }

    static void Flood(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 5);
        var link = new Link(r);
        link.Host.Record = true;
        link.Host.Flood = 3;
        link.Host.Time = 1000;
        string[] lines = ["a", "b", "c", "d", "e", "team 1", "score", "mr 3", "f"];
        foreach (string l in lines) link.Client.AddReliableCommand(l);
        link.Send(1, 0);
        var c = link.Host.Commands;
        // sv_floodprotect 3: three commands per 800 ms; the rest is ignored (the sequence advances); team / score / mr are exempt
        string verdict = string.Join(",", c.Select(x => x.Line + (x.Ok ? "+" : "-")));
        rig.Check(verdict == "a+,b+,c+,d-,e-,team 1+,score+,mr 3+,f-", "flood verdicts: " + verdict);
        rig.Check(link.Cl.LastClientCommand == lines.Length, "ignored commands still advance the sequence");

        // the window reopens 800 ms after the last command
        link.Host.Time = 1000 + 5000;
        link.Client.ReliableAcknowledge = link.Cl.LastClientCommand;
        link.Client.AddReliableCommand("g");
        link.Send(2, 0);
        rig.Check(c[^1].Line == "g" && c[^1].Ok, "after the window the command runs");

        // loopback and flood off are never limited
        var l2 = new Link(r);
        l2.Host.Record = true;
        l2.Host.Flood = 1;
        l2.Host.Loopback = true;
        for (int i = 0; i < 10; ++i) l2.Client.AddReliableCommand("x" + i);
        l2.Send(1, 0);
        rig.Check(l2.Host.Commands.All(x => x.Ok), "a loopback client is not flood limited");
    }

    static void Key(T6MsgDeltaTests.Rig rig, int seed)
    {
        // the right key: bit exact (covered above); a wrong feed, a wrong server command text or a wrong message sequence: garbage, no throw
        int trials = 200, garbled = 0, exactOk = 0;
        for (int variant = 0; variant < 4; ++variant)
        {
            garbled = 0;
            exactOk = 0;
            for (int trial = 0; trial < trials; ++trial)
            {
                var r = new Random(seed + variant * 7919 + trial);
                var link = new Link(r);
                link.Host.Record = true;
                T6UserCmd prev = new();
                int t = 2000;
                var sent = new List<byte[]>();
                for (int i = 0; i < 4; ++i)
                {
                    t = NextTime(r, t);
                    prev = Gen(r, prev, t);
                    var b = new byte[T6UsercmdWire.Size];
                    T6UsercmdWire.ToBytes(prev, b);
                    sent.Add(b);
                    link.Client.AddUserCmd(prev);
                }
                switch (variant)
                {
                    case 1: link.Client.ChecksumFeed ^= r.Next(1, 0x10000); break;
                    case 2: link.Client.SetServerCommand(link.Client.ServerCommandSequence, "tampered " + r.Next()); break;
                    case 3: link.Client.ServerMessageSequence ^= r.Next(1, 0x10000); break; // the server reads the real one from the header: the header is the client's, so this one still matches
                }
                var res = link.Send(1, 0);
                bool same = link.Host.Executed.Count == sent.Count;
                for (int i = 0; same && i < sent.Count; ++i)
                    same = SameCmd(sent[i], link.Host.Executed[i]);
                if (same) ++exactOk; else ++garbled;
                rig.Check(!res.ShouldDrop || res.Status == T6SvClientMessageStatus.Malformed, "wrong key: no retail drop");
                rig.Check(link.Exec.InternalFaults == 0, "wrong key: no internal fault");
            }
            if (variant == 0 || variant == 3)
                rig.Check(exactOk == trials, "variant " + variant + ": the matching key decodes exactly (" + exactOk + "/" + trials + ")");
            else
                rig.Check(garbled >= trials * 95 / 100, "variant " + variant + ": a wrong key garbles the commands, as retail (" + garbled + "/" + trials + ")");
        }
    }

    static void HeaderRules(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 11);
        var link = new Link(r);
        link.Host.Record = true;
        T6UserCmd cmd = Gen(r, new T6UserCmd(), 7000);

        // too short
        var res = link.Exec.Execute(0, link.Cl, new byte[5]);
        rig.Check(res.Status == T6SvClientMessageStatus.Malformed && res.ShouldDrop, "short header is malformed");
        // negative messageAcknowledge: ignored
        link.Client.ServerMessageSequence = -5;
        link.Client.AddUserCmd(cmd);
        res = link.Send(1, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Ignored && res.Ignore == T6SvClientMessageIgnore.InvalidMessageAcknowledge, "negative messageAcknowledge ignored");
        link.Client.ServerMessageSequence = 100;
        // reliableAcknowledge out of range: reset to the sequence, ignored
        link.Cl.ReliableSequence = 1000;
        link.Client.ServerCommandSequence = 5;
        res = link.Send(2, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Ignored && res.Ignore == T6SvClientMessageIgnore.ReliableAcknowledgeOutOfRange && link.Cl.ReliableAcknowledge == 1000, "reliableAcknowledge out of range reset");
        link.Cl.ReliableSequence = link.Client.ServerCommandSequence;
        // a free slot (state 1): nothing runs
        link.Cl.State = 1;
        res = link.Send(3, 0);
        rig.Check(res.Ignore == T6SvClientMessageIgnore.ClientFree && link.Host.Thinks == 0, "a free slot runs nothing");

        // state 4: SV_ClientEnterWorld with the first command, then the commands run
        var l2 = new Link(r);
        l2.Host.Record = true;
        l2.Cl.State = 4;
        l2.Client.AddUserCmd(cmd);
        T6UserCmd c2 = Gen(r, cmd, 7100);
        l2.Client.AddUserCmd(c2);
        res = l2.Send(1, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Ok && l2.Host.EnterWorlds == 1 && l2.Cl.State == 5 && l2.Host.Thinks == 2, "state 4: enter world, then think");

        // a client not active (state 2): decoded and acknowledged, not run; deltaMessage -1
        var l3 = new Link(r);
        l3.Cl.State = 2;
        l3.Client.AddUserCmd(cmd);
        res = l3.Send(1, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Ok && l3.Host.Thinks == 0 && l3.Cl.DeltaMessage == -1 && l3.Host.Acks == 1, "an inactive client's moves are not run");

        // serverId of another map instance: commands run as an old server's (no game command), the moves do not; the gamestate is resent
        var l4 = new Link(r);
        l4.Host.Record = true;
        l4.Client.ServerId = (l4.Host.ServerIdValue ^ 0x10) & 0xff;
        l4.Cl.GamestateMessageNum = 1;
        l4.Client.AddReliableCommand("say hi");
        l4.Client.AddUserCmd(cmd);
        res = l4.Send(1, 0);
        rig.Check(res.Ignore == T6SvClientMessageIgnore.OldServer && l4.Host.Thinks == 0 && l4.Host.Commands.Count == 1 && !l4.Host.Commands[0].Ok && l4.Host.Commands[0].Old && l4.Host.Resends == 1,
            "old serverId: commands only, gamestate resent");
        // the same map instance after a restart (the low nibble): nothing runs
        var l5 = new Link(r);
        l5.Host.Record = true;
        l5.Client.ServerId = (l5.Host.ServerIdValue ^ 0x01) & 0xff;
        l5.Client.AddReliableCommand("say hi");
        l5.Client.AddUserCmd(cmd);
        res = l5.Send(1, 0);
        rig.Check(res.Ignore == T6SvClientMessageIgnore.ServerIdRestart && l5.Host.Thinks == 0 && l5.Host.Commands.Count == 0, "restarted serverId: nothing runs");

        // too many unacknowledged server commands: the move is ignored
        var l6 = new Link(r);
        for (int i = 0; i < 130; ++i) l6.PushServerCommand("cs " + i);
        l6.Client.ServerCommandSequence = 1; // acknowledged long ago
        l6.Client.AddUserCmd(cmd);
        res = l6.Send(1, 0);
        rig.Check(res.Status == T6SvClientMessageStatus.Ignored && l6.Host.Thinks == 0, "a client 128 server commands behind runs no move");
    }

    static void Prediction(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 13);
        var link = new Link(r);
        var sink = new Sink();
        link.Client.Prediction = sink;
        link.Client.CgameOriginX = 12.5f;
        link.Client.CgameOriginY = -300.25f;
        link.Client.CgameOriginZ = 64f;
        link.Client.PredictedDataServerTime = 123456;
        link.Client.AddUserCmd(Gen(r, new T6UserCmd(), 9000));
        var res = link.Send(1, 0);
        T6SvClientUplinkState cl = link.Cl;
        rig.Check(res.Status == T6SvClientMessageStatus.Ok && cl.PredictedOriginX == 12.5f && cl.PredictedOriginY == -300.25f && cl.PredictedOriginZ == 64f && cl.PredictedOriginServerTime == 123456,
            "predicted origin + server time reach client_t");
        rig.Check(!cl.PredictedVehicle.FullPhysics && sink.Players == 1 && sink.Vehicles == 1, "no vehicle; the archive hooks ran");
        rig.Check(cl.DeltaMessage == -1, "no valid snapshot: clc_moveNoDelta (deltaMessage -1)");

        var v = link.Client.Vehicle;
        v.Entity = 5;
        v.OriginX = 1; v.OriginY = 2; v.OriginZ = 3;
        v.FullPhysics = true;
        v.AnglesX = 4; v.AnglesY = 5; v.AnglesZ = 6; v.VelocityX = 7; v.VelocityY = 8; v.VelocityZ = 9; v.AngVelocityX = 10; v.AngVelocityY = 11; v.AngVelocityZ = 12;
        link.Client.SnapshotValid = true;
        link.Client.SnapshotMessageNum = link.Client.ServerMessageSequence;
        link.Client.AddUserCmd(Gen(r, new T6UserCmd(), 9050));
        res = link.Send(2, 0);
        T6SvPredictedVehicle pv = cl.PredictedVehicle;
        bool same = pv.FullPhysics && pv.OriginX == 1 && pv.OriginY == 2 && pv.OriginZ == 3 && pv.AnglesX == 4 && pv.AnglesY == 5 && pv.AnglesZ == 6
            && pv.TVelX == 7 && pv.TVelY == 8 && pv.TVelZ == 9 && pv.AVelX == 10 && pv.AVelY == 11 && pv.AVelZ == 12 && pv.ServerTime == 123456;
        rig.Check(res.Status == T6SvClientMessageStatus.Ok && same, "predicted vehicle round trips");
        rig.Check(cl.DeltaMessage == cl.MessageAcknowledge, "a valid snapshot of the acknowledged message: clc_move delta (deltaMessage = messageAcknowledge)");

        v.Entity = 0x3ff;
        link.Client.AddUserCmd(Gen(r, new T6UserCmd(), 9100));
        link.Send(3, 0);
        rig.Check(!cl.PredictedVehicle.FullPhysics && cl.PredictedVehicle.OriginX == 0 && cl.PredictedVehicle.ServerTime == 0, "leaving the vehicle clears the predicted vehicle");
    }

    static void Stats(T6MsgDeltaTests.Rig rig, int seed)
    {
        for (int round = 0; round < 3; ++round)
        {
            var r = new Random(seed + 99 + round);
            int count = round == 2 ? 31 : 30; // retail answers with a 32-bit mask: a count past 31 cannot complete
            int lossPercent = round == 0 ? 0 : 35;
            var buf = new byte[T6StatsUplinkClient.BufferSize];
            r.NextBytes(buf);
            var cli = new T6StatsUplinkClient();
            var st = new T6SvStatsState();
            int completes = 0;
            Action<byte[], int> done = (assembled, packets) => ++completes;
            cli.Begin(buf, count);
            var payload = new byte[16 + T6StatsUplinkClient.PacketSize];
            int t = 1000;
            string? lastResponse = null;
            for (int iter = 0; iter < 5000 && !cli.Done; ++iter)
            {
                t += 25;
                int n = cli.BuildPacket(t, 777, payload);
                if (n == 0)
                    continue;
                rig.Check(payload.AsSpan(0, 6).SequenceEqual("stats\0"u8), "stats command word");
                if (r.Next(100) < lossPercent)
                    continue;
                ReadOnlySpan<byte> body = payload.AsSpan(6, n - 6);
                rig.Check(T6SvStats.TryPeekQPort(body, out int qport) && qport == 777, "stats qport");
                var res = T6SvStats.Receive(st, body, t, done);
                if (res.Response is null)
                    continue;
                lastResponse = res.Response;
                // a lost final answer would strand the client (retail never repeats it): deliver that one
                if (res.Complete || r.Next(100) >= lossPercent)
                    cli.OnStatResponse(res.Response.AsSpan("statresponse ".Length));
            }
            rig.Check(cli.Done && completes == 1, "round " + round + ": the upload completes once (done " + cli.Done + ", completes " + completes + ")");
            rig.Check(lastResponse == "statresponse 0", "round " + round + ": the last answer is 0: " + lastResponse);
            rig.Check(st.Stats.AsSpan(0, count * T6StatsUplinkClient.PacketSize).SequenceEqual(buf.AsSpan(0, count * T6StatsUplinkClient.PacketSize)), "round " + round + ": the buffer arrives bit-exact");
            if (round == 0)
                rig.Check(cli.PacketsSent == count, "lossless: each packet sent once (" + cli.PacketsSent + ")");
            else
                rig.Check(cli.PacketsSent >= count, "lossy: packets resent");
            // pacing: nothing before 100 ms have passed
            var c2 = new T6StatsUplinkClient();
            c2.Begin(buf, count);
            int a = c2.BuildPacket(5000, 1, payload), b = c2.BuildPacket(5050, 1, payload), c = c2.BuildPacket(5100, 1, payload);
            rig.Check(a > 0 && b == 0 && c > 0, "stats packets are 100 ms apart");
        }
        // rejects
        var s = new T6SvStatsState();
        var body0 = new byte[4 + T6StatsUplinkClient.PacketSize];
        body0[2] = 0x29; body0[3] = 30;
        rig.Check(T6SvStats.Receive(s, body0, 0, null).Rejected is not null, "packet 0x29 rejected");
        body0[2] = 3; body0[3] = 0;
        rig.Check(T6SvStats.Receive(s, body0, 0, null).Rejected is not null, "count 0 = nothing to receive");
        body0[3] = 255;
        rig.Check(!T6SvStats.HaveAll(0, 255) && T6SvStats.HaveAll(ulong.MaxValue, 64) && !T6SvStats.HaveAll(ulong.MaxValue, 65), "HaveAll past 64 packets");
        body0[3] = 30;
        rig.Check(T6SvStats.Receive(s, body0.AsSpan(0, 100), 0, null).Rejected is not null && s.PacketsReceived == 0, "a short packet changes nothing");
    }

    // ------------------------------------------------------------------ fuzz

    static void Fuzz(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 4242);
        // seeds: valid packets of every shape
        var seedsPackets = new List<byte[]>();
        {
            var link = new Link(r);
            var sink = new Sink();
            link.Client.Prediction = sink;
            T6UserCmd prev = new();
            int t = 3000;
            for (int i = 0; i < 64; ++i)
            {
                if (i % 3 == 0) link.Client.AddReliableCommand("say " + i);
                int moves = r.Next(0, 4);
                for (int m = 0; m < moves; ++m)
                {
                    t = NextTime(r, t);
                    prev = Gen(r, prev, t);
                    link.Client.AddUserCmd(prev);
                }
                link.Client.Vehicle.Entity = i % 5 == 0 ? 7 : 0x3ff;
                link.Client.Vehicle.FullPhysics = i % 10 == 0;
                int n = link.Write(i + 1, 0);
                seedsPackets.Add(link.Wire.AsSpan(0, n).ToArray());
            }
            seedHost = link.Host.ServerIdValue;
            seedFeed = link.Host.Feed;
        }
        var host = new Host { Feed = seedFeed, ServerIdValue = seedHost, Flood = 2 };
        for (int i = 0; i < 128; ++i) host.Ring[i] = "cs 12 something";
        var exec = new T6SvClientMessage(host);
        var cl = new T6SvClientUplinkState { State = 5 };
        host.Cl = cl;
        int total = 10_000;
        var seen = new Dictionary<T6SvClientMessageStatus, int>();
        var drops = new Dictionary<string, int>();
        var wire = new byte[8192];
        for (int i = 0; i < total; ++i)
        {
            int len;
            switch (r.Next(6))
            {
                case 0: // pure random bytes
                    len = r.Next(0, 400);
                    r.NextBytes(wire.AsSpan(0, len));
                    break;
                case 1: // random body behind a plausible header, stored or Huffman marker
                    len = r.Next(9, 300);
                    r.NextBytes(wire.AsSpan(0, len));
                    PlausibleHeader(r, wire, host);
                    wire[9] = (byte)(r.Next(10) < 4 ? 0 : r.Next(10) < 8 ? 1 : r.Next(256));
                    break;
                case 2: // a valid packet with bit flips
                {
                    byte[] p = seedsPackets[r.Next(seedsPackets.Count)];
                    len = p.Length;
                    p.CopyTo(wire, 0);
                    int flips = r.Next(1, 6);
                    for (int f = 0; f < flips; ++f)
                        wire[r.Next(len)] ^= (byte)(1 << r.Next(8));
                    break;
                }
                case 3: // truncated
                {
                    byte[] p = seedsPackets[r.Next(seedsPackets.Count)];
                    len = r.Next(0, p.Length + 1);
                    p.AsSpan(0, len).CopyTo(wire);
                    break;
                }
                case 4: // valid packet, hostile header values
                {
                    byte[] p = seedsPackets[r.Next(seedsPackets.Count)];
                    len = p.Length;
                    p.CopyTo(wire, 0);
                    int[] hostile = [int.MinValue, int.MaxValue, -1, 0, 1, 0x7f, 0x80, 0x10000];
                    if (len >= 9)
                    {
                        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(1), hostile[r.Next(hostile.Length)]);
                        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(5), hostile[r.Next(hostile.Length)]);
                    }
                    break;
                }
                default: // valid packet with garbage appended
                {
                    byte[] p = seedsPackets[r.Next(seedsPackets.Count)];
                    len = p.Length;
                    p.CopyTo(wire, 0);
                    int extra = r.Next(1, 200);
                    r.NextBytes(wire.AsSpan(len, extra));
                    len += extra;
                    break;
                }
            }
            // a random client state per packet
            int roll = r.Next(10);
            cl.State = roll < 7 ? 5 : roll < 9 ? 4 : r.Next(0, 7);
            if (r.Next(4) == 0) { cl.ReliableSequence = r.Next(0, 300); cl.LastClientCommand = r.Next(0, 5); }
            host.Time += 10;
            T6SvClientMessageResult res = default;
            bool threw = false;
            try
            {
                res = exec.Execute(i & 7, cl, wire.AsSpan(0, len));
            }
            catch
            {
                threw = true;
            }
            rig.Check(!threw, "packet " + i + " threw");
            seen[res.Status] = seen.GetValueOrDefault(res.Status) + 1;
            if (res.DropReason is not null)
                drops[res.DropReason] = drops.GetValueOrDefault(res.DropReason) + 1;
            rig.Check(res.Status is T6SvClientMessageStatus.Ok or T6SvClientMessageStatus.Ignored || res.ShouldDrop, "a failed packet carries a drop reason");
            if (res.ShouldDrop)
            {
                cl.LastClientCommand = 0; // the host dropped and reused the slot
                cl.State = 5;
            }
        }
        rig.Check(exec.Packets == total, "all packets counted");
        rig.Check(exec.Ok + exec.Ignored + exec.Malformed + exec.Dropped == total, "every packet has a status");
        rig.Check(exec.InternalFaults == 0, "no internal fault in the parser: " + exec.LastFault);
        Console.WriteLine("net-uplink: fuzz clc: " + string.Join(", ", seen.Select(kv => kv.Key + " " + kv.Value))
            + "; drops " + string.Join(", ", drops.Select(kv => kv.Key + " " + kv.Value)) + "; commands run " + exec.CommandsRun + ", usercmds executed " + exec.UsercmdsExecuted);
        rig.Check(seen.GetValueOrDefault(T6SvClientMessageStatus.Malformed) + seen.GetValueOrDefault(T6SvClientMessageStatus.Dropped) > 0, "the fuzz reached the malformed paths");

        // stats packets
        var s = new T6SvStatsState();
        var body = new byte[16 + T6StatsUplinkClient.PacketSize];
        for (int i = 0; i < total; ++i)
        {
            int len = r.Next(0, body.Length);
            r.NextBytes(body.AsSpan(0, len));
            if (r.Next(3) != 0 && len >= 4)
            {
                body[2] = (byte)r.Next(0, 0x2c);
                body[3] = (byte)r.Next(0, 0x2c);
            }
            if (r.Next(500) == 0) { s.PacketsReceived = 0; }
            try
            {
                T6SvStats.Receive(s, body.AsSpan(0, len), i, null);
                T6SvStats.TryPeekQPort(body.AsSpan(0, len), out _);
            }
            catch (Exception e)
            {
                rig.Check(false, "stats packet " + i + " threw " + e);
                break;
            }
        }
        rig.Check(true, "stats fuzz done");
    }

    static int seedHost, seedFeed;

    static void PlausibleHeader(Random r, byte[] wire, Host host)
    {
        wire[0] = r.Next(10) < 7 ? (byte)host.ServerIdValue : (byte)r.Next(256);
        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(1), r.Next(10) < 8 ? r.Next(0, 1000) : r.Next());
        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(5), r.Next(10) < 8 ? r.Next(0, 5) : r.Next());
    }

    // ------------------------------------------------------------------ allocation

    static void Allocations(T6MsgDeltaTests.Rig rig, int seed)
    {
        var r = new Random(seed + 3);
        var link = new Link(r);
        link.Host.Record = false;
        T6UserCmd cmd = new() { ServerTime = 1000 };
        cmd.WeaponData = 0x123;
        int outSeq = 1;
        void Step(int i)
        {
            cmd.ServerTime += 25;
            cmd.AnglesYaw = (cmd.AnglesYaw + 137 + i) & 0xffff;
            cmd.AnglesPitch = (cmd.AnglesPitch + 31) & 0xffff;
            cmd.Forwardmove = (sbyte)((i % 255) - 127);
            cmd.ButtonBits0 = (uint)(i & 0xff) << 8;
            if ((i & 15) == 0) cmd.WeaponData = (uint)(0x100 + (i & 0xff));
            link.Client.AddUserCmd(cmd);
            link.Client.CgameOriginX = i;
            int n = link.Write(outSeq++, i * 20);
            var res = link.Deliver(n);
            if (res.Status != T6SvClientMessageStatus.Ok)
                throw new InvalidOperationException("packet " + i + ": " + res.Status + " " + res.Detail);
        }
        for (int i = 0; i < 400; ++i)
            Step(i); // warm-up: JIT, tables
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 400; i < 2400; ++i)
            Step(i);
        long used = System.GC.GetAllocatedBytesForCurrentThread() - before;
        rig.Check(used == 0, "zero allocation per packet after warm-up (CL_WritePacket + SV_ExecuteClientMessage): " + used + " bytes in 2000 packets");
        rig.Check(link.Host.Thinks >= 2000, "the packets ran their commands");

        // informational: a packet with one client command allocates its string only
        link.Client.AddReliableCommand("say hello");
        before = System.GC.GetAllocatedBytesForCurrentThread();
        Step(2500);
        long cmdBytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine("net-uplink: allocation of a packet with one client command: " + cmdBytes + " bytes (the command line string)");
    }
}
