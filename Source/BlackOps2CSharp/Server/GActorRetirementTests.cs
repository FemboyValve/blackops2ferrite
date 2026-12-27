using System.Buffers.Binary;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-retirement")]
    static void ActorRetirementAnimationThreadRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), entity = game.G_Spawn(), sentient = game.Sentient_Alloc(entity);
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var inst = game.inst;
        var priorMemory = inst.scriptMemory;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        const uint code = 0x1000;
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "published actor retirement wait/notify fixture");
        memory.Span(code, 32).Clear();
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const["killanimscript"]);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf;
        memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        try
        {
            uint descriptor = game.Actor_RegisterAnimationScript(new(code, 0, 0));
            game.mem.U32(actor + 0x508) = descriptor;
            ushort thread = GscVm.Scr_ExecEntThreadNum(inst, game.mem.I32(entity + GE.s_number), 0, code, 0, 0);
            game.mem.U16(actor + 0x504) = thread;
            game.mem.U32(actor + 0x2b0) = 123;
            rig.Check(game.Scr_IsSystemActive() && ThreadType(thread) == VarType.VAR_NOTIFY_THREAD,
                "published retirement fixture owns a real active entity animation wait thread");
            game.G_FreeEntity(entity);
            rig.Check(game.mem.U16(actor + 0x504) == 0 && game.mem.U32(actor + 0x508) == 0 &&
                game.mem.U32(actor + 0x50c) == descriptor && game.mem.U32(actor + 0x2b0) == 0 &&
                ThreadType(thread) != VarType.VAR_NOTIFY_THREAD,
                "normal actor entity retirement notifies and releases its retained animation thread before freeing the actor");
            GscVm.Scr_IncTime(inst);
            rig.Check(ThreadType(thread) == VarType.VAR_FREE,
                "retired actor animation thread completes and releases its final VM reference");
        }
        finally
        {
            if ((game.mem.U32(actor) & 1) != 0) game.G_FreeEntity(entity);
            memory.Unmap(code);
            inst.scriptMemory = priorMemory;
            game.G_InitActors();
        }
        uint ThreadType(ushort thread) => inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK;
    }

    [HudSuite("zombies-actor-retirement")]
    static void ActorRetirementPathClaimRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), entity = game.G_Spawn(), sentient = game.Sentient_Alloc(entity);
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var zone = game.Database.Memory;
        uint nodes = game.PathNodes;
        byte[] original = zone.Span(nodes, 3 * L.pathnode_t.Size).ToArray();
        int previousCount = game.PathNodesInUse;
        try
        {
            game.PathNodesInUse = 3;
            uint path = actor + 0x540;
            game.mem.U16(path + 0x380) = game.mem.U16(path + 0x382) = 3;
            game.mem.U16(path + 0x386) = 1;
            game.mem.I32(path + 0x1c + 0x18) = 1;
            game.mem.F32(path + 0x1c + 0x14) = 1;
            game.mem.F32(path + 2 * 0x1c) = 10;
            game.mem.F32(path + 0x3c4) = 0;
            game.mem.U32(actor + 0x970) = 123;
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + L.pathnode_t.Size + 0x6e, 2), 5);
            game.mem.U32(sentient + 0x64) = nodes;
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x38, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 0x3a, 2), 2);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + L.pathnode_t.Size + 0x6a, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodes + 2 * L.pathnode_t.Size + 0x6a, 2), 2);
            foreach (int i in new[] { 0, 1, 2 }) zone.W32(nodes + (uint)(i * L.pathnode_t.Size) + 0x44, 0x12340001);
            game.G_FreeEntity(entity);
            rig.Check(game.mem.U32(path + 0x380) == 0 && game.mem.U16(path + 0x386) == 0 &&
                game.mem.U16(path + 0x38a) == 0xffff && game.mem.U32(actor + 0x970) == 0 &&
                zone.I16(nodes + L.pathnode_t.Size + 0x6e) == 4,
                "actor path clear retires negotiation reference and path/goal state through real owners");
            rig.Check(game.mem.U32(sentient + 0x64) == 0 && zone.I16(nodes + L.pathnode_t.Size + 0x6a) == 0 &&
                zone.I16(nodes + 2 * L.pathnode_t.Size + 0x6a) == 1 &&
                Enumerable.Range(0, 3).All(i => zone.U32(nodes + (uint)(i * L.pathnode_t.Size) + 0x44) == 0),
                "published actor sentient releases claim overlaps and all incoming pathnode handles");
        }
        finally
        {
            original.CopyTo(zone.Span(nodes, original.Length));
            game.PathNodesInUse = previousCount;
            if ((game.mem.U32(actor) & 1) != 0)
            {
                game.mem.U16(actor + 0x8c0) = 0;
                game.mem.U32(sentient + 0x64) = 0;
                game.G_FreeEntity(entity);
            }
            game.G_InitActors();
        }
    }

    // Owner fixtures allocate real actor/entity/sentient slots. They do not
    // bypass SpawnActor admission or establish authored spawning acceptance.
    [HudSuite("zombies-actor-retirement")]
    static void ActorRetirementRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        _ = game.Dvar("ai_eventDistNewEnemy") ?? game.Dvars.Dvar_RegisterFloat("ai_eventDistNewEnemy"u8, 1024f, 0f, 30000f, 0x3080, "");
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint[] actors = new uint[GameObjectCount], entities = new uint[GameObjectCount];
        for (int i = 0; i < GameObjectCount; ++i)
        {
            uint actor = actors[i] = game.Actor_Alloc(), entity = entities[i] = game.G_Spawn();
            uint sentient = game.Sentient_Alloc(entity);
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(actor + 8) = sentient;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.mem.U16(actor + 0x8cc) = 0x3ff;
            game.mem.I32(actor + 0x1c84) = 0x3ff;
        }
        uint victim = actors[15], ent = entities[15], sent = game.mem.U32(victim + 8);
        int number = game.mem.I32(ent + GE.s_number);
        var pool = new T6XAnimInfoPool();
        var tree = new T6XAnimTree(new T6XAnims("retirement_owner_fixture", 1), pool);
        game.activeActorOwners.Add(victim, new(tree, new T6ProximityVisitor(new T6CollisionMap(new T6ClipMap()))));
        game.Actor_InitializeFinishContext(victim);
        game.serverDObjs_[number] = new T6ServerDObj { Entity = number, ActorAnimationTree = tree };
        foreach (uint actor in actors)
        {
            game.mem.U16(actor + 0x8cc) = (ushort)number;
            game.mem.I32(actor + 0x1c84) = number;
            game.mem.U32(actor + 0x97c) = victim;
            game.mem.U32(actor + 0x980) = ent;
            game.EntHandle_SetEnt(actor + 0x9b0, ent);
            game.mem.I32(game.Actor_SentientInfo(actor, sent) + 0x10) = 123;
        }
        ushort text = (ushort)game.sl.SL_GetString("actor_retirement_reference\0"u8, 0, 0xe);
        foreach (var (offset, type) in ActorRetirementFields)
        {
            if (type == 1) game.sl.Scr_SetString(ref game.mem.U16(victim + offset), text);
            if (type == 3) game.EntHandle_SetEnt(victim + offset, entities[0]);
            if (type == 7) game.mem.U32(victim + offset) = 0xabcd0001;
        }
        game.sl.SL_RemoveRefToString(text);
        // The real event4 script listener has no authenticated original constant.
        // Its reachable pending event must reject before receiver/tree retirement.
        game.EntHandle_SetEnt(game.mem.U32(actors[31] + 8) + 0x3c, ent);
        game.mem.I32(game.mem.U32(actors[31] + 8) + 0x2c) = 1;
        byte[] actorImage = game.mem.Bytes(ActorsAddress, GameObjectCount * ActorSize).ToArray();
        byte[] entityImage = game.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
        byte[] sentientImage = game.mem.Bytes(T6GameMemory.SentientsAddress, SentientCount * SentientSize).ToArray();
        bool rejected = false;
        game.Actor_EventListener_Register(number, 4);
        try
        {
            try { game.G_FreeEntity(ent); } catch (T6GameTrap trap) when (trap.Address == 0x00637890) { rejected = true; }
        }
        finally { game.Actor_EventListener_RemoveEntity(number); }
        rig.Check(rejected && actorImage.AsSpan().SequenceEqual(game.mem.Bytes(ActorsAddress, actorImage.Length)) &&
            entityImage.AsSpan().SequenceEqual(game.mem.Bytes(ent, entityImage.Length)) &&
            sentientImage.AsSpan().SequenceEqual(game.mem.Bytes(T6GameMemory.SentientsAddress, sentientImage.Length)) &&
            ReferenceEquals(game.Com_GetServerDObj(number)?.ActorAnimationTree, tree) && game.actorFinishContexts.ContainsKey(victim),
            "incoming target rejection preserves complete actor/entity/sentient/tree/context ownership");
        game.EntHandle_SetEnt(game.mem.U32(actors[31] + 8) + 0x3c, 0);
        game.mem.I32(game.mem.U32(actors[31] + 8) + 0x2c) = 0;
        game.mem.U32(entities[31] + GL.gentity_t.vehicle) = 1;
        rejected = false;
        try { game.G_FreeEntity(ent); } catch (T6GameTrap) { rejected = true; }
        rig.Check(rejected && actorImage.AsSpan().SequenceEqual(game.mem.Bytes(ActorsAddress, actorImage.Length)) &&
            ReferenceEquals(game.Com_GetServerDObj(number)?.ActorAnimationTree, tree),
            "incoming vehicle owner rejects before actor/tree mutation");
        game.mem.U32(entities[31] + GL.gentity_t.vehicle) = 0;
        game.EntHandle_SetEnt(sent + 0x3c, entities[0]);
        game.mem.U8(victim + 0x9d8) = 1;
        uint enemySentient = game.mem.U32(entities[0] + GL.gentity_t.sentient);
        game.mem.I32(enemySentient + 0x30) = 1;
        game.G_FreeEntity(ent);
        rig.CheckEqual(game.mem.U8(victim + 0x9d8), (byte)0, "outgoing enemy-goal retirement invokes authentic script-goal publication");
        rig.CheckEqual(game.mem.I32(enemySentient + 0x30), 0, "published outgoing target retirement releases real attack count");
        rig.Check(game.mem.U32(victim) == 0 && game.mem.U32(victim + 8) == 0 && game.mem.U8(sent + 0x80) == 0 &&
            game.mem.U8(ent + GE.r_inuse) == 0 && !game.actorFinishContexts.ContainsKey(victim) &&
            !game.activeActorOwners.ContainsKey(victim) && game.Com_GetServerDObj(number) == null,
            "normal G_FreeEntity retires typed actor tree/context and actor/sentient/entity allocations");
        rig.Check(actors.All(a => game.mem.I16(a + 0x8cc) == 0x3ff && game.mem.I32(a + 0x1c84) == 0x3ff &&
            game.mem.U32(a + 0x97c) == 0 && game.mem.U32(a + 0x980) == 0 && game.mem.U32(a + 0x9b0) == 0),
            "all 32 allocated actors including slots0/31 release matching incoming references");
        rig.Check(ActorRetirementFields.All(f => f.Type == 1 ? game.mem.U16(victim + f.Offset) == 0 : game.mem.U32(victim + f.Offset) == 0),
            "compact table releases every string/entity/sentient handle field");
        byte[] retired = game.mem.Bytes(victim, ActorSize).ToArray();
        game.Actor_Free(victim);
        rig.Check(retired.AsSpan().SequenceEqual(game.mem.Bytes(victim, ActorSize)), "duplicate actor retirement is inert");
        rig.CheckEqual(game.Actor_Alloc(), victim, "retired published actor slot is reusable");
        game.Actor_ReleaseUnbound(victim);
        for (int i = 0; i < GameObjectCount; ++i)
            if (i != 15) game.G_FreeEntity(entities[i]);
        game.G_InitActors();
    }
}
