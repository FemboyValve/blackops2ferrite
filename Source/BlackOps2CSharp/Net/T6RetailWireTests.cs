using System.Buffers.Binary;
using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the RETAIL in-game wire, client side (task G7: T6RetailGamestate.cs, T6RetailSnapshot.cs, T6RetailServerMessage.cs;
// design note Docs/RetailInGameWire.md). No game install, no network:
//   BlackOps2CSharpTests net-wire-retail [--seed N]
// Steps:
//   text+crc       MessageTextCodec rules (0x92, '%', capacity), CRC-32 / StringTable_Checksum chaining, atoi
//   netfields      the netfield tables the decoders use (counts, sizes, offsets inside their structs, bit-field rows), the Huffman code book
//   configstrings  SV_WriteConfigStrings (test mirror) -> CL_ParseConfigStrings_Internal: runs of empties, table runs, jumps, literals
//   gamestate      SV_SendClientGameState (test mirror) -> CL_ParseGamestate: checksums + xuid xor, CCS validation drops, baselines,
//                  DynEnt / Destructible / Rope / Glass / gametype settings, trailer, serverId
//   snapshot       SV_WriteSnapshotToClient (test mirror over the T6MsgDelta writers) -> CL_ParseSnapshot: BASELINE snapshot, deltas
//                  (changes, removals, new entities / clients / actors), full snapshot from cls.noDeltaSnapshot, skipped frames,
//                  every retail discard reason, glass, performance data
//   message        CL_PacketEvent / CL_ParseServerMessage: header long, Huffman body, commands in order and once, gamestate, snapshot,
//                  illegible messages restore the sequences, stale acknowledge, the uplink fed from the wire
//   uplink         CL_WritePacket (T6UplinkClient) with the wire's values, decoded by a reference SV_ExecuteClientMessage reader: header,
//                  reliable client commands, clc_move / clc_moveNoDelta, the usercmd key, EOF; the client-command allowlist under the gate
//   gate off       CreateIfEnabled is null with the gate off; the Ferrite wire's bytes do not depend on the gate
//   corpus         TODO(R0): Tests/Wire/retail_capture_*.bin replay (skipped while the corpus does not exist)
// The writers here are mirrors of the recomp's listen-server encoders: round trips prove the reader agrees with them, not with a retail
// dedicated server; the corpus step is where byte-exact retail acceptance will live.
// ============================================================================

public static class T6RetailWireTests
{
    static bool Same(in T6NetField f, ReadOnlySpan<byte> decoded, ReadOnlySpan<byte> expected) =>
        decoded.Slice(f.Offset, f.Size).SequenceEqual(expected.Slice(f.Offset, f.Size))
        || T6MsgDelta.ValuesAreEqual(f.Bits, f.Size, decoded[f.Offset..], expected[f.Offset..]);

    /// <summary>Actual vs expected of the first differing record (record structs print every member), or the count mismatch.</summary>
    static string FirstRecordDifference<T>(IReadOnlyList<T> actual, IReadOnlyList<T> expected)
    {
        for (int i = 0; i < Math.Min(actual.Count, expected.Count); ++i)
            if (!EqualityComparer<T>.Default.Equals(actual[i], expected[i]))
                return $"record {i}: read {actual[i]}, sent {expected[i]}";
        return actual.Count == expected.Count ? "no record differs" : $"read {actual.Count} records, sent {expected.Count}";
    }

    static T6Msg Reader(T6Msg written)
    {
        var r = new T6Msg();
        r.InitReadOnly(written.Data, written.CurSize);
        return r;
    }

    // ------------------------------------------------------------------ text + crc

    static void TextAndCrc(T6MsgDeltaTests.Rig r, Random rng)
    {
        var m = new T6Msg(new byte[256]);
        T6RetailText.Write(m, "a\u0092b");
        T6RetailText.Write(m, "50%");
        T6RetailText.Write(m, new string('x', 40));
        T6RetailText.Write(m, new string('y', 1024));                 // >= capacity: goes out empty
        T6Msg rd = Reader(m);
        r.Check(T6RetailText.Read(rd, 1024) == "a'b", "text: 0x92 is written as '");
        r.Check(T6RetailText.Read(rd, 1024, replacePercent: true) == "50.", "text: a big string reads % as .");
        r.Check(T6RetailText.Read(rd, 0x20) == new string('x', 31), "text: a read keeps capacity - 1 characters and consumes the rest");
        r.Check(T6RetailText.Read(rd, 1024) == "" && rd.ReadCount == rd.CurSize && !rd.Overflowed, "text: an over-long string goes out empty");
        r.Check(T6RetailText.Read(rd, 1024) == "" && rd.Overflowed, "text: reading past the end overflows");

        r.Check(T6ComChecksum32.BlockChecksumKey32(Encoding.ASCII.GetBytes("123456789"), 0) == 0xcbf43926u, "crc: the CRC-32 check value");
        byte[] a = Encoding.ASCII.GetBytes("configStrings_mp_raid.csv"), b = Encoding.ASCII.GetBytes("weapon_x"), c = Encoding.ASCII.GetBytes("7");
        uint chained = T6ComChecksum32.BlockChecksumKey32(c, T6ComChecksum32.BlockChecksumKey32(b, T6ComChecksum32.BlockChecksumKey32(a, 0)));
        r.Check(chained == T6ComChecksum32.BlockChecksumKey32([.. a, .. b, .. c], 0), "crc: chaining equals one pass over the concatenation");
        var table = T6RetailStringTable.FromRows("configStrings_mp_raid.csv", [["weapon_x", "7"]]);
        r.Check(table.Checksum() == T6ComChecksum32.BlockChecksumKey32([.. a, .. b, .. c], 0), "crc: StringTable_Checksum walks name, then cells column by column");
        r.Check(T6RetailText.Atoi(" 42abc") == 42 && T6RetailText.Atoi("-7") == -7 && T6RetailText.Atoi("") == 0 && T6RetailText.Atoi("x") == 0, "atoi");
        _ = rng;
    }

    // ------------------------------------------------------------------ netfield tables

    static void NetFields(T6MsgDeltaTests.Rig r, Random rng)
    {
        r.Check(T6NetFields.Entity.Length == 22, "netfields: 22 entity lists (one per eType, t6mp 00b78740)");
        var lists = new List<(T6NetFieldList List, int Size)>();
        foreach (T6NetFieldList l in T6NetFields.Entity) lists.Add((l, GL.entityState_s.Size));
        lists.Add((T6NetFields.ClientState, GL.clientState_s.Size));
        lists.Add((T6NetFields.ActorState, T6MsgDelta.ActorStateSize));
        lists.Add((T6NetFields.MatchState, GL.MatchState.Size));
        lists.Add((T6NetFields.PlayerState, GL.playerState_s.Size));
        lists.Add((T6NetFields.Objective, GL.objective_t.Size));
        lists.Add((T6NetFields.HudElems, GL.hudelem_s.Size));
        foreach (var (list, size) in lists)
        {
            r.Check(list.Count > 0, $"netfields {list.Name}: not empty");
            foreach (T6NetField f in list.Fields)
                r.Check(f.Size is 1 or 2 or 4 or 8 && f.Offset >= 0 && f.Offset + f.Size <= size, $"netfields {list.Name}.{f.Name}: size {f.Size} at {f.Offset} inside {size} bytes");
            if (list.HasBitField)
                r.Check(list.BitRows.Length == list.RowSize * Math.Max(list.RowCount, 1), $"netfields {list.Name}: bit-field rows {list.BitRows.Length} = {list.RowSize} x {Math.Max(list.RowCount, 1)}");
        }
        r.Check(T6NetFields.ClientState.Count <= 32 * 3 && T6NetFields.ActorState.Count <= 32, "netfields: the client / actor change masks fit their words");
        // the Huffman code book is prefix free and complete enough to code every byte
        string[] codes = T6NetFields.HuffmanCodes;
        r.Check(codes.Length >= 256, "huffman: a code for every byte value");
        double kraft = 0;
        for (int i = 0; i < 256; ++i) kraft += Math.Pow(2, -codes[i].Length);
        r.Check(kraft <= 1.0 + 1e-12, "huffman: the code book satisfies Kraft's inequality (prefix free)");
        var data = new byte[3000];
        rng.NextBytes(data);
        var packed = new byte[data.Length + 1];
        var back = new byte[data.Length + 64];
        int n = T6MsgHuffman.Compress(data, packed);
        int m = T6MsgHuffman.Decompress(packed.AsSpan(0, n), back);
        r.Check(m >= data.Length && back.AsSpan(0, data.Length).SequenceEqual(data), "huffman: MSG_WriteBitsCompress / MSG_ReadBitsCompress round trip");
    }

    // ------------------------------------------------------------------ configstrings

    static T6RetailStringTable MakeTable(Random rng, int rows)
    {
        var list = new List<string[]>();
        for (int i = 0; i < rows; ++i) list.Add([i == 0 ? "" : "row_" + i + "_" + rng.Next(1000), "x" + i]);
        return T6RetailStringTable.FromRows("mp/configStrings/configStrings_mp_test.csv", list);
    }

    static string[] MakeConfigstrings(Random rng, T6RetailStringTable? table)
    {
        var cs = new string[T6RetailGamestate.MaxConfigstrings];
        int row = 0;
        for (int i = 0; i < cs.Length; ++i)
        {
            int kind = rng.Next(10);
            if (i == 3) { cs[i] = rng.Next(1, 255).ToString(); continue; }
            if (i == 1) { cs[i] = "\\sv_serverid\\" + rng.Next(); continue; }
            if (kind < 4) { cs[i] = ""; continue; }
            if (table is not null && kind < 8 && table.RowCount > 2)
            {
                // the next rows in order mostly (runs), sometimes a jump
                row = kind < 7 ? Math.Min(row + 1, table.RowCount - 1) : rng.Next(1, table.RowCount);
                cs[i] = table.Row(row);
                continue;
            }
            cs[i] = "literal " + i + " " + rng.Next();
        }
        return cs;
    }

    static void ConfigStrings(T6MsgDeltaTests.Rig r, Random rng)
    {
        for (int sample = 0; sample < 12; ++sample)
        {
            T6RetailStringTable? table = sample % 4 == 3 ? null : MakeTable(rng, rng.Next(3, 400));
            string[] cs = MakeConfigstrings(rng, table);
            if (sample == 0) cs[200] = "50% off";
            var m = new T6Msg(new byte[0x20000]);
            T6RetailGamestateWriter.WriteConfigStrings(m, cs, table);
            r.Check(!m.Overflowed, $"configstrings {sample}: no overflow");
            T6Msg rd = Reader(m);
            var back = new string[T6RetailGamestate.MaxConfigstrings];
            Array.Fill(back, "");
            T6RetailGamestateReader.ReadConfigStrings(rd, table, back);
            int bad = 0;
            for (int i = 0; i < cs.Length; ++i)
            {
                string want = cs[i].Replace('%', '.');
                if (back[i] != want && ++bad <= 3) r.Check(false, $"configstrings {sample}: [{i}] read '{back[i]}' want '{want}'");
            }
            r.Check(bad == 0, $"configstrings {sample}: every index ({bad} differ)");
            r.Check(!rd.Overflowed && rd.ReadCount == rd.CurSize, $"configstrings {sample}: the reader stops exactly after index 0xaf5 ({rd.ReadCount}/{rd.CurSize})");
            if (sample == 1 && table is not null)
            {
                int literalBytes = 0;
                foreach (string s in cs) literalBytes += s.Length + 1;
                r.Check(m.CurSize < literalBytes, $"configstrings: the table coding is smaller than the strings ({m.CurSize} < {literalBytes})");
            }
        }
    }

    // ------------------------------------------------------------------ gamestate

    static T6RetailGamestate MakeGamestate(Random rng, T6RetailStringTable? table, int ropes, int glasses)
    {
        var g = new T6RetailGamestate
        {
            ServerCommandSequence = rng.Next(0, 5000),
            MapName = "mp_test",
            Gametype = "tdm",
            GfxWorldChecksum = (uint)rng.Next(),
            ClientFieldHash = (uint)rng.Next(),
            ClientFieldHighestVersion = (uint)rng.Next(1, 9),
            MatchUIVisibilityFlags = rng.Next(),
            ClientNum = rng.Next(0, 18),
            ChecksumFeed = rng.Next(),
        };
        for (int i = 0; i < 3; ++i) g.ScrChecksum[i] = rng.Next();
        MakeConfigstrings(rng, table).CopyTo(g.Configstrings, 0);
        for (int i = 0; i < 5; ++i)
        {
            // the six physics longs exist on the wire only behind the physics bit (DynEnt_WriteGameState 005442b0, DynEntity_gamestate.cpp:240-283;
            // DynEnt_ReadGameState 005445d0, :52-82): a record without physics carries zeros
            bool physics = i % 2 == 0;
            uint P() => physics ? (uint)rng.Next() : 0u;
            g.DynEnts.Add(new T6RetailDynEnt(i * 3 + (i == 4 ? 0x100 : 0), (uint)rng.Next(), (uint)rng.Next(), (uint)rng.Next(), (uint)rng.Next(), physics,
                P(), P(), P(), P(), P(), P()));
        }
        g.Destructibles.Add(new T6RetailDestructible(77, [100, -5, 3]));
        g.Destructibles.Add(new T6RetailDestructible(500, []));
        g.RopeTargets = new int[ropes];
        for (int i = 0; i < ropes; ++i) g.RopeTargets[i] = rng.Next(-1, 1000);
        if (glasses > 0)
        {
            g.Glass.Present = true;
            g.Glass.Full = true;
            for (int i = 0; i < glasses; ++i)
                g.Glass.Entries.Add(i % 2 == 0 ? new T6RetailGlass(i, T6RetailGlass.Shattered, 1, 2, 3, 4, 5, 6) : new T6RetailGlass(i, 1, 0, 0, 0, 0, 0, 0));
        }
        g.GametypeSettings = new byte[0xc00];
        rng.NextBytes(g.GametypeSettings.AsSpan(0, 64));
        return g;
    }

    static T6Msg WriteGamestate(T6RetailGamestate g, T6RetailStringTable? table, ulong xuid, int ropes, int glasses, bool baselines = false)
    {
        var m = new T6Msg(new byte[0x20000]);
        T6RetailGamestateWriter.Write(m, g, table, xuid, ropes, glasses, baselines);
        m.WriteByte(T6RetailGamestateReader.SvcEof);   // the message's own svc_EOF
        return m;
    }

    static void Gamestate(T6MsgDeltaTests.Rig r, Random rng)
    {
        const ulong xuid = 0x0110000112345678UL;
        T6RetailStringTable table = MakeTable(rng, 300);
        var world = new T6RetailEmptyWorld { Table = table, Ropes = 3, Glasses = 4 };
        T6RetailGamestate g = MakeGamestate(rng, table, world.Ropes, world.Glasses);
        var baseline = new byte[GL.entityState_s.Size];
        T6MsgDeltaTests.Randomize(rng, T6NetFields.Entity[1].Fields, baseline, 1.0, null);
        T6MsgDeltaTests.FixEntity(baseline, 33, 1, 2);
        g.Baselines[33] = baseline;
        T6Msg m = WriteGamestate(g, table, xuid, world.Ropes, world.Glasses, baselines: true);
        r.Check(!m.Overflowed, "gamestate: no overflow");
        T6Msg rd = Reader(m);
        r.Check(rd.ReadByte() == T6RetailGamestateReader.SvcGamestate, "gamestate: svc_gamestate");
        T6RetailGamestate b = T6RetailGamestateReader.Read(rd, world, xuid);
        r.Check(rd.ReadByte() == T6RetailGamestateReader.SvcEof && rd.ReadCount == rd.CurSize, "gamestate: the message's svc_EOF follows the trailer");
        r.Check(b.ServerCommandSequence == g.ServerCommandSequence && b.MapName == g.MapName && b.Gametype == g.Gametype, "gamestate: sequence, map, gametype");
        r.Check(b.ScrChecksum.AsSpan().SequenceEqual(g.ScrChecksum), "gamestate: script checksums after the xuid xor");
        r.Check(b.ScrChecksumWire[0] == (g.ScrChecksum[0] ^ 0x12345678), "gamestate: the wire carries the checksum xor-ed with the xuid's low dword");
        r.Check(b.GfxWorldChecksum == g.GfxWorldChecksum && b.ClientFieldHash == g.ClientFieldHash && b.ClientFieldHighestVersion == g.ClientFieldHighestVersion, "gamestate: gfx / clientfield checksums");
        r.Check(b.ConfigStringTableChecksum == unchecked((int)table.Checksum()) && b.LocalConfigStringTableChecksum == b.ConfigStringTableChecksum, "gamestate: config table checksum validated");
        r.Check(b.Configstrings.AsSpan().SequenceEqual(g.Configstrings), "gamestate: configstrings");
        r.Check(b.ServerId == T6RetailText.Atoi(g.Configstrings[3]), "gamestate: serverId = atoi(configstring 3)");
        r.Check(b.MatchUIVisibilityFlags == g.MatchUIVisibilityFlags && b.ClientNum == g.ClientNum && b.ChecksumFeed == g.ChecksumFeed, "gamestate: visibility flags, clientNum, checksumFeed");
        r.Check(b.SectionMarkers.AsSpan().SequenceEqual(new[] { 6, 7, 8, 9 }), "gamestate: section markers 6..9");
        r.Check(b.DynEnts.SequenceEqual(g.DynEnts), "gamestate: DynEnt records (pose bits, quaternion bytes, physics): " + FirstRecordDifference(b.DynEnts, g.DynEnts) + $" (reader after the gamestate at byte {rd.ReadCount}, bit {rd.Bit})");
        r.Check(b.Destructibles.Count == 2 && b.Destructibles[0].EntityNum == 77 && b.Destructibles[0].PieceHealth.SequenceEqual(new short[] { 100, -5, 3 })
            && b.Destructibles[1].PieceHealth.Length == 0, "gamestate: destructible records");
        r.Check(b.RopeTargets.SequenceEqual(g.RopeTargets), "gamestate: rope targets");
        r.Check(b.Glass.Present && b.Glass.Full && b.Glass.Entries.SequenceEqual(g.Glass.Entries), "gamestate: glass full state");
        r.Check(b.GametypeSettings.AsSpan().SequenceEqual(g.GametypeSettings), "gamestate: gametype settings decompress to the 0xc00-byte buffer");
        // Com_Compress/DecompressWithZLib are RAW deflate (inflateInit2(-13), zlib123_adapter.c:53): no 0x78 zlib header byte (live 2026-12-04: a zlib-header
        // reader refused the retail gamestate with EXE_GAMESETTINGS).
        r.Check(b.GametypeSettingsCompressed.Length > 0 && b.GametypeSettingsCompressed[0] != 0x78
            && T6Zlib123.Decompress(b.GametypeSettingsCompressed, new byte[0xc00]) == 0xc00, "gamestate: the gametype settings are a raw deflate stream (Com_DecompressWithZLib)");
        r.Check(b.Trailer == T6RetailGamestate.TrailerMagic, "gamestate: trailer 0x30a5f3");
        r.Check(b.Baselines.TryGetValue(33, out byte[]? bl) && T6NetFields.Entity[1].Fields.All(f => Same(in f, bl, baseline)), "gamestate: svc 4 baseline");
        var quat = b.DynEnts[0].Quat();
        r.Check(float.IsFinite(quat.X) && Math.Abs(quat.X * quat.X + quat.Y * quat.Y + quat.Z * quat.Z + quat.W * quat.W - 1f) < 1e-4f || quat == (0, 0, 0, 0), "gamestate: MSG_ReadQuat normalises");

        // not signed in: no xor
        rd = Reader(m);
        rd.ReadByte();
        T6RetailGamestate unsigned = T6RetailGamestateReader.Read(rd, world, null);
        r.Check(unsigned.ScrChecksum[1] == unsigned.ScrChecksumWire[1], "gamestate: no xor without a signed-in user");

        // CCS_ValidateChecksums drops
        Expect(r, "EXE_CONFIGSTRINGMISMATCH", () => ReadWith(m, new T6RetailEmptyWorld { Table = MakeTable(rng, 5), Ropes = 3, Glasses = 4 }, xuid));
        Expect(r, "EXE_CONFIGSTRINGMISMATCH3", () => ReadWith(m, new T6RetailEmptyWorld { Table = null, Ropes = 3, Glasses = 4 }, xuid));
        T6Msg noTable = WriteGamestate(g, null, xuid, 3, 4);
        Expect(r, "EXE_CONFIGSTRINGMISMATCH2", () => ReadWith(noTable, world, xuid));
        // a front-end map has no table on either side
        g.MapName = "ui_mp";
        T6Msg frontEnd = WriteGamestate(g, null, xuid, 3, 4);
        r.Check(ReadWith(frontEnd, world, xuid).LocalConfigStringTableChecksum == 0, "gamestate: ui_mp has no configstring table");
        // a bad clientNum is illegible
        g.ClientNum = 18;
        T6Msg badClient = WriteGamestate(g, null, xuid, 3, 4);
        bool threw = false;
        try { ReadWith(badClient, world, xuid); }
        catch (T6RetailWireDropException) { }
        catch (InvalidDataException) { threw = true; }
        r.Check(threw, "gamestate: clientNum 18 is a bad clientNum");
        // a world that disagrees on glass breaks the trailer (the end marker)
        g.ClientNum = 1;
        T6Msg glassMismatch = WriteGamestate(g, null, xuid, 3, 4);
        threw = false;
        try { ReadWith(glassMismatch, new T6RetailEmptyWorld { Ropes = 3, Glasses = 5 }, xuid); }
        catch (InvalidDataException) { threw = true; }
        r.Check(threw, "gamestate: a glass count mismatch is detected");
    }

    static T6RetailGamestate ReadWith(T6Msg written, IT6RetailWorld world, ulong? xuid)
    {
        T6Msg rd = Reader(written);
        rd.ReadByte();
        return T6RetailGamestateReader.Read(rd, world, xuid);
    }

    static void Expect(T6MsgDeltaTests.Rig r, string code, Action run)
    {
        string? got = null;
        try { run(); }
        catch (T6RetailWireDropException e) { got = e.ExeCode; }
        catch (Exception e) { got = e.GetType().Name + ": " + e.Message; }
        r.Check(got == code, $"drop {code} (got {got ?? "none"})");
    }

    // ------------------------------------------------------------------ snapshots

    static void FinitePs(byte[] ps)
    {
        foreach (int o in new[] { GL.playerState_s.origin, GL.playerState_s.origin + 4, GL.playerState_s.origin + 8 })
            if (!float.IsFinite(BitConverter.ToSingle(ps, o)) || Math.Abs(BitConverter.ToSingle(ps, o)) > 1e9f)
                BinaryPrimitives.WriteSingleLittleEndian(ps.AsSpan(o), 1f);
    }

    static byte[] NewEntity(Random rng, int number, int eType)
    {
        var e = new byte[GL.entityState_s.Size];
        T6MsgDeltaTests.Randomize(rng, T6MsgDelta.EntityListForEType(eType).Fields, e, 1.0, null);
        T6MsgDeltaTests.FixEntity(e, number, eType, 2);
        return e;
    }

    static byte[] NewState(Random rng, T6NetFieldList list, int size, int index)
    {
        var s = new byte[size];
        T6MsgDeltaTests.Randomize(rng, list.Fields, s, 1.0, null);
        BinaryPrimitives.WriteInt32LittleEndian(s, index);
        return s;
    }

    static T6RetailClSnapshot MakeFrame(Random rng, int serverTime, int flags, int[] entities, int[] clients, int[] actors)
    {
        var f = new T6RetailClSnapshot { ServerTime = serverTime, PhysicsTime = serverTime - 3, SnapFlags = flags };
        T6MsgDeltaTests.MakePlayerState(rng, f.Ps, null, 1.0);
        FinitePs(f.Ps);
        T6MsgDeltaTests.Randomize(rng, T6NetFields.MatchState.Fields, f.Match, 1.0, null);
        foreach (int n in entities) f.AppendEntity(n, NewEntity(rng, n, n % 22));
        foreach (int c in clients) f.AppendClient(NewState(rng, T6NetFields.ClientState, GL.clientState_s.Size, c));
        foreach (int a in actors) f.AppendActor(NewState(rng, T6NetFields.ActorState, T6MsgDelta.ActorStateSize, a));
        f.Performance = new T6RetailPerformance { HasServerFrame = true, ServerFrameMs = 50, ServerKbps = 77 };
        return f;
    }

    /// <summary>The next server frame: most members change a little, one entity / client / actor goes, one comes.</summary>
    static T6RetailClSnapshot Evolve(Random rng, T6RetailClSnapshot o, int serverTime)
    {
        var f = new T6RetailClSnapshot { ServerTime = serverTime, PhysicsTime = serverTime - 1, SnapFlags = 0 };
        o.Ps.CopyTo(f.Ps, 0);
        T6MsgDeltaTests.MakePlayerState(rng, f.Ps, o.Ps, 0.2);
        FinitePs(f.Ps);
        o.Match.CopyTo(f.Match, 0);
        T6MsgDeltaTests.Randomize(rng, T6NetFields.MatchState.Fields, f.Match, 0.2, o.Match);
        int added;
        do added = 600 + rng.Next(300); while (Array.IndexOf(o.EntityNumbers, added, 0, o.EntityCount) >= 0);
        bool addedDone = false;
        for (int i = 0; i < o.EntityCount; ++i)
        {
            int n = o.EntityNumbers[i];
            if (!addedDone && added < n) { f.AppendEntity(added, NewEntity(rng, added, added % 22)); addedDone = true; }
            if (i == 1) continue;                                    // removed
            byte[] e = o.Entity(i).ToArray();
            if (i % 3 == 0)
            {
                byte[] basis = (byte[])e.Clone();
                T6MsgDeltaTests.Randomize(rng, T6MsgDelta.EntityListForEType(n % 22).Fields, e, 0.3, basis);
                T6MsgDeltaTests.FixEntity(e, n, n % 22, 2);
            }
            f.AppendEntity(n, e);
        }
        if (!addedDone) f.AppendEntity(added, NewEntity(rng, added, added % 22));
        for (int i = 0; i < o.ClientCount; ++i)
        {
            if (i == 0) continue;                                    // left
            byte[] c = o.Client(i).ToArray();
            byte[] basis = (byte[])c.Clone();
            T6MsgDeltaTests.Randomize(rng, T6NetFields.ClientState.Fields, c, 0.2, basis);
            BinaryPrimitives.WriteInt32LittleEndian(c, o.ClientIndex(i));
            f.AppendClient(c);
        }
        // a new client / actor above the highest index (the lists ascend by index)
        int nextClient = (o.ClientCount > 0 ? o.ClientIndex(o.ClientCount - 1) : 2) + 1;
        if (nextClient < 18) f.AppendClient(NewState(rng, T6NetFields.ClientState, GL.clientState_s.Size, nextClient));
        for (int i = 0; i < o.ActorCount; ++i) f.AppendActor(o.Actor(i));
        int nextActor = (o.ActorCount > 0 ? o.ActorIndex(o.ActorCount - 1) : 4) + 1;
        if (nextActor < 32) f.AppendActor(NewState(rng, T6NetFields.ActorState, T6MsgDelta.ActorStateSize, nextActor));
        f.Glass.Present = true;
        f.Glass.Entries.Add(new T6RetailGlass(2, T6RetailGlass.Shattered, 9, 8, 7, 6, 5, 4));
        f.Performance = new T6RetailPerformance { HasLagometer = true, LagometerBits = 0x2d, ServerBandwidth = 200, EntitySamples = 300, ArchivedEntitySamples = 4, KillcamTime = -1 };
        return f;
    }

    static void CompareFrames(T6MsgDeltaTests.Rig r, string what, T6RetailClSnapshot d, T6RetailClSnapshot x)
    {
        r.Check(d.ServerTime == x.ServerTime && d.PhysicsTime == x.PhysicsTime && d.SnapFlags == x.SnapFlags, $"{what}: header");
        int psBad = 0;
        foreach (T6NetField f in T6NetFields.PlayerState.Fields)
            if (f.Hint != 6 && !Same(in f, d.Ps, x.Ps) && ++psBad <= 3) r.Check(false, $"{what}: ps.{f.Name}");
        r.Check(psBad == 0, $"{what}: playerState ({psBad} fields differ)");
        r.Check(T6NetFields.MatchState.Fields.All(f => Same(in f, d.Match, x.Match)), $"{what}: matchState");
        bool entities = d.EntityCount == x.EntityCount;
        for (int i = 0; entities && i < x.EntityCount; ++i)
        {
            entities &= d.EntityNumbers[i] == x.EntityNumbers[i];
            byte[] de = d.Entity(i).ToArray(), xe = x.Entity(i).ToArray();
            foreach (T6NetField f in T6MsgDelta.EntityListForEType(x.EntityNumbers[i] % 22).Fields) entities &= Same(in f, de, xe);
        }
        r.Check(entities, $"{what}: entities ({d.EntityCount} read, {x.EntityCount} sent)");
        bool clients = d.ClientCount == x.ClientCount;
        for (int i = 0; clients && i < x.ClientCount; ++i)
        {
            byte[] dc = d.Client(i).ToArray(), xc = x.Client(i).ToArray();
            clients &= d.ClientIndex(i) == x.ClientIndex(i) && T6NetFields.ClientState.Fields.All(f => Same(in f, dc, xc));
        }
        r.Check(clients, $"{what}: clients ({d.ClientCount} read, {x.ClientCount} sent)");
        bool actors = d.ActorCount == x.ActorCount;
        for (int i = 0; actors && i < x.ActorCount; ++i)
        {
            byte[] da = d.Actor(i).ToArray(), xa = x.Actor(i).ToArray();
            actors &= d.ActorIndex(i) == x.ActorIndex(i) && T6NetFields.ActorState.Fields.All(f => Same(in f, da, xa));
        }
        r.Check(actors, $"{what}: actors ({d.ActorCount} read, {x.ActorCount} sent)");
        r.Check(d.Glass.Present == x.Glass.Present && d.Glass.Full == x.Glass.Full && d.Glass.Entries.SequenceEqual(x.Glass.Entries),
            $"{what}: glass: read present {d.Glass.Present} full {d.Glass.Full}, sent present {x.Glass.Present} full {x.Glass.Full}; "
            + FirstRecordDifference(d.Glass.Entries, x.Glass.Entries));
        r.Check(d.Performance.Equals(x.Performance), $"{what}: performance data");
    }

    const int GlassCount = 4;

    /// <summary>Writes a snapshot section with the mirror and parses it with <paramref name="reader"/>; returns the parsed frame (null = discarded).</summary>
    static T6RetailClSnapshot? Send(T6RetailSnapshotReader reader, int messageNum, int deltaByte, T6RetailClSnapshot? from, T6RetailClSnapshot to, out T6Msg rd)
    {
        var m = new T6Msg(new byte[0x20000]);
        T6RetailSnapshotWriter.Write(m, new T6SnapshotInfo(), deltaByte, from, to, GlassCount);
        m.WriteByte(T6RetailClientWire.SvcEof);
        rd = Reader(m);
        if (rd.ReadByte() != T6RetailSnapshotWriter.SvcSnapshot) throw new InvalidDataException("svc_snapshot expected");
        return reader.Parse(rd, messageNum, 0);
    }

    static void Snapshots(T6MsgDeltaTests.Rig r, Random rng)
    {
        var reader = new T6RetailSnapshotReader { GlassCount = GlassCount };
        // 1: the BASELINE snapshot (entities only: retail writes it with no client / actor lists), no delta frame
        T6RetailClSnapshot s1 = MakeFrame(rng, 1000, T6RetailSnapshotReader.SnapFlagBaseline, [1, 2, 5, 40, 41, 300, 1022], [], []);
        s1.Glass.Present = true;
        s1.Glass.Full = true;
        // hit position / direction are on the wire only for a shattered glass (GlassesServer::WriteSnapshotToClient 007fc450,
        // Game/Server/src/Misc/glass_server.cpp:1202-1206 / 1239-1243; GlassesClient::ParseSnapshot 007f5f60, glass_client.cpp:1094-1107 / 1123): the others read as zero
        for (int i = 0; i < GlassCount; ++i)
            s1.Glass.Entries.Add(i == 1 ? new T6RetailGlass(i, T6RetailGlass.Shattered, 1, 2, 3, 4, 5, 6) : new T6RetailGlass(i, 0, 0, 0, 0, 0, 0, 0));
        T6RetailClSnapshot? d1 = Send(reader, 1, 0, null, s1, out T6Msg rd);
        r.Check(d1 is not null && d1.Valid && d1.DeltaNum == -1, "snapshot 1: BASELINE snapshot parsed (deltaNum -1)");
        if (d1 is null) return;
        CompareFrames(r, "snapshot 1", d1, s1);
        r.Check(rd.ReadByte() == T6RetailClientWire.SvcEof && rd.ReadCount == rd.CurSize, "snapshot 1: the section ends where svc_EOF follows");
        var sent1 = new T6RetailClSnapshot();
        sent1.CopyFrom(d1);                                         // the server's copy of what the client holds (same delta bases on both ends)

        // 2: a delta from 1, with a client and an actor appearing
        T6RetailClSnapshot s2 = Evolve(rng, s1, 1050);
        T6RetailClSnapshot? d2 = Send(reader, 2, 1, sent1, s2, out _);
        r.Check(d2 is not null && d2.DeltaNum == 1, "snapshot 2: delta from 1");
        if (d2 is null) return;
        CompareFrames(r, "snapshot 2", d2, s2);
        var sent2 = new T6RetailClSnapshot();
        sent2.CopyFrom(d2);

        // 3: a delta from 2 (removals, new entities, a client leaves, another comes)
        T6RetailClSnapshot s3 = Evolve(rng, s2, 1100);
        T6RetailClSnapshot? d3 = Send(reader, 3, 1, sent2, s3, out _);
        r.Check(d3 is not null, "snapshot 3: delta from 2");
        if (d3 is null) return;
        CompareFrames(r, "snapshot 3", d3, s3);

        // 5: a full snapshot that is not a BASELINE: matchState / playerState from zero, entities from cls.noDeltaSnapshot (frame 1);
        // retail's SV_WriteSnapshotToClient emits the clients / actors from an empty list there (the baseline has none)
        T6RetailClSnapshot s5 = Evolve(rng, s1, 1200);
        var entityBase = new T6RetailClSnapshot();
        entityBase.CopyFrom(sent1);
        T6RetailClSnapshot? d5 = SendFullFromBaseline(reader, 5, entityBase, s5);
        r.Check(d5 is not null && d5.DeltaNum == -1, "snapshot 5: full snapshot from cls.noDeltaSnapshot");
        if (d5 is null) return;
        CompareFrames(r, "snapshot 5", d5, s5);
        r.Check(reader.Current == d5, "snapshot 5: cl.snap");

        // 6: delta from 4 (never received; and invalidated when 5 arrived) -> discarded "invalid"
        T6RetailClSnapshot? d6 = Send(reader, 6, 2, sent2, Evolve(rng, s5, 1250), out rd);
        r.Check(d6 is null && reader.LastDiscardReason == "invalid" && rd.Overflowed, "snapshot 6: a delta from a frame never received is discarded (invalid)");
        // 7: delta from 3 (still valid: 5 only invalidated 4)
        var sent3 = new T6RetailClSnapshot();
        sent3.CopyFrom(d3);
        T6RetailClSnapshot s7 = Evolve(rng, s3, 1300);
        T6RetailClSnapshot? d7 = Send(reader, 7, 4, sent3, s7, out _);
        r.Check(d7 is not null, "snapshot 7: delta from 3 (older frames stay valid)");
        if (d7 is not null) CompareFrames(r, "snapshot 7", d7, s7);
        // 40: delta from 8 (outside the ring / not received) -> invalid
        r.Check(Send(reader, 40, 32, sent3, s7, out _) is null && reader.LastDiscardReason == "invalid", "snapshot 40: a delta from outside the ring is discarded");
        // a BASELINE snapshot with no delta frame that claims a delta matchState -> nooldmatchstate
        r.Check(Send(reader, 41, 0, sent3, MakeFrame(rng, 2000, T6RetailSnapshotReader.SnapFlagBaseline, [1], [], []), out _) is null
            && reader.LastDiscardReason == "nooldmatchstate", "a delta matchState without a delta frame is discarded (nooldmatchstate)");
        // a fresh client: a full snapshot that is not a BASELINE, before any baseline -> nobaseline
        var fresh = new T6RetailSnapshotReader { GlassCount = GlassCount };
        r.Check(Send(fresh, 1, 0, null, MakeFrame(rng, 10, 0, [1], [], []), out _) is null && fresh.LastDiscardReason == "nobaseline",
            "a full non-BASELINE snapshot before any BASELINE one is discarded (nobaseline)");
        // a glass count mismatch -> overflowglass
        var wrongGlass = new T6RetailSnapshotReader { GlassCount = GlassCount + 1 };
        r.Check(Send(wrongGlass, 1, 0, null, s1, out _) is null && wrongGlass.LastDiscardReason == "overflowglass", "a glass mismatch is discarded (overflowglass)");

        // the port's snapshot record
        ServerSnapshot port = d5.ToServerSnapshot();
        byte[] lane = port.Extensions[T6ServerGame.MovementEntityStateExtension];
        r.Check(port.TransportSequence == 5 && port.ServerTime == s5.ServerTime && BinaryPrimitives.ReadInt32LittleEndian(lane.AsSpan(4)) == d5.EntityCount
            && port.ClientStates.Count == d5.ClientCount && lane.Length == 8 + d5.EntityCount * (12 + GL.entityState_s.Size), "ToServerSnapshot: header, entity lane, clients");
    }

    static T6RetailClSnapshot? SendFullFromBaseline(T6RetailSnapshotReader reader, int messageNum, T6RetailClSnapshot baseline, T6RetailClSnapshot to)
    {
        // the mirror's general writer deltas everything from one frame; here entities use the baseline and the rest start from zero
        var info = new T6SnapshotInfo();
        var m = new T6Msg(new byte[0x20000]);
        int time = to.ServerTime;
        m.WriteByte(T6RetailSnapshotWriter.SvcSnapshot);
        m.WriteLong(to.ServerTime);
        m.WriteLong(to.PhysicsTime);
        m.WriteByte(0);
        m.WriteByte(to.SnapFlags);
        m.LastEntityRef = -1;
        m.WriteBit0();
        T6MsgDelta.WriteDeltaMatchState(info, m, time, ReadOnlySpan<byte>.Empty, to.Match);
        m.LastEntityRef = -1;
        m.WriteBit0();
        T6MsgDelta.WriteDeltaPlayerState(info, m, time, ReadOnlySpan<byte>.Empty, to.Ps);
        // entities from the baseline's list, clients / actors from empty lists (the baseline has none)
        WriteListsLikeRetail(m, info, time, baseline, to);
        m.WriteByte(T6RetailClientWire.SvcEof);
        T6Msg rd = Reader(m);
        rd.ReadByte();
        return reader.Parse(rd, messageNum, 0);
    }

    static void WriteListsLikeRetail(T6Msg m, T6SnapshotInfo info, int time, T6RetailClSnapshot from, T6RetailClSnapshot to)
    {
        // SV_EmitPacketEntities over the baseline's entities; SV_EmitPacketClients / Actors over empty lists; glass; performance data
        info.PacketIsDelta = false;
        m.LastEntityRef = -1;
        int oc = from.EntityCount, nc = to.EntityCount, oi = 0, ni = 0;
        var zero = new byte[GL.entityState_s.Size];
        while (oi < oc || ni < nc)
        {
            int on = oi < oc ? from.EntityNumbers[oi] : 9999, nn = ni < nc ? to.EntityNumbers[ni] : 9999;
            if (on == nn) { T6MsgDelta.WriteEntity(info, m, time, from.Entity(oi), to.Entity(ni), false); ++oi; ++ni; }
            else if (on < nn) { T6MsgDelta.WriteEntity(info, m, time, from.Entity(oi), ReadOnlySpan<byte>.Empty, true); ++oi; }
            else
            {
                Array.Clear(zero);
                BinaryPrimitives.WriteInt32LittleEndian(zero, nn);
                info.FromBaseline = true;
                T6MsgDelta.WriteEntity(info, m, time, zero, to.Entity(ni), true);
                info.FromBaseline = false;
                ++ni;
            }
        }
        T6MsgDelta.WriteEntityEnd(m);
        m.LastEntityRef = -1;
        for (int i = 0; i < to.ClientCount; ++i) T6MsgDelta.WriteDeltaClient(info, m, time, ReadOnlySpan<byte>.Empty, to.Client(i), true);
        m.WriteBit0();
        m.LastEntityRef = -1;
        for (int i = 0; i < to.ActorCount; ++i) T6MsgDelta.WriteDeltaActor(info, m, time, ReadOnlySpan<byte>.Empty, to.Actor(i), true);
        m.WriteBit0();
        m.LastEntityRef = -1;
        T6RetailGlassUpdate.Write(m, GlassCount, to.Glass);
        to.Performance.Write(m);
    }

    // ------------------------------------------------------------------ the message loop and the uplink

    sealed class Sink : IT6RetailServerMessageSink
    {
        public readonly List<(int Sequence, string Text)> Commands = [];
        public readonly List<T6WireGamestate> Gamestates = [];
        public readonly List<ServerSnapshot> Snapshots = [];
        public readonly List<T6RetailGamestate> RetailGamestates = [];
        public readonly List<T6RetailClSnapshot> RetailSnapshots = [];
        public void ServerCommand(int sequence, string text) => Commands.Add((sequence, text));
        public void Gamestate(in T6WireGamestate gamestate) => Gamestates.Add(gamestate);
        public void Snapshot(ServerSnapshot snapshot) => Snapshots.Add(snapshot);
        public void RetailGamestate(T6RetailGamestate gamestate) => RetailGamestates.Add(gamestate);
        public void RetailSnapshot(T6RetailClSnapshot snapshot) => RetailSnapshots.Add(snapshot);
    }

    /// <summary>SV_SendMessageToClient's form after the netchan header: [long lastClientCommand raw][Huffman(the rest)].</summary>
    static byte[] Pack(T6Msg m)
    {
        var wire = new byte[m.CurSize + 8];
        m.Data.AsSpan(0, 4).CopyTo(wire);
        int n = 4 + T6MsgHuffman.Compress(m.Data.AsSpan(4, m.CurSize - 4), wire.AsSpan(4));
        return wire[..n];
    }

    static void Message(T6MsgDeltaTests.Rig r, Random rng)
    {
        const ulong xuid = 0xabcdef0011223344UL;
        T6RetailStringTable table = MakeTable(rng, 50);
        var world = new T6RetailEmptyWorld { Table = table, Ropes = 0, Glasses = GlassCount };
        T6RetailClientWire? wire;
        using (T6RetailWire.Override(true))
            wire = T6RetailClientWire.CreateIfEnabled(world, xuid, new T6UplinkClient());
        r.Check(wire is not null, "message: the wire exists under the gate");
        if (wire is null) return;
        var sink = new Sink();

        // message 1: two server commands, the gamestate, EOF (SV_SendClientGameState's layout)
        T6RetailGamestate g = MakeGamestate(rng, table, 0, GlassCount);
        g.ServerCommandSequence = 2;
        var m = new T6Msg(new byte[0x20000]);
        m.WriteLong(0);                                             // lastClientCommand
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(1); T6RetailText.Write(m, "e \"first\"");
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(2); T6RetailText.Write(m, "d 5 hello");
        T6RetailGamestateWriter.Write(m, g, table, xuid, 0, GlassCount);
        m.WriteByte(T6RetailClientWire.SvcEof);
        r.Check(wire.ProcessMessage(1, Pack(m), sink), $"message 1: legible ({wire.LastIllegibleReason})");
        r.Check(sink.Commands.Count == 2 && sink.Commands[0] == (1, "e \"first\"") && sink.Commands[1] == (2, "d 5 hello"), "message 1: server commands in order");
        r.Check(sink.Gamestates.Count == 1 && sink.RetailGamestates.Count == 1 && sink.Gamestates[0].Configstrings.AsSpan().SequenceEqual(g.Configstrings)
            && sink.Gamestates[0].ServerCommandSequence == 2, "message 1: the gamestate reaches the sink (port record and retail record)");
        r.Check(wire.ServerId == g.ServerId && wire.ChecksumFeed == g.ChecksumFeed && wire.ClientNum == g.ClientNum && wire.ServerMessageSequence == 1, "message 1: connection values");
        T6UplinkClient up = wire.Uplink!;
        r.Check(up.ServerId == g.ServerId && up.ChecksumFeed == g.ChecksumFeed && up.ServerCommandSequence == 2 && up.ServerMessageSequence == 1 && !up.SnapshotValid,
            "message 1: the uplink has the values CL_WritePacket reads");

        // message 2: a repeated command (dropped), a new one, a BASELINE snapshot, EOF
        T6RetailClSnapshot s = MakeFrame(rng, 5000, T6RetailSnapshotReader.SnapFlagBaseline, [3, 9], [], []);
        s.Glass.Present = false;
        m = new T6Msg(new byte[0x20000]);
        m.WriteLong(0);
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(2); T6RetailText.Write(m, "d 5 hello");
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(3); T6RetailText.Write(m, "cs 12 \"x\"");
        T6RetailSnapshotWriter.Write(m, new T6SnapshotInfo(), 0, null, s, GlassCount);
        m.WriteByte(T6RetailClientWire.SvcEof);
        r.Check(wire.ProcessMessage(2, Pack(m), sink), $"message 2: legible ({wire.LastIllegibleReason})");
        r.Check(sink.Commands.Count == 3 && sink.Commands[2] == (3, "cs 12 \"x\""), "message 2: the repeated command is dropped, the new one arrives");
        r.Check(sink.Snapshots.Count == 1 && sink.RetailSnapshots.Count == 1 && sink.Snapshots[0].TransportSequence == 2 && sink.Snapshots[0].ServerCommandSequence == 3,
            "message 2: the snapshot reaches the sink with clc.serverCommandSequence");
        r.Check(up.SnapshotValid && up.SnapshotMessageNum == 2 && up.ServerMessageSequence == 2 && up.ServerCommandSequence == 3, "message 2: the uplink can send clc_move (delta) now");
        r.Check(wire.ServerCommand(3) == "cs 12 \"x\"", "message 2: clc.serverCommands ring");

        // message 3: an illegible svc byte restores the sequences
        m = new T6Msg(new byte[256]);
        m.WriteLong(0);
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(4); T6RetailText.Write(m, "x");
        m.WriteByte(99);
        int before = wire.Illegible;
        r.Check(!wire.ProcessMessage(3, Pack(m), sink) && wire.Illegible == before + 1 && wire.ServerMessageSequence == 2, "message 3: an illegible message is ignored and the sequence restored");
        // a stale reliable acknowledge (older than reliableSequence - 128) is refused
        up.ReliableAcknowledge = 200;                               // lets 130 commands queue (reliableSequence 130); the header below acknowledges 1 < 130 - 128
        for (int i = 0; i < 130; ++i) up.AddReliableCommand("userinfo \"\\name\\p\"");
        m = new T6Msg(new byte[64]);
        m.WriteLong(1);
        m.WriteByte(T6RetailClientWire.SvcEof);
        r.Check(!wire.ProcessMessage(4, Pack(m), sink) && wire.ReliableAcknowledge == up.ReliableSequence, "message 4: a reliable acknowledge 128 behind is refused (acknowledge = reliableSequence)");
        r.Check(!wire.ProcessMessage(5, [1, 2], sink), "message 5: a runt payload is refused");
    }

    static void Uplink(T6MsgDeltaTests.Rig r, Random rng)
    {
        var world = new T6RetailEmptyWorld { Ropes = 0, Glasses = 0 };
        T6RetailClientWire? wire;
        using (T6RetailWire.Override(true))
        {
            wire = T6RetailClientWire.CreateIfEnabled(world, null, new T6UplinkClient());
            if (wire is null) { r.Check(false, "uplink: wire"); return; }
            var previous = T6RetailWire.Log;
            T6RetailWire.Log = _ => { };
            try
            {
                r.Check(!wire.AddClientCommand("say hello"), "uplink: a command off the allowlist never queues");
                r.Check(wire.AddClientCommand("userinfo \"\\name\\Ferrite\""), "uplink: userinfo is on the allowlist");
                r.Check(wire.AddClientCommand("mr 3 1 autoassign"), "uplink: mr is on the allowlist");
            }
            finally
            {
                T6RetailWire.Log = previous;
            }
        }
        var sink = new Sink();
        var g = new T6RetailGamestate { ServerCommandSequence = 1, MapName = "ui_mp", Gametype = "tdm", ClientNum = 2, ChecksumFeed = 0x5eed1234 };
        g.Configstrings[3] = "203";
        g.GametypeSettings = new byte[16];
        var m = new T6Msg(new byte[0x8000]);
        m.WriteLong(0);
        m.WriteByte(T6RetailClientWire.SvcServerCommand); m.WriteLong(1); T6RetailText.Write(m, "e \"key text\"");
        T6RetailGamestateWriter.Write(m, g, null, 0, 0, 0);
        m.WriteByte(T6RetailClientWire.SvcEof);
        r.Check(wire.ProcessMessage(77, Pack(m), sink), $"uplink: gamestate message ({wire.LastIllegibleReason})");
        T6UplinkClient up = wire.Uplink!;
        // ServerCommandSequence is the gamestate's (1, client_t.reliableSequence): the key hashes serverCommands[1], the command that came before it
        var cmds = new List<byte[]>();
        for (int i = 0; i < 5; ++i)
        {
            var uc = new byte[T6UsercmdWire.Size];
            BinaryPrimitives.WriteInt32LittleEndian(uc.AsSpan(GL.usercmd_s.serverTime), 10000 + i * 50);
            BinaryPrimitives.WriteUInt32LittleEndian(uc.AsSpan(GL.usercmd_s.button_bits), (uint)rng.Next());
            for (int a = 0; a < 3; ++a) BinaryPrimitives.WriteInt32LittleEndian(uc.AsSpan(GL.usercmd_s.angles + 4 * a), rng.Next(0, 65536));
            up.AddUserCmdBytes(uc);
            cmds.Add(uc);
        }
        up.CgameOriginX = 1.5f; up.CgameOriginY = -2f; up.CgameOriginZ = 64f;
        up.PredictedDataServerTime = 10200;
        var packet = new byte[T6UplinkClient.MessageSize + 16];
        int length = up.WritePacket(5, 1234, packet);
        r.Check(length > T6UplinkClient.HeaderSize, "uplink: CL_WritePacket wrote a packet");
        if (length <= T6UplinkClient.HeaderSize) return;

        // the reference reader (SV_ExecuteClientMessage 0068b5a0 / SV_UserMove 0068b0a0 layout)
        r.Check(packet[0] == (byte)g.ServerId, "uplink: the first byte is cl.serverId (atoi of configstring 3)");
        int messageAcknowledge = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(1));
        int reliableAcknowledge = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(5));
        r.Check(messageAcknowledge == 77 && reliableAcknowledge == 1, "uplink: messageAcknowledge = serverMessageSequence, reliableAcknowledge = serverCommandSequence");
        var body = new byte[0x10000];
        int n = T6MsgHuffman.Decompress(packet.AsSpan(T6UplinkClient.HeaderSize, length - T6UplinkClient.HeaderSize), body);
        var rd = new T6Msg();
        rd.InitReadOnly(body, Math.Max(0, n));
        var commands = new List<(int, string)>();
        int op;
        while ((op = rd.ReadBits(3)) == 2)
        {
            int seq = rd.ReadLong();
            commands.Add((seq, T6RetailText.Read(rd, 1024)));
        }
        r.Check(commands.Count == 2 && commands[0].Item1 == 1 && commands[0].Item2.StartsWith("userinfo") && commands[1] == (2, "mr 3 1 autoassign"),
            "uplink: clc_clientCommand entries (only the allowed ones, in order)");
        r.Check(op == 0 || op == 1, "uplink: clc_move / clc_moveNoDelta");
        r.Check(op == 1, "uplink: clc_moveNoDelta while no snapshot is valid");
        int count = rd.ReadByte();
        r.Check(count == 5, "uplink: five usercmds");
        int key = T6ComHash.UsercmdKey("e \"key text\"", g.ChecksumFeed, messageAcknowledge);   // server: Com_HashKey(reliableCommandInfo[ack].cmd) ^ ack ^ checksumFeed
        var from = new byte[T6UsercmdWire.Size];
        bool ok = true;
        for (int i = 0; i < count && i < cmds.Count; ++i)
        {
            var to = new byte[T6UsercmdWire.Size];
            T6MsgDelta.ReadDeltaUsercmdKey(rd, key, from, to);
            ok &= to.AsSpan(GL.usercmd_s.serverTime, 4).SequenceEqual(cmds[i].AsSpan(GL.usercmd_s.serverTime, 4))
                && to.AsSpan(GL.usercmd_s.button_bits, 8).SequenceEqual(cmds[i].AsSpan(GL.usercmd_s.button_bits, 8))
                && to.AsSpan(GL.usercmd_s.angles, 12).SequenceEqual(cmds[i].AsSpan(GL.usercmd_s.angles, 12));
            from = to;
        }
        r.Check(ok, "uplink: the usercmds decode with the key the server derives (checksumFeed from the gamestate)");
        r.Check(BitConverter.Int32BitsToSingle(rd.ReadLong()) == 1.5f && BitConverter.Int32BitsToSingle(rd.ReadLong()) == -2f && BitConverter.Int32BitsToSingle(rd.ReadLong()) == 64f
            && rd.ReadLong() == 10200, "uplink: predicted origin and server time");
        r.Check(rd.ReadBit() == 0, "uplink: no vehicle");
        r.Check(rd.ReadBits(3) == 3 && !rd.Overflowed, "uplink: clc_EOF");
    }

    // ------------------------------------------------------------------ the gate

    static void GateOff(T6MsgDeltaTests.Rig r, Random rng)
    {
        r.Check(!T6RetailWire.Enabled, "gate: off by default");
        r.Check(T6RetailClientWire.CreateIfEnabled(T6RetailEmptyWorld.Instance, null, null) is null, "gate off: no retail wire is built");
        using (T6RetailWire.Override(true))
            r.Check(T6RetailClientWire.CreateIfEnabled(T6RetailEmptyWorld.Instance, null, null) is not null, "gate on: the retail wire is built");
        // the Ferrite wire's bytes are the same with the gate on and off (nothing in T6SnapshotWire reads it)
        var cs = new string[64];
        for (int i = 0; i < cs.Length; ++i) cs[i] = i % 3 == 0 ? "" : "cs" + i + "_" + rng.Next();
        byte[] Encode()
        {
            var sender = new T6WireSender();
            int len = sender.EncodeGamestate(cs, 7, 11, new T6ClientFieldLayout(0x1234u, 3u));
            return sender.Buffer.AsSpan(0, len).ToArray();
        }
        byte[] off = Encode();
        byte[] on;
        using (T6RetailWire.Override(true)) on = Encode();
        r.Check(off.AsSpan().SequenceEqual(on), "gate: the Ferrite gamestate bytes do not depend on the gate");
        var receiver = new T6WireReceiver();
        T6WireGamestate back = receiver.DecodeGamestate(off, off.Length);
        r.Check(back.Configstrings.AsSpan().SequenceEqual(cs) && back.ServerCommandSequence == 7, "gate off: the Ferrite gamestate still round-trips");
    }

    // ------------------------------------------------------------------ the capture corpus (task R0)

    static void Corpus(T6MsgDeltaTests.Rig r, Random rng)
    {
        _ = rng;
        string? dir = Environment.GetEnvironmentVariable("T6_RETAIL_WIRE_CORPUS");
        if (string.IsNullOrEmpty(dir))
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            {
                string candidate = Path.Combine(d.FullName, "projects", "BlackOps2CSharp", "Tests", "Wire");
                if (Directory.Exists(candidate)) { dir = candidate; break; }
                candidate = Path.Combine(d.FullName, "Tests", "Wire");
                if (Directory.Exists(candidate)) { dir = candidate; break; }
            }
        }
        string[] files = dir is not null && Directory.Exists(dir) ? Directory.GetFiles(dir, "retail_capture_*.bin") : [];
        if (files.Length == 0)
        {
            Console.WriteLine("net-wire-retail: corpus: skipped (no Tests/Wire/retail_capture_*.bin yet; task R0)");
            return;
        }
        // TODO(R0): the corpus record format is defined by Docs/RetailJoinSequence.md (task R0). Once it exists:
        //   * every server->client in-game datagram: T6Netchan.Process, then T6RetailClientWire.ProcessMessage must accept it and the
        //     decoded gamestate / snapshots must re-encode (T6RetailGamestateWriter / T6RetailSnapshotWriter) to the captured bytes;
        //   * every client->server datagram: T6UplinkClient.WritePacket fed with the decoded commands must reproduce it byte for byte.
        Console.WriteLine($"net-wire-retail: corpus: {files.Length} capture file(s) present in {dir}; replay not implemented until R0 fixes the record format");
        r.Check(true, "corpus present");
    }

    // ------------------------------------------------------------------ the command

    public static int Run(string[] args)
    {
        int seed = 20261203;
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--seed") seed = int.Parse(args[i + 1]);
        var rig = new T6MsgDeltaTests.Rig();
        var rng = new Random(seed);
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, Random> Run)[]
        {
            ("text+crc", TextAndCrc),
            ("netfields", NetFields),
            ("configstrings", ConfigStrings),
            ("gamestate", Gamestate),
            ("snapshot", Snapshots),
            ("message", Message),
            ("uplink", Uplink),
            ("gate off", GateOff),
            ("corpus", Corpus),
        };
        foreach (var (name, run) in steps)
        {
            int before = rig.Failures;
            try
            {
                run(rig, rng);
            }
            catch (Exception e)
            {
                rig.Check(false, name + ": exception " + e);
            }
            Console.WriteLine("net-wire-retail: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        rig.Check(!T6RetailWire.Enabled, "the gate is left off");
        Console.WriteLine("net-wire-retail: " + rig.Checks + " checks, " + rig.Failures + " failures (seed " + seed + ")");
        return rig.Failures == 0 ? 0 : 1;
    }
}
