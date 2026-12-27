using System.Buffers.Binary;
using System.Security.Cryptography;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-reacquire-node")]
    static void ZombiesActorReacquireNodeRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint actor = game.Actor_Alloc(), self = game.Sentient_Alloc(entity);
        var zone = game.Database.Memory;
        uint nodes = game.PathNodes;
        if (zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount) < 10)
            throw new InvalidOperationException("reacquire-node fixtures require ten real loaded map nodes");
        uint Node(int i) => nodes + (uint)(i * L.pathnode_t.Size);
        try
        {
            foreach (var c in T6ActorReacquireNodeOracle.Cases)
            {
                game.mem.Clear(actor, ActorSize);
                game.mem.U32(actor + 4) = entity;
                game.mem.U32(actor + 8) = self;
                game.mem.U32(actor + 0x40) = c.Depth;
                game.mem.I32(actor + 0x10 + c.Depth * 4) = c.State;
                game.mem.I16(actor + 0x8c0) = c.Path;
                game.mem.I32(actor + 0x36c) = c.Count;
                game.mem.I32(actor + 0x96c) = c.Wait;
                for (uint i = 0; i < 10; ++i) game.mem.U32(actor + 0x344 + i * 4) = Node((int)i);
                game.level_time = c.Time;
                game.EntHandle_SetEnt(self + 0x3c, c.Target ? other : 0);
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(0x36c, 4), c.ResultCount);
                uint result = game.Actor_ExposedGetReacquireNode(actor);
                uint expectedNode = c.Result == 0 ? 0 : Node((int)((c.Result - 0x50000000) / 0x80));
                rig.CheckEqual(result, expectedNode, "original node stack/time/signed path return with real loaded map pointers");
                rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(expected),
                    "whole original reacquire-node actor record retains all bytes except actual candidate count");
            }
            // A corrupt successful stack read must reject before decrementing.
            game.mem.I32(actor + 0x10 + game.Actor_StateDepth(actor) * 4) = 1;
            game.EntHandle_SetEnt(self + 0x3c, other);
            game.mem.I16(actor + 0x8c0) = 1;
            foreach (int count in new[] { -1, 11, int.MinValue, int.MaxValue })
            {
                game.mem.I32(actor + 0x36c) = count;
                byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
                uint rejected = 0;
                try { game.Actor_ExposedGetReacquireNode(actor); }
                catch (T6GameTrap trap) { rejected = trap.Address; }
                rig.Check(rejected == 0x006f2850 && game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                    "invalid candidate owner rejects before any node-count store");
            }
        }
        finally
        {
            game.EntHandle_SetEnt(self + 0x3c, 0);
            game.mem.Clear(actor, ActorSize);
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(self);
            game.G_FreeEntity(other); game.G_FreeEntity(entity);
        }
    }

    [HudSuite("zombies-actor-path-clear")]
    static void ZombiesActorPathClearRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc(), path = actor + 0x540;
        var zone = game.Database.Memory;
        uint nodes = game.PathNodes;
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        try
        {
            foreach (var c in T6ActorPathClearOracle.Cases)
            {
                for (uint i = 0; i < ActorSize; ++i) game.mem.U8(actor + i) = unchecked((byte)(i * 17 + 3));
                game.mem.U32(actor + 4) = entity;
                for (int i = 0; i < 32; ++i)
                {
                    uint point = path + (uint)(i * 28);
                    game.WriteVec(point, [i * 13f, i * 7f, i * 2f]);
                    game.WriteVec(point + 12, [.8f, .6f, 21f]);
                    game.mem.I32(point + 24) = i % 4;
                }
                game.mem.I16(path + 0x380) = c.Length;
                game.mem.I16(path + 0x382) = 32;
                game.mem.I16(path + 0x384) = 0;
                game.mem.I16(path + 0x386) = c.Negotiation;
                game.mem.F32(path + 0x3c4) = 512f;
                game.mem.F32(path + 0x3e0) = 11f;
                game.WriteVec(entity + GE.r_currentOrigin, c.Origin.Select(BitConverter.UInt32BitsToSingle).ToArray());
                game.level_time = 0x7ffffff0;
                for (int i = 0; i < 4; ++i)
                    BitConverter.TryWriteBytes(zone.Span(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e, 2), (short)(i + 3));
                game.Actor_ClearPath(actor);
                byte[] normalized = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(normalized.AsSpan(4, 4), 0x21c56c0);
                rig.CheckEqual(Convert.ToHexString(SHA256.HashData(normalized)), c.Hash,
                    $"whole original path-clear actor record length{c.Length}/negotiation{c.Negotiation}/origin{c.Origin[0]:x}");
                rig.Check(Enumerable.Range(0, 4).Select(i => zone.I16(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e)).SequenceEqual(c.NodeRefs),
                    "original actual map negotiation-node reference retirement");
            }
        }
        finally
        {
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length));
            game.mem.Clear(actor, ActorSize);
            game.Actor_ReleaseUnbound(actor);
            game.G_FreeEntity(entity);
        }
    }
}
