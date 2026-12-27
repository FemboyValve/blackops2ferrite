using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

/// <summary>The cgame's one interpolation pair (CG_ProcessSnapshots): cg.snap->serverTime, cg.nextSnap->serverTime and
/// cg.frameInterpolation. Every entity's prevState / nextState is evaluated against it.</summary>
internal readonly record struct T6CgameLerp(int SnapTime, int NextSnapTime, float FrameInterpolation)
{
    internal static T6CgameLerp Of(T6.Content.LuiCod.LuiCodCgame? cg) => cg is { snap: { } snap, nextSnap: { } next }
        ? new(snap.serverTime, next.serverTime, cg.frameInterpolation) : default;
}

// CG_CalcEntityLerpPositions -> CG_InterpolateEntityPosition. Ordinary
// trajectory type10 is stationary during interpolation; only missiles take
// CG_CalcEntityPhysicsPositions. This is not the missile physics consumer.
internal static class T6ClientEntityPose
{
    internal static (Vector3 Origin, Vector3 Angles) Interpolate(T6MissilePresentation.Entity entity,
        float alpha, Func<string, float> gravity)
    {
        if (entity.Current.Type is not (0 or 6))
            throw new InvalidOperationException("Ordinary cgame pose evaluator requires general/scriptmover ownership.");
        return InterpolateStates(entity, new T6CgameLerp(entity.PreviousTime, entity.CurrentTime, alpha), gravity);
    }

    internal static (Vector3 Origin, Vector3 Angles) Interpolate(T6MissilePresentation.Entity entity,
        in T6CgameLerp lerp, Func<string, float> gravity)
    {
        if (entity.Current.Type is not (0 or 6))
            throw new InvalidOperationException("Ordinary cgame pose evaluator requires general/scriptmover ownership.");
        return InterpolateStates(entity, lerp, gravity);
    }

    // CG_InterpolateEntityPosition (t6mp 004389c0) itself: every packet entity below 0x400, whatever its type. The
    // prevState / nextState trajectories at cg.snap->serverTime / cg.nextSnap->serverTime (source_part22.cpp:736..760),
    // lerped by cg.frameInterpolation.
    internal static (Vector3 Origin, Vector3 Angles) InterpolateStates(T6MissilePresentation.Entity entity,
        in T6CgameLerp lerp, Func<string, float> gravity)
    {
        float alpha = lerp.FrameInterpolation;
        var a = T6MissilePresentation.Evaluate(entity.Previous.Pos, lerp.SnapTime, gravity);
        var b = T6MissilePresentation.Evaluate(entity.Current.Pos, lerp.NextSnapTime, gravity);
        var origin = new Vector3((b.X - a.X) * alpha + a.X, (b.Y - a.Y) * alpha + a.Y,
            (b.Z - a.Z) * alpha + a.Z);
        a = T6MissilePresentation.Evaluate(entity.Previous.Angles, lerp.SnapTime, gravity);
        b = T6MissilePresentation.Evaluate(entity.Current.Angles, lerp.NextSnapTime, gravity);
        return (origin, new(T6MissilePresentation.LerpAngle(a.X, b.X, alpha),
            T6MissilePresentation.LerpAngle(a.Y, b.Y, alpha), T6MissilePresentation.LerpAngle(a.Z, b.Z, alpha)));
    }

    internal static T6FxEvaluation.Orientation Frame(Vector3 origin, Vector3 angles)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        return new(origin, new(axis[0], axis[1], axis[2]), new(axis[3], axis[4], axis[5]),
            new(axis[6], axis[7], axis[8]));
    }

    // CG_LinkTransformForEntity: nextState trajectory deltas are LOCAL
    // translation/angles; the parent frame is already evaluated in world space.
    internal static (Vector3 Origin, Vector3 Angles) Link(Vector3 localOrigin, Vector3 localAngles,
        T6FxEvaluation.Orientation parent)
    {
        Span<float> local = stackalloc float[12], parentAxis = stackalloc float[12], result = stackalloc float[12];
        GscBuiltinsCommon.AnglesToAxis([localAngles.X, localAngles.Y, localAngles.Z], local);
        local[9] = localOrigin.X; local[10] = localOrigin.Y; local[11] = localOrigin.Z;
        parentAxis[0] = parent.Forward.X; parentAxis[1] = parent.Forward.Y; parentAxis[2] = parent.Forward.Z;
        parentAxis[3] = parent.Right.X; parentAxis[4] = parent.Right.Y; parentAxis[5] = parent.Right.Z;
        parentAxis[6] = parent.Up.X; parentAxis[7] = parent.Up.Y; parentAxis[8] = parent.Up.Z;
        parentAxis[9] = parent.Origin.X; parentAxis[10] = parent.Origin.Y; parentAxis[11] = parent.Origin.Z;
        T6MissilePresentation.Multiply43(local, parentAxis, result);
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(result, angles);
        return (new(result[9], result[10], result[11]), new(angles[0], angles[1], angles[2]));
    }
}
