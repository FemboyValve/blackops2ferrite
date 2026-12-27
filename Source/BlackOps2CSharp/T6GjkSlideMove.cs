using System.Numerics;

namespace T6.Game;

/// <summary>gjk_slide_move_input_t as setup_player_gjk_slide_move_input (server 0x008560d0) fills it.</summary>
internal sealed class T6GjkSlideMoveInput
{
    public Vector3 Position;          // *+0x04 &ps->origin
    public Vector3 Velocity;          // *+0x08 &ps->velocity
    public int Gravity;               // +0x0c ps->gravity
    public bool HasGravity;           // +0x10
    public Vector3 Mins, Maxs;        // *+0x14 / *+0x18
    public int Tracemask;             // +0x1c
    public int ClientNum;             // +0x20
    public float Frametime;           // +0x24
    public bool DoStepDown;           // +0x28
    /// <summary>player_gjk_slide_move_input_t::custom_process (server 0x00856060): PM_AddTouchEnt / PM_AddTouchGlass
    /// of each hit. World hits (hitId 0x3fe) add nothing.</summary>
    public Action<T6GjkTraceOutput>? CustomProcess;
}

/// <summary>gjk_slide_move_output_t.</summary>
internal struct T6GjkSlideMoveOutput
{
    public Vector3 NewPosition;
    public Vector3 NewVelocity;
    public bool ExpensivePushOut;
    public bool ExpensivePushOutFailed;
}

/// <summary>The GJK slide move of bg_slidemove (server 0x00854810 .. 0x00855530).</summary>
internal static class T6GjkSlideMove
{
    const float MinTime = 0.016666668f;                 // __real_3c888889 (0x00b863cc)
    const float StopLengthSq = 9.99999974737875e-05f;   // DAT_00b0326c (1e-4)
    const float PushOutMinSq = 400f;                    // DAT_00b0e6f0
    const float DeltaMin = 0.001f;                      // delta_min
    const float PushOutViolation = -5f;                 // 0x00abcc94
    const float PushOutConverged = 0.010000001f;        // 0x00b86114 (0x3c23d70b)

    /// <summary>add_hit_info (server 0x00853e80).</summary>
    internal static void AddHitInfo(T6GjkTraceOutput gto, T6GeomPlaneArray planes, List<T6GjkGeomInfo> skipList)
    {
        // Retail writes through a null slot once all 128 are used (a crash); the port drops the hit instead.
        T6GeomPlane? plane = planes.Allocate();
        if (plane is not null)
        {
            plane.Normal = gto.HitNormal;
            plane.Arm = gto.Arm;
            Vector3 hp = gto.HitPoint, n = plane.Normal;
            float dist = hp.Y * n.Y + n.X * hp.X;
            plane.Dist = dist + hp.Z * n.Z;
            plane.Enabled = true;
            plane.Walkable = T6GjkTrace.IsWalkable(gto);
            plane.NoPushOut = false;   // no_push_out (0x00853e10): world geoms have no entity
        }
        skipList.Add(gto.Gi);
    }

    // The right-hand side of every plane at a position: dist - n . (arm + position), clamped to 0 when requested.
    static void UpdateRightSides(T6GeomPlaneArray planes, Vector3 p, bool clampAll)
    {
        for (int i = 0; i < planes.Count; ++i)
        {
            T6GeomPlane plane = planes.Slots[i];
            plane.Lambda = 0f;
            Vector3 n = plane.Normal, a = plane.Arm;
            float s = n.Y * (a.Y + p.Y) + n.X * (a.X + p.X);
            s += n.Z * (a.Z + p.Z);
            float rs = plane.Dist - s;
            plane.RightSide = rs;
            if ((clampAll || plane.NoPushOut) && rs > 0f)
                plane.RightSide = 0f;
        }
    }

    /// <summary>gjk_slide_move1 (server 0x00854810).</summary>
    internal static int SlideMove1(T6GjkContext gcci, T6GjkSlideMoveInput input, bool noPushOut,
        ref T6GjkSlideMoveOutput output, out bool needsPushOut)
    {
        var planes = new T6GeomPlaneArray();
        Vector3 v = input.Velocity;
        Vector3 pos = input.Position;
        float endVz = v.Z;
        if (input.HasGravity)
            endVz = v.Z - (float)input.Gravity * input.Frametime;
        float halfFrame = input.Frametime * 0.5f;
        Vector3 end = new(pos.X + (v.X + v.X) * halfFrame, pos.Y + (v.Y + v.Y) * halfFrame,
            pos.Z + (v.Z + endVz) * halfFrame);
        T6GjkTraceInput gti = T6GjkTrace.Setup(gcci, pos, input.Mins, input.Maxs, end, input.ClientNum,
            input.Tracemask);
        float ft = input.Frametime;
        Vector3 translation = new(end.X - pos.X, end.Y - pos.Y, end.Z - pos.Z);   // local_1950
        Vector3 moveTarget = new(v.X * ft, v.Y * ft, endVz * ft);                 // local_1920
        Vector3 moveResult = moveTarget;                                          // local_1910
        Vector3 remainingTranslation = translation;                               // local_18f0
        gti.ExitOnPenetration = false;
        needsPushOut = false;
        float maxDistSq = (translation.X * translation.X + translation.Y * translation.Y +
            translation.Z * translation.Z) * 16f;
        if (!(maxDistSq > PushOutMinSq))
            maxDistSq = PushOutMinSq;
        Vector3 start = pos;
        float used = 0f;
        int limit = T6GeomPlaneArray.Capacity - planes.Count;
        var output1 = new T6GjkTraceOutputList();
        for (int iteration = 0; iteration < limit; ++iteration)
        {
            gti.ExtraTime = MinTime;
            gcci.CgToWorld.W = pos;
            gti.QueryInput.CgPosition = pos;
            float remaining = input.Frametime - used;
            gti.ExtraTime = MinTime > remaining ? 1f : MinTime / remaining;
            gti.SkipSentients = 0f;
            gti.QueryInput.CgTranslation = translation;
            T6GjkTrace.Trace(gti, output1);
            if (output1.FirstHit is not { } firstHit)
            {
                pos = new(pos.X + gti.QueryInput.CgTranslation.X, pos.Y + gti.QueryInput.CgTranslation.Y,
                    pos.Z + gti.QueryInput.CgTranslation.Z);
                break;
            }
            float hitTime = firstHit.HitTime * remaining;
            float usedThis = 0f;
            if (hitTime > MinTime)
            {
                float t = firstHit.HitTime;
                Vector3 q = gti.QueryInput.CgTranslation;
                pos = new(t * q.X + pos.X, t * q.Y + pos.Y, t * q.Z + pos.Z);
                float s = 1f - firstHit.HitTime;
                remainingTranslation = new(s * translation.X, translation.Y * s, translation.Z * s);
                moveTarget = moveResult;
                used = hitTime + used;
                usedThis = hitTime;
            }
            foreach (T6GjkTraceOutput gto in output1.List)
            {
                if (!(MinTime >= gto.HitTime * remaining - usedThis))
                    continue;
                if (noPushOut && 0f > gto.HitDist)
                {
                    float d = gto.HitDist;
                    gto.HitPoint = new(d * gto.HitNormal.X + gto.HitPoint.X, gto.HitNormal.Y * d + gto.HitPoint.Y,
                        gto.HitNormal.Z * d + gto.HitPoint.Z);
                    gto.HitDist = 0f;
                }
                AddHitInfo(gto, planes, gti.QueryInput.GeomSkipList);
                input.CustomProcess?.Invoke(gto);
            }
            UpdateRightSides(planes, pos, noPushOut);
            translation = T6GjkProject.Project(remainingTranslation, planes);
            float dy = translation.Y + pos.Y - start.Y;
            float dx = translation.X + pos.X - start.X;
            float dz = translation.Z + pos.Z - start.Z;
            float distSq = dy * dy + dx * dx;
            distSq += dz * dz;
            if (distSq > maxDistSq)
            {
                needsPushOut = true;
                return 0;
            }
            for (int i = 0; i < planes.Count; ++i)
                if (planes.Slots[i].RightSide > 0f)
                    planes.Slots[i].RightSide = 0f;
            moveResult = T6GjkProject.Project(moveTarget, planes);
            float lengthSq = translation.X * translation.X + translation.Y * translation.Y;
            lengthSq += translation.Z * translation.Z;
            if (StopLengthSq > lengthSq)
                break;
        }

        float inverse = 1f / input.Frametime;
        Vector3 velocity = new(inverse * moveResult.X, moveResult.Y * inverse, moveResult.Z * inverse);
        Vector3 outVelocity = velocity;
        if (input.DoStepDown && planes.Count != 0)
            StepDown(planes, ref pos, velocity, ref outVelocity);
        output.NewPosition = pos;
        output.NewVelocity = outVelocity;
        return planes.Count > 0 ? 1 : 0;
    }

    // gjk_slide_move1's step-down tail (0x00854f45 .. 0x008554c2): settle onto the nearest walkable plane below.
    static void StepDown(T6GeomPlaneArray planes, ref Vector3 pos, Vector3 velocity, ref Vector3 outVelocity)
    {
        float nearest = 10000f;
        for (int i = 0; i < planes.Count; ++i)
        {
            T6GeomPlane plane = planes.Slots[i];
            plane.Enabled = false;
            if (!plane.Walkable)
                continue;
            float d = Height(plane, pos);
            if (nearest > d)
                nearest = d;
        }
        if (!(nearest > 0.1f) || nearest == 10000f)
            return;
        Vector3 downStart = new(0f, 0f, -30f);   // local_1920
        Vector3 down = downStart;                  // local_1950
        for (int iteration = 0; iteration < planes.Count; ++iteration)
        {
            float best = 1f;
            T6GeomPlane? bestPlane = null;
            for (int i = 0; i < planes.Count; ++i)
            {
                T6GeomPlane plane = planes.Slots[i];
                if (plane.Enabled)
                    continue;
                Vector3 n = plane.Normal, a = plane.Arm;
                float az = pos.Z + a.Z;
                float denominator = n.X * down.X + n.Y * down.Y;
                denominator += n.Z * down.Z;
                if (!(MathF.Abs(denominator) > DeltaMin))
                    continue;
                float s = n.X * (a.X + pos.X) + n.Y * (a.Y + pos.Y);
                s += n.Z * az;
                s -= plane.Dist;
                float t = s * (-1f / denominator);
                if (best > t)
                {
                    best = t;
                    bestPlane = plane;
                }
            }
            if (bestPlane is null)
                return;
            bestPlane.Enabled = true;
            Vector3 moved = new(down.X * best + pos.X, down.Y * best + pos.Y, down.Z * best + pos.Z);
            T6GeomPlane? ground = bestPlane.Walkable ? bestPlane : null;
            if (ground is null)
            {
                float lowest = 0.1f;
                for (int i = 0; i < planes.Count; ++i)
                {
                    T6GeomPlane plane = planes.Slots[i];
                    if (!plane.Walkable)
                        continue;
                    float d = Height(plane, moved);
                    if (lowest >= d)
                    {
                        ground = plane;
                        lowest = d;
                    }
                }
            }
            if (ground is not null)
            {
                if (!(0f < best) && !float.IsNaN(best))
                    return;
                pos = moved;
                outVelocity = ProjectOnto(velocity, ground.Normal);
                return;
            }
            // Retail tests the best plane's flag, which was just set, so every plane's side is refreshed.
            for (int i = 0; i < planes.Count; ++i)
            {
                T6GeomPlane plane = planes.Slots[i];
                Vector3 n = plane.Normal, a = plane.Arm;
                float s = n.Y * (a.Y + pos.Y) + n.X * (a.X + pos.X);
                s += n.Z * (pos.Z + a.Z);
                float rs = plane.Dist - s;
                plane.RightSide = rs;
                if (rs > 0f)
                    plane.RightSide = 0f;
            }
            down = T6GjkProject.Project(downStart, planes);
        }
    }

    // n . (arm + p) - dist.
    static float Height(T6GeomPlane plane, Vector3 p)
    {
        Vector3 n = plane.Normal, a = plane.Arm;
        float s = n.Y * (a.Y + p.Y) + n.X * (a.X + p.X);
        s += n.Z * (p.Z + a.Z);
        return s - plane.Dist;
    }

    // The step-down velocity projection (0x00855353): PM_ProjectVelocity's rule with an x87 sqrtf compare.
    static Vector3 ProjectOnto(Vector3 v, Vector3 n)
    {
        float horizontalSq = v.Y * v.Y + v.X * v.X;
        if (DeltaMin > MathF.Abs(n.Z) || horizontalSq == 0f)
            return v;
        float pz = -((n.Y * v.Y + n.X * v.X) / n.Z);
        float num = v.Z * v.Z + horizontalSq;
        float den = pz * pz + horizontalSq;
        double scale = Math.Sqrt((double)(num / den));   // _sqrtf: x87 fsqrt at 53-bit precision
        float scaleF = (float)scale;
        if (1.0 > scale || 0f > pz || v.Z > 0f)
            return new(scaleF * v.X, v.Y * scaleF, scaleF * pz);
        return v;
    }

    /// <summary>gjk_push_out (server 0x00853f30): push the player out of what it overlaps.</summary>
    internal static bool PushOut(T6GjkContext gcci, T6GjkSlideMoveInput input, bool skipSentients,
        ref T6GjkSlideMoveOutput output)
    {
        var planes = new T6GeomPlaneArray();
        var geoms = new T6GjkGeomInfo[T6GeomPlaneArray.Capacity];
        Vector3 pos = input.Position;
        Vector3 target = pos;
        T6GjkTraceInput gti = T6GjkTrace.Setup(gcci, pos, input.Mins, input.Maxs, pos, input.ClientNum,
            input.Tracemask);
        gti.ExtraTime = 1f;
        gti.SkipSentients = skipSentients ? 1f : 0f;
        gti.KeepAllCollisions = true;
        gti.ExitOnPenetration = false;
        var list = new T6GjkTraceOutputList();
        var info = new T6GjkInfo();                 // the push-out's own phys_gjk_info, reused by every collide
        var gto = new T6GjkTraceOutput();           // its gjk_trace_output_t, stale when a collide fails
        Vector3 displacement = Vector3.Zero;
        for (int outer = 0; outer < 5; ++outer)
        {
            gcci.CgToWorld.W = pos;
            gti.QueryInput.CgTranslation = new(target.X - pos.X, target.Y - pos.Y, target.Z - pos.Z);
            gti.QueryInput.CgPosition = pos;
            T6GjkTrace.Trace(gti, list);
            if (list.FirstHit is null)
            {
                Vector3 q = gti.QueryInput.CgTranslation;
                target = new(q.X + pos.X, q.Y + pos.Y, q.Z + pos.Z);
                break;
            }
            foreach (T6GjkTraceOutput hit in list.List)
            {
                if (planes.Count < geoms.Length)
                    geoms[planes.Count] = hit.Gi;
                AddHitInfo(hit, planes, gti.QueryInput.GeomSkipList);
                input.CustomProcess?.Invoke(hit);
            }
            UpdateRightSides(planes, pos, clampAll: false);
            displacement = T6GjkProject.Project(Vector3.Zero, planes);
            if (Violates(planes, displacement))
                return false;
            float length = MathF.Sqrt(displacement.X * displacement.X + displacement.Y * displacement.Y +
                displacement.Z * displacement.Z);
            if (DeltaMin >= length)
                break;
            target = new(displacement.X + pos.X, displacement.Y + pos.Y, displacement.Z + pos.Z);
            gti.QueryInput.CgTranslation = Vector3.Zero;
            var pgi = new T6GjkInput
            {
                Cg1Translation = Vector3.Zero,
                Cg2Translation = Vector3.Zero,
                StartTime = 0f,
                EndTime = 1f,
                Cg1Radius = gti.Cg.GeomRadius,
                SepThresh = length + 1e9f,
                Cg1 = gti.Cg,
                Cg2Radius = 0f,
                IntersectionTestOnly = false,
                ContinuousCollision = true,
            };
            for (int inner = 0; inner < 5; ++inner)
            {
                gcci.CgToWorld.W = target;
                gti.QueryInput.CgPosition = target;
                for (int i = 0; i < planes.Count; ++i)
                {
                    T6GjkGeomInfo gi = geoms[i];
                    pgi.Cg2 = gi.Cg;
                    pgi.Cg1ToWorld = gcci.CgToWorld;
                    pgi.Cg2ToWorld = gi.Transform;
                    pgi.Cg2Radius = gi.Cg.GeomRadius;
                    pgi.CacheInfo = gcci.Cache.Get(gti.Cg.GeomId, gi.Cg.GeomId);
                    // Retail ignores gjk_collide's result and copies its output either way.
                    T6GjkTrace.Collide(info, pgi, gto, gti, gi);
                    T6GeomPlane plane = planes.Slots[i];
                    plane.Normal = gto.HitNormal;
                    plane.Arm = gto.Arm;
                    Vector3 hp = gto.HitPoint, n = plane.Normal;
                    float dist = n.X * hp.X + hp.Y * n.Y;
                    plane.Dist = dist + hp.Z * n.Z;
                    plane.Enabled = true;
                    plane.Walkable = gto.Gi is not null && T6GjkTrace.IsWalkable(gto);
                    plane.NoPushOut = false;
                }
                UpdateRightSides(planes, pos, clampAll: false);
                Vector3 previous = displacement;
                displacement = T6GjkProject.Project(Vector3.Zero, planes);
                if (Violates(planes, displacement))
                    return false;
                float ddy = displacement.Y - previous.Y, ddx = displacement.X - previous.X,
                    ddz = displacement.Z - previous.Z;
                float change = ddy * ddy + ddx * ddx;
                change += ddz * ddz;
                target = new(displacement.X + pos.X, displacement.Y + pos.Y, displacement.Z + pos.Z);
                if (PushOutConverged >= change)
                    break;
            }
        }
        output.NewPosition = target;
        output.NewVelocity = input.Velocity;
        return true;
    }

    // A plane the push-out displacement violates by more than five units aborts the push-out.
    static bool Violates(T6GeomPlaneArray planes, Vector3 d)
    {
        for (int i = 0; i < planes.Count; ++i)
        {
            T6GeomPlane plane = planes.Slots[i];
            float v = plane.Normal.X * d.X + plane.Normal.Y * d.Y;
            v += plane.Normal.Z * d.Z;
            if (PushOutViolation > v - plane.RightSide)
                return true;
        }
        return false;
    }

    /// <summary>gjk_slide_move (server 0x00855530).</summary>
    internal static int SlideMove(T6GjkContext gcci, T6GjkSlideMoveInput input, out T6GjkSlideMoveOutput output)
    {
        output = default;
        int result = SlideMove1(gcci, input, false, ref output, out bool needsPushOut);
        if (needsPushOut)
        {
            output.ExpensivePushOut = true;
            if (!PushOut(gcci, input, false, ref output) && !PushOut(gcci, input, true, ref output))
            {
                output.ExpensivePushOutFailed = true;
                SlideMove1(gcci, input, true, ref output, out _);
            }
            result = 1;
        }
        return result;
    }
}
