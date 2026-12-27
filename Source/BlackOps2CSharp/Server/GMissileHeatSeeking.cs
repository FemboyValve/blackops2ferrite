using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // HeatSeekingSteering00834120. A lost target preserves the current
    // velocity; the owning EntHandle retirement path clears that reference.
    void HeatSeekingMissileSteering(uint missile, T6WeaponDef def)
    {
        if (mem.U16(missile + GL.gentity_t.missileTargetEnt) == 0) return;
        uint pos = missile + GE.s_pos;
        Vector3 relative = GetMissileTargetPosition(missile) - new Vector3(
            mem.F32(pos + TrajectoryBase), mem.F32(pos + TrajectoryBase + 4), mem.F32(pos + TrajectoryBase + 8));
        float length = MathF.Sqrt(relative.Y * relative.Y + relative.X * relative.X + relative.Z * relative.Z);
        float inverse = 1f / T6GrenadeMath.LengthOrOne(length);
        float speed = def.iProjectileSpeed;
        Vector3 desired = new(relative.X * inverse * speed, relative.Y * inverse * speed, relative.Z * inverse * speed);
        WriteVector(pos + TrajectoryDelta, new(
            TrackHeatSeekingVelocity(desired.X, mem.F32(pos + TrajectoryDelta)),
            TrackHeatSeekingVelocity(desired.Y, mem.F32(pos + TrajectoryDelta + 4)),
            TrackHeatSeekingVelocity(desired.Z, mem.F32(pos + TrajectoryDelta + 8))));
    }

    // DiffTrack004ba190: the intermediate products are single precision,
    // followed by an x87 add and one float store. Preserve the unordered
    // branches and the close-enough snap to the actual desired component.
    static float TrackHeatSeekingVelocity(float desired, float current)
    {
        float difference = desired - current;
        float step = difference * 10f * .05f;
        return MathF.Abs(difference) > .001f && !(MathF.Abs(step) > MathF.Abs(difference))
            ? (float)((double)step + current) : desired;
    }
}
