using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using T6.Content.Gsc;

/// <summary>
/// T6ContentTests gsc-strings: GSC VM lane A (Docs/T6GscVmContract.md) — the script memory tree, the script strings and
/// scr_const — against t6mp itself. Tools/gsc_strings_oracle.py runs t6mp's own MT_Init / MT_AllocIndex /
/// MT_FreeIndex / SL_Init / GScr_LoadConsts / SL_GetStringOfSize / SL_FreeString in unicorn over a fixed workload; this
/// command runs the same workload through the C# port and compares the step results and the sha1 of the node array,
/// the free-tree heads, the string hash table and scr_const with the oracle's (pinned below).
///   gsc-strings [--verbose]
/// </summary>
internal static class GscStringsCommand
{
    // python Tools/gsc_strings_oracle.py (t6mp.exe, 2026-09-26)
    const string MtSteps = "f55087de8fe62830b9bb4af75a4bf2ea9c8cbf82";
    const string MtNodes = "95823c334fce55968e8d2827ccd1cf77cee19abd";
    const string MtHead = "9badf2fb617b9d381a57211c6b14b4ef6272d4ac";
    const string ConstsScrConst = "92bbfd327272e9e245559530ef752c76a7bf2497";
    const string ConstsHashTable = "b4e9b4d92c90cf4c7e0570eaed97ca79172d1dc9";
    const string ConstsNodes = "5f66eeab3da66809a30dce99cf5ba65a5e2c5538";
    const string SlSteps = "d239397dee0e271fdd3836387ceb397826ec1e18";
    const string SlNodes = "737698dfec608e6c03eaec9deeba59827edaa9cf";
    const string SlHashTable = "d998bc0a0b20c275a65a8ceab88fff264270eaef";
    const string ApiSteps = "6c571191eb618d21dc989bcf7dd5d3f2f4c5a8c5";
    const string ApiSlots = "57d0f6ed75fc6009c15b626b0dac2c0f5792c8e0";
    const string ApiNodes = "dc89ea1af6fa55d9a204c92c889b13773816b8de";
    const string ApiHashTable = "fde9279445ab5093682b05fb084167a155c6db0b";

    static int failures_;

    static void Check(string what, string actual, string expected)
    {
        bool ok = actual == expected;
        if (!ok)
            ++failures_;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {actual}{(ok ? "" : $" (t6mp {expected})")}");
    }

    sealed class Lcg(uint seed)
    {
        uint x = seed;
        public uint Next() => x = (x * 1103515245 + 12345) & 0x7fffffff;
    }

    static string Sha1(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA1.HashData(data));

    static string HashTableSha1(GscStringList sl)
    {
        var bytes = new byte[GscStringList.HASH_TABLE_SIZE * 8];
        for (int i = 0; i < GscStringList.HASH_TABLE_SIZE; ++i)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 8), sl.status_next[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 8 + 4), sl.u[i]);
        }
        return Sha1(bytes);
    }

    static string ScrConstSha1(GscScrConst scr)
    {
        var bytes = new byte[GscConsts.Count * 2];
        for (int i = 0; i < GscConsts.Count; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), scr.values[i]);
        return Sha1(bytes);
    }

    static string HeadSha1(GscMemoryTree mt)
    {
        var bytes = new byte[34];
        for (int i = 0; i < 17; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), mt.head[i]);
        return Sha1(bytes);
    }

    static List<byte[]> StringsPool()
    {
        var pool = new List<byte[]>();
        for (int i = 0; i < 97; ++i)
        {
            var s = new StringBuilder($"str_{i}_").Append('x', i % 13);
            for (int k = 0; k < i % 3; ++k)
                s.Append("_long");
            pool.Add(Encoding.ASCII.GetBytes(s.ToString()));
        }
        pool.Add("active"u8.ToArray());
        pool.Add([]);
        return pool;
    }

    static List<byte[]> ApiPool()
    {
        var pool = new List<byte[]>();
        for (int i = 0; i < 31; ++i)
        {
            pool.Add(Encoding.ASCII.GetBytes($"MixedCase_{i}"));
            pool.Add(Encoding.ASCII.GetBytes(i % 2 != 0 ? $"pf_gun_{i}" : $"me_anim_{i}"));
            pool.Add(Encoding.ASCII.GetBytes(i % 3 != 0 ? $"Maps\\MP\\Script_{i}.GSC" : $"//lead//sep\\x{i}"));
        }
        return pool;
    }

    // The oracle's third workload (Tools/gsc_strings_oracle.py api_workload): the rest of the string API.
    static void ApiWorkload(GscStringList sl)
    {
        var pool = ApiPool();
        var held = new List<uint>();
        var slots = new ushort[8];
        var steps = new List<string>();
        var rng = new Lcg(4242);
        for (int step = 0; step < 300; ++step)
        {
            uint x = rng.Next();
            uint op = x % 14;
            byte[] s = [.. pool[(int)((x >> 6) % (uint)pool.Count)], 0];
            int k = (int)((x >> 4) & 7);
            uint v;
            switch (op)
            {
                case 0:
                    v = sl.SL_GetString(s, 0, 0xe) & 0xffff;
                    held.Add(v);
                    break;
                case 1:
                    v = sl.SL_FindString(s) & 0xffff;
                    break;
                case 2:
                    v = sl.SL_FindLowercaseString(s) & 0xffff;
                    break;
                case 3:
                    v = sl.SL_GetLowercaseString(s, 0, 6) & 0xffff;
                    held.Add(v);
                    break;
                case 4:
                    {
                        if (held.Count == 0)
                        {
                            steps.Add("N");
                            continue;
                        }
                        int i = (int)((x >> 9) % (uint)held.Count);
                        uint old = held[i];
                        held.RemoveAt(i);
                        v = sl.SL_ConvertToLowercase(old, 0, 6) & 0xffff;
                        held.Add(v);
                        break;
                    }
                case 5:
                    sl.Scr_SetString(ref slots[k], held.Count > 0 ? held[(int)((x >> 9) % (uint)held.Count)] : 0);
                    v = slots[k];
                    break;
                case 6:
                    sl.Scr_SetStringFromCharString(ref slots[k], s);
                    v = slots[k];
                    break;
                case 7:
                    sl.Scr_SetStringLiveUpdateSafe(ref slots[k], s);
                    v = slots[k];
                    break;
                case 8:
                    v = sl.Scr_CreateCanonicalFilename(s) & 0xffff;
                    held.Add(v);
                    break;
                case 9:
                    v = sl.SL_GetStringForInt(unchecked((int)(x - 0x40000000u))) & 0xffff;
                    held.Add(v);
                    break;
                case 10:
                    v = sl.SL_GetStringForFloat((float)(((long)(x % 20000) - 10000) / 7.0)) & 0xffff;
                    held.Add(v);
                    break;
                case 11:
                    v = sl.SL_GetStringForVector([(float)((x % 1000) / 3.0), (float)(-(double)(x % 777) * 1.5),
                        (float)((x % 13) * 1e6)]) & 0xffff;
                    held.Add(v);
                    break;
                default:
                    {
                        if (held.Count == 0)
                        {
                            steps.Add("N");
                            continue;
                        }
                        int i = (int)((x >> 9) % (uint)held.Count);
                        v = held[i];
                        held.RemoveAt(i);
                        if (op == 12)
                            sl.SL_TransferRefToUser(v, 2);
                        else
                            sl.SL_RemoveRefToString(v);
                        break;
                    }
            }
            steps.Add($"{op}:{v}");
        }
        sl.SL_TransferSystem(4, 8);
        sl.SL_ShutdownSystem(2);
        var slotBytes = new byte[16];
        for (int i = 0; i < 8; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(slotBytes.AsSpan(i * 2), slots[i]);
        Check("API steps", Sha1(Encoding.ASCII.GetBytes(string.Join(' ', steps))), ApiSteps);
        Check("API slots", Sha1(slotBytes), ApiSlots);
        Check("API nodes", Sha1(sl.mt.nodes), ApiNodes);
        Check("API hash table", HashTableSha1(sl), ApiHashTable);
    }

    public static int Run(string[] args)
    {
        failures_ = 0;
        var mt = new GscMemoryTree { Sys_IsServerThread = () => true };
        var sl = new GscStringList(mt);

        // The memory tree workload (the oracle's first part).
        mt.MT_Init();
        var rng = new Lcg(12345);
        var live = new List<(int Node, int Bytes)>();
        var steps = new List<string>();
        for (int step = 0; step < 600; ++step)
        {
            uint x = rng.Next();
            if (live.Count > 0 && (x & 1) == 0)
            {
                int k = (int)((x >> 4) % (uint)live.Count);
                var (node, n) = live[k];
                live.RemoveAt(k);
                mt.MT_FreeIndex(node, n);
                steps.Add($"F{node}");
            }
            else
            {
                int n = 1 + (int)((x >> 8) % (step % 64 == 63 ? 0x8000u : 0x800u));
                int node = mt.MT_AllocIndex(n, 0);
                live.Add((node, n));
                steps.Add($"A{node}");
            }
        }
        foreach (var (node, n) in live)
            mt.MT_FreeIndex(node, n);
        Check("MT steps", Sha1(Encoding.ASCII.GetBytes(string.Join(' ', steps))), MtSteps);
        Check("MT nodes", Sha1(mt.nodes), MtNodes);
        Check("MT head", HeadSha1(mt), MtHead);

        // SL_Init + GScr_LoadConsts.
        sl.SL_Init();
        var scr = new GscScrConst();
        GscConsts.GScr_LoadConsts(sl, scr);
        Check("scr_const", ScrConstSha1(scr), ConstsScrConst);
        Check("hash table after the constants", HashTableSha1(sl), ConstsHashTable);
        Check("MT nodes after the constants", Sha1(mt.nodes), ConstsNodes);

        // The string workload.
        var pool = StringsPool();
        var refs = new Dictionary<int, List<uint>>();
        steps.Clear();
        rng = new Lcg(777);
        for (int step = 0; step < 400; ++step)
        {
            uint x = rng.Next();
            int s = (int)((x >> 5) % (uint)pool.Count);
            if (refs.TryGetValue(s, out var held) && held.Count > 0 && (x & 7) < 3)
            {
                uint value = held[^1];
                held.RemoveAt(held.Count - 1);
                sl.SL_RemoveRefToString(value);
                steps.Add($"R{value}");
            }
            else
            {
                uint user = (step % 3) switch { 0 => 0u, 1 => 1u, _ => 4u };
                byte[] text = [.. pool[s], 0];
                uint value = sl.SL_GetStringOfSize(text, user, (uint)text.Length, 0) & 0xffff;
                if (!refs.TryGetValue(s, out held))
                    refs[s] = held = [];
                held.Add(value);
                steps.Add($"G{value}");
            }
        }
        Check("SL steps", Sha1(Encoding.ASCII.GetBytes(string.Join(' ', steps))), SlSteps);
        Check("SL nodes", Sha1(mt.nodes), SlNodes);
        Check("SL hash table", HashTableSha1(sl), SlHashTable);
        Check("scr_const after the strings", ScrConstSha1(scr), ConstsScrConst);

        ApiWorkload(sl);

        // Lookups that are not part of the oracle's workload: the constants resolve to themselves.
        uint spawn = sl.SL_FindString("spawn\0"u8);
        Console.WriteLine($"{(spawn == scr["spawn"] ? "ok  " : "FAIL")} SL_FindString(\"spawn\") = scr_const.spawn ({spawn})");
        if (spawn != scr["spawn"])
            ++failures_;
        string text0 = Encoding.Latin1.GetString(sl.SL_ConvertToString(scr["aim_bone"]));
        Console.WriteLine($"{(text0 == "j_spine4" ? "ok  " : "FAIL")} SL_ConvertToString(scr_const.aim_bone) = \"{text0}\"");
        if (text0 != "j_spine4")
            ++failures_;

        Console.WriteLine(failures_ == 0 ? "gsc-strings checks passed" : $"{failures_} gsc-strings check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }
}
