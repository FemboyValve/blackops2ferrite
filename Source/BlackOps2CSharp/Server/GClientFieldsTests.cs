using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Rig suites of the client field system (Docs/T6HudPort.md "Client fields"):
//   clientfields          replays GClientFieldsOracle (Tools/clientfields_oracle.py: t6mp's own registration,
//                         finalization, bit packing, hash and value accessors in unicorn) through BgClientFields line
//                         by line, then the script builtins and the game-memory records by hand-derived expectations.
// ============================================================================

internal static class GClientFieldsTests
{
    /// <summary>The words of a scratch state record (the oracle's DATA block).</summary>
    sealed class ScratchWords : IClientFieldWords
    {
        public readonly uint[] Words = new uint[0x180];
        public ref uint Word(uint byteOffset) => ref Words[byteOffset / 4];
    }

    sealed class Replay(T6HudRig rig)
    {
        BgClientFields fields_ = null!;

        public string Step(string line)
        {
            string[] t = line.Split(' ');
            switch (t[0])
            {
                case "init":
                    fields_ = new BgClientFields(rig.Game.sl, new LevelBgsClientFieldApi());
                    return "ok";
                case "reg":
                    return Register(t);
                case "fin":
                    try
                    {
                        fields_.FinalizeRegistration();
                        return "ok";
                    }
                    catch (GscComErrorException e)
                    {
                        return "error:" + e.Text;
                    }
                case "dump":
                    return Dump();
                case "seti":
                case "setf":
                case "geti":
                case "getf":
                    return Value(t);
                case "ver":
                    return "ver:" + (int)fields_.GetClientFieldVersion(t[1], t[2]);
                default:
                    throw new InvalidOperationException(line);
            }
        }

        string Register(string[] t)
        {
            int system = int.Parse(t[1], CultureInfo.InvariantCulture);
            int version = int.Parse(t[3], CultureInfo.InvariantCulture);
            uint bits = uint.Parse(t[4], CultureInfo.InvariantCulture);
            uint type = uint.Parse(t[5], CultureInfo.InvariantCulture);
            try
            {
                ClientField? f = fields_.RegisterClientFieldInternal(system, t[2], version, bits, type, 0, 0, 0);
                if (f != null && type == ClientFieldType.Float)
                {
                    f.floatMin = BitConverter.UInt32BitsToSingle(Convert.ToUInt32(t[6], 16));
                    f.floatMax = BitConverter.UInt32BitsToSingle(Convert.ToUInt32(t[7], 16));
                }
                return f != null ? "ok" : "null";
            }
            catch (GscComErrorException e)
            {
                return "error:" + e.Text;
            }
        }

        string Dump()
        {
            var parts = new List<string>
            {
                $"registered:{(fields_.Finalized ? 1 : 0)} hash:{fields_.FieldHash:x8} highest:{fields_.HighestVersionUsed}",
            };
            for (int set = 0; set < ClientFieldSet.Count; ++set)
            {
                var words = fields_.WordsOfSet(set);
                var list = fields_.FieldsOf(set);
                parts.Add($"set{set} fields={list.Count} words={words.Count} [" +
                    string.Join(' ', words.Select(w => $"{w.offset:x}/{w.bitsUsed:x}")) + "]");
                foreach (ClientField f in list)
                {
                    string name = Encoding.Latin1.GetString(rig.Game.sl.SL_ConvertToString(f.nameHash));
                    parts.Add($"  {name} ver={f.version} type={f.fieldType} bits={f.numBits} bitOfs={f.bitOffset} off={f.fieldOffset:x} " +
                        $"mask={f.accessMask:x8} obs={(f.obsolete ? 1 : 0)} min={BitConverter.SingleToUInt32Bits(f.floatMin):x8} " +
                        $"max={BitConverter.SingleToUInt32Bits(f.floatMax):x8}");
                }
            }
            return string.Join('|', parts);
        }

        string Value(string[] t)
        {
            int system = int.Parse(t[1], CultureInfo.InvariantCulture);
            uint word = Convert.ToUInt32(t[3], 16);
            ClientField? f = fields_.GetClientField(system, t[2]);
            if (f == null)
                return "nofield";
            var data = new ScratchWords();
            data.Word(f.fieldOffset) = word;
            switch (t[0])
            {
                case "seti":
                    BgClientFields.SetClientFieldIntVal(f, data, int.Parse(t[4], CultureInfo.InvariantCulture));
                    return $"word:{data.Word(f.fieldOffset):x8}";
                case "setf":
                    BgClientFields.SetClientFieldFloatVal(f, data, BitConverter.UInt32BitsToSingle(Convert.ToUInt32(t[4], 16)));
                    return $"word:{data.Word(f.fieldOffset):x8}";
                case "geti":
                    return $"int:{fields_.GetClientFieldIntVal(system, t[2], data):x8}";
                default:
                    return $"float:{BitConverter.SingleToUInt32Bits(fields_.GetClientFieldFloatVal(system, t[2], data)):x8}";
            }
        }
    }

    [HudSuite("clientfields")]
    static void ClientFields(T6HudRig rig)
    {
        // t6mp's own system, replayed.
        int steps = 0;
        foreach (string[] scenario in GClientFieldsOracle.Scenarios)
        {
            var replay = new Replay(rig);
            foreach (string line in scenario)
            {
                int arrow = line.IndexOf(" => ", StringComparison.Ordinal);
                string input = line[..arrow], expected = line[(arrow + 4)..];
                string actual;
                try
                {
                    actual = replay.Step(input);
                }
                catch (GscTrapException e)
                {
                    actual = "trap:" + e.Message;
                }
                rig.CheckEqual(actual, expected, $"oracle step '{input}'");
                ++steps;
            }
        }
        Console.WriteLine($"clientfields oracle: {steps} steps (t6mp sha1 {GClientFieldsOracle.Sha1})");

        // The layout constants against the server game's own offsets (no duplicated magic numbers).
        rig.CheckEqual(BgClientFields.Layout.EntityClientFields, (uint)GL.LerpEntityState.clientFields, "entity word = lerp.clientFields");
        rig.CheckEqual(BgClientFields.Layout.PlayerClientFields, (uint)GL.playerState_s.clientFields, "player word 0");
        rig.CheckEqual(BgClientFields.Layout.PlayerClientFields2, (uint)GL.playerState_s.clientFields2, "player word 1");
        rig.CheckEqual(BgClientFields.Layout.PlayerEntityStateClientFields, (uint)GL.playerState_s.entityStateClientFields, "player entity-state word");
        rig.CheckEqual(BgClientFields.Layout.WorldFields0, (uint)(GL.MatchState.archivedState + 0x10), "worldFields[0] in MatchState");
        // The client's roundsPlayed is MatchState +0x10 (Engine.GetRoundsPlayed t6zm 00974110 reads snapshot +0x23b10), the
        // dword setroundsplayed writes; the world client field word follows it and is not the round.
        var matchImage = new byte[GL.MatchState.Size];
        BitConverter.GetBytes(3).CopyTo(matchImage, 0x10);
        BitConverter.GetBytes(0x01000000).CopyTo(matchImage, (int)BgClientFields.Layout.WorldFields0);
        var parsedMatch = new T6.Content.LuiCod.LuiCodMatchState();
        CgameSnapshotFeed.ParseMatchState(matchImage, parsedMatch);
        rig.CheckEqual(parsedMatch.roundsPlayed, 3, "the snapshot feed reads roundsPlayed at MatchState +0x10, not worldFields[0]");

        GClientFieldsBuiltinTests.Run(rig);
    }
}
