using System.Buffers.Binary;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed record ActiveActorOwner(T6XAnimTree Tree, T6ProximityVisitor Proximity)
    {
        // actorInfo+3a8 is actorLerpFrame_t: two integers, initially zero.
        internal readonly ActorAnimationLerp Lerp = new();
    }
    readonly Dictionary<uint, ActiveActorOwner> activeActorOwners = [];
    readonly HashSet<uint> retiringActorTrees = [];
    T6CollisionMap? actorCollisionMap;
    T6XAnimInfoPool? actorAnimPool;

    // Paired ZM006123e6..0061287c. Every allocation dependency is resolved
    // before binding the record; process-local tree/vtable pointers become typed
    // owners. No foreign image address is stored in the game's memory.
    int SP_ZombiesActiveActor(uint ent)
    {
        string classname = S(sl.SL_ConvertToString(mem.U16(ent + GE.classname)));
        if (!classname.StartsWith("actor_", StringComparison.Ordinal) ||
            !actorTypeIndices.TryGetValue(classname[6..], out byte type))
            throw Trap(0x00612838, $"SP_actor: authored type '{classname}' has not completed precache");
        T6XAnims anims = ResolveActorAnimTree(type);
        actorCollisionMap ??= new T6CollisionMap(T6ClipMap.Parse(LevelCollision.ClipMapBlob));
        var proximity = new T6ProximityVisitor(actorCollisionMap);
        var tree = new T6XAnimTree(anims, ActorAnimationPool);
        var activeOwner = new ActiveActorOwner(tree, proximity);
        Actor_DropToFloor(ent);
        uint actor = Actor_Alloc();
        if (actor == 0)
        {
            if ((mem.U32(ent + GE.spawnflags) & 2) != 0)
                throw Trap(0x006e15c0, "SP_actor: exhausted expendable actor retirement is not ported");
            G_FreeEntity(ent);
            return 0;
        }
        uint sentient = Sentient_Alloc(ent);
        if (sentient == 0)
        {
            Actor_ReleaseUnbound(actor);
            G_FreeEntity(ent);
            return 0;
        }
        mem.U32(ent + GL.gentity_t.actor) = actor;
        mem.U32(actor + 4) = ent;
        mem.U32(actor + 8) = sentient;
        // G_DObjUpdate binds this same tree to each replacement server DObj.
        // Species finish/init, perception and think still gate publication.
        try
        {
            activeActorOwners.Add(actor, activeOwner);
            mem.U8(ent + GE.r_svFlags) |= 2;
            mem.U32(ent + GE.flags) |= 0x1000;
            mem.U8(ent + GE.handler) = 2;
            mem.U8(ent + GE.takedamage) = 1;
            mem.I32(ent + GE.health) = mem.I32(ent + GE.maxHealth) = 100;
            mem.I32(ent + GE.nextthink) = level_time + 50;
            WriteVec(ent + GE.r_mins, [-15f, -15f, 0]);
            WriteVec(ent + GE.r_maxs, [15f, 15f, 48f]);
            mem.U16(ent + GE.s_eType) = 16;
            mem.U16(ent + 0x78) = unchecked((ushort)(mem.I32(ent + GE.useCount) + 1));
            mem.U32(ent + GE.clipmask) = 0x2820011;
            mem.U32(ent + GE.r_contents) = 0x8000;
            mem.I32(ent + 0x60) = 0x3ff;
            G_SetOrigin(ent, ReadVec(ent + GE.r_currentOrigin));
            Actor_InitActiveRecord(ent, actor, DvarInt("ai_pathRandomPercent"), DvarInt("ai_threatUpdateInterval"));
            mem.I32(ent + 0x54) = mem.I32(actor + 0xd4);
            mem.U32(ent + 0x64) = 0;
            mem.U16(ent + 0x6a) = type;
            G_DObjUpdate(ent);
            SV_LinkEntity(ent);
            Sentient_InitialActorNearestNode(sentient);
        }
        catch
        {
            Actor_ReleaseUnpublished(actor);
            throw;
        }
        return 1;
    }

    // ZM00684b50 captures entity.pAnimTree before model construction and passes
    // it through006fe9a0 to DObjCreate. Retain the owner reference rather than
    // manufacturing a native pointer in entity+0x2f8.
    void BindActorDObjAnimationTree(uint ent, T6ServerDObj dobj)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor == 0)
        {
            if (serverEntityAnimTrees.TryGetValue(ent, out var entTree))
            {
                dobj.ActorAnimationTree = entTree;
                if (entTree.Children != 0)
                    entTree.XAnimResetAnimMap(ActorXAnimDObj(dobj, entTree), entTree.Children);
            }
            return;
        }
        if (retiringActorTrees.Contains(actor)) return;
        if (!activeActorOwners.TryGetValue(actor, out var owner))
        {
            // This owner is installed only by the Zombies constructor. Keep
            // the existing MP DObj path unchanged.
            if ((env_.SessionModeState() & 0x10) == 0) return;
            throw Trap(0x00684b50, "G_DObjUpdate: active actor has no animation tree owner");
        }
        if (mem.U32(actor + 4) != ent)
            throw Trap(0x00684b50, "G_DObjUpdate: active actor has no matching animation tree owner");
        dobj.ActorAnimationTree = owner.Tree;
        // DObjCreate (t6zm, MP dobj.cpp 0x151): a tree with instances re-maps every leaf to the new model list
        // (XAnimResetAnimMap 0071a820), so a changed composition (a detached head) never reads the old bone map.
        if (owner.Tree.Children != 0)
            owner.Tree.XAnimResetAnimMap(ActorXAnimDObj(dobj, owner.Tree), owner.Tree.Children);
    }

    // This only retires the constructor transaction, before any type/script
    // callback, enemy information, avoidance or spawn notification is published.
    // Full Actor_Free has distinct navigation/perception/damage owners.
    void Actor_ReleaseUnpublished(uint actor)
    {
        uint ent = mem.U32(actor + 4), sentient = mem.U32(actor + 8);
        if (actorFinishContexts.ContainsKey(actor) || sentient == 0 || mem.U32(sentient + 0x64) != 0 ||
            mem.U32(actor + 0x980) != 0 || mem.U8(ent + GL.gentity_t.avoidHandle) != T6Avoidance.Invalid)
            throw Trap(0x00787da0, "Actor_ReleaseUnpublished: constructor acquired published navigation/perception owners");
        foreach (uint offset in new uint[] { 8, 0x34, 0x38, 0x3c, 0x40 })
            if (mem.U32(sentient + offset) != 0)
                throw Trap(0x00787da0, "Actor_ReleaseUnpublished: sentient acquired a published entity handle");
        _ = G_ScriptedAnimationBytes(ent).Length;
        SV_UnlinkEntity(ent);
        G_FreeScriptedAnimation(ent);
        Com_SafeServerDObjFree(mem.I32(ent + GE.s_number));
        if (activeActorOwners.Remove(actor, out var owner))
        {
            owner.Tree.XAnimFreeTree();
            owner.Lerp.Retired = true;
        }
        // No callback has run: this newly allocated sentient has no outgoing
        // handles or claimed nodes, and no incoming published actor info.
        mem.U32(ent + GL.gentity_t.actor) = 0;
        mem.U32(ent + GL.gentity_t.sentient) = 0;
        mem.U8(sentient + 0x80) = 0;
        mem.U32(actor + 4) = mem.U32(actor + 8) = 0;
        Actor_ReleaseUnbound(actor);
        G_FreeEntity(ent);
    }

    // Actual plain initialization calls006d57c0,00692fd0,004d0620,
    // 004ef890,0062df40,006452d0,006766e0 and005ed760 plus SP_actor's stores.
    void Actor_InitActiveRecord(uint ent, uint actor, int pathRandomPercent, int threatInterval)
    {
        mem.Clear(actor + 0x1b90, 0xb20);
        for (uint k = 0; k < 3; ++k)
        {
            mem.U32(actor + 0x1cc0 + k * 4) = 0x7e967699;
            mem.U32(actor + 0x1cd0 + k * 4) = 0xfe967699;
            mem.U32(actor + 0x1bdc + k * 4) = mem.U32(ent + GE.r_mins + k * 4);
            mem.U32(actor + 0x1be8 + k * 4) = mem.U32(ent + GE.r_maxs + k * 4);
        }
        mem.I32(actor + 0x1bcc) = mem.I32(ent + GE.s_number);
        mem.I32(actor + 0x1bd8) = 50;
        mem.I32(actor + 0x1bc8) = 1;
        mem.I32(actor + 0x1bf8) = 0x2820011;
        mem.I32(actor + 0x1c84) = 0x3ff;
        mem.U16(actor + 0x1ba8) = 0x3fe;
        // Actor_InitPath00591560 is an actual RET in this paired ZM image.
        mem.Clear(actor + 0x540, 0x414);
        mem.F32(actor + 0x904) = 32768f;
        mem.U16(actor + 0x8cc) = 0x3ff;
        mem.I32(actor + 0x948) = mem.I32(ent + GE.s_number);
        mem.I32(actor + 0x944) = pathRandomPercent;
        mem.F32(actor + 0x138) = 0.2f;
        mem.F32(actor + 0x13c) = 1f;
        mem.F32(actor + 0x148) = mem.F32(actor + 0x160) = -6969f;
        mem.I32(actor + 0x140) = 4;
        mem.U8(actor + 0x523) = 1;
        mem.I32(actor + 0x1fc) = mem.I32(actor + 0xa70) = mem.I32(actor + 0xa74) = 1;
        mem.U32(actor) = (mem.U32(actor) & 0xfffffffb) | 8;
        mem.U16(actor + 0x1d8) = 1;
        mem.U8(actor + 0xa28) = 1;
        mem.I32(actor + 0xa38) = -1;
        mem.F32(actor + 0xa3c) = 562500f;
        float pitch = T6GrenadeMath.AngleNormalize360(mem.F32(ent + GE.r_currentAngles));
        float yaw = T6GrenadeMath.AngleNormalize360(mem.F32(ent + GE.r_currentAngles + 4));
        mem.F32(actor + 0x1b8) = pitch;
        mem.F32(actor + 0x1bc) = mem.F32(actor + 0x1c0) = yaw;
        G_SetAngle(ent, ReadVec(ent + GE.r_currentAngles));
        mem.F32(actor + 0x168) = pitch;
        mem.F32(actor + 0x16c) = yaw;
        T6View.AngleVectors(new(pitch, yaw, 0), out var forward, out var right, out var up);
        WriteVec(actor + 0x170, [forward.X, forward.Y, forward.Z]);
        WriteVec(actor + 0x17c, [right.X, right.Y, right.Z]);
        WriteVec(actor + 0x188, [up.X, up.Y, up.Z]);
        mem.Clear(actor + 0xba4, 80);
        for (uint k = 0; k < 3; ++k) mem.U32(actor + 0xb60 + k * 4) = mem.U32(ent + GE.r_currentOrigin + k * 4);
        mem.F32(actor + 0xb78) = 4f;
        mem.F32(actor + 0xb7c) = 80f;
        mem.Bytes(actor + 0xb60, 40).CopyTo(mem.Bytes(actor + 0xb34, 40));
        mem.F32(actor + 0xb90) = 64f;
        mem.F32(actor + 0x19c) = -1f;
        mem.U16(actor + 0x341) = 0;
        mem.I32(actor + 0x33c) = -1;
        mem.I32(actor + 0x9bc) = int.MinValue;
        mem.I32(actor + 0x9c0) = 5000;
        mem.I32(actor + 0xa00) = 1;
        mem.F32(actor + 0xa1c) = 1f;
        int interval = threatInterval;
        mem.I32(actor + 0xa68) = interval == 0 ? 0 : (level_time / interval) * interval - GscRandom.G_irand(0, interval);
        mem.Clear(actor + 0x228, 24);
        mem.F32(actor + 0x28c) = 120f;
        mem.F32(actor + 0x290) = mem.F32(actor + 0x294) = 90f;
        mem.I32(actor + 0xd4) = (int)((actor - ActorsAddress) / ActorSize);
        mem.I32(actor + 0xd8) = mem.I32(ent + GE.s_number);
    }

    [HudSuite("zombies-actor-active-record")]
    static void ZombiesActorActiveRecordRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        uint entity = T6GameMemory.SpectatorScratchAddress + 0x2000;
        game.mem.Clear(entity, T6GameMemory.GENTITY_SIZE);
        game.mem.I32(entity + GE.s_number) = 123;
        game.WriteVec(entity + GE.r_currentOrigin, [12, 34, 56]);
        game.WriteVec(entity + GE.r_mins, [-15, -15, 0]);
        game.WriteVec(entity + GE.r_maxs, [15, 15, 48]);
        game.Actor_InitActiveRecord(entity, actor, 15, 0);
        byte[] expected = new byte[ActorSize];
        foreach (var (offset, value) in T6ZombiesActorActiveOracle.Words)
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(offset, 4), value);
        var actual = game.mem.Bytes(actor, ActorSize).ToArray();
        foreach (int offset in new[] { 4, 8, 0x1cb0 }) actual.AsSpan(offset, 4).Clear();
        int mismatch = Enumerable.Range(0, actual.Length).FirstOrDefault(i => actual[i] != expected[i], -1);
        rig.Check(mismatch < 0, $"complete plain active actor record matches unchanged paired SP_actor (first mismatch 0x{mismatch:x})");
        game.Actor_ReleaseUnbound(actor);
        game.G_InitActors();
    }

    [HudSuite("zombies-actor-constructor-retirement")]
    static void ZombiesActorConstructorRetirementRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc();
        uint sentient = game.Sentient_Alloc(entity);
        rig.Check(sentient != 0, "real constructor allocates a sentient slot");
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var pool = new T6XAnimInfoPool();
        var tree = new T6XAnimTree(new T6XAnims("constructor_owner_fixture", 1), pool);
        game.activeActorOwners.Add(actor, new(tree, new T6ProximityVisitor(new T6CollisionMap(new T6ClipMap()))));
        var first = new T6ServerDObj { Entity = game.mem.I32(entity + GE.s_number) };
        var replacement = new T6ServerDObj { Entity = first.Entity };
        game.BindActorDObjAnimationTree(entity, first);
        game.BindActorDObjAnimationTree(entity, replacement);
        rig.Check(ReferenceEquals(first.ActorAnimationTree, tree) && ReferenceEquals(replacement.ActorAnimationTree, tree),
            "model replacement retains the actor's same typed server animation tree");
        rig.CheckEqual(game.mem.U32(entity + 0x2f8), 0u, "typed actor tree binding writes no native image pointer");
        game.serverDObjs_[first.Entity] = replacement;
        game.Actor_ReleaseUnpublished(actor);
        rig.Check(game.Com_GetServerDObj(first.Entity) == null && !game.activeActorOwners.ContainsKey(actor),
            "constructor retirement releases the DObj before removing the actor tree owner");
        rig.CheckEqual(game.mem.U8(entity + GE.r_inuse), (byte)0, "constructor failure releases its entity slot");
        rig.CheckEqual(game.mem.U8(sentient + 0x80), (byte)0, "constructor failure releases its unpublished sentient slot");
        rig.CheckEqual(game.mem.U32(actor), 0u, "constructor failure releases its actor allocation flags");
        rig.CheckEqual(game.Actor_Alloc(), actor, "failed constructor actor slot is reusable");
        game.Actor_ReleaseUnbound(actor);
        game.G_InitActors();
    }

    void Sentient_InitialActorNearestNode(uint sentient) => Sentient_NearestNode(sentient);
}
