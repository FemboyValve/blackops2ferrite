using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual ZM005e9740's g_apl2e05380 is invocation-local here; CallThink owns
    // the persistent GJK input for the entire invocation, including step trials.
    sealed class ActorPhysicsLocal
    {
        public float FrameTime, StepHeight;
        public bool Walking, GroundPlane;
        public readonly T6GjkTraceResult Ground = new();
        public Vector3 PreviousOrigin, PreviousVelocity;
        public int TraceMask;
        public ActorPhysicsLocal Copy()
        {
            var copy = new ActorPhysicsLocal { FrameTime = FrameTime, StepHeight = StepHeight,
                Walking = Walking, GroundPlane = GroundPlane, PreviousOrigin = PreviousOrigin,
                PreviousVelocity = PreviousVelocity, TraceMask = TraceMask };
            copy.Ground.CopyFrom(Ground);
            return copy;
        }
    }

    Vector3 AIPhys_ReadVector(uint address) => new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));
    void AIPhys_WriteVector(uint address, Vector3 value)
    {
        mem.F32(address) = value.X; mem.F32(address + 4) = value.Y; mem.F32(address + 8) = value.Z;
    }
    static float AIPhys_Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    static Vector3 AIPhys_Lerp(Vector3 a, Vector3 b, float fraction) =>
        new((b.X - a.X) * fraction + a.X, (b.Y - a.Y) * fraction + a.Y, (b.Z - a.Z) * fraction + a.Z);

    // Actual0053ebf0. This entry point admits the authenticated no-avoid,
    // world-collision domain. Reachable live entity collision is a
    // strict prerequisite because shared GJK Query has no entity geometry owner.
    int Actor_Physics(uint actor)
    {
        int result = AIPhys_Core(actor);                                                        // 0053ebf7 005e9740
        // 0053ebfe..0053ec45: the entity's avoidance agent (if any) takes the moved origin and velocity
        // (Avoid_UpdateNoGoal 00819b40).
        uint physics = actor + 0x1b90;
        byte handle = mem.U8(T6GameMemory.Ent(mem.I32(physics + 0x3c)) + GL.gentity_t.avoidHandle);
        if (handle != T6Avoidance.Invalid)
            avoidance.UpdateNoGoal(handle, AIPhys_ReadVector(physics), AIPhys_ReadVector(physics + 0xc));
        return result;
    }

    // Actual005e9740, the physics core.
    int AIPhys_Core(uint actor)
    {
        ActorThinkInput? active = AIPhys_Preflight(actor);
        uint physics = actor + 0x1b90;
        var local = new ActorPhysicsLocal
        {
            FrameTime = mem.I32(physics + 0x48) * 0.001f, // original00c5afc4
            StepHeight = mem.U8(physics + 0x64) != 0 ? 10f : 18f, // c0ecfc/bcd8d8
            PreviousOrigin = AIPhys_ReadVector(physics), PreviousVelocity = AIPhys_ReadVector(physics + 0xc),
            TraceMask = mem.I32(physics + 0x68)
        };
        mem.I32(physics + 0xf4) = 0x3ff;
        mem.I32(physics + 0x70) = 0;
        mem.U8(physics + 0x111) = 0;
        mem.I32(physics + 0x20) = 0;
        mem.F32(physics + 0x24) = 0f;
        int type = mem.I32(physics + 0x40);
        if (type == 3)
        {
            AIPhys_WriteVector(physics, AIPhys_ReadVector(physics) + AIPhys_ReadVector(physics + 0x2c));
            return 1;
        }
        if (type == 4)
        {
            ActorThinkInput slide = active!;
            AIPhys_WriteVector(physics + 0xc, AIPhys_ReadVector(physics + 0x2c) * (1f / local.FrameTime));
            AIPhys_SlideMove(physics, slide.Context, local, false);
            return 1;
        }
        ActorThinkInput input = active!;
        using (T6Profile.Scope("actor.phys.groundtrace")) AIPhys_GroundTrace(physics, input.Context, local);
        if (type == 7) { AIPhys_AirMove(physics, input.Context, ref local); return 1; }
        int result;
        using var moveScope = T6Profile.Scope("actor.phys.move");
        if (type is 5 or 6)
        {
            Vector3 wish = AIPhys_ReadVector(physics + 0x2c);
            float inverse = 1f / local.FrameTime;
            AIPhys_WriteVector(physics + 0xc, new(wish.X * inverse, wish.Y * inverse, 0f));
            result = AIPhys_StepSlideMove(physics, input.Context, ref local, true);
        }
        else result = local.Walking ? AIPhys_WalkMove(physics, input.Context, ref local) :
            AIPhys_AirMove(physics, input.Context, ref local);
        AdjustBigDog(physics, input.Context.Map);                                               // 007a61e0 / t6zm 00517db0
        if (local.GroundPlane && local.Ground.Normal.Z >= 0.3f) // original00c628c0
        {
            mem.I32(physics + 0x20) = 1;
            mem.F32(physics + 0x24) = local.Ground.Normal.Z;
            mem.I32(physics + 0x28) = (local.Ground.Sflags >> 20) & 63;
        }
        else mem.I32(physics + 0x28) = 0;
        return result;
    }

    // ===== 007a61e0 (t6zm 00517db0): AdjustBigDog =====
    // For AI_SPECIES_BIGDOG (1), offsets a 60-unit query box forward by 40 units along entity pitch/yaw and up by 50
    // units, then pushes the sphere (radius 27) out of every intersecting static brush (contents 0x2838013) and adds
    // the accumulated pushout to vOrigin.
    void AdjustBigDog(uint physics, T6CollisionMap map)
    {
        const float DegToRad = 0.017453292f;        // __real_3c8efa35 (00b86170)
        const float BoxRadius = 60.0f;              // ACTOR_PLAYER_PUSH_MIN_SPEED (00abcca0)
        const float ForwardOffset = 40.0f;          // TEST_bullet_step[0] (00ad8e64)
        const float HeightOffset = 50.0f;           // DCONSTriotshield_placement_maxs (00ab6ae4)
        const int ContentsMask = 0x2838013;

        uint ent = T6GameMemory.Ent(mem.I32(physics + 0x3c));
        uint entActor = mem.U32(ent + GL.gentity_t.actor);
        if (entActor == 0 || mem.I32(entActor + 0xc) != 1)
            return;

        float yaw = mem.F32(ent + GE.r_currentAngles + 4) * DegToRad;
        float cosYaw = (float)Math.Cos(yaw), sinYaw = (float)Math.Sin(yaw);
        float pitch = mem.F32(ent + GE.r_currentAngles) * DegToRad;
        float cosPitch = (float)Math.Cos(pitch), sinPitch = (float)Math.Sin(pitch);
        Vector3 origin = AIPhys_ReadVector(physics);
        Vector3 center = new(
            cosPitch * cosYaw * ForwardOffset + origin.X,
            cosPitch * sinYaw * ForwardOffset + origin.Y,
            ForwardOffset * -sinPitch + origin.Z + HeightOffset);
        Vector3 mn = new(center.X - BoxRadius, center.Y - BoxRadius, center.Z - BoxRadius);
        Vector3 mx = new(center.X + BoxRadius, center.Y + BoxRadius, center.Z + BoxRadius);
        var visitor = new T6StaticVisitor(map);
        visitor.IntersectBox(mn, mx, ContentsMask);
        Vector3 acc = Vector3.Zero;
        for (int i = 0; i < visitor.Brushes.Count; ++i)
        {
            if (AIPhys_SphereBrushPushout(center, map, visitor.Brushes[i], out Vector3 pushv))
            {
                acc = new(pushv.X + acc.X, pushv.Y + acc.Y, pushv.Z + acc.Z);
                center = new(pushv.X + center.X, pushv.Y + center.Y, pushv.Z + center.Z);
            }
        }
        AIPhys_WriteVector(physics, new(acc.X + origin.X, origin.Y + acc.Y, origin.Z + acc.Z));
    }

    // ===== 007a60f0: SphereBrushPushout =====
    static bool AIPhys_SphereBrushPushout(Vector3 pos, T6CollisionMap map, int brushIndex, out Vector3 pushv)
    {
        const float PushRadius = 27.0f;             // retail 00ea2df0 (radius)
        Vector3 closest = AIPhys_GetClosestPointToBrush(pos, map, brushIndex);
        float dx = closest.X - pos.X, dy = closest.Y - pos.Y, dz = closest.Z - pos.Z;
        float dist = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        float divisor = 0.0f <= -dist ? 1.0f : dist;
        float invDist = 1.0f / divisor;
        if (PushRadius <= dist)
        {
            pushv = Vector3.Zero;
            return false;
        }
        float push = -(PushRadius - dist);
        pushv = new(push * invDist * dx, dy * invDist * push, dz * invDist * push);
        return true;
    }

    // ===== 0065f3a0: CM_GetClosestPointToBrush =====
    static Vector3 AIPhys_GetClosestPointToBrush(Vector3 p, T6CollisionMap map, int brushIndex)
    {
        T6ClipMap.Brush brush = map.Clip.Brushes[brushIndex];
        float rx = p.X < brush.Maxs.X ? p.X : brush.Maxs.X;
        float ry = p.Y < brush.Maxs.Y ? p.Y : brush.Maxs.Y;
        float rz = p.Z < brush.Maxs.Z ? p.Z : brush.Maxs.Z;
        if (rx <= brush.Mins.X) rx = brush.Mins.X;
        if (ry <= brush.Mins.Y) ry = brush.Mins.Y;
        if (rz <= brush.Mins.Z) rz = brush.Mins.Z;
        T6Walkability.Plane[] sides = map.BrushSides[brushIndex];
        for (int i = 0; i < sides.Length; ++i)
        {
            Vector3 n = sides[i].Normal;
            float d = (n.Y * ry + n.X * rx + n.Z * rz) - sides[i].Distance;
            if (0.0f < d)
            {
                float nd = -d;
                rx = n.X * nd + rx;
                ry = ry + n.Y * nd;
                rz = n.Z * nd + rz;
            }
        }
        return new(rx, ry, rz);
    }

    // The active CallThink input is retail's physics +114 gjkcc pointer: null outside Actor_CallThink.
    ActorThinkInput? AIPhys_Preflight(uint actor)
    {
        uint physics = actor + 0x1b90;
        ActorThinkInput? input = actorActiveThinkInputs.TryGetValue(actor, out var active) ? active : null;
        if (input != null && input.PhysicsId != physics)
            throw Trap(0x0053ebf0, "Actor_Physics: the active CallThink input belongs to another physics record");
        int type = mem.I32(physics + 0x40);
        // Every arm but NOCLIP traces through 004def00 with physics +114 (actor +1ca4), which only Actor_CallThink
        // (008fa3c2..008fa3ff) holds; outside it the pointer is 0 and 00588bd9 dereferences it. Refused before any store.
        if (type != 3 && input == null)
            throw Trap(0x00588bd9, "Actor_Physics: a tracing physics type outside Actor_CallThink dereferences a null gjkcc (physics +114)");
        if (type is < 1 or > 7 || mem.I32(physics + 0x48) <= 0)
            throw Trap(0x005e9740, "Actor_Physics: invalid physics type or frame duration");
        // The live entities an actor's physics reaches are resolved per query by the server GJK source (each candidate's
        // geometry kind is checked there, 005284b0); there is no whole-world scan in retail.
        if (type != 3)
            ServerCollisionSource.PreflightAuxiliary(new T6GjkQueryInput
            {
                Contents = mem.I32(physics + 0x68), QueryFlags = 3, IsServerThread = true,
                PassEntityNum = input!.EntityNumber, PassOwnerNum = ServerCollisionSource.PassOwner(input.EntityNumber)
            });
        return input;
    }

    // Actual0041cab0: none1023 is retained; only world1022 is excluded.
    void AIPhys_AddTouchEnt(uint physics, int entity)
    {
        if (entity == 0x3fe) return;
        int count = mem.I32(physics + 0x70);
        if (count == 32) return;
        if (count is < 0 or > 32) throw Trap(0x0041cab0, "AIPhys_AddTouchEnt: corrupt touch count");
        for (int k = 0; k < count; ++k)
            if (mem.I32(physics + 0x74 + (uint)k * 4) == entity) return;
        mem.I32(physics + 0x74 + (uint)count * 4) = entity;
        mem.I32(physics + 0x70) = count + 1;
    }

    // Actual00702fc0 vtable00c001ac slot0. FillResults is genuine005cfac0's
    // supported world geometry arm; non-world query geometry is preflighted out.
    void AIPhys_CustomProcess(uint physics, T6GjkTraceOutput hit)
    {
        var trace = new T6GjkTraceResult();
        T6GjkTrace.FillResults(hit, false, trace);
        int entity = AIPhys_TraceEntity(trace);
        mem.U8(physics + 0x111) = 1;
        AIPhys_AddTouchEnt(physics, entity);
        if (mem.I32(physics + 0xf4) == 0x3ff && (hit.HitNormal.X != 0f || hit.HitNormal.Y != 0f))
        {
            mem.I32(physics + 0xf4) = entity;
            AIPhys_WriteVector(physics + 0xf8, hit.HitPoint);
            AIPhys_WriteVector(physics + 0x104, hit.HitNormal);
        }
    }

    static int AIPhys_TraceEntity(T6GjkTraceResult trace) => trace.HitType == T6TraceHitType.Entity ? trace.HitId :
        trace.HitType is T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass ? 0x3fe : 0x3ff;

    // Actual00904370 explicitly normalizes shared6416b0's result to boolean.
    int AIPhys_SlideMove(uint physics, T6GjkContext context, ActorPhysicsLocal local, bool gravity)
    {
        float g = mem.F32(physics + 0x44);
        int integerGravity = !float.IsFinite(g) || g >= 2147483648f || g < -2147483648f ? int.MinValue : (int)g;
        int result = T6GjkSlideMove.SlideMove(context, new T6GjkSlideMoveInput
        {
            Position = AIPhys_ReadVector(physics), Velocity = AIPhys_ReadVector(physics + 0xc),
            Gravity = integerGravity, HasGravity = gravity, Mins = AIPhys_ReadVector(physics + 0x4c),
            Maxs = AIPhys_ReadVector(physics + 0x58), Tracemask = local.TraceMask,
            ClientNum = mem.I32(physics + 0x3c), Frametime = local.FrameTime, DoStepDown = false,
            CustomProcess = hit => AIPhys_CustomProcess(physics, hit)
        }, out var output);
        AIPhys_WriteVector(physics, output.NewPosition);
        AIPhys_WriteVector(physics + 0xc, output.NewVelocity);
        mem.U8(physics + 0x110) = 0;
        return result == 0 ? 0 : 1;
    }

    // Actual004def00 non-null physics arm. The active context is retained.
    T6GjkTraceResult AIPhys_Trace(uint physics, T6GjkContext context, ActorPhysicsLocal local, Vector3 start, Vector3 end)
    {
        var trace = new T6GjkTraceResult();
        T6GjkTrace.PlayerTrace(context, trace, start, AIPhys_ReadVector(physics + 0x4c),
            AIPhys_ReadVector(physics + 0x58), end, mem.I32(physics + 0x3c), local.TraceMask);
        return trace;
    }

    // Actual00903de0. Walkable slope projection avoids overbounce only when
    // horizontal speed squared is at least vertical speed squared.
    static Vector3 AIPhys_ClipVelocity(Vector3 velocity, Vector3 normal, bool walkable, float overbounce)
    {
        if (walkable && velocity.X * velocity.X + velocity.Y * velocity.Y >= velocity.Z * velocity.Z)
            return new(velocity.X * normal.Z, velocity.Y * normal.Z, -velocity.X * normal.X - velocity.Y * normal.Y);
        float dot = AIPhys_Dot(velocity, normal);
        float backoff = dot < 0f ? dot * overbounce : dot / overbounce;
        return new(velocity.X - normal.X * backoff, velocity.Y - normal.Y * backoff, velocity.Z - normal.Z * backoff);
    }

    // Air/Walk inline positive-dot multiplication uses original00c0d910,
    // whereas the standalone ClipVelocity owner divides by its argument.
    static Vector3 AIPhys_ProjectMotion(Vector3 velocity, Vector3 normal, bool walkable)
    {
        if (walkable && velocity.X * velocity.X + velocity.Y * velocity.Y >= velocity.Z * velocity.Z)
            return new(velocity.X * normal.Z, velocity.Y * normal.Z, -velocity.X * normal.X - velocity.Y * normal.Y);
        float dot = AIPhys_Dot(velocity, normal);
        float backoff = dot < 0f ? dot * 1.001f : dot * 0.99900097f;
        return new(velocity.X - normal.X * backoff, velocity.Y - normal.Y * backoff, velocity.Z - normal.Z * backoff);
    }

    int AIPhys_AirMove(uint physics, T6GjkContext context, ref ActorPhysicsLocal local)
    {
        if (local.GroundPlane)
            AIPhys_WriteVector(physics + 0xc, AIPhys_ProjectMotion(AIPhys_ReadVector(physics + 0xc),
                local.Ground.Normal, local.Ground.Walkable));
        return AIPhys_StepSlideMove(physics, context, ref local, true);
    }

    int AIPhys_WalkMove(uint physics, T6GjkContext context, ref ActorPhysicsLocal local)
    {
        Vector3 wish = AIPhys_ReadVector(physics + 0x2c);
        float inverse = 1f / local.FrameTime;
        Vector3 velocity = new(wish.X * inverse, wish.Y * inverse, 0f);
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
        Vector3 projected = AIPhys_ProjectMotion(velocity, local.Ground.Normal, local.Ground.Walkable);
        if (velocity.X * projected.X + velocity.Y * projected.Y > 0f)
        {
            float length = MathF.Sqrt(projected.X * projected.X + projected.Y * projected.Y + projected.Z * projected.Z);
            float scale = 1f / (length > 0f ? length : 1f);
            projected = new(projected.X * scale * speed, projected.Y * scale * speed, projected.Z * scale * speed);
        }
        AIPhys_WriteVector(physics + 0xc, projected);
        if (projected.X == 0f && projected.Y == 0f && local.GroundPlane) return 1;
        return AIPhys_StepSlideMove(physics, context, ref local, false);
    }
}
