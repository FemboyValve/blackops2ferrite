using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-close-entity")]
    static void ZombiesActorCloseEntityRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        var maxClients = game.Dvar("com_maxclients")!;
        var priorMax = maxClients.Current;
        maxClients.Current.Integer = 1;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint own = game.G_Spawn(), close = game.G_Spawn(), player = T6GameMemory.Ent(0);
        uint actor = game.Actor_Alloc(), other = game.Actor_Alloc();
        uint self = game.Sentient_Alloc(own), playerSentient = game.Sentient_Alloc(player);
        uint client = T6GameMemory.Client(0);
        try
        {
            foreach (var c in ActorCloseFixtures)
            {
                game.EntHandle_SetEnt(actor + 0x9b0, 0); game.EntHandle_SetEnt(other + 0x9b0, 0);
                game.mem.Clear(actor, ActorSize); game.mem.Clear(other, ActorSize);
                game.mem.U32(actor + 4) = own; game.mem.U32(actor + 8) = self;
                game.mem.U32(own + GL.gentity_t.actor) = actor;
                game.mem.U32(close + GL.gentity_t.actor) = c.OtherGameObject ? other : 0;
                game.mem.U32(other + 0x980) = c.Pile ? own : 0;
                game.mem.U32(actor + 0x97c) = c.PileUp ? other : 0;
                game.mem.I32(self + 4) = 2; game.mem.U32(self + 0x64) = 0;
                game.mem.U32(playerSentient + 0x64) = 0; game.mem.I32(playerSentient + 4) = c.Team;
                game.mem.U32(player + GL.gentity_t.sentient) = c.Client ? playerSentient : 0;
                game.mem.U32(player + GL.gentity_t.client) = c.Client ? client : 0;
                game.mem.I32(player + GL.gentity_t.health) = c.Health;
                game.WriteVec(own + GE.r_currentOrigin, [0f, 0f, 0f]);
                game.WriteVec(close + GE.r_currentOrigin, [c.Distance, 0f, 0f]);
                game.WriteVec(player + GE.r_currentOrigin, [c.PlayerX, 0f, 0f]);
                game.WriteVec(client + 0x34, [c.Velocity, 0f, 0f]);
                game.mem.U8(own + GE.r_svFlags) = 0x40;
                game.WriteVec(own + GE.r_maxs, [15f, 15f, 70f]);
                game.mem.I32(actor + 0x984) = c.DontAvoid;
                game.mem.I32(actor + 0x1bf8) = c.Trace;
                game.mem.I32(actor + 0x10) = c.State;
                game.mem.I32(actor + 0x528) = c.Anim;
                game.mem.I16(actor + 0x8c0) = c.Path;
                game.WriteVec(actor + 0x8e8, [c.Look, 0f, 0f]);
                if (c.Handle) game.EntHandle_SetEnt(actor + 0x9b0, close);
                if (c.Reciprocal && c.Handle) game.EntHandle_SetEnt(other + 0x9b0, own);
                var before = new (uint Address, byte[] Expected)[]
                {
                    (actor, game.mem.Bytes(actor, ActorSize).ToArray()),
                    (other, game.mem.Bytes(other, ActorSize).ToArray()),
                    (own, game.mem.Bytes(own, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (close, game.mem.Bytes(close, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (player, game.mem.Bytes(player, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (self, game.mem.Bytes(self, SentientSize).ToArray()),
                    (playerSentient, game.mem.Bytes(playerSentient, SentientSize).ToArray()),
                    (client, game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray()),
                };
                uint expectedClose = c.CloseResult switch { 1 => close, 2 => player, _ => 0 };
                BinaryPrimitives.WriteUInt32LittleEndian(before[0].Expected.AsSpan(0x9b0, 4),
                    expectedClose == 0 ? 0u : (uint)(T6GameMemory.EntNum(expectedClose) + 1));
                BinaryPrimitives.WriteUInt32LittleEndian(before[1].Expected.AsSpan(0x9b0, 4),
                    c.ReciprocalResult ? (uint)(T6GameMemory.EntNum(own) + 1) : 0u);
                game.Actor_UpdateCloseEnt(actor);
                foreach (var record in before)
                    rig.Check(record.Expected.AsSpan().SequenceEqual(game.mem.Bytes(record.Address, record.Expected.Length)),
                        c.Name + ": complete record matches unchanged original with relocated identities and allocator-private index normalization");
                if (expectedClose != 0)
                    rig.Check(game.entHandleLists_[T6GameMemory.EntNum(expectedClose)].Contains(actor + 0x9b0),
                        c.Name + ": actual incoming close handle ownership retained");
            }
            game.EntHandle_SetEnt(actor + 0x9b0, close);
            game.mem.I32(actor + 0x984) = 0; game.mem.I32(actor + 0x1bf8) = 0x2000000;
            game.mem.I32(actor + 0x10) = 1;
            game.WriteVec(close + GE.r_currentOrigin, [10f, 0f, 0f]);
            game.mem.U32(player + GL.gentity_t.sentient) = playerSentient;
            game.mem.I32(playerSentient + 4) = 2;
            game.mem.U32(player + GL.gentity_t.client) = 0;
            byte[] original = game.mem.Bytes(actor, ActorSize).ToArray();
            bool refused = false;
            try { game.Actor_UpdateCloseEnt(actor); }
            catch (T6GameTrap trap) { refused = trap.Address == 0x008fa030; }
            rig.Check(refused && original.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "missing playerstate owner refuses before complete actor mutation");
            game.mem.U32(player + GL.gentity_t.client) = client;
            game.WriteVec(player + GE.r_currentOrigin, [80f, 0f, 0f]);
            game.WriteVec(client + 0x34, [0f, 0f, 0f]);
            game.WriteVec(actor + 0x998, [0f, 0f, 0f]);
            uint node = game.PathNodes;
            var zone = game.Database.Memory;
            byte[] savedNode = zone.Span(node, 0x90).ToArray();
            int savedTime = game.level_time;
            try
            {
                foreach (var fixture in ActorCloseClaimFixtures)
                {
                // Isolated coherent claim fixture: unchanged original transfer
                // receipt authenticates every changed byte. Spatial flags zero
                // make the genuine BanNearNodes owner end after its timer write.
                zone.Span(node, 0x90).Clear();
                BinaryPrimitives.WriteInt16LittleEndian(zone.Span(node + 0x38, 2), -1);
                BinaryPrimitives.WriteInt16LittleEndian(zone.Span(node + 0x3a, 2), -1);
                game.mem.U32(self + 0x64) = node;
                game.mem.U8(self + 0x70) = 1;
                game.mem.U32(playerSentient + 0x64) = 0;
                game.mem.I32(playerSentient + 0x84) = 0;
                game.mem.I32(actor + 0x2b0) = 99;
                game.Sentient_SetNodeHandle(node, self);
                zone.W32(node + 0x48, int.MaxValue);
                game.level_time = 100;
                game.EntHandle_SetEnt(actor + 0x9b0, close);
                game.mem.F32(actor + 0x998) = fixture.NaN ? float.NaN : 0f;
                var records = new (uint Address, byte[] Expected)[]
                {
                    (actor, game.mem.Bytes(actor, ActorSize).ToArray()),
                    (other, game.mem.Bytes(other, ActorSize).ToArray()),
                    (own, game.mem.Bytes(own, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (close, game.mem.Bytes(close, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (player, game.mem.Bytes(player, T6GameMemory.GENTITY_SIZE).ToArray()),
                    (self, game.mem.Bytes(self, SentientSize).ToArray()),
                    (playerSentient, game.mem.Bytes(playerSentient, SentientSize).ToArray()),
                    (client, game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray()),
                };
                byte[] expectedNode = zone.Span(node, 0x90).ToArray();
                var expectedRecords = new Dictionary<string, byte[]>
                {
                    ["actor"] = records[0].Expected, ["otherActor"] = records[1].Expected,
                    ["ownEntity"] = records[2].Expected, ["closeEntity"] = records[3].Expected,
                    ["playerEntity"] = records[4].Expected, ["self"] = records[5].Expected,
                    ["playerSentient"] = records[6].Expected, ["client"] = records[7].Expected,
                    ["node"] = expectedNode,
                };
                foreach (var patch in fixture.Patches)
                {
                    byte[] expected = expectedRecords[patch.Record];
                    if (patch.Relocation == "") patch.Bytes.CopyTo(expected, patch.Offset);
                    else BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(patch.Offset, 4), patch.Relocation switch
                    {
                        "playerHandle" => (uint)(T6GameMemory.EntNum(player) + 1),
                        "playerSentientHandle" => (playerSentient - T6GameMemory.SentientsAddress) / SentientSize + 1,
                        "node" => node,
                        "zero" => 0,
                        _ => throw new InvalidOperationException("Unknown generated oracle relocation"),
                    });
                }
                game.Actor_UpdateCloseEnt(actor);
                foreach (var record in records)
                    rig.Check(record.Expected.AsSpan().SequenceEqual(game.mem.Bytes(record.Address, record.Expected.Length)),
                        fixture.Name + ": whole record matches generated unchanged original differential");
                rig.Check(expectedNode.AsSpan().SequenceEqual(zone.Span(node, 0x90)),
                    fixture.Name + ": whole node and normalized incoming sentient handle match original");
                rig.Check(game.entHandleLists_[T6GameMemory.EntNum(player)].Contains(actor + 0x9b0),
                    fixture.Name + ": real incoming player close handle registration");
                }
                // Genuine authored spatial leaf: the claim's BanNearNodes query
                // visits a mover-parented node (spawnflags 0x100) via get_pathnode_parent
                // (006e4e10) and completes the claim transfer cleanly without trapping.
                uint path = game.GameWorldMpPath();
                uint root = zone.U32(path + (uint)L.PathData.nodeTree);
                uint NonemptyLeaf(uint branch)
                {
                    if (branch == 0) return 0;
                    if (zone.I32(branch) < 0) return zone.I32(branch + 8) > 0 ? branch : 0;
                    uint left = NonemptyLeaf(zone.U32(branch + 8));
                    return left != 0 ? left : NonemptyLeaf(zone.U32(branch + 0xc));
                }
                uint tree = NonemptyLeaf(root);
                if (tree == 0) throw new InvalidOperationException("Claim fixture requires an authored nonempty spatial leaf");
                // Reuse an authored leaf's index storage; no injected query owner.
                byte[] savedTree = zone.Span(tree, 16).ToArray();
                uint list = zone.U32(tree + 0xc);
                byte[] savedList = zone.Span(list, 2).ToArray();
                try
                {
                    zone.W32(path + (uint)L.PathData.nodeTree, tree);
                    zone.W32(tree + 8, 1); BinaryPrimitives.WriteUInt16LittleEndian(zone.Span(list, 2), 0);
                    zone.W32(node + 4, 0x8100);
                    game.Path_SetupNodeParent(node, T6GameMemory.EntNum(close), 0f, 0f, 0f);
                    game.mem.F32(actor + 0x998) = 0f;
                    game.mem.U32(self + 0x64) = node; game.mem.U8(self + 0x70) = 1;
                    game.mem.U32(playerSentient + 0x64) = 0;
                    game.mem.I32(playerSentient + 0x84) = 0;
                    game.mem.I32(actor + 0x2b0) = 99; game.Sentient_SetNodeHandle(node, self);
                    zone.W32(node + 0x48, int.MaxValue);
                    game.EntHandle_SetEnt(actor + 0x9b0, close);
                    rig.CheckEqual(game.GetPathnodeParent(node).EntNum, T6GameMemory.EntNum(close),
                        "get_pathnode_parent resolves mover-parented node to its owning entity number");
                    game.Actor_UpdateCloseEnt(actor);
                    rig.CheckEqual(game.mem.U32(self + 0x64), 0u,
                        "authored spatial-tree mover parent relinquishes previous sentient claim");
                    rig.CheckEqual(game.mem.U32(playerSentient + 0x64), node,
                        "authored spatial-tree mover parent completes player sentient claim");
                    rig.CheckEqual(game.mem.I32(playerSentient + 0x84), game.level_time + 0x992,
                        "authored spatial-tree mover parent runs BanNearNodes timer update");
                    rig.CheckEqual(game.mem.U16(actor + 0x9b0), (ushort)(T6GameMemory.EntNum(player) + 1),
                        "authored spatial-tree mover parent updates close entity handle to player");
                    rig.Check(game.entHandleLists_[T6GameMemory.EntNum(player)].Contains(actor + 0x9b0),
                        "authored spatial-tree mover parent registers incoming player handle");
                }
                finally
                {
                    game.Path_ClearParentedNodes();
                    zone.W32(path + (uint)L.PathData.nodeTree, root);
                    savedTree.CopyTo(zone.Span(tree, 16)); savedList.CopyTo(zone.Span(list, 2));
                }
            }
            finally
            {
                savedNode.CopyTo(zone.Span(node, 0x90)); game.level_time = savedTime;
                game.mem.U32(self + 0x64) = game.mem.U32(playerSentient + 0x64) = 0;
            }
            uint secondPlayer = T6GameMemory.Ent(1), secondClient = T6GameMemory.Client(1);
            uint secondSentient = game.Sentient_Alloc(secondPlayer);
            game.mem.I32(secondSentient + 4) = 2;
            game.mem.U32(secondPlayer + GL.gentity_t.actor) = 0;
            game.mem.U32(secondPlayer + GL.gentity_t.sentient) = secondSentient;
            game.mem.U32(secondPlayer + GL.gentity_t.client) = secondClient;
            game.WriteVec(secondClient + 0x34, [0f, 0f, 0f]);
            game.WriteVec(secondPlayer + GE.r_currentOrigin, [35f, 0f, 0f]);
            maxClients.Current.Integer = 2;
            game.EntHandle_SetEnt(actor + 0x9b0, secondPlayer);
            byte[] multiBefore = game.mem.Bytes(actor, ActorSize).ToArray();
            game.Actor_UpdateCloseEnt(actor);
            rig.CheckEqual(game.mem.U16(actor + 0x9b0), (ushort)2,
                "unchanged original ordered two-client contact reprocesses later original close player");
            rig.Check(multiBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "ordered two-client original contact round trip restores whole actor record");
            game.mem.U32(secondPlayer + GL.gentity_t.client) = 0;
            original = game.mem.Bytes(actor, ActorSize).ToArray(); refused = false;
            try { game.Actor_UpdateCloseEnt(actor); }
            catch (T6GameTrap trap) { refused = trap.Address == 0x008fa030; }
            rig.Check(refused && original.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "later original close client preflights before earlier player's handle replacement");
        }
        finally
        {
            game.EntHandle_SetEnt(actor + 0x9b0, 0); game.EntHandle_SetEnt(other + 0x9b0, 0);
            game.mem.U32(own + GL.gentity_t.actor) = game.mem.U32(close + GL.gentity_t.actor) = 0;
            game.G_FreeEntity(own); game.G_FreeEntity(close);
            game.mem.Clear(actor, ActorSize); game.mem.Clear(other, ActorSize);
            game.G_InitActors(); maxClients.Current = priorMax;
        }
    }
}
