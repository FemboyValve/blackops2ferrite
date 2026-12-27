using System.Buffers.Binary;
using System.Text;
using T6.Content.LuiCod;

// challenge-paths: the install-free parts of the challenge stat paths: CL_GetChallengeStatNameByName (recomp 004e59d0) over a synthetic table in the
// layout of s_challengeTableInfo's hash-name arrays, and the tier walk of LiveStats_GetCurrentChallengeIndex (BgChallenges.CurrentTierIndex) over
// synthetic challenge rows. The stat paths themselves (LiveStats_MoveTo*StatPath, BG_UnlockablesGetStatPathForChallenge) need the stats DDL
// (ddl_mp/stats.ddl, in the zones) and the milestone tables: check them in a flow with the stats buffer (GetChallengeInfoForImages rows
// carry currChallengeStatValue / currentChallengeRow; an emblem whose challenge goal is met reads isLocked false). Needs no install.
internal static class ChallengePathsCommand
{
    static int failures_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"FAIL {what}");
        }
    }

    static string S(byte[]? s) => s == null ? "<null>" : Encoding.ASCII.GetString(s);

    static byte[] B(string s) => Encoding.ASCII.GetBytes(s);

    public static int Run()
    {
        // ---- CL_GetChallengeStatNameByName ----------------------------------------------------------------------------
        const int baseOff = 0, hashOff = 0x100, slots = 6, items = 4;
        var table = new byte[hashOff + items * slots * 8];
        string[] baseNames = ["kills", "deaths", "headshots"];
        for (int i = 0; i < baseNames.Length; ++i)
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(baseOff + i * 4), BgParse.HashLower(B(baseNames[i]), false));
        // item 2: slot 0 holds "ak_kills_total", slot 1 holds "ak_streak".
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(hashOff + (2 * slots + 0) * 8), BgParse.HashLower(B("ak_kills_total"), false));
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(hashOff + (2 * slots + 1) * 8), BgParse.HashLower(B("ak_streak"), false));

        byte[]? Name(string stat, int item, bool zombies = false) =>
            BgChallenges.StatNameByName(table, B(stat), item, hashOff, baseOff, baseNames.Length, slots, items, zombies);

        Check(S(Name("kills", 2)) == "kills", "a base stat name is returned as is");
        Check(S(Name("KILLS", -1)) == "KILLS", "a base stat name matches case-insensitively and with no item");
        Check(S(Name("ak_kills_total", 2)) == "challenge1", "an item's slot 0 maps to challenge1");
        Check(S(Name("ak_streak", 2)) == "challenge2", "an item's slot 1 maps to challenge2");
        Check(Name("ak_streak", 1) == null, "another item has no such name");
        Check(Name("ak_streak", -1) == null, "no item and not a base name: null");
        Check(Name("ak_streak", items) == null, "an item outside the table: null");
        Check(Name("", 2) == null, "an empty name does not match");
        Check(S(Name("ak_streak", 1, zombies: true)) == "ak_streak", "a Zombies session returns the name unchanged");

        // ---- the tier walk ------------------------------------------------------------------------------------------------
        uint[] none = new uint[8], excludeItem5 = new uint[8];
        excludeItem5[0] = 1u << 5;
        var rows = new List<BgChallenges.Tier>
        {
            new(10, 1, 2, 77, 10, 0, 0, none),
            new(11, 1, 2, 77, 50, 0, 0, none),
            new(12, 1, 2, 77, 100, 0, 1, none),            // needs prestige 1
            new(13, 1, 2, 77, 200, 20, 1, none),            // needs prestige 1 and rank 20
            new(14, 1, 2, 77, 400, 0, 1, excludeItem5),     // needs prestige 1; excludes item 5
            new(20, 1, 2, 78, 5, 0, 0, none),               // another stat: never reached
        };
        int Tier(uint value, int prestige, int rank, int item) => BgChallenges.CurrentTierIndex(rows, 0, value, prestige, rank, item);

        Check(Tier(0, 0, 0, 3) == 10, "value 0: the first tier");
        Check(Tier(9, 0, 0, 3) == 10, "value below the first goal: the first tier");
        Check(Tier(10, 0, 0, 3) == 11, "value at the first goal: the second tier (walks while maxVal <= value)");
        Check(Tier(50, 0, 0, 3) == 11, "value at the second goal, prestige 0: stays (the third tier is not allowed)");
        Check(Tier(1000, 0, 0, 3) == 11, "a huge value without prestige: the last allowed tier");
        Check(Tier(50, 1, 0, 3) == 12, "prestige 1 allows the third tier");
        Check(Tier(100, 1, 19, 3) == 14, "value at the third goal, rank 19: the 4th tier is gated by rank, the 5th is next");
        Check(Tier(100, 1, 20, 3) == 13, "rank 20 allows the 4th tier");
        Check(Tier(200, 1, 20, 3) == 14, "past the 4th goal: the 5th tier");
        Check(Tier(200, 1, 20, 5) == 13, "an item the 5th tier excludes stops at the 4th");
        Check(Tier(0, 0, 0, -1) == 10, "no item: nothing is excluded");
        Check(BgChallenges.CurrentTierIndex(rows, 5, 0, 0, 0, 3) == 20, "a first row of another stat walks only its own rows");
        var gated = new List<BgChallenges.Tier> { new(1, 1, 2, 9, 10, 5, 0, none) };
        Check(BgChallenges.CurrentTierIndex(gated, 0, 0, 0, 4, 3) == -1, "no allowed tier: -1");

        Console.WriteLine(failures_ == 0 ? "challenge-paths: ok" : $"challenge-paths: {failures_} failure(s)");
        return failures_ == 0 ? 0 : 1;
    }
}
