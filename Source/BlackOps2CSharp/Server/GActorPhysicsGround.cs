using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual00903f60, including6d8ba0's actual entity s.lerp.eFlags predicate,
    // retry without02000000 and third trace from current origin on startsolid.
    void AIPhys_GroundTrace(uint physics, T6GjkContext context, ActorPhysicsLocal local)
    {
        int ground = mem.U16(physics + 0x18);
        bool mover = ground < level_num_entities &&
            (mem.U32(T6GameMemory.Ent(ground) + 8) & 0x80000000u) != 0;
        Vector3 origin = AIPhys_ReadVector(physics);
        Vector3 start = new(origin.X, origin.Y, origin.Z + 0.25f);
        float drop = mover || (mem.F32(physics + 0x14) <= 0f && ground != 0x3ff) ? local.StepHeight : 0.25f;
        Vector3 end = new(origin.X, origin.Y, origin.Z - drop);
        float firstHit = 1f;
        void Query(Vector3 queryStart)
        {
            firstHit = 1f;
            T6GjkTrace.GroundTrace(context, local.Ground, queryStart, AIPhys_ReadVector(physics + 0x4c),
                AIPhys_ReadVector(physics + 0x58), end, mem.I32(physics + 0x3c), local.TraceMask,
                fraction => firstHit = fraction);
        }
        Query(start);
        if (local.Ground.StartSolid)
        {
            if ((local.Ground.Cflags & 0x2000000) != 0)
            {
                AIPhys_AddTouchEnt(physics, AIPhys_TraceEntity(local.Ground));
                local.TraceMask &= ~0x2000000;
                Query(start);
            }
            if (local.Ground.StartSolid)
            {
                start = origin;
                Query(start);
                if (local.Ground.StartSolid)
                {
                    mem.U16(physics + 0x18) = (ushort)AIPhys_TraceEntity(local.Ground);
                    local.GroundPlane = false;
                    local.Walking = true;
                    return;
                }
            }
        }
        if (local.Ground.Fraction == 1f ||
            (mem.F32(physics + 0x14) > 0f && AIPhys_Dot(AIPhys_ReadVector(physics + 0xc), local.Ground.Normal) > 10f && !mover))
        {
            mem.U16(physics + 0x18) = 0x3ff;
            local.GroundPlane = local.Walking = false;
            return;
        }
        if (!local.Ground.Walkable)
        {
            mem.U16(physics + 0x18) = 0x3ff;
            local.GroundPlane = true; local.Walking = false;
            if (mem.I32(physics + 0xf4) == 0x3ff && (local.Ground.Normal.X != 0f || local.Ground.Normal.Y != 0f))
            {
                mem.I32(physics + 0xf4) = AIPhys_TraceEntity(local.Ground);
                // ZM only stores the two lateral lanes in this arm.
                mem.F32(physics + 0xf8) = mem.F32(physics);
                mem.F32(physics + 0xfc) = mem.F32(physics + 4);
                mem.F32(physics + 0x104) = local.Ground.Normal.X;
                mem.F32(physics + 0x108) = local.Ground.Normal.Y;
                mem.U8(physics + 0x110) = 0;
            }
            return;
        }
        float height = (end.Z - start.Z) * firstHit + start.Z;
        if (mem.F32(physics + 8) > height || mem.I32(physics + 0x40) is 5 or 6)
            mem.F32(physics + 8) = height;
        local.GroundPlane = local.Walking = true;
        int entity = AIPhys_TraceEntity(local.Ground);
        mem.U16(physics + 0x18) = (ushort)entity;
        AIPhys_AddTouchEnt(physics, entity);
    }

    sealed record ActorPhysicsSaved(byte[] Prefix, byte[] Tail,
        T6ProximityVisitor.ActorPhysicsSnapshot Visitor);

    // Constructor004f2420 initializes only the local visitor (zero vectors,
    // empty bounds, zero primitive count); assignment0046bb50 supplies all
    // persistent fields. Preserve target padding and the same typed input owner.
    ActorPhysicsSaved AIPhys_Save(uint physics, T6GjkContext context) =>
        new(mem.Bytes(physics, 0x118).ToArray(), mem.Bytes(physics + 0xb10, 12).ToArray(),
            context.Proximity.CaptureActorPhysics());

    void AIPhys_Restore(uint physics, T6GjkContext context, ActorPhysicsSaved saved)
    {
        saved.Prefix.AsSpan(0, 0x1a).CopyTo(mem.Bytes(physics, 0x1a));
        saved.Prefix.AsSpan(0x1c, 0x49).CopyTo(mem.Bytes(physics + 0x1c, 0x49));
        saved.Prefix.AsSpan(0x68, 0xaa).CopyTo(mem.Bytes(physics + 0x68, 0xaa));
        // Native input pointer is represented by ActorThinkInput.Context; no
        // new cache/visitor allocation occurs and query cache is not rewound.
        saved.Tail.AsSpan(0, 1).CopyTo(mem.Bytes(physics + 0xb10, 1));
        saved.Tail.AsSpan(4, 8).CopyTo(mem.Bytes(physics + 0xb14, 8));
        context.Proximity.RestoreActorPhysics(saved.Visitor);
    }

    // Whole paired00904440. All three trials use real shared49b9b0 collision;
    // saved physics/local state is restored when the step is worse or too steep.
    int AIPhys_StepSlideMove(uint physics, T6GjkContext context, ref ActorPhysicsLocal local, bool gravity)
    {
        Vector3 start = AIPhys_ReadVector(physics), velocity = AIPhys_ReadVector(physics + 0xc);
        int result = AIPhys_SlideMove(physics, context, local, gravity);
        if (result == 0) return 1;
        if (result == 2) return 0; // unreachable under authentic904370 boolean adapter
        if (mem.F32(physics + 0x14) > 0f && !local.Walking)
        {
            var down = AIPhys_Trace(physics, context, local, start, new(start.X, start.Y, start.Z - local.StepHeight));
            if (down.Fraction == 1f || !down.Walkable) return 1;
        }
        Vector3 upEnd = new(start.X, start.Y, start.Z + local.StepHeight);
        var up = AIPhys_Trace(physics, context, local, start, upEnd);
        if (up.AllSolid) return up.Fraction == 0f ? 0 : 1;
        var saved = AIPhys_Save(physics, context);
        var savedLocal = local.Copy();
        Vector3 trialStart = AIPhys_Lerp(start, upEnd, up.Fraction);
        mem.I32(physics + 0xf4) = 0x3ff;
        local.GroundPlane = false;
        AIPhys_WriteVector(physics, trialStart);
        AIPhys_WriteVector(physics + 0xc, velocity);
        result = AIPhys_SlideMove(physics, context, local, gravity);
        void Restore() { AIPhys_Restore(physics, context, saved); }
        if (result == 2) { Restore(); local = savedLocal; return 1; }
        Vector3 expected = new(velocity.X * local.FrameTime + start.X, velocity.Y * local.FrameTime + start.Y, 0f);
        Vector3 trial = AIPhys_ReadVector(physics);
        // Original compares error relative to the desired end, not distance
        // travelled; this matters when the unstepped move overshoots or slides.
        float oldX = expected.X - BitConverter.ToSingle(saved.Prefix, 0);
        float oldY = expected.Y - BitConverter.ToSingle(saved.Prefix, 4);
        float newX = expected.X - trial.X, newY = expected.Y - trial.Y;
        if (newY * newY + newX * newX > oldY * oldY + oldX * oldX)
        { Restore(); local = savedLocal; return 1; }
        Vector3 downEnd = new(trial.X, trial.Y, (start.Z - trialStart.Z) + trial.Z);
        var trace = AIPhys_Trace(physics, context, local, trial, downEnd);
        if (!trace.StartSolid) AIPhys_WriteVector(physics, AIPhys_Lerp(trial, downEnd, trace.Fraction));
        if (trace.Fraction < 1f)
        {
            if (trace.Normal.Z < 0.3f) { Restore(); local = savedLocal; return 1; }
            AIPhys_WriteVector(physics + 0xc, AIPhys_ClipVelocity(AIPhys_ReadVector(physics + 0xc),
                trace.Normal, trace.Walkable, 1.001f));
            // Actual6290d0 is max(float,float), evaluated with x87 addition.
            float oldZ = BitConverter.ToSingle(saved.Prefix, 8);
            if ((double)mem.F32(physics + 8) > (double)MathF.Max(start.Z, oldZ) + (double)0.1f)
                mem.I32(physics + 0xf4) = 0x3ff;
        }
        return 1;
    }
}
