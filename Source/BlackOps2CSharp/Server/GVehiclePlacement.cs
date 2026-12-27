using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Player vehicle placement (t6mp 00829c40 PlayerCmd_CanPlayerPlaceVehicle / server 0058c020,
// VEH_CanPlayerPlaceVehicle server 00617e30): used by Dragonfire (maps/mp/killstreaks/_qrdrone.gsc:
// updatecarryqrdroneplacement) and other deployable vehicles.
// ============================================================================

/// <summary>Delegate for checking whether another player's projected placement overlaps ours.</summary>
internal delegate bool T6VehiclePlacementOverlapCheck(Vector3 moverOrigin, Vector3 placeBase, float radius, float forwardDist, int moverEntNum);

internal static class T6VehiclePlacement
{
    /// <summary>Line-of-sight trace mask from eye to placement point (server 00618307).</summary>
    public const uint LosTraceMask = 0x2818011;

    /// <summary>Downward box and corner trace mask (server 006183f4, 006185be).</summary>
    public const uint SweepTraceMask = 0x2818211;

    /// <summary>Area entity search half-extent for overlapping players (DCONSTcg_hudDamageIconWidth = 128).</summary>
    public const float OverlapSearchRadius = 128.0f;

    /// <summary>Maximum allowed height difference between any corner and the swept origin (DCONSTturret_placement_feet_trace_dist_z = 20).</summary>
    public const float MaxCornerHeightDiff = 20.0f;

    const float DegToRad = 0.017453292f; // __real_3c8efa35 (pi / 180)

    // ===== server 00617e30: VEH_CanPlayerPlaceVehicle (internal seam with pluggable trace & overlap callbacks) =====
    public static int VEH_CanPlayerPlaceVehicle_Internal(
        T6TurretTraceHandler trace,
        T6VehiclePlacementOverlapCheck? overlapCheck,
        int moverEntNum,
        Vector3 moverOrigin,
        float viewHeightCurrent,
        float viewYawDeg,
        float radius,
        float height,
        float forwardDist,
        float upDist,
        float sweepDist,
        float minNormal,
        out Vector3 outOrigin,
        out Vector3 outAngles)
    {
        Vector3 viewOrigin = new(moverOrigin.X, moverOrigin.Y, moverOrigin.Z + viewHeightCurrent);
        outAngles = new Vector3(0.0f, viewYawDeg, 0.0f);
        float yawRad = viewYawDeg * DegToRad;
        float fx = MathF.Cos(yawRad);
        float fy = MathF.Sin(yawRad);
        const float fz = 0.0f;

        Vector3 sweepStart = new(
            moverOrigin.X + fx * forwardDist,
            moverOrigin.Y + fy * forwardDist,
            moverOrigin.Z + upDist + fz * forwardDist);
        Vector3 sweepEnd = new(sweepStart.X, sweepStart.Y, sweepStart.Z - sweepDist);
        Vector3 placeBase = new(
            fx * forwardDist + moverOrigin.X,
            fy * forwardDist + moverOrigin.Y,
            fz * forwardDist + moverOrigin.Z);

        // 006180cc..0061823c: check nearby players for overlapping placement spots (distance^2 < 4 * radius^2).
        if (overlapCheck is not null && overlapCheck(moverOrigin, placeBase, radius, forwardDist, moverEntNum))
        {
            outOrigin = new Vector3(sweepStart.X, sweepStart.Y, moverOrigin.Z);
            return 0;
        }

        // 00618244..00618367: point trace from eye to front edge of the placement volume.
        outAngles = Vector3.Zero;
        Vector3 losEnd = new(fx * radius + sweepStart.X, fy * radius + sweepStart.Y, sweepStart.Z);
        T6Trace losTrace = trace(viewOrigin, Vector3.Zero, Vector3.Zero, losEnd, moverEntNum, LosTraceMask);
        if (losTrace.StartSolid || losTrace.AllSolid ||
            losTrace.HitType is T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass ||
            (losTrace.HitType == T6TraceHitType.Entity && (losTrace.HitId & 0xffff) != 0x3ff))
        {
            outOrigin = new Vector3(sweepStart.X, sweepStart.Y, moverOrigin.Z);
            return 0;
        }

        // 006183b6..006184b8: downward box sweep with mins (-r, -r, 0), maxs (+r, +r, height * 2).
        Vector3 boxMins = new(-radius, -radius, 0.0f);
        Vector3 boxMaxs = new(radius, radius, height * 2.0f);
        T6Trace sweepTrace = trace(sweepStart, boxMins, boxMaxs, sweepEnd, moverEntNum, SweepTraceMask);
        outOrigin = new Vector3(
            sweepStart.X,
            sweepStart.Y,
            (sweepEnd.Z - sweepStart.Z) * sweepTrace.Fraction + sweepStart.Z);
        if (sweepTrace.StartSolid || sweepTrace.AllSolid)
        {
            outOrigin.Z = moverOrigin.Z;
            return 0;
        }

        int sweepHitId = Trace_GetEntityHitId(sweepTrace);
        if (sweepDist != 0.0f && sweepHitId != 0x3fe)
            return 0;

        // 006184d3..006187c0: 4 rotated corner point traces to establish ground normal and height variance.
        float nx = 0.0f, ny = 0.0f, nz = 1.0f;
        float maxHeightDiff = 0.0f;
        if (sweepDist != 0.0f)
        {
            float cosY = MathF.Cos(yawRad);
            float sinY = MathF.Sin(yawRad);
            Span<Vector3> corners = stackalloc Vector3[4];
            for (int c = 0; c < 4; ++c)
            {
                float lx = (c & 1) != 0 ? radius : -radius;
                float ly = (c & 2) != 0 ? radius : -radius;
                float cx = (lx * cosY - ly * sinY) + sweepStart.X;
                float cy = (lx * sinY + ly * cosY) + sweepStart.Y;
                T6Trace cornerTrace = trace(
                    new Vector3(cx, cy, sweepStart.Z),
                    Vector3.Zero, Vector3.Zero,
                    new Vector3(cx, cy, sweepEnd.Z),
                    moverEntNum, SweepTraceMask);
                if (cornerTrace.Fraction == 1.0f)
                    return 0;
                float cz = (sweepEnd.Z - sweepStart.Z) * cornerTrace.Fraction + sweepStart.Z;
                corners[c] = new Vector3(cx, cy, cz);
                float diff = MathF.Abs(cz - outOrigin.Z);
                if (diff > maxHeightDiff)
                    maxHeightDiff = diff;
                if (cz > outOrigin.Z)
                    outOrigin.Z = cz;
            }

            // Diagonal cross product: (corners[0] - corners[3]) x (corners[1] - corners[2]).
            Vector3 u = corners[0] - corners[3];
            Vector3 v = corners[1] - corners[2];
            nx = u.Y * v.Z - u.Z * v.Y;
            ny = u.Z * v.X - u.X * v.Z;
            nz = u.X * v.Y - u.Y * v.X;
            float len = MathF.Sqrt(ny * ny + nx * nx + nz * nz);
            float scale = 1.0f / (-len >= 0.0f ? 1.0f : len);
            nx *= scale;
            ny *= scale;
            nz *= scale;
        }

        // 006187c0..006188da: build orthonormal basis around (nx, ny, nz) and convert to Euler angles.
        Span<float> axis = stackalloc float[9];
        float a1x = ny * fz - nz * fy;
        float a1y = nz * fx - nx * fz;
        float a1z = nx * fy - ny * fx;
        axis[0] = nz * a1y - ny * a1z;
        axis[1] = nx * a1z - nz * a1x;
        axis[2] = ny * a1x - nx * a1y;
        axis[3] = a1x;
        axis[4] = a1y;
        axis[5] = a1z;
        axis[6] = nx;
        axis[7] = ny;
        axis[8] = nz;
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        outAngles = new Vector3(angles[0], angles[1], angles[2]);

        if (nz >= minNormal && (sweepDist == 0.0f || maxHeightDiff <= MaxCornerHeightDiff))
            return 1;
        return 0;
    }

    static int Trace_GetEntityHitId(in T6Trace t) => t.HitType switch
    {
        T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass => 0x3fe,
        T6TraceHitType.Entity => t.HitId & 0xffff,
        _ => 0x3ff,
    };
}

internal sealed partial class T6ServerGame
{
    readonly List<int> vehPlaceOverlapList_ = new(32);

    /// <summary>Registers canplayerplacevehicle (t6mp 0x00829c40 / server 0058c020).</summary>
    internal void RegisterVehiclePlacementBuiltins()
    {
        // ===== t6mp 0x00829c40: PlayerCmd_CanPlayerPlaceVehicle (server 0058c020) =====
        // 6 float parameters: radius, height, forward distance, up distance, sweep distance, min normal.
        // Returns a script array/struct with string-indexed fields: result (int), origin (vec3), angles (vec3).
        Method(0x00829c40, (g, entref) =>
        {
            uint player = g.PlayerOfEntref(entref);
            if (GscVm.Scr_GetNumParam(g.inst) != 6)
                GscVm.Scr_Error(g.inst, "USAGE: CanPlayerPlaceVehicle( <radius>, <height>, <forward distance>, <up distance>, <sweep distance>, <min normal> )\n", false);
            float minNormal = (float)GscVm.Scr_GetFloat(g.inst, 5);
            float sweepDist = (float)GscVm.Scr_GetFloat(g.inst, 4);
            float upDist = (float)GscVm.Scr_GetFloat(g.inst, 3);
            float forwardDist = (float)GscVm.Scr_GetFloat(g.inst, 2);
            float height = (float)GscVm.Scr_GetFloat(g.inst, 1);
            float radius = (float)GscVm.Scr_GetFloat(g.inst, 0);
            int result = g.VEH_CanPlayerPlaceVehicle(player, radius, height, forwardDist, upDist, sweepDist, minNormal, out Vector3 origin, out Vector3 angles);
            GscVm.Scr_MakeArray(g.inst);
            GscVm.Scr_AddInt(g.inst, result);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["result"]);
            GscVm.Scr_AddVector(g.inst, [origin.X, origin.Y, origin.Z]);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["origin"]);
            GscVm.Scr_AddVector(g.inst, [angles.X, angles.Y, angles.Z]);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["angles"]);
        });
    }

    // ===== server 00617e30: VEH_CanPlayerPlaceVehicle =====
    internal int VEH_CanPlayerPlaceVehicle(
        uint playerEnt,
        float radius,
        float height,
        float forwardDist,
        float upDist,
        float sweepDist,
        float minNormal,
        out Vector3 outOrigin,
        out Vector3 outAngles)
    {
        uint client = mem.U32(playerEnt + GE.client);
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        Vector3 origin = new(
            mem.F32(client + GL.playerState_s.origin),
            mem.F32(client + GL.playerState_s.origin + 4),
            mem.F32(client + GL.playerState_s.origin + 8));
        float viewHeightCurrent = mem.F32(client + GL.playerState_s.viewHeightCurrent);
        float viewYawDeg = mem.F32(client + GL.playerState_s.viewangles + 4);

        return T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (start, mins, maxs, end, pass, mask) => GTraceWorld.HandlerTrace(start, mins, maxs, end, pass, mask),
            CheckVehiclePlacementPlayerOverlap,
            clientNum,
            origin,
            viewHeightCurrent,
            viewYawDeg,
            radius,
            height,
            forwardDist,
            upDist,
            sweepDist,
            minNormal,
            out outOrigin,
            out outAngles);
    }

    bool CheckVehiclePlacementPlayerOverlap(Vector3 moverOrigin, Vector3 placeBase, float radius, float forwardDist, int moverEntNum)
    {
        Span<float> mins =
        [
            moverOrigin.X - T6VehiclePlacement.OverlapSearchRadius,
            moverOrigin.Y - T6VehiclePlacement.OverlapSearchRadius,
            moverOrigin.Z - T6VehiclePlacement.OverlapSearchRadius,
        ];
        Span<float> maxs =
        [
            moverOrigin.X + T6VehiclePlacement.OverlapSearchRadius,
            moverOrigin.Y + T6VehiclePlacement.OverlapSearchRadius,
            moverOrigin.Z + T6VehiclePlacement.OverlapSearchRadius,
        ];
        vehPlaceOverlapList_.Clear();
        CM_AreaEntities_r(1, mins, maxs, (int)PlayerCollision.BodyContents, vehPlaceOverlapList_, 0x400);
        float minDistSq = radius * 4.0f * radius;
        const float degToRad = 0.017453292f;
        for (int i = 0; i < vehPlaceOverlapList_.Count; ++i)
        {
            uint otherEnt = T6GameMemory.Ent(vehPlaceOverlapList_[i]);
            if (mem.I32(otherEnt + GE.s_number) == moverEntNum)
                continue;
            uint otherClient = mem.U32(otherEnt + GE.client);
            if (otherClient == 0)
                continue;
            float otherYawRad = mem.F32(otherClient + GL.playerState_s.viewangles + 4) * degToRad;
            float dx = placeBase.X - (MathF.Cos(otherYawRad) * forwardDist + mem.F32(otherClient + GL.playerState_s.origin));
            float dy = placeBase.Y - (MathF.Sin(otherYawRad) * forwardDist + mem.F32(otherClient + GL.playerState_s.origin + 4));
            float dz = placeBase.Z - mem.F32(otherClient + GL.playerState_s.origin + 8);
            if (dy * dy + dx * dx + dz * dz < minDistSq)
                return true;
        }
        return false;
    }
}
