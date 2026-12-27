using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Only release-bearing entries from actual compact C6AC90, in table order.
    // Type11 (+504) is deliberately absent: KillAnimScript owns that VM ref.
    static readonly (uint Offset, int Type)[] ActorRetirementFields =
    [
        (0x518, 1), (0x1f0, 1), (0x1f2, 1), (0x1f4, 1), (0x4de, 1),
        (0xa6c, 7), (0xa84, 3), (0xa98, 3), (0xac4, 3), (0xac8, 1),
        (0x4e8, 1), (0x4ea, 1), (0x4ec, 1), (0x9b0, 3), (0x978, 3),
        (0xb88, 3), (0xb98, 3)
    ];

    void Sentient_PreflightDissociate(uint sentient)
    {
        uint entity = mem.U32(sentient), actor = mem.U32(entity + GL.gentity_t.actor);
        if (actor != 0 && mem.U16(sentient + 0x3c) != 0 && mem.U8(actor + 0x9d8) != 0)
            Actor_PreflightGoalPosition(actor, clearEnemyGoal: true);
        uint pool = LevelU32(GL.level_locals_t.sentients);
        for (int i = 0; i < SentientCount; ++i)
        {
            uint other = pool + (uint)(i * SentientSize);
            if (other == sentient || mem.U8(other + 0x80) == 0) continue;
            uint otherEntity = mem.U32(other), otherActor = mem.U32(otherEntity + GL.gentity_t.actor);
            if (otherActor != 0) Actor_ValidateDissociateSentient(otherActor, sentient);
            if (mem.U32(otherEntity + GL.gentity_t.vehicle) != 0)
                throw Trap(0x00459e50, "Vehicle_DissociateSentient: vehicle source owner missing");
        }
        uint node = mem.U32(sentient + 0x64);
        if (node == 0) return;
        _ = scr_const["node_relinquished"];
        var zone = Database.Memory;
        _ = zone.Span(node, L.pathnode_t.Size);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            if (index >= PathNodesInUse)
                throw Trap(0x0047d080, "Sentient relinquishment overlap has no pathnode owner");
            _ = zone.Span(PathNodeAt(PathNodes, index), L.pathnode_t.Size);
        }
    }

    void Sentient_PreflightFree(uint sentient, uint retiringActor = 0)
    {
        uint entity = mem.U32(sentient);
        if ((mem.U32(entity + GE.flags) & 0x400000) != 0)
            throw Trap(0x0055f290, "Sentient_Free: linked turret entity references are not ported");
        Sentient_PreflightDissociate(sentient);
        for (int i = 0; i < PathNodesInUse; ++i)
            _ = Database.Memory.Span(PathNodeAt(PathNodes, i) + 0x44, 4);
    }

    void Actor_PreflightFree(uint actor)
    {
        uint pool = LevelU32(GL.level_locals_t.actors);
        if (actor < pool || actor >= pool + GameObjectCount * ActorSize || (actor - pool) % ActorSize != 0)
            throw new ArgumentOutOfRangeException(nameof(actor));
        if ((mem.U32(actor) & 1) == 0) return;
        if (actorActiveThinkInputs.ContainsKey(actor))
            throw Trap(0x004b0ba0, "Actor_Free: GJK input is still active");
        uint entity = mem.U32(actor + 4), sentient = mem.U32(actor + 8);
        if (entity == 0 || sentient == 0 || mem.U32(entity + GL.gentity_t.actor) != actor ||
            mem.U32(entity + GL.gentity_t.sentient) != sentient || mem.U32(sentient) != entity)
            throw Trap(0x00663fd0, "Actor_Free: actor/entity/sentient binding is invalid");
        Sentient_PreflightFree(sentient, actor);
        _ = G_ScriptedAnimationBytes(entity).Length;
        if (Scr_IsSystemActive()) Actor_PreflightAnimationScript(actor);
        if (mem.U32(entity + 0x2f8) != 0)
            throw Trap(0x00663fd0, "Actor_Free: native animation tree has no typed owner");
        if (activeActorOwners.ContainsKey(actor))
        {
            // Model rebuilding still executes normally. Resolve unsupported model
            // owners before freeing the tree or any DObj.
            if (mem.U32(entity + GL.gentity_t.vehicle) != 0 || mem.U32(entity + GL.gentity_t.destructible) != 0)
                throw Trap(0x00684b50, "Actor_Free: actor model has unsupported vehicle/destructible ownership");
            ushort model = mem.U16(entity + GE.model);
            if (model != 0)
            {
                if (cached_models[model] == 0)
                    throw Trap(0x004721c0, "Actor_Free: model has no XModel owner");
                for (int i = 0; i < 19; ++i)
                {
                    ushort attached = mem.U16(entity + (uint)(GL.gentity_t.attachModelNames + i * 2));
                    if (attached == 0) break;
                    if (cached_models[attached] == 0)
                        throw Trap(0x004bd6d8, "Actor_Free: attached model has no XModel owner");
                }
            }
        }
        uint path = actor + 0x540;
        int length = mem.I16(path + 0x380), original = mem.I16(path + 0x382), negotiation = mem.I16(path + 0x386);
        if (length != 0)
        {
            if (length < 0 || length > 32 || original < length || original > 32 || negotiation < 0 || negotiation >= length)
                throw Trap(0x006f6200, "Actor_Free: path has invalid point ownership");
            if (negotiation > 0)
            {
                int index = mem.I32(path + (uint)(negotiation * 0x1c) + 0x18);
                if ((uint)index >= (uint)PathNodesInUse)
                    throw Trap(0x00413aa0, "Actor_Free: negotiation point has no pathnode owner");
                _ = Database.Memory.Span(PathNodeAt(PathNodes, index) + 0x6e, 2);
            }
        }
    }

    // Authenticated ZM00663fd0. Typed tree retirement suppresses rebinding only
    // during the real G_DObjUpdate call, preserving native owner order.
    void Actor_Free(uint actor)
    {
        Actor_PreflightFree(actor);
        if ((mem.U32(actor) & 1) == 0) return;
        uint entity = mem.U32(actor + 4), sentient = mem.U32(actor + 8);
        G_FreeScriptedAnimation(entity);
        if (activeActorOwners.TryGetValue(actor, out var owner))
        {
            retiringActorTrees.Add(actor);
            try
            {
                owner.Tree.XAnimFreeTree();
                owner.Lerp.Retired = true;
                if (Com_GetServerDObj(mem.I32(entity + GE.s_number)) is { } dobj) dobj.ActorAnimationTree = null;
                G_DObjUpdate(entity);
            }
            finally { retiringActorTrees.Remove(actor); }
        }
        Actor_ClearPath(actor);
        if (Scr_IsSystemActive()) Actor_KillAnimScript(actor);
        Sentient_Dissociate(sentient);
        int number = mem.I32(entity + GE.s_number);
        uint pool = LevelU32(GL.level_locals_t.actors);
        for (uint i = 0; i < GameObjectCount; ++i)
        {
            uint other = pool + i * ActorSize;
            if ((mem.U8(other) & 1) == 0) continue;
            if (mem.I16(other + 0x8cc) == number) mem.U16(other + 0x8cc) = 0x3ff;
            if (mem.I32(other + 0x1c84) == number) mem.I32(other + 0x1c84) = 0x3ff;
            if (mem.U32(other + 0x97c) == actor) mem.U32(other + 0x97c) = mem.U32(other + 0x980) = 0;
            ushort target = mem.U16(other + 0x9b0);
            if (target != 0 && T6GameMemory.Ent(target - 1) == entity) EntHandle_SetEnt(other + 0x9b0, 0);
        }
        mem.U32(entity + GL.gentity_t.actor) = 0;
        Sentient_Free(sentient);
        mem.U32(actor + 8) = 0;
        foreach (var (offset, type) in ActorRetirementFields)
        {
            if (type == 1) sl.Scr_SetString(ref mem.U16(actor + offset), 0);
            else if (type == 3) EntHandle_SetEnt(actor + offset, 0);
            else SentientHandle_Clear(actor + offset);
        }
        mem.I32(entity + 0x54) = 32;
        Actor_RetireFinishContext(actor);
        activeActorOwners.Remove(actor);
        mem.U32(actor) = 0;
    }
}
