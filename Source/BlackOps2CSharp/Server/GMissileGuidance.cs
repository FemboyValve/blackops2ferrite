using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // GetTargetPosition00832b30. EntHandle_SetEnt owns the target reference;
    // G_FreeEntity clears every registered reference before its slot is reused.
    internal Vector3 GetMissileTargetPosition(uint missile)
    {
        ushort targetNumber = mem.U16(missile + GL.gentity_t.missileTargetEnt);
        if (targetNumber == 0)
            throw Trap(0x00832b30, "GetTargetPosition requires the missile's owned target handle");
        uint target = T6GameMemory.Ent(targetNumber - 1);
        T6View.AngleVectors(new(mem.F32(target + GE.r_currentAngles),
            mem.F32(target + GE.r_currentAngles + 4), mem.F32(target + GE.r_currentAngles + 8)),
            out Vector3 forward, out Vector3 right, out Vector3 up);
        Vector3 point = EntOrigin(target);
        float x = mem.F32(missile + RocketTargetOffset);
        point = new(forward.X * x + point.X, forward.Y * x + point.Y, forward.Z * x + point.Z);
        float y = mem.F32(missile + RocketTargetOffset + 4);
        point = new(-right.X * y + point.X, -right.Y * y + point.Y, -right.Z * y + point.Z);
        float z = mem.F32(missile + RocketTargetOffset + 8);
        return new(up.X * z + point.X, up.Y * z + point.Y, up.Z * z + point.Z);
    }

    // Both SSE clamp chains use subtract/COMISS/JAE, including unordered
    // selection. Math.Clamp changes those branch semantics for invalid inputs.
    static float ClampMissileAcceleration(float value, float maximum)
        => ClampMissileAcceleration(value, -maximum, maximum);

    static float ClampMissileAcceleration(float value, float minimum, float maximum)
    {
        float high = maximum;
        if (!(value - maximum >= 0)) high = value;
        float low = minimum;
        if (!(low - value >= 0)) low = high;
        return low;
    }

    // MissileHorzSteerToTarget00836ac0. The proximity detonation is part of
    // the saturated behind-target branch, not a general target-distance gate.
    void MissileHorizontalSteering(uint missile, T6WeaponDef def, Vector2 right,
        Vector3 relative, float horizontalSpeed, ref Vector3 steering)
    {
        float lateral = relative.Y;
        float radius = float.MaxValue;
        if (lateral != 0) radius = (relative.X * relative.X + lateral * lateral) / (lateral * 2f);
        float speed = def.iProjectileSpeed;
        float minimumRadius = speed * speed / def.maxSteeringAccel;
        if (!(relative.X > 0))
        {
            // COMISS/JA exits only when minimum+60 exceeds |radius|.
            if (minimumRadius + 60f > MathF.Abs(radius)) return;
            float acceleration = lateral > 0 ? def.maxSteeringAccel : -def.maxSteeringAccel;
            steering.X = right.X * acceleration;
            steering.Y = right.Y * acceleration;
            ushort targetNumber = mem.U16(missile + GL.gentity_t.missileTargetEnt);
            if (targetNumber != 0)
            {
                uint target = T6GameMemory.Ent(targetNumber - 1);
                if (WeaponDefs.Def(mem.U32(target + GL.entityState_s.weapon)).guidedMissileType == 6)
                {
                    Vector3 distance = GetMissileTargetPosition(missile) - EntOrigin(missile);
                    float length = MathF.Sqrt(distance.Y * distance.Y + distance.X * distance.X + distance.Z * distance.Z);
                    if (def.iExplosionRadius > length) G_ExplodeMissile(missile);
                }
            }
            return;
        }
        if (lateral == 0) return;
        if (minimumRadius > MathF.Abs(radius)) radius = radius > 0 ? minimumRadius : -minimumRadius;
        float requested = (horizontalSpeed * 2f * horizontalSpeed) / radius;
        float clamped = ClampMissileAcceleration(requested, def.maxSteeringAccel);
        steering.X = right.X * clamped;
        steering.Y = right.Y * clamped;
    }

    // MissileVerticalSteerToTarget00832c50: a target behind the current
    // horizontal direction contributes no vertical steering.
    void MissileVerticalToTarget(uint missile, T6WeaponDef def, float alongDirection,
        float horizontalDistance, float height, float horizontalSpeed, ref Vector3 steering)
    {
        if (0f > alongDirection) return;
        float alignedSpeed = MathF.Abs(alongDirection * horizontalSpeed);
        float requested = ((alignedSpeed * height) / horizontalDistance -
            mem.F32(missile + GE.s_pos + TrajectoryDelta + 8)) * 20f;
        steering.Z = ClampMissileAcceleration(requested, def.maxSteeringAccel);
    }

    // MissileVerticalSteering00832ce0. Hellfire has a real two-phase ascent
    // state in pos.trDuration; all other admitted kinds use target tracking.
    void MissileVerticalSteering(uint missile, T6WeaponDef def, Vector3 relative,
        float horizontalSpeed, ref Vector3 steering)
    {
        float horizontalDistance = MathF.Sqrt(relative.X * relative.X + relative.Y * relative.Y);
        float inverse = 1f / T6GrenadeMath.LengthOrOne(horizontalDistance);
        float alongDirection = relative.X * inverse;
        steering.Z = 0;
        if (horizontalDistance == 0) return;
        uint duration = missile + GE.s_pos + TrajectoryDuration;
        if (def.guidedMissileType != 2 || mem.I32(duration) != 0)
        {
            MissileVerticalToTarget(missile, def, alongDirection, horizontalDistance,
                relative.Z, horizontalSpeed, ref steering);
            return;
        }
        float time = relative.X > 0 && horizontalSpeed != 0
            ? relative.X / def.iProjectileSpeed : horizontalDistance / def.iProjectileSpeed;
        float maximumUpSpeed = (relative.Z / time + def.maxSteeringAccel * 0.5f * time) * 0.9f;
        float slopeSpeed = DvarFloat("missileHellfireMaxSlope") * horizontalSpeed;
        if (maximumUpSpeed > slopeSpeed) maximumUpSpeed = slopeSpeed;
        float currentVertical = mem.F32(missile + GE.s_pos + TrajectoryDelta + 8);
        if (maximumUpSpeed > currentVertical)
        {
            float requested = (maximumUpSpeed - currentVertical) * 20f;
            steering.Z = ClampMissileAcceleration(requested, -def.maxSteeringAccel, DvarFloat("missileHellfireUpAccel"));
        }
        else mem.I32(duration) = 1;
    }

    // GuidedMissileSteering00837090: the lock-on (1 / 2 / 4), javelin (3), drone (7) and heat-seeking (8)
    // arms. The wire and TV bodies retain their explicit failure until ported.
    void GuidedMissileSteering(uint missile, T6WeaponDef def)
    {
        uint pos = missile + GE.s_pos;
        if (!T6RocketMath.ShouldSteer(def.guidedMissileType,
            mem.U16(missile + GL.gentity_t.missileTargetEnt) != 0, def.timeToAccelerate,
            level_time, mem.I32(pos + TrajectoryTime))) return;
        if (def.guidedMissileType == 3)
        {
            JavelinMissileSteering(missile, def);                                               // 00837143..0083714c 00834000
            return;
        }
        if (def.guidedMissileType == 7)
        {
            DroneMissileSteering(missile, def);                                                 // 00837158..00837161 008338d0
            return;
        }
        if (def.guidedMissileType == 8)
        {
            HeatSeekingMissileSteering(missile, def);
            return;
        }
        // Every other kind (1 sidewinder, 2 hellfire, 4: GetTargetPosition) runs the lock-on steering below; the wire (5)
        // and TV (6) target points (00837478..008375c9 / 008371c8..00837473) are not ported.
        if (def.guidedMissileType is not (1 or 2 or 4))
        {
            string weapon = WeaponDefs.Variant(mem.U32(missile + GL.entityState_s.weapon)).szInternalName ?? "<unnamed>";
            string arm = def.guidedMissileType switch
            {
                5 => "wire 00837478", 6 => "TV 008371c8",
                _ => "unknown",
            };
            throw Trap(0x00837090, $"GuidedMissileSteering: {weapon} guidedMissileType {def.guidedMissileType} ({arm}) steering is not ported");
        }
        Vector3 velocity = new(mem.F32(pos + TrajectoryDelta), mem.F32(pos + TrajectoryDelta + 4),
            mem.F32(pos + TrajectoryDelta + 8));
        float horizontalSpeed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
        float inverse = 1f / T6GrenadeMath.LengthOrOne(horizontalSpeed);
        Vector2 forward = new(velocity.X * inverse, velocity.Y * inverse);
        Vector2 right = new(forward.Y, -forward.X);
        Vector3 targetDelta = GetMissileTargetPosition(missile) - new Vector3(
            mem.F32(pos + TrajectoryBase), mem.F32(pos + TrajectoryBase + 4), mem.F32(pos + TrajectoryBase + 8));
        Vector3 relative = new(targetDelta.X * forward.X + targetDelta.Y * forward.Y,
            targetDelta.Y * right.Y + targetDelta.X * forward.Y, targetDelta.Z);
        Vector3 steering = Vector3.Zero;
        MissileHorizontalSteering(missile, def, right, relative, horizontalSpeed, ref steering);
        MissileVerticalSteering(missile, def, relative, horizontalSpeed, ref steering);
        WriteVector(pos + TrajectoryDelta, new(steering.X * .05f + velocity.X,
            steering.Y * .05f + velocity.Y, steering.Z * .05f + velocity.Z));
    }
}
