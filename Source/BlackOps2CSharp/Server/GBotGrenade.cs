using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterBotGrenade()
    {
        Method(0x00824200, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "ThrowGrenade");
            if (record == 0) return;
            uint weapon = g.G_GetWeaponForFullName(S(GscVm.Scr_GetString(g.inst, 0)));
            Span<float> target = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 1, target);
            uint ent = g.mem.U32(record);
            uint client = g.mem.U32(ent + GE.client);
            Vector3 position = new(target[0], target[1], target[2] - g.mem.F32(client + GL.playerState_s.viewHeightCurrent));
            bool accepted = g.DvarBool("bot_AllowGrenades") && (weapon & 0xff) != 0
                && g.mem.U32(record + 0x84) == 0 && g.mem.I32(record + 0x94) <= g.level_time
                && T6BgWeaponsAmmo.WeaponAmmo(g.WeaponDefs, g.LoadPlayerState(ent), weapon) > 0;
            if (accepted)
            {
                accepted = g.BotProjectileTry(record, weapon, position, out _);
                g.mem.I32(record + 0x94) = g.level_time + 1000;
            }
            AddBool(g.inst, accepted);
        });
    }

    // ===== server 00570af0: Bot_TryThrowGrenade(cl, target, weapon) =====
    // ===== server 00570750: Bot_ProjectileSolve(vDelta, vGravity, speed, time0, time1, weapon) =====
    internal static bool BotProjectileSolve(Vector3 delta, Vector3 gravity, float speed, out float time0, out float time1)
    {
        time0 = 0f;
        time1 = 0f;
        float gSq = gravity.X * gravity.X + gravity.Y * gravity.Y + gravity.Z * gravity.Z;
        float b = (delta.X * gravity.X + delta.Y * gravity.Y + delta.Z * gravity.Z + speed * speed) * -4f;
        float ac4 = gSq * 4f * (delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z) * 4f;
        if (b * b < ac4) return false;
        float root = MathF.Sqrt(b * b - ac4);
        float denom = gSq * 2f;
        time0 = MathF.Sqrt((root - b) / denom);
        time1 = MathF.Sqrt((-b - root) / denom);
        return !(time0 <= 0f && time1 <= 0f);
    }

    // ===== server 00570140: Bot_ProjectilePredict launch velocity + pitch gate =====
    // Computes pitch/yaw of vDir, rejects |pitch| > player_view_pitch_up, and builds the
    // actual missile launch velocity from the weapon's speed fields (including horizontal forward boost).
    internal static bool BotProjectileLaunchVelocity(Vector3 dir, float viewPitchUp, T6WeaponDef def, out Vector3 velocity)
    {
        velocity = Vector3.Zero;
        float pitch;
        float yaw;
        if (dir.Y == 0f && dir.X == 0f)
        {
            pitch = !(-dir.Z >= 0f) ? -90f : 90f;
            yaw = 0f;
        }
        else
        {
            float horiz = MathF.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            pitch = (float)(Math.Atan2(dir.Z, horiz) * -180.0 * (1.0 / Math.PI));
            float rawYaw = (float)(Math.Atan2(dir.Y, dir.X) * 180.0 * (1.0 / Math.PI));
            yaw = rawYaw < 0f ? rawYaw + 360f : rawYaw;
        }
        if (MathF.Abs(pitch) > viewPitchUp) return false;

        float deg2rad = GscBuiltinsCommon.DEG2RAD;
        GscBuiltinsCommon.X87SinCos(yaw * deg2rad, out float sy, out float cy);
        GscBuiltinsCommon.X87SinCos(pitch * deg2rad, out float sp, out float cp);
        float fy = cp * sy;
        float fx = cp * cy;
        // Roll is 0: cr = 1, sr = 0 -> up = (sp * cy, sp * sy, cp), fwd = (fx, fy, -sp).
        float speed = def.iProjectileSpeed;
        float relUp = def.iProjectileSpeedRelativeUp;
        velocity.X = (sp * cy) * relUp + fx * speed;
        velocity.Y = (sp * sy) * relUp + fy * speed;
        velocity.Z = def.iProjectileSpeedUp + (cp * relUp + (-sp) * speed);
        if (def.iProjectileSpeedForward != 0)
        {
            // Retail 0057046e..00570487: Quake fast inverse sqrt (0x5f3759df) + 1 Newton step.
            float horizSq = fx * fx + fy * fy;
            float approx = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(horizSq) >> 1));
            float invLen = (1.5f - horizSq * 0.5f * approx * approx) * approx;
            float fwdBoost = def.iProjectileSpeedForward;
            velocity.X += fx * invLen * fwdBoost;
            velocity.Y += fy * invLen * fwdBoost;
        }
        return true;
    }

    // ===== server 0056ff50: Bot_ProjectileArcTrace(vOrigin, vVelocity, vTarget, travelTime, weapon) =====
    // Samples TR_GRAVITY in 3 segments (step = totalMs / 3) with G_MissileTrace(pass=0x3ff, mask=0x801).
    // Any hit within 64 units (distSq < 4096) of vTarget is accepted; farther hits reject the arc.
    internal static bool BotProjectileArcTraceCore(Vector3 origin, Vector3 velocity, Vector3 target,
        float travelTime, float gravity, Func<Vector3, Vector3, T6MissileTrace> missileTrace)
    {
        const float TravelTimeScale = 999.9999389648438f; // 0x4479ffff
        int totalMs = (int)(travelTime * TravelTimeScale);
        int stepMs = totalMs / 3;
        if (totalMs < stepMs || stepMs <= 0) return true;
        Vector3 prev = origin;
        for (int tMs = stepMs; tMs <= totalMs; tMs += stepMs)
        {
            float t = tMs * TrajectoryDeltaMin;
            double drop = (double)gravity * 0.5 * t * t;
            Vector3 next = new(
                origin.X + velocity.X * t,
                origin.Y + velocity.Y * t,
                (float)((double)(origin.Z + velocity.Z * t) - drop));
            T6MissileTrace trace = missileTrace(prev, next);
            if (!(trace.Fraction >= 1f))
            {
                float hx = (next.X - prev.X) * trace.Fraction + prev.X - target.X;
                float hy = (next.Y - prev.Y) * trace.Fraction + prev.Y - target.Y;
                float hz = (next.Z - prev.Z) * trace.Fraction + prev.Z - target.Z;
                if (!(hy * hy + hx * hx + hz * hz < 4096f)) return false;
            }
            else
            {
                prev = next;
            }
        }
        return true;
    }

    // ===== server 00570500: Bot_ProjectileTrajectory(vOrigin, vDir, vTarget, vGravity, speed, time0, time1, weapon) =====
    // Tries low arc before high arc, enforcing fuseTime + 100ms (exempting OFFHAND_CLASS_SMOKE_GRENADE).
    internal static bool BotProjectileTrajectoryCore(Vector3 origin, ref Vector3 deltaOrDir, Vector3 target,
        Vector3 gravity, float speed, float time0, float time1, float viewPitchUp, T6WeaponDef def,
        Func<Vector3, Vector3, float, bool> arcTrace)
    {
        float tLow = time0, tHigh = time1;
        if (tHigh < tLow) (tLow, tHigh) = (tHigh, tLow);
        bool smoke = def.offhandClass == T6OffhandClass.OFFHAND_CLASS_SMOKE_GRENADE;
        float maxTime = (def.fuseTime + 100) * TrajectoryDeltaMin;
        Span<float> times = [tLow, tHigh];
        foreach (float t in times)
        {
            if (!(t > 0f) || (!smoke && !(t < maxTime))) continue;
            float tSq = t * t;
            float inv = 1f / (speed * 2f * t);
            Vector3 dir = new(
                (deltaOrDir.X * 2f - gravity.X * tSq) * inv,
                (deltaOrDir.Y * 2f - gravity.Y * tSq) * inv,
                (deltaOrDir.Z * 2f - gravity.Z * tSq) * inv);
            if (!BotProjectileLaunchVelocity(dir, viewPitchUp, def, out Vector3 velocity)) continue;
            if (arcTrace(origin, velocity, t))
            {
                deltaOrDir = dir;
                return true;
            }
        }
        return false;
    }

    // ===== server 005708b0: Bot_ProjectileTry(bot, target, weapon, outDir) =====
    bool BotProjectileTry(uint record, uint weapon, Vector3 target, out Vector3 direction)
    {
        direction = Vector3.Zero;
        if (WeaponDefs.VariantOrNull(weapon) is null) return false;
        T6WeaponDef def = WeaponDefs.Def(weapon);
        if (def.iProjectileSpeed == 0)
        {
            mem.U32(record + 0x84) = weapon;
            return true;
        }
        uint ent = mem.U32(record);
        uint client = mem.U32(ent + GE.client);
        float[] body = G_GetPlayerBodyViewOrigin(client);
        Vector3 origin = new(body[0], body[1], body[2]);
        Vector3 delta = target - origin;
        float gravityValue = DvarFloat("bg_gravity");
        Vector3 gravity = new(0f, 0f, -gravityValue);
        float speed = MathF.Sqrt((float)def.iProjectileSpeed * def.iProjectileSpeed
            + (float)def.iProjectileSpeedForward * def.iProjectileSpeedForward
            + (float)def.iProjectileSpeedUp * def.iProjectileSpeedUp
            + (float)def.iProjectileSpeedRelativeUp * def.iProjectileSpeedRelativeUp);
        if (!BotProjectileSolve(delta, gravity, speed, out float time0, out float time1)) return false;
        float pitchUp = DvarFloat("player_view_pitch_up");
        if (!BotProjectileTrajectoryCore(origin, ref delta, target, gravity, speed, time0, time1, pitchUp, def,
            (start, velocity, travelTime) => BotProjectileArcTraceCore(start, velocity, target, travelTime, gravityValue,
                (a, b) => G_MissileTrace(a, b, 0x3ff, 0x801, weapon))))
            return false;
        mem.U32(record + 0x84) = weapon;
        BotWriteVector(record + 0x88, target);
        direction = delta;
        return true;
    }

    // ===== server 00570c00: Bot_TossGrenade(bot, cmd) =====
    bool BotTossGrenade(uint record, uint client, T6UserCmd cmd)
    {
        uint weapon = mem.U32(record + 0x84);
        if (!BotProjectileTry(record, weapon, BotVector(record + 0x88), out Vector3 direction))
            return false;
        uint ent = mem.U32(record);
        uint lethal = T6BgWeaponsPs.GetFirstAvailableOffhand(WeaponDefs, LoadPlayerState(ent), 1, false);
        uint button = (weapon & 0xff) == (lethal & 0xff) ? CmdFrag : CmdOffhand;
        cmd.ButtonBits0 |= button;
        int weaponState = mem.I32(client + GL.playerState_s.weaponstate);
        if (WeaponDefs.Def(weapon).iProjectileSpeed == 0)
        {
            if (weaponState is > 0x15 and < 0x1e)
                cmd.ButtonBits0 &= ~button;
        }
        else
        {
            BotSteer(record, client, direction, cmd);
            float desiredPitch = mem.F32(record + 0x98), desiredYaw = mem.F32(record + 0x9c);
            float actualPitch = BotAngleMod360(mem.F32(record + 0xa8));
            float actualYaw = BotAngleMod360(mem.F32(record + 0xac));
            float dp = desiredPitch - actualPitch, dy = desiredYaw - actualYaw;
            if (dp * dp <= 1f && dy * dy <= 1f && weaponState is > 0x15 and < 0x1e)
                cmd.ButtonBits0 &= ~button;
        }
        return true;
    }

    // Retail 00570d75..00570ddc: wraps angle into [0, 360) for Bot_TossGrenade aim comparison.
    static float BotAngleMod360(float angle)
    {
        float scaled = angle * BitConverter.Int32BitsToSingle(0x3b360b61);
        float wrapped = (scaled - MathF.Floor(scaled)) * 360f;
        float adjusted = wrapped - 360f;
        return adjusted >= 0f ? adjusted : wrapped;
    }
}
