using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Carried-turret placement (Docs/T6VehiclePort.md, group 2): Turret_PlaceTurret_Internal (t6mp 00509c10) and
// Turret_PlaceTurret_UpdateFooting (t6mp 00925bd0), the bgame code the server (Turret_PlaceTurret_Server 005e4e30, from
// canplayerplaceturret) and the cgame (Turret_PlaceTurret_Client, the ghost model of CG_Turret) share through
// turretTraceHandlers (t6mp 010475f4: [0] the cgame's 00655450, [1] the server's G_TraceCapsule 0057cc20). The dedicated
// server's Shared\src\Misc\turret_placement.cpp names them; t6mp's Internal has no zombies arm (no wall mount, no
// tu11_zombie_turret_placement_ignores_bodies mask), so Turret_PlaceTurret_Wallmount is not part of the MP image's path.
// ============================================================================

/// <summary>turretTraceHandlers[handler] (t6mp 010475f4): a capsule trace (results, start, mins, maxs, end, passEntityNum, mask).</summary>
internal delegate T6Trace T6TurretTraceHandler(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask);

/// <summary>The dvars Turret_PlaceTurret_Internal reads (the names by the server body's order of reads; t6mp's globals
/// 0324f9a8, 0324f890 / 0324f87c, 0324d70c / 0324d66c, 0324f9ec / 0324d6fc).</summary>
internal readonly record struct T6TurretPlacementDvars(bool UseTraceOffset, float TraceOffset, float MicrowaveTraceOffset,
    float TraceMins, float TraceMaxs, float MicrowaveTraceMins, float MicrowaveTraceMaxs);

internal static class T6TurretPlacement
{
    /// <summary>The placement traces' content mask (t6mp 00509dd4, 00925de9).</summary>
    public const uint TraceMask = 0x2818011;

    /// <summary>The turret flag (s.lerp.u.turret.flags) of a guardian: the microwave trace dvars (t6mp 00509cbb: test bl, bl / jns).</summary>
    public const int MicrowaveFlag = 0x80;

    // ===== t6mp 00509c10: Turret_PlaceTurret_Internal(handler, moverEntNum, moverOrigin, viewOrigin, viewAngles, outOrigin, outAngles, turretFlags) =====
    // outAngles = (0, view yaw, 0). A box (the trace mins / maxs dvars on every axis) is swept straight down from 47 units
    // along the view yaw pitched 20 degrees down, starting at the view height (plus the trace offset dvar) and ending at the
    // mover's feet. outOrigin is where it stops, less the box's maxs. Placement fails (outOrigin.z = the mover's) on a
    // solid start, a hit fraction under 1e-4 or a ground normal under 0.7; it also needs the hit to be the world. Then the
    // ground-aligned axis (the hit normal as up) is refined by the four feet (UpdateFooting).
    public static int Turret_PlaceTurret_Internal(T6TurretTraceHandler trace, in T6TurretPlacementDvars dvars, int moverEntNum,
        Vector3 moverOrigin, Vector3 viewOrigin, Vector3 viewAngles, out Vector3 outOrigin, out Vector3 outAngles, int turretFlags)
    {
        outAngles = new Vector3(0.0f, viewAngles.Y, 0.0f);
        T6View.AngleVectors(new Vector3(20.0f, viewAngles.Y, 0.0f), out Vector3 forward, out _, out _);   // 00509c7d 0056bdc0
        float viewX = viewOrigin.X, viewY = viewOrigin.Y, viewZ = viewOrigin.Z;
        bool microwave = (turretFlags & MicrowaveFlag) != 0;
        if (dvars.UseTraceOffset)
            viewZ = (float)((double)(microwave ? dvars.MicrowaveTraceOffset : dvars.TraceOffset) + viewZ);   // 00509cce..00509cda (x87 fadd)
        float startZ = forward.Z * 47.0f + viewZ;
        float startX = forward.X * 47.0f + viewX;
        float startY = forward.Y * 47.0f + viewY;
        float endZ = startZ - (viewZ - moverOrigin.Z);
        float mins = microwave ? dvars.MicrowaveTraceMins : dvars.TraceMins;
        float maxs = microwave ? dvars.MicrowaveTraceMaxs : dvars.TraceMaxs;
        Vector3 start = new(startX, startY, startZ), end = new(startX, startY, endZ);
        T6Trace t = trace(start, new Vector3(mins, mins, mins), new Vector3(maxs, maxs, maxs), end, moverEntNum, TraceMask);   // 00509e03
        float fraction = t.Fraction;
        float x = (end.X - start.X) * fraction + start.X;
        float y = (end.Y - start.Y) * fraction + start.Y;
        float z = (end.Z - start.Z) * fraction + start.Z;
        outOrigin = new Vector3(x, y, z);
        if (t.AllSolid || t.StartSolid || 1e-4f > fraction || 0.7f > t.Normal.Z)                // 00509e55..00509ea1
        {
            outOrigin.Z = moverOrigin.Z;
            return 0;
        }
        outOrigin.Z = z - maxs;
        if (Trace_GetEntityHitId(t) != 0x3fe)                                                   // 00509ebd 004ac3d0
            return 0;
        float nx = t.Normal.X, ny = t.Normal.Y, nz = t.Normal.Z;
        Span<float> axis = stackalloc float[9];
        // axis[1] = normal x forward, axis[0] = axis[1] x normal, axis[2] = normal (00509ed3..00509fa9).
        float a1x = ny * forward.Z - nz * forward.Y;
        float a1y = nz * forward.X - nx * forward.Z;
        float a1z = nx * forward.Y - ny * forward.X;
        axis[0] = a1y * nz - a1z * ny;
        axis[1] = a1z * nx - a1x * nz;
        axis[2] = a1x * ny - a1y * nx;
        axis[3] = a1x;
        axis[4] = a1y;
        axis[5] = a1z;
        axis[6] = nx;
        axis[7] = ny;
        axis[8] = nz;
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 00509faf 005f4590
        outAngles = new Vector3(angles[0], angles[1], angles[2]);
        if (Turret_PlaceTurret_UpdateFooting(trace, moverEntNum, ref outOrigin, axis) == 0)     // 00509fc6 00925bd0
            return 0;
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 00509fd6
        outAngles = new Vector3(angles[0], angles[1], angles[2]);
        return 1;
    }

    // ===== t6mp 004ac3d0: Trace_GetEntityHitId(trace) =====
    static int Trace_GetEntityHitId(T6Trace t) => t.HitType is 2 or 3 or 4 ? 0x3fe : t.HitType == 1 ? t.HitId & 0xffff : 0x3ff;

    // ===== t6mp 00925bd0: Turret_PlaceTurret_UpdateFooting(handler, moverEntNum, trace, outOrigin, axis in esi) (server 00805580) =====
    // Four feet: p0 = origin + 17 forward + 20 left + 10 up, p1 = p0 - 34 forward, p2 = p1 - 40 left, p3 = p2 + 34 forward.
    // Each is traced 20 units down the up axis; a foot that hits moves down by (fraction * 20 - 10), one that misses stays
    // and counts. The origin drops by the larger of the two diagonals' mean distances (a missing foot takes its diagonal
    // partner's), the up axis becomes the normal of the feet's diagonals, and the frame is rebuilt around it. More than one
    // missing foot fails.
    public static int Turret_PlaceTurret_UpdateFooting(T6TurretTraceHandler trace, int moverEntNum, ref Vector3 origin, Span<float> axis)
    {
        Span<float> p = stackalloc float[12];
        Span<float> dist = stackalloc float[4];
        Span<bool> hit = stackalloc bool[4];
        float a0x = axis[0], a0y = axis[1], a0z = axis[2];
        p[0] = axis[6] * 10.0f + (axis[3] * 20.0f + (a0x * 17.0f + origin.X));
        p[1] = axis[7] * 10.0f + (axis[4] * 20.0f + (a0y * 17.0f + origin.Y));
        p[2] = axis[8] * 10.0f + (axis[5] * 20.0f + (a0z * 17.0f + origin.Z));
        p[3] = p[0] - a0x * 34.0f;
        p[4] = p[1] - a0y * 34.0f;
        p[5] = p[2] - a0z * 34.0f;
        p[6] = p[3] - axis[3] * 40.0f;
        p[7] = p[4] - axis[4] * 40.0f;
        p[8] = p[5] - axis[5] * 40.0f;
        p[9] = a0x * 34.0f + p[6];
        p[10] = a0y * 34.0f + p[7];
        p[11] = a0z * 34.0f + p[8];
        int misses = 0;
        for (int i = 0; i < 4; ++i)
        {
            Vector3 start = new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
            Vector3 end = new(start.X - axis[6] * 20.0f, start.Y - axis[7] * 20.0f, start.Z - axis[8] * 20.0f);
            T6Trace t = trace(start, Vector3.Zero, Vector3.Zero, end, moverEntNum, T6TurretPlacement.TraceMask);   // 00925e0e
            float d;
            if (t.HitType == T6TraceHitType.None)
            {
                ++misses;
                d = 0.0f;
                hit[i] = false;
            }
            else
            {
                d = t.Fraction * 20.0f - 10.0f;
                hit[i] = true;
            }
            dist[i] = d;
            d *= -1.0f;
            p[i * 3] = axis[6] * d + p[i * 3];
            p[i * 3 + 1] = axis[7] * d + p[i * 3 + 1];
            p[i * 3 + 2] = axis[8] * d + p[i * 3 + 2];
        }
        // 00925eab..00925f18
        float d0 = hit[0] ? dist[0] : dist[2];
        float d1 = hit[1] ? dist[1] : dist[3];
        float d2 = hit[2] ? dist[2] : d0;
        float d3 = hit[3] ? dist[3] : d1;
        float drop = (d0 + d2) * 0.5f;
        float other = (d1 + d3) * 0.5f;
        if (!(drop - other >= 0.0f))
            drop = other;
        drop *= -1.0f;
        origin = new Vector3(drop * axis[6] + origin.X, axis[7] * drop + origin.Y, axis[8] * drop + origin.Z);
        // u = p1 - p3, v = p0 - p2; the new up axis is their cross product (u.z v.y - u.y v.z, u.x v.z - u.z v.x,
        // u.y v.x - u.x v.y), normalised (a zero length divides by 1).
        float uz = p[5] - p[11], vy = p[1] - p[7], vz = p[2] - p[8], ux = p[3] - p[9], vx = p[0] - p[6], uy = p[4] - p[10];
        float nx = uz * vy - uy * vz;
        float ny = ux * vz - uz * vx;
        float nz = uy * vx - ux * vy;
        float length = MathF.Sqrt(ny * ny + nx * nx + nz * nz);
        float scale = 1.0f / (-length >= 0.0f ? 1.0f : length);
        axis[8] = nz * scale;
        axis[6] = nx * scale;
        axis[7] = ny * scale;
        // 0092602f..009260de: left = up x forward, forward = left x up.
        axis[3] = axis[7] * axis[2] - axis[8] * axis[1];
        axis[4] = axis[8] * axis[0] - axis[2] * axis[6];
        axis[5] = axis[1] * axis[6] - axis[7] * axis[0];
        axis[0] = axis[8] * axis[4] - axis[7] * axis[5];
        axis[1] = axis[5] * axis[6] - axis[8] * axis[3];
        axis[2] = axis[7] * axis[3] - axis[4] * axis[6];
        return misses < 2 ? 1 : 0;
    }
}

internal sealed partial class T6ServerGame
{
    T6TurretPlacementDvars TurretPlacementDvars() => new(DvarBool("turretplacement_useTraceOffset"),
        DvarFloat("turretplacement_traceOffset"), DvarFloat("microwave_turretplacement_traceOffset"),
        DvarFloat("turret_placement_trace_mins"), DvarFloat("turret_placement_trace_maxs"),
        DvarFloat("microwave_turret_placement_trace_mins"), DvarFloat("microwave_turret_placement_trace_maxs"));

    /// <summary>Test seam (GTurretPlacementTests.cs): a point trace of the level with the placement mask.</summary>
    internal T6Trace TurretTestTrace(Vector3 start, Vector3 end, float halfExtent = 0.0f) =>
        GTraceWorld.HandlerTrace(start, new Vector3(-halfExtent), new Vector3(halfExtent), end, 0x3ff, T6TurretPlacement.TraceMask);

    // ===== t6mp 005e4e30: Turret_PlaceTurret_Server(ps, outOrigin, outAngles, turret) (server 008069d0) =====
    // The view origin (BG_GetPlayerViewOrigin 004b72f0 at level.time) raised to the standing view height
    // (player_standingViewHeight - ps.viewHeightCurrent), the internal with the server's trace handler (G_TraceCapsule
    // 0057cc20), the player's client number as the pass entity and the turret's s.lerp.u.turret.flags. A mantling player
    // (pm_flags 4) or a failed placement sets ps.weapFlags 0x2000000 and answers 0; a good one clears it.
    internal int Turret_PlaceTurret_Server(uint client, out Vector3 outOrigin, out Vector3 outAngles, uint turret)
    {
        Vector3 view = BG_GetPlayerViewOrigin(client, level_time);
        view.Z = (float)DvarInt("player_standingViewHeight") - mem.F32(client + GL.playerState_s.viewHeightCurrent) + view.Z;
        Vector3 origin = new(mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4), mem.F32(client + GL.playerState_s.origin + 8));
        Vector3 angles = new(mem.F32(client + GL.playerState_s.viewangles), mem.F32(client + GL.playerState_s.viewangles + 4), mem.F32(client + GL.playerState_s.viewangles + 8));
        int result = T6TurretPlacement.Turret_PlaceTurret_Internal(
            (start, mins, maxs, end, pass, mask) => GTraceWorld.HandlerTrace(start, mins, maxs, end, pass, mask),
            TurretPlacementDvars(), mem.I32(client + GL.playerState_s.clientNum), origin, view, angles, out outOrigin, out outAngles,
            mem.I32(turret + TurretLerpFlags));
        if ((mem.U32(client + GL.playerState_s.pm_flags) & 4) != 0)
        {
            mem.U32(client + GL.playerState_s.weapFlags) |= 0x2000000;
            return 0;
        }
        if (result == 0)
        {
            mem.U32(client + GL.playerState_s.weapFlags) |= 0x2000000;
            return result;
        }
        mem.U32(client + GL.playerState_s.weapFlags) &= 0xfdffffff;
        return result;
    }
}
