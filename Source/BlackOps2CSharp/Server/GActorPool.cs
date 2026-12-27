using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Managed game's address space uses MP addresses for its shared owners. The
    // actor records retain the paired ZM 004eabc0 layout, independent of image base.
    const uint ActorsAddress = 0x7fd00000;
    const int ActorSize = 0x2720, GameObjectCount = 32;
    bool actorsMapped;

    internal void G_InitActors()
    {
        if (activeActorOwners.Count != 0 || actorFinishContexts.Count != 0 ||
            actorThinkContexts.Count != 0 || actorActiveThinkInputs.Count != 0 || serverScriptedAnimationNodes.Count != 0)
            throw Trap(0x004eabc0, "G_InitActors: previous active actor animation/physics owners have not retired");
        actorCollisionMap = null;
        actorAnimPool = null;
        actorTypeIndices.Clear();
        actorAnimationDescriptors.Clear();
        actorSpeciesAnimScripts.Clear();
        actorCustomAnimScripts.Clear();
        nextActorAnimationDescriptor = 0;
        zombieFlashAnimationDescriptor = 0;
        zombieScriptedAnimationDescriptor = 0;
        zombieReactionAnimationDescriptor = 0;
        if (!actorsMapped)
        {
            mem.MapGlobal(ActorsAddress, GameObjectCount * ActorSize, "g_actors[32]");
            actorsMapped = true;
        }
        LevelU32(GL.level_locals_t.actors) = ActorsAddress;
        mem.Clear(ActorsAddress, GameObjectCount * ActorSize);
        LevelI32(GL.level_locals_t.num_actors) = 0;
        g_enableZombies = 1;                                                                    // t6zm 0058030b
    }

    // Paired ZM Actor_Alloc 004eabc0..004eacfe. Allocation alone deliberately
    // does not bind an entity or publish an actor: SP_actor owns that transaction.
    internal uint Actor_Alloc()
    {
        uint pool = LevelU32(GL.level_locals_t.actors);
        if (pool == 0)
            throw Trap(0x004eabc0, "Actor_Alloc: G_InitActors has not established actor storage");
        for (uint i = 0; i < GameObjectCount; ++i)
        {
            uint actor = pool + i * ActorSize;
            if ((mem.U8(actor) & 1) != 0) continue;
            mem.Clear(actor, ActorSize);
            mem.U32(actor) = 0x7c1;
            // Actor_InitState 004a9770, called by the actual ZM allocator.
            mem.I32(actor + 0x10) = 1;
            mem.I32(actor + 0xb8) = 1;
            mem.I32(actor + 0xc) = 2; // ZM species; this image does not branch on mode.
            mem.I32(actor + 0x51c) = 2;
            mem.F32(actor + 0x3fc) = 0.01f;
            mem.F32(actor + 0x4c4) = 0.574f;
            mem.F32(actor + 0x400) = 67108864f;
            mem.F32(actor + 0x1a4) = 250000f;
            mem.F32(actor + 0x534) = 64f;
            mem.F32(actor + 0x538) = 64f;
            mem.F32(actor + 0x964) = 96f;
            mem.F32(actor + 0xac0) = 0.33f;
            mem.F32(actor + 0x53c) = 0.75f;
            mem.I32(actor + 0x1ac) = -1;
            mem.I32(actor + 0xa08) = -1;
            mem.I32(actor + 0xa0c) = -1;
            mem.I32(actor + 0x1f8) = 0x4002000;
            mem.I32(actor + 0x4c8) = 100;
            mem.I32(actor + 0x1b4) = 1;
            mem.I32(actor + 0xa58) = 20000;
            mem.I32(actor + 0xb00) = 1;
            return actor;
        }
        return 0;
    }

    // Roll back an allocation which SP_actor has not bound. Full Actor_Free
    // additionally owns animation, path, perception and entity retirement.
    internal void Actor_ReleaseUnbound(uint actor)
    {
        uint pool = LevelU32(GL.level_locals_t.actors);
        if (actor < pool || actor >= pool + GameObjectCount * ActorSize || (actor - pool) % ActorSize != 0)
            throw new ArgumentOutOfRangeException(nameof(actor));
        if (mem.U32(actor + 4) != 0 || mem.U32(actor + 8) != 0)
            throw Trap(0x00787da0, "Actor_ReleaseUnbound: a bound actor requires full Actor_Free ownership");
        mem.U32(actor) = 0; // SP_actor 00612425: allocation failure clears all flags.
    }

    [HudSuite("zombies-actor-pool")]
    static void ZombiesActorPoolRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint first = game.Actor_Alloc();
        byte[] expected = new byte[ActorSize];
        foreach (var (offset, value) in T6ZombiesActorPoolOracle.Words)
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(offset, 4), value);
        rig.Check(game.mem.Bytes(first, ActorSize).SequenceEqual(expected),
            "entire allocated actor record matches actual paired ZM allocator bytes, including zero regions");
        game.Actor_ReleaseUnbound(first);
        rig.CheckEqual(game.Actor_Alloc(), first, "failed unbound allocation returns first slot for reuse");
        for (uint i = 1; i < GameObjectCount; ++i)
            rig.CheckEqual(game.Actor_Alloc(), first + i * ActorSize, "actor allocation selects first free retail slot");
        rig.CheckEqual(game.Actor_Alloc(), 0u, "32 allocated slots exhaust the actual actor pool");
        game.G_InitActors();
        rig.CheckEqual(game.Actor_Alloc(), first, "new level resets actor slot ownership");
        game.G_InitActors();
    }
}
