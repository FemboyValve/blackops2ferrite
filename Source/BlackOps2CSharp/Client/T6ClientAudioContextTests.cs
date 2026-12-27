using System.Buffers.Binary;
using System.Text.Json;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientAudioContextTests
{
    [HudSuite("client-audio-context")]
    static void Context(T6HudRig rig)
    {
        var owner = new T6ClientAudioContext(() => false);
        string? path = null;
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
        {
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_audio_context.json", "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_audio_context.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { path = candidate; break; }
            }
            if (path != null) break;
        }
        using var fixtures = JsonDocument.Parse(File.ReadAllText(path ?? throw new FileNotFoundException("Missing unchanged client audio context fixture.")));
        foreach (var row in fixtures.RootElement.GetProperty("ambientCases").EnumerateArray())
        {
            byte[] input = row.GetProperty("input").EnumerateArray().Select(v => v.GetByte()).ToArray();
            byte[] expected = row.GetProperty("output").EnumerateArray().Select(v => v.GetByte()).ToArray();
            owner.SetAmbient(input);
            rig.Check(owner.Ambient[^1].SequenceEqual(expected), "ambient full record matches unchanged client owner");
            rig.CheckEqual(owner.Ambient.Count, row.GetProperty("count").GetInt32(), "ambient client owner count");
        }
        var rejected = new byte[0xfc];
        BinaryPrimitives.WriteUInt32LittleEndian(rejected.AsSpan(0x74), 1000);
        owner.SetAmbient(rejected);
        rig.CheckEqual(owner.Ambient.Count, 32, "ambient pool remains bounded at retail 32 identities");
        BinaryPrimitives.WriteUInt32LittleEndian(rejected.AsSpan(0x74), 5);
        rejected[2] = 1;
        owner.SetAmbient(rejected);
        rig.Check(ReferenceEquals(owner.DefaultRoom, owner.Ambient[4]), "existing default identity updates after capacity exhaustion");
        owner.AllocateRandoms(4);
        owner.RandomPool![37] = 42;
        owner.AllocateRandoms(2);
        rig.CheckEqual(owner.RandomPool[37], (byte)0, "random allocation clears requested bytes of original pool");
        rig.CheckEqual(owner.RandomPool.Length, 128, "random pool retains first allocation size");
        bool failed = false;
        try { owner.AllocateRandoms(5); } catch (GscTrapException) { failed = true; }
        rig.Check(failed, "source random pool overflow remains explicit rather than silently reallocating");
        owner.RequirePublisher(0x007bf720);
        var initialized = new T6ClientAudioContext(() => true);
        failed = false;
        try { initialized.RequirePublisher(0x007bf720); } catch (GscTrapException) { failed = true; }
        rig.Check(failed, "initialized publisher requires actual shared consumer");
        owner.Clear();
        rig.Check(owner.Ambient.Count == 0 && owner.RandomPool == null && owner.DefaultRoom == null,
            "cgame retirement releases ambient and random owners");
    }
}
