using T6.Content.Loader;
using T6.Content.LuiCod;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-claimed-node")]
    static void ZombiesActorClaimedRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), volume = game.G_Spawn(), sentient = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        uint node = game.PathNodes;
        var zone = game.Database.Memory;
        byte[] savedNode = zone.Span(node, L.pathnode_t.Size).ToArray();
        float F(uint v) => BitConverter.UInt32BitsToSingle(v);
        game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = sentient;
        game.mem.U32(sentient + 0x64) = node;
        try
        {
            foreach (var c in T6ActorClaimOracle.Cases)
            {
                game.mem.U8(actor + 0x341) = c.Keep; game.mem.U8(actor + 0x342) = c.Conditional;
                game.WriteVec(entity + GE.r_currentOrigin, c.Origin.Select(F).ToArray());
                for (int i = 0; i < 3; ++i) zone.W32(node + 0x18 + (uint)(i * 4), c.Node[i]);
                for (int i = 0; i < 2; ++i) game.mem.U32(actor + 0x998 + (uint)(i * 4)) = c.Offset[i];
                game.WriteVec(actor + 0xb34, c.Goal.Select(F).ToArray());
                game.mem.U32(actor + 0xb4c) = c.Radius; game.mem.U32(actor + 0xb50) = c.Height;
                game.mem.U32(actor + 0xb58) = c.Volume == 0 ? 0 : volume;
                game.mem.U8(volume + GE.r_svFlags) = 0x20;
                game.WriteVec(volume + GE.r_currentOrigin, [c.Volume == 1 ? 0f : 1000f, 0f, -20f]);
                game.WriteVec(volume + GE.r_maxs, [40f, 40f, 100f]);
                rig.CheckEqual(game.Actor_AtClaimNode(actor), c.Expected, c.Name + ": original claimed-node/retention/real-volume result");
                rig.CheckEqual(game.mem.U8(actor + 0x342), c.After, c.Name + ": original conditional-retention mutation");
            }
        }
        finally { savedNode.CopyTo(zone.Span(node, savedNode.Length)); }
    }

    [HudSuite("zombies-sentient-nearest-node")]
    static void ZombiesSentientNearestRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        var zone = game.Database.Memory;
        uint nodes = game.PathNodes;
        int authoredCount = zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount);
        if (authoredCount < 4) throw new InvalidOperationException("nearest-node CPU fixtures require four loaded map nodes");
        byte[] savedNodes = zone.Span(nodes, L.pathnode_t.Size * 4).ToArray();
        var wideDvar = game.Dvar("zombie_double_wide_checks")!;
        bool oldWide = game.DvarBool("zombie_double_wide_checks");
        uint entity = game.G_Spawn(), sentient = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        uint Node(int i) => i < 0 ? 0 : nodes + (uint)(i * L.pathnode_t.Size);
        float F(uint v) => BitConverter.UInt32BitsToSingle(v);
        try
        {
            foreach (var c in T6SentientNavigationOracle.Cases)
            {
                game.mem.U32(entity + GE.client) = c.Client ? T6GameMemory.Client(0) : 0;
                game.mem.U32(entity + GL.gentity_t.actor) = c.Actor ? actor : 0;
                game.mem.U32(sentient + 0x6c) = Node(c.Old);
                game.mem.U8(sentient + 0x70) = c.Valid; game.mem.U8(sentient + 0x71) = c.Bad;
                game.WriteVec(entity + GE.r_currentOrigin, c.Origin.Select(F).ToArray());
                game.WriteVec(sentient + 0x74, c.Check.Select(F).ToArray());
                game.mem.F32(actor + 0x1be8) = F(c.Hull[0]); game.mem.F32(actor + 0x1bf0) = F(c.Hull[1]);
                game.Dvars.Dvar_SetBoolFromSource(wideDvar, c.Wide, DvarSetSource.Internal);
                for (int i = 0; i < 4; ++i)
                    for (int j = 0; j < 3; ++j) zone.W32(Node(i) + 0x18 + (uint)(j * 4), c.Positions[i][j]);
                int callCount = 0;
                uint Query(float[] origin, PathSortEntry[] candidates, float radius, out int count,
                    int ignoreEntity, float hullRadius, float hullHeight, uint flags)
                {
                    var response = c.Responses[callCount];
                    uint[] actual = [0xfffffffe, BitConverter.SingleToUInt32Bits(radius), 0, 64, 0,
                        (uint)ignoreEntity, BitConverter.SingleToUInt32Bits(hullRadius), BitConverter.SingleToUInt32Bits(hullHeight), flags];
                    var expected = c.Calls[callCount++].ToArray();
                    // The original fixture entity number is123; map allocation owns the actual number.
                    if (expected[5] == 123) expected[5] = (uint)game.mem.I32(entity + GE.s_number);
                    rig.Check(actual.SequenceEqual(expected), c.Name + ": original dependent query arguments");
                    rig.Check(origin.Select(BitConverter.SingleToUInt32Bits).SequenceEqual(c.Origin), c.Name + ": original query position");
                    count = response.Candidates.Length;
                    for (int i = 0; i < count; ++i) candidates[i].Node = Node(response.Candidates[i]);
                    return Node(response.Result);
                }
                uint actualNode = game.Sentient_NearestNode(sentient, Query);
                rig.CheckEqual(actualNode, Node(c.Node), c.Name + ": unchanged original return node");
                rig.CheckEqual(game.mem.U8(sentient + 0x70), c.ExpectedValid, c.Name + ": original valid flag");
                rig.CheckEqual(game.mem.U8(sentient + 0x71), c.ExpectedBad, c.Name + ": original bad flag");
                rig.Check(Enumerable.Range(0, 3).Select(i => game.mem.U32(sentient + 0x74 + (uint)(i * 4))).SequenceEqual(c.ExpectedCheck),
                    c.Name + ": original cached position bits");
                rig.CheckEqual(callCount, c.Calls.Length, c.Name + ": original query count");
            }
        }
        finally
        {
            savedNodes.CopyTo(zone.Span(nodes, savedNodes.Length));
            game.Dvars.Dvar_SetBoolFromSource(wideDvar, oldWide, DvarSetSource.Internal);
        }

        // Real production query against the unchanged loaded map's authored
        // graph, node coordinates and links; no injected query or fabricated graph.
        int savedCount = game.PathNodesInUse;
        byte[] authoredNodes = zone.Span(nodes, L.pathnode_t.Size * authoredCount).ToArray();
        var authoredLinks = new List<(uint Address, byte[] Bytes)>();
        for (int i = 0; i < authoredCount; ++i)
        {
            uint node = Node(i);
            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            int count = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            if (links != 0 && count != 0)
                authoredLinks.Add((links, zone.Span(links, count * L.pathlink_s.Size).ToArray()));
        }
        try
        {
            game.PathNodesInUse = authoredCount; // HUD fixture omits map path-entity spawn.
            game.Path_InitBotNodes(); // Actual startup initializes authored link counts.
            uint linked = 0;
            for (int i = 0; i < authoredCount; ++i)
            {
                uint node = Node(i);
                int type = zone.I32(node);
                if (type > 0 && type < 32 && game.PathNodeLinkCount(node) != 0 && (zone.U32(node + 4) & 0x100) == 0)
                { linked = node; break; }
            }
            if (linked == 0) throw new InvalidOperationException("loaded map has no eligible linked node for production nearest-node composition");
            game.mem.U32(entity + GE.client) = 0;
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U8(sentient + 0x70) = 0;
            float[] origin = [zone.F32(linked + 0x18), zone.F32(linked + 0x1c), zone.F32(linked + 0x20)];
            game.WriteVec(entity + GE.r_currentOrigin, origin);
            uint actual = game.Sentient_NearestNode(sentient);
            rig.Check(actual != 0 && game.mem.U8(sentient + 0x71) == 0,
                "production nearest-node refresh traverses the actual authored map graph successfully");
            game.Actor_ValidateThreatNode(actual);
            rig.CheckEqual(game.Sentient_ThreatNearestNode(sentient), actual, "threat consumes the actual refreshed map-node owner");
        }
        finally
        {
            authoredNodes.CopyTo(zone.Span(nodes, authoredNodes.Length));
            foreach (var link in authoredLinks) link.Bytes.CopyTo(zone.Span(link.Address, link.Bytes.Length));
            game.PathNodesInUse = savedCount;
        }
    }
}
