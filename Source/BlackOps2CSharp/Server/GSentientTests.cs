using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

internal static class GSentientTests
{
    [HudSuite("sentient-cleanup")]
    static void CapturedPathOwner(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        rig.ConnectPlayer(0, 1);
        game.TestInitializeSentientPool();
        uint sentient = game.TestSentientAllocate(T6GameMemory.Ent(0));
        rig.Check(sentient == T6GameMemory.SentientsAddress, "actual source initializer and allocator bind claimed-node owner");
        XMemory zone = game.Database.Memory;
        var world = game.Database.LevelZone!.OfType(XAssetType.GameWorldMp).First();
        uint nodes = zone.U32(world.Header + (uint)L.GameWorldMp.path + (uint)L.PathData.nodes);
        byte[] original = zone.Span(nodes, 3 * 0x90).ToArray();
        int previousCount = game.PathNodesInUse;
        try
        {
            game.PathNodesInUse = 3;
            game.mem.U32(sentient + 0x64) = nodes;
            game.mem.U8(sentient + 0x70) = 1;
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x38, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x3a, 2), 2);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x90 + 0x6a, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x120 + 0x6a, 2), 2);
            foreach (uint node in new uint[] { nodes, nodes + 0x90, nodes + 0x120 })
            {
                // Native infoIndex remains opaque to gameplay, but release must clear it too.
                zone.W32(node + 0x44, 0x12340001);
                zone.W32(node + 0x48, int.MaxValue);
            }
            game.Sentient_Dissociate(sentient);
            rig.Check(game.mem.U32(sentient + 0x64) == 0 && game.mem.U8(sentient + 0x70) == 0,
                "capturedRaid claimed node relinquished and nearest-node invalidated");
            rig.Check(zone.U32(nodes + 0x44) == 0 && zone.I32(nodes + 0x48) == 0,
                "capturedRaid actualclaimed owner and free time released");
            rig.Check(zone.I16(nodes + 0x90 + 0x6a) == 0 && zone.U32(nodes + 0x90 + 0x44) == 0 &&
                zone.I32(nodes + 0x90 + 0x48) == 0, "capturedRaid zero overlap retires fullhandle");
            rig.Check(zone.I16(nodes + 0x120 + 0x6a) == 1 && zone.U32(nodes + 0x120 + 0x44) == 0x12340001 &&
                zone.I32(nodes + 0x120 + 0x48) == int.MaxValue, "capturedRaid remaining overlap preserves fullowner");
            game.Sentient_Free(sentient);
            rig.Check(zone.U32(nodes + 0x120 + 0x44) == 0 && zone.I32(nodes + 0x120 + 0x48) == int.MaxValue,
                "source free clears incoming capturedhandle without inventing free-time reset");
        }
        finally
        {
            original.CopyTo(zone.Span(nodes, 3 * 0x90));
            game.PathNodesInUse = previousCount;
        }
        rig.Check(zone.Span(nodes, 3 * 0x90).SequenceEqual(original), "capturedRaid pathnode bytes fully restored");
    }

    [HudSuite("sentient-cleanup")]
    static void CompletePool(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        rig.ConnectPlayer(0, 1);
        game.TestInitializeSentientPool();
        uint pool = T6GameMemory.SentientsAddress;
        foreach (int dead in new[] { 0, 1, 17, 71 })
        {
            game.mem.Clear(pool, 72 * 0x8c);
            for (int i = 0; i < 72; ++i)
            {
                uint s = pool + (uint)(i * 0x8c), e = T6GameMemory.Ent(i);
                game.mem.Clear(e, GL.gentity_t.Size);
                game.mem.U32(s) = e; game.mem.I32(s + 4) = i % 10;
                game.mem.U8(s + 0x80) = 1;
                game.mem.I32(e + GE.s_number) = i;
                game.mem.U32(e + GL.gentity_t.sentient) = s;
                for (uint k = 0; k < 4; ++k) game.mem.I32(s + 0x4c + k * 4) = k % 2 != 0 ? dead : 123;
            }
            byte[] before = game.mem.Bytes(pool, 72 * 0x8c).ToArray();
            game.Sentient_Dissociate(pool + (uint)(dead * 0x8c));
            for (int i = 0; i < 72; ++i)
            {
                byte[] expected = before.AsSpan(i * 0x8c, 0x8c).ToArray();
                if (i == dead) BitConverter.GetBytes(9).CopyTo(expected, 4);
                else if (dead != 0)
                    foreach (int k in new[] { 1, 3 }) Array.Clear(expected, 0x4c + k * 4, 4);
                rig.Check(game.mem.Bytes(pool + (uint)(i * 0x8c), 0x8c).SequenceEqual(expected), $"full original sentient image dying{dead} slot{i}");
            }
        }
        uint victim = pool + 17 * 0x8c, target = pool + 18 * 0x8c;
        game.mem.I32(victim + 0x2c) = 777;
        game.mem.I32(target + 0x30) = 5;
        const uint grenadeClient = 0x7ff68000;
        game.mem.MapGlobal(grenadeClient, 0x100, "paired source client throwback field fixture");
        game.mem.U32(T6GameMemory.Ent(18) + GE.client) = grenadeClient;
        game.mem.I32(grenadeClient + GL.playerState_s.throwBackGrenadeOwner) = 17;
        game.EntHandle_SetEnt(victim + 0x3c, T6GameMemory.Ent(18));
        game.Sentient_Dissociate(victim);
        rig.Check(game.mem.U32(victim + 0x3c) == 0 && game.mem.I32(victim + 0x2c) == 0 &&
            game.mem.I32(target + 0x30) == 4, "original target handle release and attacker decrement");
        rig.Check(game.mem.I32(grenadeClient + GL.playerState_s.throwBackGrenadeOwner) == 1022,
            "real client throwback owner invalidated on source death");
        foreach (uint offset in new uint[] { 8, 0x34, 0x38, 0x40 })
            game.EntHandle_SetEnt(victim + offset, T6GameMemory.Ent(18));
        game.mem.U32(victim + 0x44) = 0x12345678;
        game.Sentient_Free(victim);
        rig.Check(game.mem.U32(T6GameMemory.Ent(17) + GL.gentity_t.sentient) == 0 &&
            game.mem.U8(victim + 0x80) == 0 && game.mem.U32(victim + 0x44) == 0x12345678,
            "full original free detaches allocation and preserves non-free-field string bytes");
        rig.Check(new uint[] { 8, 0x34, 0x38, 0x3c, 0x40 }.All(offset => game.mem.U32(victim + offset) == 0),
            "full original free releases all five outgoing entity handles");
        game.mem.Clear(pool, 72 * 0x8c);
        for (int cycle = 0; cycle < 3; ++cycle)
        {
            for (int i = 0; i < 72; ++i)
                rig.Check(game.TestSentientAllocate(T6GameMemory.Ent(i)) == pool + (uint)(i * 0x8c),
                    $"actual source pool allocation cycle{cycle} slot{i}");
            rig.Check(game.TestSentientAllocate(T6GameMemory.Ent(72)) == 0, "actual72slot source pool exhaustion");
            for (int i = 0; i < 72; ++i) game.Sentient_Free(pool + (uint)(i * 0x8c));
            rig.Check(Enumerable.Range(0, 72).All(i => game.mem.U8(pool + (uint)(i * 0x8c) + 0x80) == 0),
                $"full free permits subsequent reconnect generation cycle{cycle}");
        }
    }
}
