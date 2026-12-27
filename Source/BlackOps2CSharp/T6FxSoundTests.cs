using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Loader;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-sound")]
    static void CheckAuthoredFxSound(T6HudRig rig)
    {
        var actions = new T6FxSoundActions();
        for (int i = 0; i < 128; ++i)
            rig.Check(actions.Enqueue($"alias{i}", new(i, 2, 3)), "source sound action ring admits complete128capacity");
        rig.Check(!actions.Enqueue("overflow", default) && actions.Pending == 128,
            "full source sound ring drops new request without overwriting queued actions");
        bool missing = false;
        try { actions.Process(true, null); } catch (InvalidOperationException) { missing = true; }
        rig.Check(missing && actions.Pending == 128, "missing initialized audio owner rejects before consumption");
        var delivered = new List<(string Alias, Vector3 Origin)>();
        actions.Process(true, (name, origin) => delivered.Add((name, origin)));
        rig.Check(delivered.Count == 128 && delivered[0] == ("alias0", new Vector3(0, 2, 3)) &&
            delivered[^1] == ("alias127", new Vector3(127, 2, 3)) && actions.Pending == 0,
            "source sound consumer preserves aliases/origins and advances all ordered actions");
        actions.Enqueue("disabled", default);
        actions.Process(false, null);
        rig.Check(actions.Pending == 0, "actual audio initialization false consumes source action without playback");
        actions.Enqueue("retry", new(4, 5, 6));
        bool failed = false;
        try { actions.Process(true, (_, _) => throw new InvalidOperationException("injected playback failure")); }
        catch (InvalidOperationException) { failed = true; }
        rig.Check(failed && actions.Pending == 1, "delivery exception retains exact failed sound action for explicit retry");
        actions.Process(true, (name, origin) => delivered.Add((name, origin)));
        rig.Check(delivered[^1] == ("retry", new Vector3(4, 5, 6)) && actions.Pending == 0,
            "retry consumes retained request once");

        // A complete authored type10 definition captured from a separate zone
        // proves that a sound request owns its alias after provider retirement.
        var memory = new XMemory();
        memory.Map(0x1000, 0x1000, "sound fixture");
        const uint root = 0x1000, element = 0x1100, nameAddress = 0x1400, aliasAddress = 0x1500;
        Encoding.ASCII.GetBytes("sound_fixture\0").CopyTo(memory.Span(nameAddress, 14));
        Encoding.ASCII.GetBytes("captured_alias\0").CopyTo(memory.Span(aliasAddress, 15));
        memory.W32(root, nameAddress);
        BinaryPrimitives.WriteInt16LittleEndian(memory.Span(root + L.FxEffectDef.elemDefCountOneShot, 2), 1);
        memory.W32(root + L.FxEffectDef.field9_0x1c, element);
        memory.Span(element + L.FxElemDef.elemType, 1)[0] = 10;
        memory.Span(element + L.FxElemDef.visualCount, 1)[0] = 1;
        memory.W32(element + L.FxElemDef.visuals, aliasAddress);
        memory.W32(element + L.FxElemDef.spawn, 1);
        foreach (var item in new (int Axis, float Value)[] { (0, 3), (1, 4), (2, 5) })
            memory.W32(element + L.FxElemDef.spawnOrigin + (uint)(item.Axis * 8), BitConverter.SingleToUInt32Bits(item.Value));
        var graph = T6FxGraph.Capture(memory, root);
        memory.Unmap(0x1000);
        foreach (var fixture in new (int Count, int Seed, uint Flags, Quaternion Rotation, uint[] Bits, int Alias)[]
        {
            (1, 0, 0, Quaternion.Identity, [0x4135df1f, 0x41c13745, 0x421c6845], 0),
            (4, 0, 0, Quaternion.Identity, [0x4135df1f, 0x41c13745, 0x421c6845], 3),
            (4, 0, 2, new(0, 0, .70710677f, .70710677f), [0x40bb22ec, 0x41aaef8f, 0x421c6845], 3),
            (4, 17, 0, Quaternion.Identity, [0x4143b306, 0x41b8f7ad, 0x420d5f62], 3),
            (4, 255, 2, new(.3f, .4f, .5f, .70710677f), [0x416a2bfe, 0x41ba75e5, 0x4216a024], 0),
            (1, 17, 0, Quaternion.Identity, [0x4143b306, 0x41b8f7ad, 0x420d5f62], 0),
            (1, 255, 0, Quaternion.Identity, [0x413eecff, 0x41c9a1a1, 0x42170b4c], 0),
            (3, 0, 0, Quaternion.Identity, [0x4135df1f, 0x41c13745, 0x421c6845], 2),
            (3, 17, 2, new(0, 0, .70710677f, .70710677f), [0x40dc214c, 0x41b1d983, 0x420d5f62], 2),
            (3, 255, 2, new(.3f, .4f, .5f, .70710677f), [0x416a2bfe, 0x41ba75e5, 0x4216a024], 0),
            (3, 0, 0x10, Quaternion.Identity, [0x4167a7ca, 0x41cd2c40, 0x4238e065], 2),
            (3, 17, 0x10, Quaternion.Identity, [0x40faabd4, 0x41838b22, 0x41fd38b6], 2),
            (3, 255, 0x10, Quaternion.Identity, [0x419c9e4e, 0x41cee44f, 0x42252fc8], 0),
            (3, 0, 0x20, Quaternion.Identity, [0x419154fd, 0x41fa4204, 0x422a1b84], 2),
            (3, 17, 0x22, new(0, 0, .70710677f, .70710677f), [0x413b8fc4, 0x41d3250c, 0x41dfe7d1], 2),
            (3, 255, 0x22, new(.3f, .4f, .5f, .70710677f), [0x41461abb, 0x41fc1806, 0x422d9f29], 0),
        })
        {
            var definition = graph[root].Elements[0] with
            {
                Flags = fixture.Flags,
                SpawnOrigin = [new(1, 2), new(3, 4), new(5, 6)],
                OffsetRadius = new(7, 2), OffsetHeight = new(3, 4),
                SoundVisuals = Enumerable.Range(0, fixture.Count).Select(n => $"fx_test_alias_{n}").ToArray(),
            };
            var frame = Frame.Identity with { Origin = new(10, 20, 30), Rotation = fixture.Rotation };
            actions.Spawn(definition, SpawnOrigin(definition, frame, fixture.Seed), fixture.Seed);
            actions.Process(true, (alias, origin) =>
            {
                rig.Check(alias == $"fx_test_alias_{fixture.Alias}", "actual00816c50 count/seed alias selection");
                uint[] bits = [BitConverter.SingleToUInt32Bits(origin.X), BitConverter.SingleToUInt32Bits(origin.Y), BitConverter.SingleToUInt32Bits(origin.Z)];
                rig.Check(bits.SequenceEqual(fixture.Bits), "actual00816c50 complete randomized/rotated spawn origin bits");
            });
        }
        var runtime = new T6FxRuntime(graph, () => 17,
            (_, _) => throw new InvalidOperationException("Sound must not allocate or evaluate a particle."));
        int id = runtime.Play(root, 100, Frame.Identity with { Origin = new(10, 20, 30) });
        runtime.ReleaseCallerReference(id);
        var publication = runtime.Update(101);
        rig.Check(publication.Elements.Count == 0 && runtime.ActiveEffects == 0 && runtime.SoundActions.Pending == 1,
            "sound action survives its retired effect without allocating particles or retaining effect references");
        runtime.SoundActions.Process(true, (name, origin) => delivered.Add((name, origin)));
        rig.Check(delivered[^1] == ("captured_alias", new Vector3(13, 24, 35)),
            "captured immutable alias and source displaced origin survive zone and effect retirement");
    }
}
