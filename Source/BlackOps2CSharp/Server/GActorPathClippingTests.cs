using System.Buffers.Binary;
using System.Security.Cryptography;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-path-clipping")]
    static void ZombiesActorPathClippingRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc(), path = actor + 0x540;
        var zone = game.Database.Memory;
        uint nodes = game.PathNodes;
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        void Initialize()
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
            game.mem.F32(path + 0x3c4) = 512f;
            game.mem.F32(path + 0x3e0) = 11f;
            game.WriteVec(path + 0x3e4, [0f, 0f, 0f]);
            game.WriteVec(entity + GE.r_currentOrigin, [15f, -9f, 32f]);
            game.level_time = 0x7ffffff0;
            for (int i = 0; i < 4; ++i)
                BitConverter.TryWriteBytes(zone.Span(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e, 2), (short)(i + 3));
        }
        void Check(string hash, short[] refs, string owner)
        {
            byte[] normalized = game.mem.Bytes(actor, ActorSize).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(normalized.AsSpan(4, 4), 0x21c56c0);
            rig.CheckEqual(Convert.ToHexString(SHA256.HashData(normalized)), hash, owner + " whole original actor record");
            rig.Check(Enumerable.Range(0, 4).Select(i => zone.I16(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e)).SequenceEqual(refs),
                owner + " original actual loaded map negotiation-node reference ownership");
        }
        try
        {
            foreach (var c in T6ActorPathClippingOracle.TrimCases)
            {
                Initialize();
                game.mem.I16(path + 0x380) = c.Length;
                game.mem.I16(path + 0x382) = 32;
                game.mem.I16(path + 0x384) = c.Dodge;
                game.mem.I16(path + 0x386) = c.Negotiation;
                game.mem.I16(path + 0x388) = c.Lookahead;
                game.mem.U32(path + 0x3d0) = 0x7fffffff;
                game.mem.I32(path + 0x3f0) = 987;
                game.Path_TrimLastNodes(path, c.Count, c.Keep);
                Check(c.Hash, c.NodeRefs, "TrimLastNodes");
            }
            foreach (var c in T6ActorPathClippingOracle.ClipCases)
            {
                Initialize();
                game.mem.I16(path + 0x380) = c.Length;
                game.mem.I16(path + 0x382) = 32;
                game.mem.I16(path + 0x384) = 0;
                game.mem.I16(path + 0x386) = 1;
                game.mem.I16(path + 0x388) = 0;
                game.WriteVec(actor + 0xb34, [0f, 0f, 0f]);
                game.mem.F32(actor + 0xb4c) = c.Radius;
                game.mem.F32(actor + 0xb50) = c.Height;
                game.mem.U32(actor + 0xb58) = 0;
                // Preserve the original fixture NaN bits rather than C#'s sign.
                if (c.Mode == 1) game.mem.U32(path + 0x3e4) = 0x7fc00000;
                if (c.Mode == 2) game.mem.U32(path + 0x3ec) = 0x7fc00000;
                if (c.Mode == 3) game.mem.U32(path + 28) = 0x7fc00000;
                if (c.Mode == 4) game.mem.U32(path + 36) = 0x7fc00000;
                game.Actor_ClipPathToGoal(actor);
                Check(c.Hash, c.NodeRefs, "Actor_ClipPathToGoal/PointAtGoal/TrimLastNodes/ClearPath");
            }
            // Exact live hardware FLD/FSTP outputs from review/x87-hardware.json.
            // Unicorn retains signaling bits here, so its whole-body output is
            // not an authority for this primitive's exceptional-input behavior.
            foreach (bool collapse in new[] { false, true })
            foreach (bool keepGoal in new[] { false, true })
            {
                Initialize();
                game.mem.I16(path + 0x380) = collapse ? (short)2 : (short)4;
                game.mem.I16(path + 0x382) = 4;
                game.mem.I16(path + 0x384) = -1;
                game.mem.I16(path + 0x386) = 0;
                game.mem.I16(path + 0x388) = 0;
                uint input = collapse ? path + 0x3e4 : path + 28;
                game.mem.U32(input) = 0x7f812345;
                game.mem.U32(input + 4) = 0xff812345;
                game.mem.U32(input + 8) = 0x80000000;
                byte[] savedGoal = game.mem.Bytes(path + 0x390, 12).ToArray();
                game.Path_TrimLastNodes(path, 1, keepGoal);
                rig.CheckEqual(game.mem.U32(path), collapse ? 0x7fc12345u : 0x7f812345u,
                    "original x87 collapse quiets positive signaling NaN; memmove preserves it");
                rig.CheckEqual(game.mem.U32(path + 4), collapse ? 0xffc12345u : 0xff812345u,
                    "original x87 collapse quiets negative signaling NaN; memmove preserves it");
                rig.CheckEqual(game.mem.U32(path + 8), 0x80000000u,
                    "original x87 and memmove both retain negative zero");
                if (keepGoal)
                    rig.Check(game.mem.Bytes(path + 0x390, 12).SequenceEqual(savedGoal),
                        "maintain-goal arm retains every prior final-goal byte");
                else
                    rig.Check(game.mem.U32(path + 0x390) == 0x7fc12345 &&
                        game.mem.U32(path + 0x394) == 0xffc12345 && game.mem.U32(path + 0x398) == 0x80000000,
                        "original x87 final-goal copy quiets both signaling payloads and retains negative zero");
            }
            Initialize();
            game.mem.I16(path + 0x380) = 4;
            game.mem.I16(path + 0x382) = 32;
            game.mem.I16(path + 0x386) = 33;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            uint rejected = 0;
            try { game.Path_TrimLastNodes(path, 33, false); }
            catch (T6GameTrap trap) { rejected = trap.Address; }
            rig.Check(rejected == 0x008ff330 && game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                "invalid negotiation owner rejects before any path mutation");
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
