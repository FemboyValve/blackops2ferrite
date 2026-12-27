using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM005866a0: gjkcc_id=&actor.Physics, server=true, the persistent
    // physics visitor, mask02838013, Physics.iEntNum, flags3, no custom geom,
    // transform or create_info. Constructor0046e4e0 dispatches through004fba50
    // to authenticated0051c8b0. The no-create-info owner creates type7 at004d5700.
    const int ActorThinkProximityMask = 0x2838013;
    sealed record ActorThinkInput(uint PhysicsId, int EntityNumber, T6GjkContext Context);
    readonly Dictionary<uint, T6GjkContext> actorThinkContexts = [];
    readonly Dictionary<uint, ActorThinkInput> actorActiveThinkInputs = [];

    T6GjkContext? Actor_PreflightThinkContext(uint actor)
    {
        if (actorActiveThinkInputs.ContainsKey(actor))
            throw Trap(0x0056c0d0, "gjkcc_prolog: this actor context is already active");
        if (!activeActorOwners.TryGetValue(actor, out var owner) || actorCollisionMap == null)
            throw Trap(0x0056c0d0, "gjkcc_prolog: actor has no persistent collision map/visitor owner");
        uint entity = mem.U32(actor + 4);
        if (mem.U32(entity + GL.gentity_t.actor) != actor || mem.U8(entity + GE.r_inuse) == 0)
            throw Trap(0x008fa370, "Actor_CallThink: actor is not bound to its live entity");
        int number = mem.I32(actor + 0x1bcc);
        if (number != mem.I32(entity + GE.s_number))
            throw Trap(0x005866a0, "Actor_CallThink: Physics.iEntNum does not match its entity owner");
        actorThinkContexts.TryGetValue(actor, out var context);
        Actor_PreflightServerCollisionContext(actor, number, context);
        if (context is null) return null; // Constructor runs only after state-transition preflight.
        if (!ReferenceEquals(context.Map, actorCollisionMap) || !ReferenceEquals(context.Proximity, owner.Proximity))
            throw Trap(0x005866a0, "Actor_CallThink: collision visitor changed without retiring its GJK cache");
        if (context.InputProximityMask != ActorThinkProximityMask)
            throw Trap(0x005866a0, "Actor_CallThink: retained cache has a non-actor proximity mask");
        return context;
    }

    void Actor_PreflightServerCollisionContext(uint actor, int number, T6GjkContext? context)
    {
        var source = ServerCollisionSource;
        // Auxiliary/reached-shape refusal precedes context creation, cached
        // prolog and every persistent physics write. Original Town mask stays.
        if (mem.I32(actor + 0x1bd0) != 3)
            source.PreflightAuxiliary(new T6GjkQueryInput
            {
                Contents = mem.I32(actor + 0x1bf8), QueryFlags = 3, IsServerThread = true,
                PassEntityNum = number, PassOwnerNum = source.PassOwner(number)
            });
        if (context is not null && context.QueryOutput.AccumQueryInfo.Contents != 0)
            source.PreflightAuxiliary(new T6GjkQueryInput
            {
                Contents = context.QueryOutput.AccumQueryInfo.Contents,
                QueryFlags = context.QueryOutput.AccumQueryInfo.Flags, IsServerThread = true,
                PassEntityNum = 0x3ff, PassOwnerNum = 0x3ff
            });
    }

    ActorThinkInput Actor_BeginThinkContext(uint actor)
    {
        var context = Actor_PreflightThinkContext(actor);
        uint entity = mem.U32(actor + 4);
        int number = mem.I32(actor + 0x1bcc);
        var source = ServerCollisionSource;
        Vector3 origin = new(mem.F32(entity + GE.r_currentOrigin),
            mem.F32(entity + GE.r_currentOrigin + 4), mem.F32(entity + GE.r_currentOrigin + 8));
        if (context == null)
        {
            context = T6ActorCollisionCache.Create(actor + 0x1b90, actorCollisionMap!,
                activeActorOwners[actor].Proximity, origin, ActorThinkProximityMask);
            actorThinkContexts.Add(actor, context);
        }
        if (context.QueryOutput.EntitySource is { } retained && !ReferenceEquals(retained, source))
            throw Trap(0x005866a0, "Actor_CallThink: retained GJK cache belongs to another server");
        context.QueryOutput.EntitySource = source;
        mem.F32(actor + 0x1b90) = origin.X;
        mem.F32(actor + 0x1b94) = origin.Y;
        mem.F32(actor + 0x1b98) = origin.Z;
        var input = new ActorThinkInput(actor + 0x1b90, number, context);
        // Native actor+1ca4 points into CallThink's stack. The typed active input
        // dictionary represents that temporary reference, never a foreign pointer.
        actorActiveThinkInputs.Add(actor, input);
        try { using (T6Profile.Scope(T6ProfileScopes.ActorThinkContextProlog)) context.Prolog(origin); }
        catch { actorActiveThinkInputs.Remove(actor); throw; }
        return input;
    }

    void Actor_EndThinkContext(uint actor)
    {
        if (!actorActiveThinkInputs.TryGetValue(actor, out var input))
            throw Trap(0x004b0ba0, "gjkcc_epilog: actor has no active input");
        try
        {
            using (T6Profile.Scope(T6ProfileScopes.ActorThinkContextEpilog))
                input.Context.Epilog(new(mem.F32(actor + 0x1b90), mem.F32(actor + 0x1b94), mem.F32(actor + 0x1b98)));
        }
        finally { actorActiveThinkInputs.Remove(actor); }
    }

    void Actor_RetireThinkContext(uint actor)
    {
        if (actorActiveThinkInputs.ContainsKey(actor))
            throw Trap(0x004b0ba0, "Actor retirement: GJK input is still active");
        actorThinkContexts.Remove(actor);
    }
}
