using System.Numerics;

namespace T6.Game;

// ============================================================================
// The arithmetic of the grenade launch, free of the game state so that the t6mp routines can be replayed against it
// (Tests/WeaponOracle/proj_oracle.py runs 005fc210 / 004cdc70 / 008344b0 in unicorn; `BlackOps2CSharpTests projectile-oracle`).
// Every product and sum is in the order of the t6mp instructions (SSE float; the x87 values at the width the code keeps).
//
//   InitMovement      t6mp 005fc210  G_InitGrenadeMovement: trajectory, angles and spin of a new grenade
//   ThrowVelocity     t6mp 004cdc70..004cdd95  Weapon_Throw_Grenade's toss velocity from the weapon definition and the aim axes
//   ThrowInherit      t6mp 004cdde5..004cdeb7  the thrower's velocity along the throw added to the grenade's
//   LaunchDelay       t6mp 005ed69f..005ed6f7  the launch-time delay of a client's throw (20..50 ms by the toss speed)
//   InitTimer         t6mp 008344b0  InitGrenadeTimer: the next think (the fuse) of a new grenade
// ============================================================================

internal static class T6GrenadeMath
{
    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);

    /// <summary>cvttss2si: truncation toward zero; a NaN or a value outside the int range answers 0x80000000 (the x86 "integer indefinite").</summary>
    internal static int Cvttss2si(float value) =>
        float.IsNaN(value) || value >= 2147483648.0f || value < -2147483648.0f ? int.MinValue : (int)value;

    /// <summary>The game's irand (t6mp 0067b260): holdrand = holdrand * 0x343fd + 0x269ec3; (holdrand &gt;&gt; 17) * (max - min) &gt;&gt; 15 + min.</summary>
    internal static int Irand(ref uint holdrand, int min, int max)
    {
        holdrand = holdrand * 0x343fdu + 0x269ec3u;
        long product = (long)(int)(holdrand >> 17) * (max - min);
        return (int)(product >> 15) + min;
    }

    /// <summary>The game's flrand (t6mp 00641670) as the x87 value it leaves on the stack: min + (max - min) * (holdrand &gt;&gt; 17) * 2^-15.</summary>
    internal static double FlrandX87(ref uint holdrand, float min, float max)
    {
        holdrand = holdrand * 0x343fdu + 0x269ec3u;
        double r = (double)(int)(holdrand >> 17);
        return (r * ((double)max - (double)min)) * (double)Bits(0x38000000) + (double)min;
    }

    /// <summary>AngleNormalize360 (t6mp 0062c920): (a * 1/360 - floor(a * 1/360)) * 360, less 360 when that is not negative.</summary>
    internal static float AngleNormalize360(float angle)
    {
        float t = angle * Bits(0x3b360b61);
        float wrapped = (t - MathF.Floor(t)) * 360.0f;
        float shifted = wrapped - 360.0f;
        return shifted >= 0.0f ? shifted : wrapped;
    }

    /// <summary>vectoangles (t6mp 005cd2a0): pitch, yaw, 0 of a direction; atan2 is the CRT's SSE2 routine (a749c8) over doubles.</summary>
    internal static Vector3 VecToAngles(Vector3 v)
    {
        if (v.Y == 0.0f && v.X == 0.0f)
            return new Vector3(-v.Z < 0.0f || float.IsNaN(v.Z) ? 270.0f : 90.0f, 0.0f, 0.0f);   // 005cd2c8..005cd30d
        float yaw = (float)T6Sse2Atan2.Atan2((double)v.Y, (double)v.X);                         // 005cd30f..005cd321
        yaw *= 180.0f;                                                                          // 005cd325
        yaw *= Bits(0x3ea2f983);                                                                // 005cd32d
        yaw = (yaw >= 0.0f ? 0.0f : 360.0f) + yaw;                                              // 005cd335..005cd346
        float horizontal = MathF.Sqrt(v.X * v.X + v.Y * v.Y);                                   // 005cd35a..005cd366
        float pitch = (float)T6Sse2Atan2.Atan2((double)v.Z, (double)horizontal);                // 005cd36a..005cd375
        pitch *= -180.0f;                                                                       // 005cd37c
        pitch *= Bits(0x3ea2f983);                                                              // 005cd384
        pitch = (pitch >= 0.0f ? 0.0f : 360.0f) + pitch;                                        // 005cd38c..005cd39e
        return new Vector3(pitch, yaw, 0.0f);
    }

    /// <summary>The toss velocity of Weapon_Throw_Grenade: up * relativeUp + forward * speed, plus speedUp on z, and a horizontal
    /// forward push (the fast inverse square root of the horizontal forward) times speedForward.</summary>
    internal static Vector3 ThrowVelocity(int speed, int speedUp, int speedRelativeUp, int speedForward, Vector3 forward, Vector3 up)
    {
        float s = (float)speed;
        float relativeUp = (float)speedRelativeUp;
        float vx = up.X * relativeUp + forward.X * s;                                           // 004cdcf0
        float vy = up.Y * relativeUp + forward.Y * s;                                           // 004cdcfa
        float vz = (float)speedUp + (up.Z * relativeUp + forward.Z * s);                        // 004cdce2 / 004cdd0b
        if (speedForward != 0)
        {
            float horizontalSq = forward.Y * forward.Y + forward.X * forward.X;                 // 004cdd2e..004cdd39
            float half = horizontalSq * 0.5f;                                                   // 004cdd4f
            float r = Bits(0x5f3759df - (BitConverter.SingleToInt32Bits(horizontalSq) >> 1));   // 004cdd57..004cdd64
            float scale = (1.5f - half * r * r) * r;                                            // 004cdd6a..004cdd76
            float f = (float)speedForward;                                                      // 004cdd85
            vx = forward.X * scale * f + vx;                                                    // 004cdd7a..004cdd91
            vy = forward.Y * scale * f + vy;                                                    // 004cdd7e..004cdd95
        }
        return new Vector3(vx, vy, vz);
    }

    /// <summary>The launch-time delay a client's throw adds: trunc(|dir| * -35 * (1/600) + 85) clamped to 20..50.</summary>
    internal static int LaunchDelay(Vector3 dir)
    {
        float lenSq = dir.X * dir.X + dir.Y * dir.Y;
        lenSq += dir.Z * dir.Z;
        return LaunchDelayForSpeed(MathF.Sqrt(lenSq));
    }

    // The dedicated server image differs here (G_FireGrenade 005b3e33..005b3e4d): it keeps sqrt * -35 * (1/600) + 85 unrounded
    // on the x87 stack until __ftol2_sse. t6mp (the listen-server image, this port's authority) rounds every step to a
    // float (sqrtss, mulss, mulss, addss, cvttss2si), which is what this is. The results can differ by 1 ms only when the
    // value is within float rounding distance of an integer (Docs/T6RetailFloatSemanticsAudit.md, GAME-02).
    /// <summary>The same clamp for a speed (G_FireRocket 0066fad0..0066fb16: the weapon's projectile speed).</summary>
    internal static int LaunchDelayForSpeed(float length)
    {
        int delay = Cvttss2si(length * -35.0f * Bits(0x3ada740e) + 85.0f);                          // 005ed6c1..005ed6dd
        return delay >= 0x32 ? 0x32 : (delay <= 0x14 ? 0x14 : delay);                           // 005ed6e1..005ed6f7
    }

    /// <summary>The x87 test of a normalisation: length, or 1.0 when it is not positive (comiss -len, 0; jb).</summary>
    internal static float LengthOrOne(float length) => (-length < 0.0f || float.IsNaN(length)) ? length : 1.0f;

    /// <summary>The grenade's velocity after it inherits the thrower's velocity along the throw direction (004cde14..004cdeb7).</summary>
    internal static Vector3 ThrowInherit(Vector3 velocity, Vector3 shooterVelocity, Vector3 grenadeDelta)
    {
        float lenSq = velocity.X * velocity.X + velocity.Y * velocity.Y;
        lenSq += velocity.Z * velocity.Z;
        float inverse = 1.0f / LengthOrOne(MathF.Sqrt(lenSq));                                  // 004cde14..004cde41
        float dx = velocity.X * inverse, dy = velocity.Y * inverse, dz = velocity.Z * inverse;
        float dot = shooterVelocity.Y * dy + shooterVelocity.X * dx;                            // 004cde63..004cde75
        dot += shooterVelocity.Z * dz;                                                          // 004cde79..004cde82
        return new Vector3(dx * dot + grenadeDelta.X, dy * dot + grenadeDelta.Y, dz * dot + grenadeDelta.Z);   // 004cde86..004cdeb7
    }

    /// <summary>The launch velocity of Weapon_GrenadeLauncher_Fire (t6mp 004d1869..004d18be): the aim times the projectile speed, the up speed added on z.</summary>
    internal static Vector3 LauncherVelocity(int speed, int speedUp, Vector3 forward)
    {
        float s = (float)speed;
        return new Vector3(forward.X * s, forward.Y * s, (float)speedUp + forward.Z * s);
    }

    /// <summary>The grenade velocity after Weapon_GrenadeLauncher_Fire (t6mp 004d1919..004d19e2): a client's launch inherits the shooter's velocity along
    /// the shot (as a throw does); a launch without a client adds the velocity times the multiplier 0.0 the routine starts with.</summary>
    internal static Vector3 LauncherInherit(Vector3 velocity, bool hasClient, Vector3 shooterVelocity, Vector3 grenadeDelta) =>
        hasClient
            ? ThrowInherit(velocity, shooterVelocity, grenadeDelta)
            : new Vector3(velocity.X * 0.0f + grenadeDelta.X, velocity.Y * 0.0f + grenadeDelta.Y, velocity.Z * 0.0f + grenadeDelta.Z);

    /// <summary>The trajectories of a freshly initialised grenade (G_InitGrenadeMovement).</summary>
    internal struct Movement
    {
        public int PosTime;
        public Vector3 PosBase, PosDelta, Origin;
        public byte AposType;
        public int AposTime;
        public Vector3 AposBase, AposDelta, Angles;
    }

    /// <summary>G_InitGrenadeMovement (t6mp 005fc210) for a grenade whose thrower's lag compensation is <paramref name="lagTime"/>:
    /// gravity trajectory from the start along the (whole-unit) toss velocity; unless it spins, the angles of the direction; a spinning one
    /// (apos type 3) starts 120 degrees back in pitch and turns at the blade rate (type 1) or at random rates.</summary>
    internal static Movement InitMovement(int lagTime, int levelTime, Vector3 start, Vector3 dir, bool rotate, int rotateType, ref uint holdrand)
    {
        var m = new Movement
        {
            PosTime = lagTime + levelTime,                                                      // 005fc22a..005fc231
            PosBase = start,
            Origin = start,
            PosDelta = dir,
        };
        Vector3 angles = VecToAngles(dir);                                                      // 005fc280
        m.PosDelta = new Vector3((float)Cvttss2si(dir.X), (float)Cvttss2si(dir.Y), (float)Cvttss2si(dir.Z));      // 005fc285..005fc2bb
        if (!rotate)
        {
            m.AposType = 0;                                                                     // 00429a4e
            m.AposTime = 0;
            m.AposBase = angles;                                                                // 00429a30..00429a80
            m.AposDelta = Vector3.Zero;
            m.Angles = angles;
            return m;
        }
        m.AposType = 3;                                                                         // 005fc2cc
        m.AposTime = lagTime + levelTime;                                                       // 005fc2d0..005fc2d6
        float pitch = AngleNormalize360(angles.X - 120.0f);                                     // 005fc2eb..005fc302
        m.AposBase = new Vector3(pitch, angles.Y, angles.Z);
        if (rotateType == 1)
            m.AposDelta = new Vector3(1500.0f, 0.0f, 0.0f);                                     // 005fc30f..005fc324
        else
        {
            float signX = (float)(Irand(ref holdrand, 0, 2) * 2 - 1);                           // 005fc32d
            float x = (float)(FlrandX87(ref holdrand, 340.0f, 800.0f) * (double)signX);         // 005fc35d..005fc36d
            float signZ = (float)(Irand(ref holdrand, 0, 2) * 2 - 1);                           // 005fc375
            float z = (float)(FlrandX87(ref holdrand, 180.0f, 540.0f) * (double)signZ);         // 005fc3a8..005fc3be
            m.AposDelta = new Vector3((float)Cvttss2si(x), 0.0f, (float)Cvttss2si(z));                      // 005fc3b1..005fc3e7
        }
        m.Angles = m.AposBase;                                                                  // 005fc3ec: currentAngles = the apos base
        return m;
    }
    /// <summary>InitGrenadeTimer (t6mp 008344b0): the grenade's nextthink and spawn time. A weapon with an activation distance and no fuse
    /// keeps nextthink as it is; otherwise a client's timed-detonation throw takes the cooked time (and clears it), a client's other throw
    /// clears the cooked time and leaves nextthink alone, everything else is level.time + fuse. Never 0 (30 s), never more than a minute
    /// past the spawn time.</summary>
    internal static void InitTimer(int activateDist, int fuseTime, bool hasClient, bool timedDetonation, ref int clientGrenadeTimeLeft,
        int levelTime, int lag, ref int nextthink, out int spawnTime)
    {
        if (activateDist == 0 || fuseTime > 0)
        {
            bool fromLevelTime = true;
            if (hasClient)
            {
                if (!timedDetonation)
                {
                    clientGrenadeTimeLeft = 0;                                                  // 008344d0
                    fromLevelTime = false;
                }
                else if (clientGrenadeTimeLeft != 0)
                {
                    nextthink = clientGrenadeTimeLeft + levelTime;                              // 008344e6..008344ec
                    clientGrenadeTimeLeft = 0;                                                  // 008344f8
                    fromLevelTime = false;
                }
            }
            if (fromLevelTime)
                nextthink = levelTime + fuseTime;                                               // 00834501..00834509
        }
        spawnTime = levelTime + lag;                                                            // 00834524
        if (nextthink == 0)
            nextthink = levelTime + 30000;                                                      // 00834532
        int limit = lag + levelTime + 60000;                                                    // 00834544
        if (nextthink > limit)
            nextthink = limit;
    }
}
