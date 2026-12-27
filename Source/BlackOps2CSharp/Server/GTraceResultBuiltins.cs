using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The trace builtins that return a result array: bullettrace (over G_LocationalTrace, GLocationalTrace.cs), worldtrace (the
// static world only), physicstrace and playerphysicstrace (SV_TraceCapsule: the world and the entities of the capsule
// trace, GSvTrace.cs). Each transcribed from its t6mp handler.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterTraceResultBuiltins()
    {
        Fn(0x0085ad00, g => g.GScr_BulletTrace());
        Fn(0x00514c60, g => g.GScr_WorldTrace());
        Fn(0x0084e850, g => g.GScr_PhysicsTrace());
        Fn(0x0084ebf0, g => g.GScr_PlayerPhysicsTrace());
    }

    // ===== the trace result array (bullettrace / worldtrace / physicstrace) =====
    // An array keyed by script strings: fraction, position (start + (end - start) * fraction), entity (only with
    // `withEntity`: the hit entity's object, undefined for the world / no hit / dynents / glass), normal and surfacetype. A
    // trace that reached its end (fraction >= 1) reports the normalised start-to-end direction and the surface type "none";
    // otherwise the hit normal and the name of the surface type (sflags >> 20 & 0x3f, 1..31 -> infoParms, else "default").
    void AddTraceResult(Vector3 start, Vector3 end, in T6Trace trace, bool withEntity)
    {
        GscVm.Scr_MakeArray(inst);                                                              // 0049e5e0
        GscVm.Scr_AddFloat(inst, trace.Fraction);                                               // 006025a0
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["fraction"]);                           // 006b3090
        float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
        GscVm.Scr_AddVector(inst, [dx * trace.Fraction + start.X, dy * trace.Fraction + start.Y, dz * trace.Fraction + start.Z]);   // 0052c450
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["position"]);
        if (withEntity)
        {
            int hit = trace.HitType is 2 or 3 or 4 ? 0x3fe : trace.HitType == 1 ? trace.HitId : 0x3ff;   // 004ac3d0
            if (hit == EntityNone || hit == 0x3fe)
                GscVm.Scr_AddUndefined(inst);                                                   // 004099d0
            else
                Scr_AddEntity(T6GameMemory.Ent(hit));                                           // 006a4790
            GscVm.Scr_AddArrayStringIndexed(inst, scr_const["entity"]);
        }
        if (1.0f > trace.Fraction)
        {
            GscVm.Scr_AddVector(inst, [trace.Normal.X, trace.Normal.Y, trace.Normal.Z]);
            GscVm.Scr_AddArrayStringIndexed(inst, scr_const["normal"]);
            int type = T6SurfaceTypes.SurfaceType(trace.Sflags);
            string name = (uint)(type - 1) < 0x1f ? T6SurfaceTypes.InfoParms[type - 1].Name : "default";
            GscVm.Scr_AddString(inst, Encoding.Latin1.GetBytes(name));                          // 0048f350
        }
        else
        {
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);                             // 00514e01 / 0085af6f
            if (!(-length < 0.0f))
                length = 1.0f;
            float inv = 1.0f / length;
            GscVm.Scr_AddVector(inst, [dx * inv, dy * inv, dz * inv]);
            GscVm.Scr_AddArrayStringIndexed(inst, scr_const["normal"]);
            GscVm.Scr_AddConstString(inst, scr_const["none"]);                                  // 0066b740
        }
        GscVm.Scr_AddArrayStringIndexed(inst, scr_const["surfacetype"]);
    }

    static Vector3 V3(ReadOnlySpan<float> v) => new(v[0], v[1], v[2]);

    // ===== t6mp 0085ad00: bullettrace(start, end, includePlayers, ignoreEntity [, noSolidClip [, noCharacters]]) =====
    // The mask is 0x280e033 (0x806033 without players); with exactly five parameters a set fifth clears bit 0x20, with exactly
    // six a set sixth clears bit 0x10 (retail tests the parameter count with `==`). G_LocationalTrace (GLocationalTrace.cs).
    void GScr_BulletTrace()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);                                                    // 0085ad26 006be970
        GscVm.Scr_GetVector(inst, 1, end);
        uint mask = GscVm.Scr_GetInt(inst, 2) == 0 ? BulletTraceMaskNoPlayers : BulletTraceMaskDefault;
        int pass = ParamEntityNumberOrNone(3);
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count == 5 && GscVm.Scr_GetInt(inst, 4) != 0)
            mask &= 0xffffffdf;                                                                 // 0085ad9b
        if (count == 6 && GscVm.Scr_GetInt(inst, 5) != 0)
            mask &= 0xffffffef;                                                                 // 0085adbd
        T6Trace trace = G_LocationalTrace(V3(start), V3(end), pass, mask);                      // 0085add5 004a25f0
        AddTraceResult(V3(start), V3(end), trace, withEntity: true);
    }

    // ===== t6mp 00514c60: worldtrace(start, end) =====
    // The static world only (G_Trace with the mask 0x10001, no entities, no passes): fraction, position, normal, surfacetype.
    void GScr_WorldTrace()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);                                                    // 00514c86 006be970
        GscVm.Scr_GetVector(inst, 1, end);
        T6Trace world = T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, V3(start), Vector3.Zero, Vector3.Zero, V3(end), 0x10001);   // 00514cbf 005cae50
        AddTraceResult(V3(start), V3(end), world, withEntity: false);
    }

    // ===== t6mp 0084e850: physicstrace(start, end [, mins [, maxs [, ignoreEntity [, flags]]]]) =====
    // SV_TraceCapsule of the box (zero by default) with the mask built from the flags (default 1): bit 1 0x280ec93, 2 +0x211,
    // 4 +0x20, 8 +0x376c0; the flags value 0x10 alone is 0x200. The pass entity is the ignore entity.
    void GScr_PhysicsTrace()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3], mins = stackalloc float[3], maxs = stackalloc float[3];
        mins.Clear();
        maxs.Clear();
        uint flags = 1;
        int pass = EntityNone;
        uint count = GscVm.Scr_GetNumParam(inst);                                               // 0084e8b5 006bc560
        if (count == 6)
            flags = (uint)GscVm.Scr_GetInt(inst, 5);                                            // 0084e8d0
        if (count >= 5)
            pass = ParamEntityNumberOrNone(4);                                                  // 0084e8de..0084e909
        if (count >= 4)
            GscVm.Scr_GetVector(inst, 3, maxs);                                                 // 0084e90c
        if (count >= 3)
            GscVm.Scr_GetVector(inst, 2, mins);
        GscVm.Scr_GetVector(inst, 0, start);
        GscVm.Scr_GetVector(inst, 1, end);
        uint mask = 0;
        if ((flags & 1) != 0)
            mask = 0x280ec93;
        if ((flags & 2) != 0)
            mask |= 0x211;
        if ((flags & 4) != 0)
            mask |= 0x20;
        if ((flags & 8) != 0)
            mask |= 0x376c0;
        if (flags == 0x10)
            mask = 0x200;
        T6Trace trace = GTraceWorld.HandlerTrace(V3(start), V3(mins), V3(maxs), V3(end), pass, mask);   // SV_TraceCapsule
        AddTraceResult(V3(start), V3(end), trace, withEntity: true);
    }

    // ===== t6mp 0084ebf0: playerphysicstrace(start, end) =====
    // The player hull (playerMins / playerMaxs) with the mask 0x820011 and no pass entity: the position it reaches.
    void GScr_PlayerPhysicsTrace()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);
        GscVm.Scr_GetVector(inst, 1, end);
        var mins = new Vector3(-PlayerCollision.HalfWidth, -PlayerCollision.HalfWidth, 0f);
        var maxs = new Vector3(PlayerCollision.HalfWidth, PlayerCollision.HalfWidth, PlayerCollision.StandingHeight);
        T6Trace trace = GTraceWorld.HandlerTrace(V3(start), mins, maxs, V3(end), EntityNone, 0x820011);
        GscVm.Scr_AddVector(inst, [(end[0] - start[0]) * trace.Fraction + start[0], (end[1] - start[1]) * trace.Fraction + start[1],
            (end[2] - start[2]) * trace.Fraction + start[2]]);
    }
}
