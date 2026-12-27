using System.Numerics;

namespace T6.Game;

/// <summary>Shared BG_WeaponFireRecoil (0086e170): seeded view kick plus accumulated gun angular velocity.</summary>
internal static class T6WeaponRecoil
{
    static float Random(ref uint seed)
    {
        seed = unchecked(seed * 0x343fd + 0x269ec3);
        return (seed >> 17) * (1f / 32768f);
    }
    static float Between(ref uint seed, float min, float max) => Random(ref seed) * (max - min) + min;

    public static void Fire(IT6WeaponDefs defs, T6PlayerState ps, ref Vector2 gunSpeed, ref Vector3 kickVelocity,
        ref int previousTime, bool previouslyFiring, ref float previousRatio, ref uint seed, int now)
    {
        uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        var def = defs.Def(weapon);
        float fraction = ps.FWeaponPosFrac;
        float reduced = ps.WeaponRestrictKickTime > 0
            ? (fraction == 1 ? def.adsGunKickReducedKickPercent : def.hipGunKickReducedKickPercent) * 0.01f : 1;
        float pitchMin, pitchMax, yawMin, yawMax, magnitude;
        float ratio = 0, reductionRate = 0;
        if (fraction == 1)
        {
            pitchMin = def.fAdsViewKickPitchMin; pitchMax = def.fAdsViewKickPitchMax;
            yawMin = def.fAdsViewKickYawMin; yawMax = def.fAdsViewKickYawMax; magnitude = def.fAdsViewKickMinMagnitude;
            reductionRate = def.fAdsRecoilReductionRate;
            float limit = def.fAdsRecoilReductionLimit;
            foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
            {
                if (attachment is null) break;
                if (attachment.fAdsRecoilReductionRate != defs.DefaultAttachment.fAdsRecoilReductionRate) reductionRate = attachment.fAdsRecoilReductionRate;
                if (attachment.fAdsRecoilReductionLimit != defs.DefaultAttachment.fAdsRecoilReductionLimit) limit = attachment.fAdsRecoilReductionLimit;
            }
            if (reductionRate > 0)
            {
                ratio = previouslyFiring ? previousRatio + reductionRate : previousRatio - (now - previousTime) * 0.001f * def.fAdsRecoilReturnRate;
                ratio = MathF.Max(0, MathF.Min(limit, ratio));
                pitchMin *= 1 - ratio; pitchMax *= 1 - ratio; yawMin *= 1 - ratio; yawMax *= 1 - ratio;
            }
            magnitude *= 1 - reductionRate;
        }
        else
        {
            pitchMin = def.fHipViewKickPitchMin; pitchMax = def.fHipViewKickPitchMax;
            yawMin = def.fHipViewKickYawMin; yawMax = def.fHipViewKickYawMax; magnitude = def.fHipViewKickMinMagnitude;
            if (T6BgWeapons.IsDualWield(defs, weapon))
            {
                var dual = defs.Def(T6BgWeapons.GetDualWieldWeapon(defs, weapon));
                bool left = ps.WeaponstateLeft is 6 or 0x28, right = ps.Weaponstate is 6 or 0x28;
                if (left && right) { pitchMin += dual.fHipViewKickPitchMin; pitchMax += dual.fHipViewKickPitchMax; yawMin += dual.fHipViewKickYawMin; yawMax += dual.fHipViewKickYawMax; }
                else if (left) { pitchMin = dual.fHipViewKickPitchMin; pitchMax = dual.fHipViewKickPitchMax; yawMin = dual.fHipViewKickYawMin; yawMax = dual.fHipViewKickYawMax; }
                magnitude = 0; // Retail does not apply the non-dual minimum-magnitude branch.
            }
        }
        float pitch = Between(ref seed, pitchMin, pitchMax), yaw = Between(ref seed, yawMin, yawMax);
        float length = MathF.Sqrt(pitch * pitch + yaw * yaw);
        if (length < magnitude && length > 0) { pitch *= magnitude / length; yaw *= magnitude / length; }
        previousRatio = ratio;
        previousTime = now;
        kickVelocity = new(-MathF.Abs(pitch) * reduced, yaw * reduced, yaw * reduced * -0.5f);
        if (fraction > 0)
        {
            pitchMin = def.fAdsGunKickPitchMin; pitchMax = def.fAdsGunKickPitchMax;
            yawMin = def.fAdsGunKickYawMin; yawMax = def.fAdsGunKickYawMax;
        }
        else
        {
            pitchMin = def.fHipGunKickPitchMin; pitchMax = def.fHipGunKickPitchMax;
            yawMin = def.fHipGunKickYawMin; yawMax = def.fHipGunKickYawMax;
            if (T6BgWeapons.IsDualWield(defs, weapon))
            {
                var dual = defs.Def(T6BgWeapons.GetDualWieldWeapon(defs, weapon));
                bool left = ps.WeaponstateLeft is 6 or 0x28, right = ps.Weaponstate is 6 or 0x28;
                if (left && right) { pitchMin += dual.fHipGunKickPitchMin; pitchMax += dual.fHipGunKickPitchMax; yawMin += dual.fHipGunKickYawMin; yawMax += dual.fHipGunKickYawMax; }
                else if (left) { pitchMin = dual.fHipGunKickPitchMin; pitchMax = dual.fHipGunKickPitchMax; yawMin = dual.fHipGunKickYawMin; yawMax = dual.fHipGunKickYawMax; }
            }
        }
        gunSpeed.X += Between(ref seed, pitchMin, pitchMax) * reduced;
        gunSpeed.Y += Between(ref seed, yawMin, yawMax) * reduced;
    }

    /// <summary>BG_CalculateWeaponMovement_Recoil (0087a940), integrating in at most 5 ms increments.</summary>
    public static void StepGun(T6WeaponDef def, float fraction, ref Vector2 angles, ref Vector2 speed, float seconds)
    {
        float Lerp(float hip, float ads) => def.aimDownSight ? hip + (ads - hip) * fraction : hip;
        float accel = Lerp(def.fHipGunKickAccel, def.fAdsGunKickAccel), maxSpeed = Lerp(def.fHipGunKickSpeedMax, def.fAdsGunKickSpeedMax);
        float decay = Lerp(def.fHipGunKickSpeedDecay, def.fAdsGunKickSpeedDecay), staticDecay = Lerp(def.fHipGunKickStaticDecay, def.fAdsGunKickStaticDecay);
        while (seconds > 0)
        {
            float step = MathF.Min(seconds, 0.005f); seconds -= step;
            Axis(ref angles.X, ref speed.X, def.fGunMaxPitch, accel, maxSpeed, decay, staticDecay, step);
            Axis(ref angles.Y, ref speed.Y, def.fGunMaxYaw, accel, maxSpeed, decay, staticDecay, step);
        }
    }
    static void Axis(ref float angle, ref float speed, float maxAngle, float accel, float maxSpeed, float decay, float staticDecay, float seconds)
    {
        if (MathF.Abs(angle) < 0.25f && MathF.Abs(speed) < 1) { angle = speed = 0; return; }
        angle += speed * seconds;
        if (angle > maxAngle) { angle = maxAngle; if (speed > 0) speed = 0; }
        else if (angle < -maxAngle) { angle = -maxAngle; if (speed < 0) speed = 0; }
        speed -= MathF.Sign(angle) * accel * seconds;
        speed -= speed * decay * seconds;
        float next = speed - MathF.Sign(speed) * staticDecay * seconds;
        speed = MathF.Sign(next) == MathF.Sign(speed) ? next : 0;
        speed = Math.Clamp(speed, -maxSpeed, maxSpeed);
    }
}
