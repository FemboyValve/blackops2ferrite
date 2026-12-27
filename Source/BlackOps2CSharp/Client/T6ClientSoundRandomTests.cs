using System.Numerics;
using System.Text.Json;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSoundRandomTests
{
    [HudSuite("client-sound-random")]
    static void Randoms(T6HudRig rig)
    {
        string? path = null;
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
        {
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_sound_random.json", "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_sound_random.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { path = candidate; break; }
            }
            if (path != null) break;
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(path ?? throw new FileNotFoundException("Missing unchanged client sound random fixture.")));
        T6ClientAudioContext? owner = null;
        uint seed = 0;
        int Random(int low, int high)
        {
            seed = unchecked(seed * 0x343fd + 0x269ec3);
            return unchecked(low + (int)(((long)unchecked(high - low) * (seed >> 17)) >> 15));
        }
        int[] Chain()
        {
            var result = new List<int>();
            for (int index = owner!.RandomListHead; index != 0; index = owner.RandomWord(index, 28))
            {
                result.Add(index);
                if (result.Count > owner.RandomCount) throw new Exception("Source random list contains a cycle.");
            }
            return result.ToArray();
        }
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            int index = row.GetProperty("index").GetInt32();
            if (index == 1)
            {
                owner = new(() => false);
                owner.AllocateRandoms(8);
                seed = row.GetProperty("seed").GetUInt32();
            }
            owner!.CreateRandom(new(1, 2, 3), 123,
                row.GetProperty("minimum").GetInt32() / 1000f,
                row.GetProperty("maximum").GetInt32() / 1000f, 1000, Random);
            rig.CheckEqual(unchecked((uint)owner.RandomWord(index, 24)), row.GetProperty("nextTime").GetUInt32(), "scheduled client time matches unchanged retail helper");
            rig.CheckEqual(seed, row.GetProperty("randomState").GetUInt32(), "scheduler advances its shared client stream exactly once");
            rig.Check(Chain().SequenceEqual(row.GetProperty("chain").EnumerateArray().Select(v => v.GetInt32())), "linked-list transaction matches retail including terminal branches");
            if (row.TryGetProperty("runChain", out var chain))
            {
                owner.RunRandoms(20000, Random);
                rig.Check(Chain().SequenceEqual(chain.EnumerateArray().Select(v => v.GetInt32())), "late frame extracts due prefix then replays source list insertion");
                uint[] expected = row.GetProperty("runTimes").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
                for (int n = 0; n < expected.Length; n++)
                    rig.CheckEqual(unchecked((uint)owner.RandomWord(n + 1, 24)), expected[n], "late source frame retains and reschedules each due record");
                rig.CheckEqual(seed, row.GetProperty("runState").GetUInt32(), "late frame shares source RNG stream without extra advances");
            }
        }
        rig.CheckEqual(T6ClientAudioContext.Milliseconds(1.999f), 1000, "source truncates seconds before multiplying1000");
        rig.CheckEqual(T6ClientAudioContext.Milliseconds(-1.999f), -1000, "source x87 chop handles negative seconds");
        rig.CheckEqual(T6ClientAudioContext.Milliseconds(float.NaN), 0, "x87 indefinite qword has a zero low dword");
        var zero = new T6ClientAudioContext(() => false);
        zero.AllocateRandoms(1);
        int calls = 0;
        int Zero(int min, int max) { calls++; return 0; }
        zero.CreateRandom(Vector3.One, 1, 0, 0, 0, Zero);
        zero.RunRandoms(0, Zero);
        rig.CheckEqual(calls, 2, "zero delay reschedules once per frame and cannot spin");
        bool rejected = false;
        try { zero.CreateRandom(Vector3.Zero, 2, 0, 0, 0); } catch (GscTrapException) { rejected = true; }
        rig.Check(rejected, "source out-of-allocation write is explicitly rejected");
        zero.Clear();
        rig.Check(zero.RandomPool == null && zero.RandomCount == 0 && zero.RandomListHead == 0, "map retirement removes schedule and pool together");
    }
}
