using System.Numerics;
using T6.Content.Gsc;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// The vehicle slide move (Docs/T6VehiclePort.md, group 3): VEH_SlideMoveAndNotify / VEH_SlideMove over the server's
// generic G_SlideMove (t6mp 0046bcb0, g_stepslide.cpp), VEH_ClipVelocity, and the crash checks. Transcribed from the
// t6mp bodies.
//
// G_SlideMove has two halves: the box / capsule slide over G_TraceCapsule (ported here) and, for a vehicle whose
// collision is a collmap or a cylinder (vehicle_t.flags & 0x600, set by VEH_InitPhysics), the GJK character-controller
// path (gjkcc_prolog / gjk_slide_move / gjkcc_epilog with a vehicle create record): a loud trap until the vehicle GJK
// input is ported.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>s_phys.hasGround (t6mp 0249d760) and its ground normal (0249d720): the ground the last vehicle ground
    /// trace found; VEH_SlideMoveAndNotify clears the flag before an aircraft slide.</summary>
    bool vehPhysHasGround_;
    Vector3 vehPhysGroundNormal_;

    // ===== t6mp 0085dc60: VEH_ClipVelocity(in, normal, out) (server 00606020) =====
    // On a walkable plane (normal.z >= 0.7) with a mostly horizontal velocity: the horizontal velocity scaled by
    // normal.z and the vertical one that keeps it on the plane. Otherwise the usual backoff (dot * 1.01 into the plane,
    // dot / 1.01 away from it).
    static void VEH_ClipVelocity(Vector3 velocity, Vector3 normal, out Vector3 result)
    {
        if (normal.Z >= 0.7f && velocity.X * velocity.X + velocity.Y * velocity.Y >= velocity.Z * velocity.Z)
        {
            float z = -(velocity.X * normal.X) - normal.Y * velocity.Y;
            result = new(velocity.X * normal.Z, velocity.Y * normal.Z, z);
            return;
        }
        float backoff = velocity.X * normal.X + normal.Y * velocity.Y + normal.Z * velocity.Z;
        if (0.0f > backoff)
            backoff = backoff * 1.0099999904632568f;
        else
            backoff = backoff * 0.9900990128517151f;
        result = new(velocity.X - normal.X * backoff, velocity.Y - normal.Y * backoff, velocity.Z - backoff * normal.Z);
    }

    /// <summary>Trace_GetEntityHitId (t6mp 004ac3d0): the entity a trace hit; a dynent or glass is 0x3fe, nothing 0x3ff.</summary>
    static int VehTraceEntityHitId(in T6Trace trace) => trace.HitType switch
    {
        T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass => 0x3fe,
        T6TraceHitType.Entity => (ushort)trace.HitId,
        _ => 0x3ff,
    };

    /// <summary>1 / length of a vector as the slide move takes it: a zero length divides by 1.</summary>
    static float VehInvLength(float lengthSquaredSum)
    {
        float len = MathF.Sqrt(lengthSquaredSum);
        return 1.0f / (-len >= 0.0f ? 1.0f : len);
    }

    // ===== t6mp 0046bcb0: G_SlideMove(params), the trace half (server 005fb610) =====
    // The classic slide: up to four traces along the velocity, each hit plane clipping the velocity (and, with gravity,
    // the end-of-frame velocity) against every plane met so far; two planes slide along their crease, three stop the
    // move. origin and velocity are phys members (game memory); returns whether anything was hit. bumpEntityNum is the
    // entity of the first hit.
    bool G_SlideMove(float deltaTime, uint origin, uint velocity, Vector3 mins, Vector3 maxs, bool gravity, bool hasGround,
        bool zerog, Vector3 groundNormal, int passEntityNum, uint clipMask, out int bumpEntityNum, out bool inSolid)
    {
        inSolid = false;
        bumpEntityNum = 0x3ff;
        Vector3 vel = new(mem.F32(velocity), mem.F32(velocity + 4), mem.F32(velocity + 8));
        Vector3 endVelocity = vel;
        float timeLeft = deltaTime;
        Span<Vector3> planes = stackalloc Vector3[6];
        int numplanes;
        if (gravity)
        {
            endVelocity.Z = vel.Z - timeLeft * 800.0f;
            vel.Z = (endVelocity.Z + vel.Z) * 0.5f;
            if (hasGround)
                VEH_ClipVelocity(vel, groundNormal, out vel);                                   // 0046bebd
        }
        if (hasGround)
        {
            planes[0] = groundNormal;
            numplanes = 1;
        }
        else
            numplanes = 0;
        float inv = VehInvLength(vel.X * vel.X + vel.Y * vel.Y + vel.Z * vel.Z);
        planes[numplanes] = new(vel.X * inv, vel.Y * inv, vel.Z * inv);
        ++numplanes;
        Vector3 pos = new(mem.F32(origin), mem.F32(origin + 4), mem.F32(origin + 8));
        int bumpcount = 0;
        bool stopped = false;
        for (; bumpcount < 4; ++bumpcount)
        {
            Vector3 end = new(vel.X * timeLeft + pos.X, vel.Y * timeLeft + pos.Y, vel.Z * timeLeft + pos.Z);
            T6Trace trace = GTraceWorld.HandlerTrace(pos, mins, maxs, end, passEntityNum, clipMask);   // 0046c009 0057cc20
            if (trace.AllSolid)
            {
                if (!zerog)
                    vel.Z = 0.0f;
                inSolid = true;
                stopped = true;
                break;
            }
            float fraction = trace.Fraction;
            if (fraction > 0.0f)
                pos = new((end.X - pos.X) * fraction + pos.X, (end.Y - pos.Y) * fraction + pos.Y, (end.Z - pos.Z) * fraction + pos.Z);
            if (fraction == 1.0f)
                break;
            timeLeft = timeLeft - fraction * timeLeft;
            if (bumpcount == 0)
                bumpEntityNum = VehTraceEntityHitId(trace);                                     // 0046c0bb 004ac3d0
            if (numplanes >= 5)
            {
                vel = Vector3.Zero;
                stopped = true;
                break;
            }
            Vector3 normal = trace.Normal;
            int i;
            for (i = 0; i < numplanes; ++i)
            {
                if (planes[i].X * normal.X + planes[i].Y * normal.Y + normal.Z * planes[i].Z > 0.99f)
                {
                    VEH_ClipVelocity(vel, normal, out vel);                                     // 0046c145
                    vel = new(normal.X + vel.X, vel.Y + normal.Y, vel.Z + normal.Z);
                    break;
                }
            }
            if (i < numplanes)
                continue;
            planes[numplanes] = normal;
            ++numplanes;
            for (i = 0; i < numplanes; ++i)
            {
                float into = planes[i].X * vel.X + planes[i].Y * vel.Y + vel.Z * planes[i].Z;
                if (into >= 0.1f)
                    continue;
                VEH_ClipVelocity(vel, planes[i], out Vector3 clipVelocity);                     // 0046c23f
                VEH_ClipVelocity(endVelocity, planes[i], out Vector3 endClipVelocity);          // 0046c253
                bool dead = false;
                for (int j = 0; j < numplanes; ++j)
                {
                    if (j == i)
                        continue;
                    if (clipVelocity.X * planes[j].X + clipVelocity.Y * planes[j].Y + clipVelocity.Z * planes[j].Z >= 0.1f)
                        continue;
                    VEH_ClipVelocity(clipVelocity, planes[j], out clipVelocity);                // 0046c2c1
                    VEH_ClipVelocity(endClipVelocity, planes[j], out endClipVelocity);          // 0046c2cf
                    Vector3 pi = planes[i], pj = planes[j];
                    if (pi.X * clipVelocity.X + pi.Y * clipVelocity.Y + pi.Z * clipVelocity.Z >= 0.0f)
                        continue;
                    // The crease of the two planes: cross(planes[i], planes[j]), normalized.
                    float cx = pi.Y * pj.Z - pi.Z * pj.Y;
                    float cz = pi.X * pj.Y - pi.Y * pj.X;
                    float cy = pi.Z * pj.X - pi.X * pj.Z;
                    float scale = VehInvLength(cy * cy + cx * cx + cz * cz);
                    cx = cx * scale;
                    cy = cy * scale;
                    cz = cz * scale;
                    float d = vel.Y * cy + cx * vel.X + vel.Z * cz;
                    clipVelocity = new(cx * d, cy * d, cz * d);
                    d = cy * endVelocity.Y + cx * endVelocity.X + cz * endVelocity.Z;
                    endClipVelocity = new(cx * d, cy * d, cz * d);
                    for (int k = 0; k < numplanes; ++k)
                    {
                        if (k == i || k == j)
                            continue;
                        if (!(planes[k].X * clipVelocity.X + planes[k].Y * clipVelocity.Y + clipVelocity.Z * planes[k].Z >= 0.1f))
                        {
                            dead = true;                                                        // 0046c586: three planes, the move stops
                            break;
                        }
                    }
                    if (dead)
                        break;
                }
                if (dead)
                {
                    vel = Vector3.Zero;
                    stopped = true;
                    break;
                }
                vel = clipVelocity;
                endVelocity = endClipVelocity;
                break;
            }
            if (stopped)
                break;
        }
        if (!stopped && gravity)
            vel = endVelocity;
        mem.F32(origin) = pos.X;
        mem.F32(origin + 4) = pos.Y;
        mem.F32(origin + 8) = pos.Z;
        mem.F32(velocity) = vel.X;
        mem.F32(velocity + 4) = vel.Y;
        mem.F32(velocity + 8) = vel.Z;
        return stopped || bumpcount != 0;
    }

    // ===== t6mp 006a0730: VEH_SlideMove(ent, gravity, frametime, bumpEntityNum out) (server 006066a0) =====
    // G_SlideMove over the vehicle's phys origin / velocity / bounds, passing the entity and its clipmask, with the ground
    // of s_phys. A vehicle with a collmap or cylinder collision (flags & 0x600) takes the GJK path.
    bool VEH_SlideMove(uint ent, bool gravity, float frametime, out int bumpEntityNum)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        if ((mem.I32(veh + VH.flags) & (VEH_FLAG_COLLMAP | VEH_FLAG_CYLINDER)) != 0)
            throw Trap(0x0047f6e0, "VEH_SlideMove: a vehicle with collmap / cylinder collision (flags & 0x600) slides through the GJK character controller (gjkcc_prolog 0047f6e0, gjk_slide_move 00508b20 with a vehicle create record): not ported");
        Vector3 mins = new(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8));
        Vector3 maxs = new(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8));
        return G_SlideMove(frametime, phys + VP.origin, phys + VP.vel, mins, maxs, gravity, vehPhysHasGround_, false,
            vehPhysGroundNormal_, mem.I32(ent + GE.s_number), (uint)mem.I32(ent + GE.clipmask), out bumpEntityNum, out _);   // 006a0804 0046bcb0
    }

    // ===== t6mp 0085e190: VEH_SlideMoveAndNotify(ent in edi) (server 00606870) =====
    // A moving vehicle slides one frame without ground; when something was hit and the vehicle did not end where its
    // velocity would have carried it, "veh_collision" is notified with the direction of the deflection and the
    // velocity before the move; a deflection pointing up (z > 0.95: landed on something) halves the velocity.
    void VEH_SlideMoveAndNotify(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint vel = phys + VP.vel;
        float vx = mem.F32(vel), vy = mem.F32(vel + 4), vz = mem.F32(vel + 8);
        if (vx == 0.0f && vy == 0.0f && vz == 0.0f)
            return;
        float ox = mem.F32(phys + VP.origin), oy = mem.F32(phys + VP.origin + 4), oz = mem.F32(phys + VP.origin + 8);
        vehPhysHasGround_ = false;                                                              // 0085e23c
        if (!VEH_SlideMove(ent, false, VehFrameTime, out _))                                    // 0085e246 006a0730
            return;
        float ez = vz * VehFrameTime + oz;
        float ex = vx * VehFrameTime + ox;
        float ey = vy * VehFrameTime + oy;
        float dx = mem.F32(phys + VP.origin) - ex;
        float dy = mem.F32(phys + VP.origin + 4) - ey;
        float dz = mem.F32(phys + VP.origin + 8) - ez;
        float len = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        float scale = 1.0f / (-len >= 0.0f ? 1.0f : len);
        dx = dx * scale;
        dy = dy * scale;
        dz = dz * scale;
        if (!(len > 0.0f))
            return;
        Span<float> v = stackalloc float[3];
        v[0] = dx;
        v[1] = dy;
        v[2] = dz;
        GscVm.Scr_AddVector(inst, v);                                                           // 0085e341 0052c450
        v[0] = vx;
        v[1] = vy;
        v[2] = vz;
        GscVm.Scr_AddVector(inst, v);
        VehNotify(ent, "veh_collision", 2);   // 0085e35d 00415b40
        if (dz > 0.95f)
        {
            mem.F32(vel) = VehCollisionUpVelScale * mem.F32(vel);
            mem.F32(vel + 4) = mem.F32(vel + 4) * VehCollisionUpVelScale;
            mem.F32(vel + 8) = mem.F32(vel + 8) * VehCollisionUpVelScale;
        }
    }

    /// <summary>The trace of the crash checks: the vehicle's bounds from its origin to `end`, passing itself.</summary>
    T6Trace VehCrashTrace(uint ent, uint phys, Vector3 end) => GTraceWorld.HandlerTrace(
        new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)),
        new(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8)),
        new(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8)),
        end, mem.I32(ent + GE.s_number), (uint)mem.I32(ent + GE.clipmask));

    void VehNotifyCrash(uint ent, uint phys, Vector3 normal, string notify)
    {
        Span<float> v = stackalloc float[3];
        v[0] = normal.X;
        v[1] = normal.Y;
        v[2] = normal.Z;
        GscVm.Scr_AddVector(inst, v);
        v[0] = mem.F32(phys + VP.vel);
        v[1] = mem.F32(phys + VP.vel + 4);
        v[2] = mem.F32(phys + VP.vel + 8);
        GscVm.Scr_AddVector(inst, v);
        VehNotify(ent, notify, 2);
    }

    bool VehIsMoving(uint phys) =>
        !(mem.F32(phys + VP.vel) == 0.0f && mem.F32(phys + VP.vel + 4) == 0.0f && mem.F32(phys + VP.vel + 8) == 0.0f);

    // ===== t6mp 0054ecf0: VEH_CheckForPredictedCrash(ent) (server 005939a0) =====
    // A moving vehicle traces its bounds along its velocity for vehHelicopterLookaheadTime seconds (0: no check); a hit
    // notifies "veh_predictedcollision" with the hit normal and the velocity.
    void VEH_CheckForPredictedCrash(uint ent)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        // vehHelicopterLookaheadTime (default 1, flags 0x80): Helicopter_RegisterDvars (006b8510) registers it from
        // BG_RegisterServerDvars at G_InitGame (Dvars.ServerGame.g.cs).
        float time = DvarFloat("vehHelicopterLookaheadTime");                                   // 0054ed1c 005be6f0
        if (time == 0.0f || !VehIsMoving(phys))
            return;
        Vector3 end = new(mem.F32(phys + VP.vel) * time + mem.F32(phys + VP.origin),
            mem.F32(phys + VP.vel + 4) * time + mem.F32(phys + VP.origin + 4),
            mem.F32(phys + VP.vel + 8) * time + mem.F32(phys + VP.origin + 8));
        T6Trace trace = VehCrashTrace(ent, phys, end);                                          // 0054edd5 0057cc20
        if (1.0f > trace.Fraction)
            VehNotifyCrash(ent, phys, trace.Normal, "veh_predictedcollision");                  // 0054ee0b
    }

    // ===== t6mp 006de9c0: VEH_CheckForCrash(ent, endPos) (server 00593b20) =====
    // A moving vehicle traces its bounds to endPos; a hit notifies "veh_collision" with the hit normal and the velocity.
    void VEH_CheckForCrash(uint ent, Vector3 endPos)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        if (!VehIsMoving(phys))
            return;
        T6Trace trace = VehCrashTrace(ent, phys, endPos);                                       // 006dea3d 0057cc20
        if (1.0f > trace.Fraction)
            VehNotifyCrash(ent, phys, trace.Normal, "veh_collision");                           // 006dea73
    }
}
