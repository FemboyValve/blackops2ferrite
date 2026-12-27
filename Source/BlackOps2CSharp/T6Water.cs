using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Water: CM_GetWaterHeight, CM_TracePointDown's hit rule, PM_GetWaterLevel and PM_SwimMove.
/// Water is CONTENTS_WATER (0x20) with a surface type in sflags (infoParms "water": sflags
/// 0x1400000, contents 0x20).
/// </summary>
internal static class T6Water
{
    internal const uint ContentsWater = 0x20;
    internal const float NoWater = -131072f;          // __real_c8000000 / [0xb861f4]
    internal const float HeightUp = 200f;             // PmoveSingle passes __real_43480000
    internal const float HeightDown = -200f;          // and __real_c3480000 (source_part102.cpp:846)

    /// <summary>
    /// CM_TracePointDown (server 0065bc40; cm_trace.cpp:1495): the point reaches the caller only
    /// when the trace hit a surface with a surface type ((sflags &amp; 0x3f00000) != 0), or started solid
    /// (then endpos = start). Returns the sflags, or 0 for no reportable hit.
    /// </summary>
    internal static uint TracePointDown(Vector3 start, Vector3 end, uint contentMask,
        IT6MoveEnvironment env, out Vector3 endpos)
    {
        T6Trace trace = env.TracePointWorld(start, end, contentMask);
        endpos = default;
        if (trace.Fraction != 1f && (trace.Sflags & 0x3f00000) != 0)
        {
            Vector3 delta = end - start;
            endpos = new(delta.X * trace.Fraction + start.X, delta.Y * trace.Fraction + start.Y,
                delta.Z * trace.Fraction + start.Z);
            return trace.Sflags;
        }
        if (trace.StartSolid)
        {
            endpos = start;
            return trace.Sflags;
        }
        return 0;
    }

    /// <summary>
    /// CM_GetWaterHeight (server 0065c150; cm_trace.cpp:537, tail verified at 0065c34f..0065c393):
    /// the optional waterbrush_entity trace, then the world CONTENTS_WATER point trace; the higher
    /// water surface wins (hit.z - waterZ &gt;= 0).
    /// </summary>
    internal static float GetWaterHeight(Vector3 pos, float zUp, float zDown, IT6MoveEnvironment env)
    {
        Vector3 start = new(pos.X, pos.Y, pos.Z + zUp);
        Vector3 end = new(pos.X, pos.Y, pos.Z + zDown);
        float waterZ = NoWater;
        int entity = env.Dvars.WaterbrushEntity;
        if (0 < entity)
        {
            T6Trace trace = env.TracePointToEntity(start, end, entity);
            // 0065c311..0065c349: only waterZ is written, and the floor is [0xb861f4] = -131072
            // (the recovery shows 1.0 * -100000.0 and also moves the world trace start; retail does neither).
            if (trace.Fraction < 1f)
            {
                float traced = (end.Z - start.Z) * trace.Fraction + start.Z;
                if (NoWater < traced)
                    waterZ = traced;
            }
        }
        if (TracePointDown(start, end, ContentsWater, env, out Vector3 hit) != 0 &&
            0f <= hit.Z - waterZ)
            waterZ = hit.Z;
        return waterZ;
    }

    // PM_SwimMove's acceleration (server 008495d3..00849654): 2 (0x00ad10b4) on a console (g_clientPlatform 1..3, an
    // UNSIGNED range test: dec eax / cmp eax, 2 / jbe); elsewhere 2 * factor, where a frame shorter than 1 / 120 s
    // (0x00b86244) has factor = 3 (0x00aba2bc) - frametime * 240 (0x00b860a0), capped at 3 and not below 1. At 1 ms: 5.52.
    internal static float SwimAccelerate(float frametime, bool consolePlatform)
    {
        float accel = 2f;
        if (!consolePlatform)
        {
            float factor = 1f;
            if (frametime < 0.008333333767950535f)
            {
                float boosted = 3f - frametime * 240f;
                float clamped = 3f;
                if (boosted - 3f < 0f)
                    clamped = boosted;
                factor = 0f <= 1f - boosted ? 1f : clamped;
            }
            accel = factor * 2f;
        }
        return accel;
    }

    // ===== PM_SwimMove (server 00849520; source_part100.cpp:588, verified against retail bytes) =====
    internal static void SwimMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = env.Dvars;
        T6PmoveShared.Friction(ps, pml, pm, env);
        float forward = (float)(int)pm.Cmd.Forwardmove;
        float right = (float)(int)pm.Cmd.Rightmove;
        float cmdScale = T6PmoveShared.CmdScale(ps, pm.Cmd.Copy(), dvars);
        // 008495d8: player_waterSpeedScale * PM_CmdScale is formed before the length multiply.
        float speedScale = dvars.PlayerWaterSpeedScale * cmdScale;

        float accel = SwimAccelerate(pml.Frametime, dvars.IsConsolePlatform);

        int waterlevel = ps.Waterlevel;
        Vector3 wishvel = new(pml.Right.X * right + pml.Forward.X * forward,
            pml.Right.Y * right + pml.Forward.Y * forward,
            pml.Right.Z * right + pml.Forward.Z * forward);
        if (waterlevel == 4 && 0f <= wishvel.Z)
            wishvel.Z = 0f;
        float inv = T6PmoveShared.InverseLength(wishvel.Y * wishvel.Y + wishvel.X * wishvel.X +
            wishvel.Z * wishvel.Z, out float length);
        float wishspeed = length * speedScale;
        Vector3 wishdir = new(wishvel.X * inv, wishvel.Y * inv, wishvel.Z * inv);

        // Idle buoyancy: moveSpeedScaleMultiplier picks the rise/sink speed (0084975d..00849832).
        float multiplier = ps.MoveSpeedScaleMultiplier;
        float capped = multiplier - 1.5f >= 0f ? 1.5f : multiplier; // DCONSTcl_anglespeedkey @00ad1a50
        float verticalSpeed;
        if (0f <= 0.5f - multiplier)
            verticalSpeed = (1f - 0.5f) * -2f * 20f + 10f;
        else if (capped <= 1f)
            verticalSpeed = (1f - capped) * -2f * 20f + 10f;
        else
            verticalSpeed = capped * 20f;
        if (4 < waterlevel && forward == 0f && right == 0f)
        {
            Vector3 up = new(0f, 0f, 1f);
            if (0f > verticalSpeed)
            {
                up.Z = -1f;
                verticalSpeed *= -1f;
            }
            T6PmoveShared.Accelerate(ps, pml, up, verticalSpeed, accel, dvars);
        }
        T6PmoveShared.Accelerate(ps, pml, wishdir, wishspeed, accel, dvars);
        if (env.GetWaterForce(ps.Origin, out Vector3 forceDir, out float force))
            T6PmoveShared.Accelerate(ps, pml, forceDir, force, accel, dvars);
        pml.GroundPlane = 0;
        pml.Walking = 0;
        env.StepSlideMove(pm, pml, 0);
        T6PmoveShared.SetMovementDir(pm, pml);
    }

    /// <summary>
    /// PM_CmdScale_Walk's wading drag (00848a09..00848a4d): scale *= 1 - waterlevel * (1/3) * 0.39999998.
    /// Exposed for the walk path (lane W); 0.39999998f is one ULP below 0.4f in the image.
    /// </summary>
    internal static float WadingScale(float scale, int waterlevel)
    {
        if (1 <= waterlevel)
            scale *= 1f - ((float)waterlevel * 0.33333334f) * 0.39999998f;
        return scale;
    }

    /// <summary>
    /// Extracts axis-aligned <see cref="WaterPlane"/> entries from every <see cref="ContentsWater"/> brush
    /// in <paramref name="geometry"/> so Ferrite's <see cref="WorldWater"/> table mirrors the map's water volumes.
    /// </summary>
    internal static WaterPlane[] ExtractWaterPlanes(CollisionQueryGeometry? geometry, int maxPlanes = WorldWater.MaxPlanesPerSet)
    {
        if (geometry is null || geometry.Brushes.Count == 0 || maxPlanes <= 0) return [];
        int limit = Math.Min(maxPlanes, WorldWater.MaxPlanesPerSet);
        List<WaterPlane>? planes = null;
        for (int i = 0; i < geometry.Brushes.Count; ++i)
        {
            var brush = geometry.Brushes[i];
            if ((brush.Contents & ContentsWater) == 0) continue;
            var min = brush.BoundsMin;
            var max = brush.BoundsMax;
            if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(min.Z) ||
                !float.IsFinite(max.X) || !float.IsFinite(max.Y) || !float.IsFinite(max.Z))
                continue;
            if (!(min.X < max.X) || !(min.Y < max.Y)) continue;
            float depth = MathF.Max(0f, max.Z - min.Z);
            planes ??= [];
            planes.Add(new WaterPlane(min.X, min.Y, max.X, max.Y, max.Z, depth, Vector3.Zero, brush.Contents));
            if (planes.Count >= limit) break;
        }
        return planes is null ? [] : planes.ToArray();
    }

    /// <summary>
    /// Registers the map's <see cref="ContentsWater"/> brushes into <see cref="World.Water"/> when the engine
    /// supports water planes (owner ABI v66). Returns null when unsupported or the map has no water brushes.
    /// </summary>
    internal static WaterPlaneSet? TryRegisterWorldWater(World? world, CollisionQueryGeometry? geometry, Action<string>? log = null)
    {
        if (world is null || geometry is null) return null;
        try
        {
            var support = world.Water.QuerySupport();
            if (!support.Available || support.MaxPlanesPerSet <= 0) return null;
            var planes = ExtractWaterPlanes(geometry, support.MaxPlanesPerSet);
            if (planes.Length == 0) return null;
            var set = world.Water.RegisterPlanes(planes);
            log?.Invoke($"T6WorldWater: registered {planes.Length} water plane(s) into World.Water.");
            return set;
        }
        catch (NotSupportedException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
