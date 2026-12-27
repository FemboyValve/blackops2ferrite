using System.Buffers.Binary;
using System.Security.Cryptography;
using T6.Content.Gsc;
using T6.Content.Loader;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-node-claim-composition")]
    static void ZombiesActorNodeClaimCompositionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), enemy = game.Sentient_Alloc(other);
        uint actor = game.Actor_Alloc(), enemyActor = game.Actor_Alloc();
        var zone = game.Database.Memory; uint nodes = game.PathNodes;
        int count = zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount), oldCount = game.PathNodesInUse;
        byte[] savedNodes = zone.Span(nodes, count * L.pathnode_t.Size).ToArray();
        var savedLinks = new List<(uint Address, byte[] Bytes)>();
        for (int i = 0; i < count; ++i)
        {
            uint node = PathNodeAt(nodes, i), links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            int linkCount = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            if (links != 0 && linkCount != 0) savedLinks.Add((links, zone.Span(links, linkCount * L.pathlink_s.Size).ToArray()));
        }
        var inst = game.inst; var priorMemory = inst.scriptMemory;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        const uint code = 0x1000;
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "actual node relinquishment entity wait"); memory.Span(code, 32).Clear();
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams; memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const["node_relinquished"]);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf; memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        ushort thread = 0;
        try
        {
            game.PathNodesInUse = count; game.Path_InitBotNodes();
            game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = self;
            game.mem.U32(enemyActor + 4) = other; game.mem.U32(enemyActor + 8) = enemy;
            game.mem.U32(entity + GL.gentity_t.actor) = actor; game.mem.U32(other + GL.gentity_t.actor) = enemyActor;
            game.mem.I32(self + 4) = game.mem.I32(enemy + 4) = 2; game.level_time = 100;
            uint linked = 0;
            for (int i = 0; i < count; ++i)
            {
                uint n = PathNodeAt(nodes, i);
                // MP authored Path nodes are valid nearest-query inputs even
                // when their type is outside the actor cover-claim mask. Claim
                // type/flags are supplied only after the genuine query below.
                int type = zone.I32(n);
                if (type > 0 && type < 32 && game.PathNodeLinkCount(n) != 0 && (zone.U32(n + 4) & 0x100) == 0)
                { linked = n; break; }
            }
            if (linked == 0) throw new InvalidOperationException("claim composition requires a real linked authored map node");
            game.WriteVec(entity + GE.r_currentOrigin, [zone.F32(linked + 0x18), zone.F32(linked + 0x1c), zone.F32(linked + 0x20)]);
            uint nearest = game.Sentient_NearestNode(self);
            rig.Check(nearest != 0 && game.mem.U8(self + 0x71) == 0,
                "claim maintenance receives nearest node produced by real authored map query");
            // Supply claimable flags as an isolated policy fixture; coordinates,
            // tree, links, query and subsequent BanNearNodes remain actual map owners.
            zone.W32(nearest + 4, (zone.U32(nearest + 4) | 0x8000) & ~0x40u);
            zone.W32(nearest, 2); zone.W32(nearest + 0x48, 0); zone.W32(nearest + 0x50, 0);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nearest + 0x38, 2), -1);
            game.mem.I32(actor + 0x1bc8) = 1;
            game.Actor_CheckNodeClaim(actor);
            rig.Check(game.mem.U32(self + 0x64) == nearest && game.Path_GetNodeOwner(nearest) == self,
                "whole actor claim maintenance and BanNearNodes consume actual query result");
            byte[] retained = game.mem.Bytes(self, SentientSize).ToArray();
            game.Actor_CheckNodeClaim(actor);
            rig.Check(game.mem.Bytes(self, SentientSize).SequenceEqual(retained), "near claimed node retains owners without re-claiming");
            game.WriteVec(entity + GE.r_currentOrigin, [zone.F32(nearest + 0x18) + 100f, zone.F32(nearest + 0x1c), zone.F32(nearest + 0x20)]);
            game.mem.I32(actor + 0x96c) = 101;
            game.Actor_CheckNodeClaim(actor);
            rig.CheckEqual(game.mem.U32(self + 0x64), nearest, "team wait retains distant real claim until signed deadline");
            game.Sentient_ClaimNode(self, 0);

            // Real VM notification on the whole steal -> relinquish chain.
            zone.Span(nodes, L.pathnode_t.Size * 3).Clear();
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x38, 2), -1);
            game.WriteVec(entity + GE.r_currentOrigin, [0f, 0f, 0f]); game.WriteVec(other + GE.r_currentOrigin, [100f, 0f, 0f]);
            game.Path_ClaimNode(nodes, enemy);
            thread = GscVm.Scr_ExecEntThreadNum(inst, game.mem.I32(other + GE.s_number), 0, code, 0, 0);
            rig.Check((inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) == VarType.VAR_NOTIFY_THREAD,
                "real node-relinquished VM wait owns the prior claim entity");
            rig.Check(game.Path_CanClaimNode(nodes, self), "whole CanClaim steals eligible distant actor claim");
            rig.Check(game.mem.U32(enemy + 0x64) == 0 && zone.U32(nodes + 0x44) == 0 &&
                (inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) != VarType.VAR_NOTIFY_THREAD,
                "steal releases actual owner and wakes real node-relinquished script wait");
            GscVm.Scr_IncTime(inst); GscVariable.RemoveRefToObject(inst, thread); thread = 0;

            game.Path_ClaimNode(nodes, enemy); zone.W32(nodes + 4, 0x40);
            game.Sentient_ClaimNode(self, nodes);
            rig.Check(game.mem.U32(enemy + 0x64) == 0 && game.mem.U32(self + 0x64) == nodes && game.Path_GetNodeOwner(nodes) == self,
                "whole priority force claim invalidates and retires competing real sentient claim");
            rig.CheckEqual(zone.U32(nodes + 0x50), 5100u, "force claim preserves competing-team invalid timestamp");
            game.level_time = int.MaxValue - 1;
            game.Path_RelinquishNode(self, 5);
            rig.CheckEqual(zone.U32(nodes + 0x48), unchecked((uint)(int.MinValue + 3)), "timed relinquishment retains original signed time wrap");
        }
        finally
        {
            if (thread != 0) { GscVm.Scr_NotifyNum(inst, game.mem.I32(other + GE.s_number), 0, game.scr_const["node_relinquished"], 0); GscVm.Scr_IncTime(inst); GscVariable.RemoveRefToObject(inst, thread); }
            game.mem.U32(entity + GL.gentity_t.actor) = game.mem.U32(other + GL.gentity_t.actor) = 0;
            game.mem.U32(self + 0x64) = game.mem.U32(enemy + 0x64) = 0;
            game.mem.Clear(actor, ActorSize); game.mem.Clear(enemyActor, ActorSize);
            game.Actor_ReleaseUnbound(actor); game.Actor_ReleaseUnbound(enemyActor);
            game.Sentient_Free(self); game.Sentient_Free(enemy);
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length)); game.PathNodesInUse = oldCount;
            foreach (var saved in savedLinks) saved.Bytes.CopyTo(zone.Span(saved.Address, saved.Bytes.Length));
            memory.Unmap(code); inst.scriptMemory = priorMemory;
            game.G_FreeEntity(entity); game.G_FreeEntity(other);
        }
    }

    [HudSuite("zombies-actor-node-claim-policy")]
    static void ZombiesActorNodeClaimPolicyRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), enemy = game.Sentient_Alloc(other);
        uint actor = game.Actor_Alloc(), enemyActor = game.Actor_Alloc();
        var zone = game.Database.Memory; uint nodes = game.PathNodes;
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        uint Node(int i) => nodes + (uint)(i * L.pathnode_t.Size);
        uint Owner(int i) => i == 0 ? 0 : i == 1 ? self : enemy;
        void Handle(uint node, int owner) => game.Sentient_SetNodeHandle(node, Owner(owner));
        try
        {
            foreach (var c in GActorNodeClaimOracle.Policies)
            {
                zone.Span(nodes, L.pathnode_t.Size * 4).Clear();
                game.mem.Clear(actor, ActorSize); game.mem.Clear(enemyActor, ActorSize);
                game.mem.U32(entity + GL.gentity_t.actor) = actor; game.mem.U32(other + GL.gentity_t.actor) = enemyActor;
                game.mem.I32(self + 4) = 2; game.mem.I32(enemy + 4) = c.Mode == 5 ? 3 : 2;
                game.mem.U32(self + 0x64) = c.Mode == 4 ? Node(1) : 0;
                game.mem.I32(enemyActor + 0x10) = c.Mode == 6 ? 6 : 1;
                BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x38, 2), 1);
                BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x3a, 2), 2);
                BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x6a, 2), (short)c.Overlap);
                Handle(nodes, c.Primary); Handle(Node(1), c.First); Handle(Node(2), c.Second);
                game.WriteVec(entity + GE.r_currentOrigin, [c.Mode == 2 ? 30f : 0f, 0f, 0f]);
                game.WriteVec(other + GE.r_currentOrigin, [c.Mode == 1 ? 0f : 100f, 0f, 0f]);
                game.mem.U8(actor + 0x520) = c.Mode == 3 ? (byte)1 : c.Mode == 7 ? (byte)2 : c.Mode == 8 ? (byte)255 : (byte)0;
                rig.CheckEqual(game.Path_GetNodeOwner(nodes), Owner(c.Owner), "whole original direct/overlap owner resolution");
                rig.CheckEqual(game.Path_IsOnlyOwner(nodes, self), c.Only, "whole original all-overlap sole-owner policy");
                rig.CheckEqual(game.Path_CanStealNode(nodes, self), c.Steal, "whole original claimed/moving/near-node steal policy");
                rig.CheckEqual(game.Path_CanStealPriorityNode(nodes, self), c.Priority, "whole original team/state/distance priority steal policy");
            }
        }
        finally
        {
            game.mem.U32(entity + GL.gentity_t.actor) = game.mem.U32(other + GL.gentity_t.actor) = 0;
            game.mem.U32(self + 0x64) = game.mem.U32(enemy + 0x64) = 0;
            game.mem.Clear(actor, ActorSize); game.mem.Clear(enemyActor, ActorSize);
            game.Actor_ReleaseUnbound(actor); game.Actor_ReleaseUnbound(enemyActor);
            game.Sentient_Free(self); game.Sentient_Free(enemy);
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length));
            game.G_FreeEntity(entity); game.G_FreeEntity(other);
        }
    }

    [HudSuite("zombies-actor-node-claim-lifecycle")]
    static void ZombiesActorNodeClaimLifecycleRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), self = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        var zone = game.Database.Memory; uint nodes = game.PathNodes;
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        int savedCount = game.PathNodesInUse;
        game.PathNodesInUse = zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount);
        uint Node(int i) => nodes + (uint)(i * L.pathnode_t.Size);
        void I16(uint p, short value) => BinaryPrimitives.WriteInt16LittleEndian(zone.Span(p, 2), value);
        try
        {
            foreach (var c in GActorNodeClaimOracle.Claims)
            {
                zone.Span(nodes, L.pathnode_t.Size * 4).Clear();
                game.mem.U32(self + 0x64) = game.mem.U32(self + 0x68) = 0; game.mem.I32(self + 0x84) = 0;
                game.mem.I32(self + 4) = 2; game.level_time = 100;
                I16(nodes + 0x38, (short)c.First); I16(nodes + 0x3a, (short)c.Second);
                I16(Node(1) + 0x6a, (short)c.Count1); I16(Node(2) + 0x6a, (short)c.Count2);
                zone.W32(nodes + 4, c.Priority == 0 ? 0u : 0x40u); zone.W32(nodes + 0x48, (uint)c.Free);
                game.Sentient_ClaimNode(self, nodes);
                rig.CheckEqual(game.mem.U32(self + 0x64), c.Claimed ? nodes : 0, "whole original claim/priority transition");
                rig.CheckEqual(game.mem.I32(self + 0x84), c.Ban, "whole original ban timestamp including declined priority claim");
                for (int i = 0; i < 4; ++i)
                {
                    rig.CheckEqual(game.Sentient_NodeHandleOwner(zone.U16(Node(i) + 0x44)), c.Owners[i] == 0 ? 0 : self,
                        "original incoming sentient handle ownership on actual loaded node");
                    rig.CheckEqual(zone.U32(Node(i) + 0x48), c.Times[i], "original node/overlap free timestamp");
                    rig.CheckEqual(zone.I16(Node(i) + 0x6a), c.Refs[i], "original signed wrapping overlap reference count");
                }
            }

            // Genuine claim -> delayed relinquishment -> slot retirement. Incoming
            // owner handles must be cleared even though the sentient no longer claims.
            zone.Span(nodes, L.pathnode_t.Size * 4).Clear();
            I16(nodes + 0x38, 1); I16(nodes + 0x3a, 2);
            game.mem.U32(self + 0x64) = 0; game.mem.I32(self + 4) = 2; game.level_time = 100;
            game.Path_ClaimNode(nodes, self);
            game.mem.U32(entity + GL.gentity_t.actor) = actor; game.mem.I32(actor + 0x2b0) = 37;
            game.Path_RelinquishNode(self, 5000);
            rig.Check(game.mem.U32(self + 0x64) == 0 && game.mem.I32(actor + 0x2b0) == 0 && game.mem.U8(self + 0x70) == 0,
                "real relinquishment clears claimed/cache/actor override owners");
            for (int i = 0; i < 3; ++i)
                rig.Check(zone.U32(Node(i) + 0x48) == 5100 && game.Path_GetNodeOwner(Node(i)) == self,
                    "delayed relinquishment retains actual incoming node/overlap owner until slot retirement");
            rig.Check(zone.I16(Node(1) + 0x6a) == 0 && zone.I16(Node(2) + 0x6a) == 0,
                "relinquishment retires both real overlap references");
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(self);
            for (int i = 0; i < 3; ++i)
                rig.CheckEqual(zone.U32(Node(i) + 0x44), 0u, "sentient retirement clears all real delayed incoming handles");
            uint reused = game.Sentient_Alloc(entity);
            rig.CheckEqual(reused, self, "retired sentient pool slot is naturally reused");
            rig.Check(game.Path_GetNodeOwner(nodes) == 0 && game.Path_GetNodeOwner(Node(1)) == 0,
                "old delayed node references never bind a reused sentient slot");
        }
        finally
        {
            game.mem.U32(entity + GL.gentity_t.actor) = 0; game.mem.U32(self + 0x64) = 0;
            game.mem.Clear(actor, ActorSize); game.Actor_ReleaseUnbound(actor);
            if (game.mem.U8(self + 0x80) != 0) game.Sentient_Free(self);
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length)); game.PathNodesInUse = savedCount;
            game.G_FreeEntity(entity);
        }
    }

    [HudSuite("zombies-actor-node-claim-close-path")]
    static void ZombiesActorNodeClaimClosePathRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn(), self = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        var zone = game.Database.Memory; uint nodes = game.PathNodes;
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        int savedTime = game.level_time;
        uint path = actor + 0x540;
        try
        {
            foreach (var c in GActorNodeClaimOracle.Clears)
            {
                game.level_time = 100; // Original Path_Clear writes this clock at actor+0x918.
                for (uint i = 0; i < ActorSize; ++i) game.mem.U8(actor + i) = unchecked((byte)(i * 17 + 3));
                game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = self;
                game.mem.U32(self + 0x64) = nodes;
                game.mem.U32(actor + 0x9b0) = 0; game.EntHandle_SetEnt(actor + 0x9b0, other);
                zone.Span(nodes, L.pathnode_t.Size * 4).Clear();
                for (int i = 0; i < 32; ++i)
                {
                    uint point = path + (uint)(i * 28);
                    game.WriteVec(point, [i * 13f, i * 7f, i * 2f]); game.WriteVec(point + 12, [.8f, .6f, 21f]);
                    game.mem.U32(point + 24) = (uint)(i % 4);
                }
                game.mem.I16(path + 0x380) = (short)c.Length; game.mem.I16(path + 0x382) = 32;
                game.mem.I16(path + 0x384) = 0; game.mem.I16(path + 0x386) = 1; game.mem.I16(path + 0x388) = 0;
                game.mem.F32(path + 0x3c4) = 512f; game.mem.F32(path + 0x3e0) = 11f; game.WriteVec(path + 0x3e4, [0f, 0f, 0f]);
                game.WriteVec(entity + GE.r_currentOrigin, [15f, -9f, 32f]);
                game.WriteVec(other + GE.r_currentOrigin, [c.Mode == 2 ? float.NaN : c.CloseX, 0f, c.Mode == 1 ? float.NaN : c.CloseZ]);
                game.WriteVec(actor + 0x8d0, [c.GoalX, 0f, 0f]);
                for (int i = 0; i < 4; ++i)
                    BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e, 2), (short)(i + 3));
                game.Actor_CheckClearNodeClaimCloseEnt(actor);
                byte[] actual = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(actual.AsSpan(4, 4), 0x21c56c0);
                BinaryPrimitives.WriteUInt32LittleEndian(actual.AsSpan(8, 4), 0x2334658);
                // Retain original dirty infoIndex bytes: original handle fixture
                // changes only the number WORD, while managed registration owns both.
                BinaryPrimitives.WriteUInt16LittleEndian(actual.AsSpan(0x9b0, 2), 2);
                actual[0x9b2] = unchecked((byte)(0x9b2 * 17 + 3)); actual[0x9b3] = unchecked((byte)(0x9b3 * 17 + 3));
                rig.CheckEqual(Convert.ToHexString(SHA256.HashData(actual)), c.Hash,
                    "whole unchanged original close-entity claim path-retirement actor record");
                for (int i = 0; i < 4; ++i)
                    rig.CheckEqual(zone.I16(nodes + (uint)(i * L.pathnode_t.Size) + 0x6e), c.Refs[i],
                        "whole unchanged original close-entity negotiation-node reference retirement");
            }
        }
        finally
        {
            game.EntHandle_SetEnt(actor + 0x9b0, 0); game.mem.U32(self + 0x64) = 0;
            game.mem.Clear(actor, ActorSize); game.Actor_ReleaseUnbound(actor); game.Sentient_Free(self);
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length)); game.G_FreeEntity(entity); game.G_FreeEntity(other);
            game.level_time = savedTime;
        }
    }
}
