using System.Numerics;

namespace T6.Game;

/// <summary>
/// The view dvars at their retail registrations (Plugins/T6Content/Source/T6Content/LuiCod/DvarCatalog.g.cs,
/// generated from t6mp.exe). The t6mp dvar pointers the view code reads are noted where they were identified.
/// </summary>
internal sealed class T6ViewDvars
{
    public float CgFov = 65.0f;                 // "cg_fov" (t6mp 0x0114227c)
    public float CgFovScale = 1.0f;             // "cg_fovScale" (t6mp 0x01140880)
    public float CgFovMin = 10.0f;              // "cg_fovMin" (t6mp 0x010aa1fc)
    public float CgViewZSmoothingMin = 1.0f;    // "cg_viewZSmoothingMin"
    public float CgViewZSmoothingMax = 16.0f;   // "cg_viewZSmoothingMax"
    public float CgViewZSmoothingTime = 0.1f;   // "cg_viewZSmoothingTime" (t6mp 0x011409d0)
    public float CgAdsZScaleMax = 1.25f;        // "cg_adsZScaleMax" (t6mp 0x010aa258)
    public float BgBobMax = 8.0f;               // "bg_bobMax" (the bg_viewBobMax global; t6mp 0x0324fa24)
    public bool CgUseWeaponBasedVariableZoom = true;   // "cg_useWeaponBasedVariableZoom" (t6mp 0x00f163cc; G5a)
    // bg_viewBobAmplitude* (vec2: x horizontal, y vertical).
    public Vector2 BgViewBobAmplitudeSprinting = new(0.02f, 0.014f);
    public Vector2 BgViewBobAmplitudeDtp = new(0.002f, 0.002f);
    public Vector2 BgViewBobAmplitudeSwimming = new(3.0f, 2.0f);
    public Vector2 BgViewBobAmplitudeStanding = new(0.007f, 0.007f);
    public Vector2 BgViewBobAmplitudeStandingAds = new(0.007f, 0.007f);
    public Vector2 BgViewBobAmplitudeDucked = new(0.0075f, 0.0075f);
    public Vector2 BgViewBobAmplitudeDuckedAds = new(0.0075f, 0.0075f);
    public Vector2 BgViewBobAmplitudeProne = new(0.08f, 0.04f);
    public bool BgAqs = true;
    public int BgAqsStyle = 2;
    public float BgWeaponBobLag = 0.25f, BgWeaponBobAmplitudeBaseLaser = 0.05f;
    public float BgWeaponBobAmplitudeRoll = 1.5f, BgWeaponBobAmplitudeRollLaser = 1;
    public float BgWeaponBobMax = 8;
    public Vector2 BgWeaponBobAmplitudeSwimming = new(4, 4);
    public Vector2 BgWeaponBobAmplitudeDtp = new(0.002f, 0.002f);
    public Vector2 BgWeaponBobAmplitudeProne = new(0.02f, 0.005f);
    public Vector2 BgWeaponBobAmplitudeDucked = new(0.045f, 0.025f);
    public Vector2 BgWeaponBobAmplitudeStanding = new(0.055f, 0.025f);
    public Vector2 BgWeaponBobAmplitudeSprinting = new(0.02f, 0.014f);
    /// <summary>"g_synchronousClients" (the cg_synchronousClients global, cg_main_mp CG_RegisterDvars; bool, default
    /// false): the client interpolates snapshots instead of predicting.</summary>
    public bool GSynchronousClients;
    /// <summary>"cl_paused" (int, default 0): CG_LastStandSway (t6mp 007d5bde, t6zm 007d546e) holds the sway still while
    /// it is non-zero.</summary>
    public int ClPaused;
}

/// <summary>transPlayerState_t: the event half CG_ExtractTransPlayerState (server 0x0046cea0) keeps.</summary>
internal sealed class T6TransPlayerState
{
    public uint OtherFlags;
    public int DamageEvent;
    public int PredictableEventSequence;
    public readonly int[] PredictableEvents = new int[4];
    public int UnpredictableEventSequence;
    public readonly int[] UnpredictableEvents = new int[4];

    // CG_ClearSavedPlayerState/CG_ExtractTransPlayerState preserve both source
    // lanes. The complete PS image supplies fields absent from the PM subset.
    internal void CopyFrom(T6ClientRespawnState.SavedPlayer source)
    {
        OtherFlags = source.OtherFlags; DamageEvent = source.DamageEvent;
        PredictableEventSequence = source.PredictableSequence;
        UnpredictableEventSequence = source.UnpredictableSequence;
        source.PredictableEvents.CopyTo(PredictableEvents, 0);
        source.UnpredictableEvents.CopyTo(UnpredictableEvents, 0);
    }

    public void Extract(T6PlayerState ps)
    {
        OtherFlags=ps.OtherFlags;DamageEvent=ps.DamageEvent;
        PredictableEventSequence = ps.PredictableEventSequence;
        Array.Copy(ps.PredictableEvents, PredictableEvents, 4);
    }
}

/// <summary>refdef.dof (GfxDepthOfField): near/far focus distances (world units) and blur radii (pixels at 640x480).</summary>
internal readonly record struct T6DepthOfField(
    float NearStart,
    float NearEnd,
    float FarStart,
    float FarEnd,
    float NearBlur,
    float FarBlur)
{
    /// <summary>True when either near or far blur is active with a valid positive range.</summary>
    internal bool IsActive =>
        (NearBlur > 0.0f && NearEnd > NearStart) ||
        (FarBlur > 0.0f && FarEnd > FarStart);
}

/// <summary>
/// The cg_t view state (offsets from pdb_layout_checks.cpp) of the port's one local client.
/// </summary>
internal sealed class T6CgView
{
    public int Time;                    // +0x4808c cg.time
    public int Frametime;               // +0x48088 cg.frametime (ms)
    /// <summary>The previous prediction frame's cg.time (the host's frame bookkeeping, for cg.frametime).</summary>
    public int PredictedFrameTime;
    public float FrameInterpolation;    // +0x48084
    public bool PlayerTeleported;       // +0x80b4c
    public int RenderingThirdPerson;    // +0x480a0 (TP_OFF)
    public int LandTime;                // +0x4d884
    public float LandChange;            // +0x4d880
    public int StepViewStart;           // +0x80b54
    public float StepViewChange;        // +0x80b58
    public int DamageTime;              // +0x69770
    public float VDmgPitch, VDmgRoll;   // +0x697a8 / +0x697ac
    public float VDmgFlash;             // +0x697b0, before perk/clamp
    public int VDmgTime;                // +0x697a4
    public readonly T6ViewDamage[] ViewDamage=new T6ViewDamage[8]; // +0x69710
    public int PredictedErrorTime;      // +0x4ae64
    public Vector3 PredictedError;      // +0x4ae68
    public float FBobCycle;             // +0x697b4
    public float Xyspeed;               // +0x697b8
    public float FLastIdleFactor;       // playerEntity.fLastIdleFactor (+0x4ae48)
    public Vector3 WeaponBaseOrigin, WeaponBaseAngles; // playerEntity+4ae4c/+4ae58
    public Vector3 WeaponSwayViewAngles, WeaponSwayAngles, WeaponSwayOrigin; // +64a38/+64a44/+64a50
    public Vector3 WeaponRecoilAngles, WeaponRecoilSpeed, DamageKickAngles; // +64a5c/+64a68/+64a74
    public Vector3 CameraKickVelocity,CameraKickAngles; // +697bc/+697c8
    public int WeaponIdleTime;          // +69790, separate from predictedPlayerState.weaponIdleTime
    public bool ResetWeaponStateFlag;   // +81f74, forces source1second settling and sway reseed
    public int ShellShockStart, ShellShockDuration; // shellshock+69890/+69894
    public byte[]? ShellShockParameters; // shellshock.parms+6988c, actual indexed0x204 source image
    public Vector3 Vieworg;             // refdef.vieworg (+0x4d8c4)
    public Vector3 RefdefViewAngles;    // +0x648f0
    /// <summary>s_cameraShakeSet of this client (T6ClientCameraShake.cs); null on a view without a shake owner.</summary>
    public T6CameraShakeSet? CameraShake;
    /// <summary>The turret camera of this client (Client/T6ClientTurretView.cs); null on a view without the cgame entities.</summary>
    public T6ClientTurretView? TurretView;
    public Vector3 RefdefAxis0,RefdefAxis1,RefdefAxis2; // +4d8d4/+4d8e0/+4d8ec
    public float FovX;                  // refdef.fov_x (+0x4d8c0)
    public float TanHalfFovX, TanHalfFovY;   // refdef +0x4d8b0 / +0x4d8b4
    public float WeaponTanHalfFovX, WeaponTanHalfFovY;   // refdef +0x64870 / +0x64874
    public float ZoomSensitivity;       // +0x682c8
    public float AdsZScale = 1.0f;      // refdef.adsZScale (+0x64800)
    /// <summary>refdef.dof: depth-of-field parameters populated by killcam entity cameras.</summary>
    public T6DepthOfField Dof;
    // cameraData: tweenStartTime +0x64948, tweenDuration +0x6494c, tweenStartFOV +0x64944, lastFOV +0x64914.
    public int TweenStartTime;
    public float TweenDuration, TweenStartFov, LastFov;
    public int LastAltScopeFracUpdateTime;   // +0x84444
    public float AltScopeFrac;               // +0x84440
    /// <summary>playerEntity.bPositionToADS and fLastWeaponPosFrac (G5a: CalculateWeaponPostion_PositionToADS).</summary>
    public bool PositionToAds;
    public float LastWeaponPosFrac;
    /// <summary>cg.lastStandSwayAngles / lastStandSwayAVel / lastStandSwayTarget (+0x64a88 / +0x64a94 / +0x64aa0).</summary>
    public Vector3 LastStandSwayAngles, LastStandSwayAVel, LastStandSwayTarget;
    /// <summary>The CRT rand() of the client (CG_LastStandSway's random(), t6mp 005efb70 / t6zm 00573fd0).</summary>
    public Func<int> Rand = T6.Content.Hks.HksCrt.rand;
    /// <summary>cg.predictedPlayerState: the render frame's player state.</summary>
    public T6PlayerState Predicted = new();
    /// <summary>cg.oldTransPlayerState, saved by CG_SavePlayerState.</summary>
    public readonly T6TransPlayerState OldTrans = new();
}

/// <summary>
/// The retail first-person view: CG_CalcViewValues (t6mp 0x007d6970; server 0x004a9dc0) on the normal player path,
/// with CG_OffsetFirstPersonView (t6mp 0x007d5ee0; server 0x004a8d40), CG_SmoothCameraZ (t6mp 0x007d5840), the
/// step-smoothing tail of CG_PredictPlayerState_Internal (server 0x004703c0), CG_InterpolatePlayerState (t6mp
/// 0x007b93d0), CG_CalcFov (t6mp 0x00646bd0 / 0x00797690) with CG_GetViewFov (t6mp 0x00477520) and
/// CG_GetWeaponViewFov (t6mp 0x00797220), CG_CheckPlayerstateEvents (server 0x0046cd00) and the landing half of
/// CG_EntityEvent (t6mp 0x004ef450). Numerics follow t6mp: where the client keeps a value on the x87 stack
/// (53-bit precision control) it is a double here and is rounded to float at the retail store.
/// </summary>
internal static class T6View
{
    const float Deg2Rad = 0.0174532924f;      // 0x3c8efa35
    const float OneOver255 = 0.00392156886f;  // 0x3b808081
    const float PiF = 3.14159274f;            // 0x40490fdb
    const float TwoPiF = 6.28318548f;         // 0x40c90fdb
    const float HalfPiF = 1.57079637f;        // 0x3fc90fdb

    /// <summary>BG_GetBobCycle (t6mp 0x005bdf40): ((float)(bobCycle &amp; 0xff) / 255 * pi * 2 + 2pi on x87.</summary>
    internal static double BgGetBobCycle(T6PlayerState ps) =>
        (double)(ps.BobCycle & 0xff) * (double)OneOver255 * (double)PiF * 2.0 + (double)TwoPiF;

    /// <summary>BG_GetSpeed (t6mp 0x004ec530): on a ladder vz (0 within 500 ms of jumpTime), else the x87
    /// sqrt(vx*vx + vy*vy).</summary>
    internal static double BgGetSpeed(T6PlayerState ps, int time)
    {
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
            return time - ps.JumpTime < 500 ? 0.0 : ps.Velocity.Z;
        double vy = ps.Velocity.Y, vx = ps.Velocity.X;
        return Math.Sqrt(vx * vx + vy * vy);
    }

    // The amplitude selection shared by both bob factors (t6mp 0x004237c0 / 0x005e5d40): swimming ignores speed.
    static float BobAmplitude(T6PlayerState ps, float speed, T6ViewDvars d, bool vertical)
    {
        static float C(Vector2 v, bool vertical) => vertical ? v.Y : v.X;
        if (ps.Waterlevel >= 4)
            return C(d.BgViewBobAmplitudeSwimming, vertical);
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            return C(d.BgViewBobAmplitudeDtp, vertical) * speed;
        if (ps.ViewHeightTarget == 0xb)
            return C(d.BgViewBobAmplitudeProne, vertical) * speed;
        float frac = ps.FWeaponPosFrac;
        if (ps.ViewHeightTarget == 0x28)
            return ((1.0f - frac) * C(d.BgViewBobAmplitudeDucked, vertical) + C(d.BgViewBobAmplitudeDuckedAds, vertical) * frac) * speed;
        if ((ps.PmFlags & T6PmFlags.Sprint) != 0)
            return C(d.BgViewBobAmplitudeSprinting, vertical) * speed;
        return ((1.0f - frac) * C(d.BgViewBobAmplitudeStanding, vertical) + C(d.BgViewBobAmplitudeStandingAds, vertical) * frac) * speed;
    }

    // fst of Dvar_GetFloat(bg_bobMax); fcompi: amplitude > max stores the max.
    static float ClampBob(float amplitude, T6ViewDvars d) => amplitude > d.BgBobMax ? d.BgBobMax : amplitude;

    /// <summary>BG_CalculateViewMovement_VerticalBobFactor (t6mp 0x004237c0): (sin(4c + pi/2) * 0.2 + sin(2c)) *
    /// 0.75 * amplitude, all on the x87 stack; returned in ST0.</summary>
    internal static double VerticalBobFactor(T6PlayerState ps, float cycle, float speed, T6ViewDvars d)
    {
        float amplitude = ClampBob(BobAmplitude(ps, speed, d, vertical: true), d);
        double c = cycle;
        double a = Math.Sin(4.0 * c + (double)HalfPiF) * (double)0.2f;
        double b = Math.Sin(c + c);
        return (a + b) * (double)0.75f * (double)amplitude;
    }

    /// <summary>BG_CalculateViewMovement_HorizontalBobFactor (t6mp 0x005e5d40): sin(c) * amplitude on x87.</summary>
    internal static double HorizontalBobFactor(T6PlayerState ps, float cycle, float speed, T6ViewDvars d)
    {
        float amplitude = ClampBob(BobAmplitude(ps, speed, d, vertical: false), d);
        return Math.Sin((double)cycle) * (double)amplitude;
    }

    // fsincos of a float argument, each result stored as a float.
    internal static void SinCos(float radians, out float sin, out float cos)
    {
        sin = (float)Math.Sin((double)radians);
        cos = (float)Math.Cos((double)radians);
    }

    /// <summary>AngleVectors (t6mp 0x0056bdc0).</summary>
    internal static void AngleVectors(Vector3 angles, out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        SinCos(angles.Y * Deg2Rad, out float sy, out float cy);
        SinCos(angles.X * Deg2Rad, out float sp, out float cp);
        forward = new(cp * cy, cp * sy, -sp);
        SinCos(angles.Z * Deg2Rad, out float sr, out float cr);
        float srsp = sr * sp;
        right = new(cr * sy - srsp * cy, cr * -1.0f * cy - srsp * sy, sr * -1.0f * cp);
        float crsp = cr * sp;
        up = new(crsp * cy + sr * sy, crsp * sy - sr * cy, cr * cp);
    }

    /// <summary>AddLeanToPosition (t6mp 0x0062d670; CG_OffsetFirstPersonView passes roll 16 and distance 20).</summary>
    internal static void AddLeanToPosition(ref Vector3 position, float viewYaw, float leanFrac, float viewRoll, float leanDist)
    {
        if (leanFrac == 0.0f)
            return;
        float f = (2.0f - MathF.Abs(leanFrac)) * leanFrac;
        AngleVectors(new Vector3(0.0f, viewYaw, f * viewRoll), out _, out Vector3 right, out _);
        float d = f * leanDist;
        position = new(right.X * d + position.X, right.Y * d + position.Y, right.Z * d + position.Z);
    }

    /// <summary>
    /// BG_CalculateViewMovement (t6mp 0x00661480): the damage kick, idle, bob and ADS-bob view angles. The idle,
    /// bob and ADS-bob terms act only for a weapon with an overlay reticle or while aiming down the sights.
    /// </summary>
    internal static Vector3 CalculateViewMovement(T6CgView cg, T6PlayerState ps, int damageTime, int time, T6ViewDvars d)
    {
        Vector3 angles = Vector3.Zero;
        DamageKick(cg, ps, damageTime, time, ref angles);
        uint viewWeapon = T6ViewWeaponDef.Source is { } defs ? T6BgWeaponsPs.GetViewmodelWeapon(defs, ps) : ps.WeaponData;
        var weapon = T6ViewWeaponDef.For(viewWeapon);
        CalculateScopedIdleAngles(cg, ps, weapon, d, ref angles);
        CalculateScopedBobAngles(ps, cg.Xyspeed, weapon, T6ViewWeaponDef.For(ps.WeaponData), d, ref angles);
        // BG_CalculateViewMovement_AdsBob (t6mp 0x00958c50): fWeaponPosFrac > 0, no turret, fAdsViewBobMult > 0.
        CalculateAdsViewBob(ps, cg.Xyspeed, T6ViewWeaponDef.For(viewWeapon).AdsViewBobMult, d, ref angles);
        return angles;
    }

    // Client 009587a0 / server 0087bc00: only scoped ADS feeds idle sway into the camera.
    internal static void CalculateScopedIdleAngles(T6CgView cg, T6PlayerState ps, T6ViewWeaponDef weapon,
        T6ViewDvars d, ref Vector3 angles)
    {
        if (ps.FWeaponPosFrac == 0 || weapon.OverlayReticle == 0) return;
        float amount = weapon.AimDownSight
            ? (float)(((double)weapon.AdsIdleAmount - weapon.HipIdleAmount) * ps.FWeaponPosFrac + weapon.HipIdleAmount)
            : weapon.HipIdleAmount != 0 ? weapon.HipIdleAmount : 80;
        float target = (ps.EFlags & 8) != 0 && (ps.PmFlags & T6PmFlags.Dive) == 0 ? weapon.IdleProneFactor
            : (ps.EFlags & 4) != 0 ? weapon.IdleCrouchFactor : 1;
        float last = cg.FLastIdleFactor;
        if (target != last)
        {
            float step = cg.Frametime * 0.001f;
            step *= 0.5f;
            last = target > last ? last + step : last - step;
            if (target > cg.FLastIdleFactor ? last > target : target > last) last = target;
        }
        // CG_OffsetFirstPersonView owns the viewState history; the client does not write its local copy back.
        float scale = last * amount;
        scale *= ps.FWeaponPosFrac;
        scale *= ps.HoldBreathScale;
        if (d.BgAqs && d.BgAqsStyle == 1) scale = ps.QuickScopeScale * scale;
        float yawSine = MathF.Sin(ps.WeaponIdleTime * 0.0007f);
        float yaw = yawSine * scale; yaw *= 0.01f; angles.Y = yaw + angles.Y;
        if (d.BgAqs && d.BgAqsStyle == 2)
        {
            float correction = ps.QuickScopeScale - 1; correction *= weapon.AntiQuickScopeSwayFactor;
            correction *= yawSine; correction *= 0.01f; angles.Y -= correction;
        }
        float pitch = MathF.Sin(ps.WeaponIdleTime * 0.001f) * scale;
        pitch *= 0.01f; angles.X = pitch + angles.X;
        if (d.BgAqs && d.BgAqsStyle == 2)
        {
            float correction = ps.QuickScopeScale - 1; correction *= weapon.AntiQuickScopeSwayFactor;
            correction *= 0.01f; angles.X = correction + angles.X;
        }
    }

    static float WeaponBobAmplitude(T6PlayerState ps, float speed, T6ViewWeaponDef weapon, T6ViewDvars d, bool vertical)
    {
        static float C(Vector2 vector, bool y) => y ? vector.Y : vector.X;
        float amplitude;
        if (ps.Waterlevel >= 4) amplitude = C(d.BgWeaponBobAmplitudeSwimming, vertical);
        else if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            amplitude = C(d.BgWeaponBobAmplitudeDtp, vertical) * speed * C(weapon.DtpBob, vertical);
        else if (ps.ViewHeightTarget == 11) amplitude = C(d.BgWeaponBobAmplitudeProne, vertical) * speed;
        else if (ps.ViewHeightTarget == 40) amplitude = (1 - ps.FWeaponPosFrac) * speed * C(d.BgWeaponBobAmplitudeDucked, vertical);
        else if ((ps.PmFlags & T6PmFlags.Sprint) != 0)
            amplitude = C(d.BgWeaponBobAmplitudeSprinting, vertical) * speed * C(weapon.SprintBob, vertical);
        else amplitude = (1 - ps.FWeaponPosFrac) * speed * C(d.BgWeaponBobAmplitudeStanding, vertical);
        return amplitude > d.BgWeaponBobMax ? d.BgWeaponBobMax : amplitude;
    }

    internal static double WeaponVerticalBobFactor(T6PlayerState ps, float cycle, float speed, T6ViewWeaponDef weapon, T6ViewDvars d)
    {
        double c = cycle;
        return (Math.Sin(c * 4 + (double)HalfPiF) * (double)0.2f + Math.Sin(c * 2)) * (double)0.75f * WeaponBobAmplitude(ps, speed, weapon, d, true);
    }
    internal static double WeaponHorizontalBobFactor(T6PlayerState ps, float cycle, float speed, T6ViewWeaponDef weapon, T6ViewDvars d) =>
        Math.Sin((double)cycle) * WeaponBobAmplitude(ps, speed, weapon, d, false);

    // Client 00958a30 / server 0087be70. The weapon bob leaves return on x87; preserve their unrounded sign test.
    internal static void CalculateScopedBobAngles(T6PlayerState ps, float speed, T6ViewWeaponDef weapon,
        T6ViewWeaponDef bobWeapon, T6ViewDvars d, ref Vector3 angles)
    {
        if (weapon.OverlayReticle == 0) return;
        float cycle = (float)BgGetBobCycle(ps);
        cycle = (float)((double)d.BgWeaponBobLag * PiF + cycle + TwoPiF);
        float scaledSpeed = speed * (weapon.LaserSight ? d.BgWeaponBobAmplitudeBaseLaser : 0.16f);
        float vertical = (float)-WeaponVerticalBobFactor(ps, cycle, scaledSpeed, bobWeapon, d);
        float horizontal = (float)-WeaponHorizontalBobFactor(ps, cycle, scaledSpeed, bobWeapon, d);
        float rollCycle = cycle - 0.471238941f;
        float rollSpeed = (weapon.LaserSight ? d.BgWeaponBobAmplitudeRollLaser : d.BgWeaponBobAmplitudeRoll) * scaledSpeed;
        double rollBob = WeaponHorizontalBobFactor(ps, rollCycle, rollSpeed, bobWeapon, d);
        float roll = -rollBob >= 0 ? (float)rollBob : 0;
        float frac = ps.FWeaponPosFrac;
        if (frac != 0)
        {
            float factor = 1 - (1 - weapon.AdsBobFactor) * frac;
            vertical *= factor; horizontal *= factor; roll *= factor;
        }
        angles.X += vertical * frac; angles.Y += horizontal * frac; angles.Z += roll * frac;
    }

    // BG_CalculateViewMovement_AdsBob: client 00958c50 / recovered server 0087c140.
    // The client recomputes the cycle with separately rounded SSE multiplies;
    // bob factors and subtraction remain on x87 until the final angle store.
    internal static void CalculateAdsViewBob(T6PlayerState ps, float speed, float multiplier,
        T6ViewDvars d, ref Vector3 angles)
    {
        if (!(ps.FWeaponPosFrac > 0f) || (ps.EFlags & 0x300) != 0 || !(multiplier > 0f))
            return;
        float scale = multiplier * ps.FWeaponPosFrac;
        float cycle = (ps.BobCycle & 0xff) * OneOver255;
        cycle *= PiF;
        cycle *= 2f;
        cycle += TwoPiF;
        double vertical = VerticalBobFactor(ps, cycle, speed, d);
        double horizontal = HorizontalBobFactor(ps, cycle, speed, d);
        angles.X = (float)((double)angles.X - vertical * (double)scale);
        angles.Y = (float)((double)angles.Y - horizontal * (double)scale);
    }

    /// <summary>BG_CalculateViewMovement_DamageKick (t6mp 0x009586a0).</summary>
    static void DamageKick(T6CgView cg, T6PlayerState ps, int damageTime, int time, ref Vector3 angles)
    {
        if (damageTime == 0)
            return;
        float frac = ps.FWeaponPosFrac;
        float scale = 1.0f - frac * 0.5f;
        if (frac != 0.0f && T6ViewWeaponDef.OverlayReticleOf(ps.WeaponData) != 0)
            scale = (frac * 0.5f + 1.0f) * scale;
        float t = (float)(time - damageTime);
        double kick;
        if (100.0f > t)
            kick = DiminishingReturns(t * 0.01f);
        else
        {
            float fade = 1.0f - (t - 100.0f) * 0.0025f;
            if (!(fade > 0.0f))
                return;
            kick = 1.0 - DiminishingReturns(1.0f - fade);
        }
        double k = kick * (double)scale;
        angles.X = (float)((double)cg.VDmgPitch * k + (double)angles.X);
        angles.Z = (float)(k * (double)cg.VDmgRoll + (double)angles.Z);
    }

    /// <summary>t6mp 0x00578be0: x * (2 - |x|) on the x87 stack.</summary>
    static double DiminishingReturns(float x) => (double)x * (2.0 - Math.Abs((double)x));

    /// <summary>CG_OffsetFirstPersonView (t6mp 0x007d5ee0).</summary>
    internal static void OffsetFirstPersonView(T6CgView cg, int nextSnapPmType, T6ViewDvars d)
    {
        T6PlayerState ps = cg.Predicted;
        if (nextSnapPmType == 6 || (ps.EFlags & 0x300) != 0)
            return;
        // Actual client 007d5f17/007d5f31: viewState_t uses historical PS time;
        // cg time, frame duration, landing and stair-step clocks remain current.
        int damageTime = cg.DamageTime == 0 ? 0 : unchecked(cg.DamageTime - ps.DeltaTime);
        Vector3 kick = CalculateViewMovement(cg, ps, damageTime, unchecked(cg.Time - ps.DeltaTime), d);
        cg.RefdefViewAngles = new(kick.X + cg.RefdefViewAngles.X, cg.RefdefViewAngles.Y + kick.Y,
            cg.RefdefViewAngles.Z + kick.Z);
        Vector3 org = cg.Vieworg;
        org.Z = ps.VehicleStateEntity == 0x3ff ? ps.ViewHeightCurrent + org.Z : org.Z + 20.0f;
        org.Z = (float)(VerticalBobFactor(ps, cg.FBobCycle, cg.Xyspeed, d) + (double)org.Z);
        float h = (float)HorizontalBobFactor(ps, cg.FBobCycle, cg.Xyspeed, d);
        AngleVectors(cg.RefdefViewAngles, out _, out Vector3 right, out _);
        org = new((float)((double)right.X * h + org.X), (float)((double)right.Y * h + org.Y),
            (float)((double)h * right.Z + org.Z));
        // The landing dip: 150 ms down (1/150), then 300 ms back (1/300).
        float land = (float)(cg.Time - cg.LandTime);
        if (land > 0.0f)
        {
            if (150.0f > land)
                org.Z = land * 0.00666666683f * cg.LandChange + org.Z;
            else if (450.0f > land)
                org.Z = (1.0f - (land - 150.0f) * 0.00333333341f) * cg.LandChange + org.Z;
        }
        AddLeanToPosition(ref org, cg.RefdefViewAngles.Y, ps.Leanf, 16.0f, 20.0f);
        float floor = ps.Origin.Z + 8.0f;
        if (floor > org.Z)
            org.Z = floor;
        cg.Vieworg = org;
    }

    /// <summary>CG_SmoothCameraZ (t6mp 0x007d5840): the stair step smoothing.</summary>
    internal static void SmoothCameraZ(T6CgView cg, T6ViewDvars d)
    {
        if (cg.StepViewChange == 0.0f)
            return;
        int elapsed = cg.Time - cg.StepViewStart;
        if (elapsed < 0)
            return;
        int duration = T6PmoveMath.Ftol((double)d.CgViewZSmoothingTime * (double)1000.0f);
        float frac = elapsed >= duration ? 1.0f : (float)elapsed / (float)duration;
        cg.Vieworg.Z -= (1.0f - frac) * cg.StepViewChange;
    }

    /// <summary>
    /// The step-smoothing tail of CG_PredictPlayerState_Internal (server 0x004709e3..0x00470b60), run after a
    /// prediction's Pmove with cg_pmove.viewChange / viewChangeTime (reset to 0 / cg.stepViewStart before it).
    /// </summary>
    internal static void PredictStepSmoothing(T6CgView cg, float viewChange, int viewChangeTime, int nextSnapPmType,
        T6ViewDvars d)
    {
        float smoothTime = d.CgViewZSmoothingTime;
        if (viewChange == 0.0f || viewChangeTime == cg.StepViewStart || cg.PlayerTeleported || nextSnapPmType != 0)
        {
            if ((float)(cg.Time - cg.StepViewStart) > smoothTime * 1000.0f)
                cg.StepViewChange = 0.0f;
            return;
        }
        if (Math.Abs((double)viewChange) < (double)d.CgViewZSmoothingMin)
        {
            if ((float)(cg.Time - cg.StepViewStart) > smoothTime * 1000.0f)
                cg.StepViewChange = 0.0f;
            return;
        }
        float remaining = 0.0f;
        float window = smoothTime * 1000.0f;
        if (window > (float)(cg.Time - cg.StepViewStart))
        {
            int since = viewChangeTime - cg.StepViewStart;
            int duration = T6PmoveMath.Cvttss2si(window);
            if (since >= 0 && since < duration)
                remaining = (1.0f - (float)since / (float)duration) * cg.StepViewChange;
        }
        float max = d.CgViewZSmoothingMax;
        float change = remaining + viewChange;
        float over;
        if (change > 0.0f)
            over = change - max;
        else
        {
            max = -max;
            over = max - change;
        }
        if (over >= 0.0f)
            change = max;
        cg.StepViewChange = change;
        cg.StepViewStart = viewChangeTime;
    }

    /// <summary>
    /// CG_CheckPlayerstateEvents (server 0x0046cd00), predictable half: every event the player state added since
    /// <paramref name="ops"/> reaches CG_EntityEvent (only the landing events have a view effect).
    /// </summary>
    internal static void CheckPlayerstateEvents(T6CgView cg, T6PlayerState ps, T6TransPlayerState ops)
    {
        int oldSequence = ops.PredictableEventSequence;
        int sequence = ps.PredictableEventSequence;
        if (sequence + 0x40 < oldSequence)
            oldSequence -= 0x100;
        for (int i = sequence - 4; i < sequence; ++i)
        {
            int slot = i & 3;
            if (i < oldSequence)
            {
                if (!(oldSequence - 4 < i) || ps.PredictableEvents[slot] == ops.PredictableEvents[slot])
                    continue;
            }
            EntityEventLanding(cg, ps.PredictableEvents[slot], ps.PredictableEventParms[slot]);
        }
    }

    /// <summary>
    /// CG_EntityEvent's landing cases for the local player (t6mp 0x004ef5a9..0x004ef6e3): EV_LANDING_FIRST
    /// (0x89 + surface) dips by the event parm; EV_LANDING_PAIN (0xa9 + surface) converts the damage parm back to a
    /// fall height between bg_fallDamageMinHeight 128 and MaxHeight 300 (t6mp 0x004fcc70 / 0x00423330) and dips by
    /// PM_CrashLand's land parm of that height. CG_DoLandEvent (t6mp 0x004044f0: sounds and effects) is not ported.
    /// </summary>
    internal static void EntityEventLanding(T6CgView cg, int eventType, int eventParm)
    {
        if (eventType is 0x18 or 0x19)
        {
            // EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON (cg_event.cpp 542-558): zero recoilAngles and recoilSpeed.
            cg.WeaponRecoilAngles = Vector3.Zero;
            cg.WeaponRecoilSpeed = Vector3.Zero;
            return;
        }
        if (eventType == 0xd2)
        {
            // EV_START_CAMERA_TWEEN (cg_event.cpp 1515-1521 -> CG_StartCameraTween, cg_camera.cpp 2431-2461).
            float tweenTime = (float)(uint)eventParm * 0.001f;
            if (cg.TweenDuration - (float)(cg.Time - cg.TweenStartTime) * 0.001f <= tweenTime)
            {
                cg.TweenDuration = tweenTime;
                cg.TweenStartTime = cg.Time;
                cg.TweenStartFov = cg.LastFov < 4.0f ? 4.0f : cg.LastFov;
            }
            return;
        }
        if ((uint)(eventType - 0x89) <= 0x1f)
        {
            cg.LandChange = -(float)eventParm;
            cg.LandTime = cg.Time;
            return;
        }
        if ((uint)(eventType - 0xa9) > 0x1f)
            return;
        float span = (float)((double)300.0f - (double)128.0f);
        float scaled = (float)((double)span * ((double)eventParm * (double)0.01f));
        float height = (float)((double)128.0f + (double)scaled);
        if (!(12.0f < height))
            return;
        int change = T6PmoveMath.Cvttss2si(((height - 12.0f) * 0.0384615399f + 1.0f) * 4.0f);
        if (change > 0x18)
            change = 0x18;
        else if (change <= 0)
            return;
        cg.LandChange = -(float)change;
        cg.LandTime = cg.Time;
    }

    /// <summary>
    /// CG_InterpolatePlayerState(localClientNum, 1) (t6mp 0x007b93d0): the render frame's player state between two
    /// simulated states. The copy is <paramref name="next"/>; with a newer next state, bobCycle, aimSpreadScale,
    /// origin, velocity, viewHeightCurrent (only while its lerp runs), leanf and fWeaponPosFrac are interpolated by
    /// cg.frameInterpolation. The view angles stay the next state's: argument 1 re-applies the latest command's
    /// angles, which the host's newest simulated state already carries.
    /// </summary>
    internal static void InterpolatePlayerState(T6CgView cg, T6PlayerState prev, T6PlayerState next)
    {
        T6PlayerState ps = next.Clone();
        cg.Predicted = ps;
        if (!(prev.CommandTime < next.CommandTime))
            return;
        float f = cg.FrameInterpolation;
        int nextBob = next.BobCycle;
        if (nextBob < prev.BobCycle)
            nextBob += 0x100;
        ps.BobCycle = T6PmoveMath.Cvttss2si((float)(nextBob - prev.BobCycle) * f) + prev.BobCycle;
        ps.AimSpreadScale = (next.AimSpreadScale - prev.AimSpreadScale) * f + prev.AimSpreadScale;
        ps.Origin = new((next.Origin.X - prev.Origin.X) * f + prev.Origin.X,
            (next.Origin.Y - prev.Origin.Y) * f + prev.Origin.Y, (next.Origin.Z - prev.Origin.Z) * f + prev.Origin.Z);
        ps.Velocity = new((next.Velocity.X - prev.Velocity.X) * f + prev.Velocity.X,
            (next.Velocity.Y - prev.Velocity.Y) * f + prev.Velocity.Y,
            (next.Velocity.Z - prev.Velocity.Z) * f + prev.Velocity.Z);
        if (next.ViewHeightLerpTime != 0)
            ps.ViewHeightCurrent = (next.ViewHeightCurrent - prev.ViewHeightCurrent) * f + prev.ViewHeightCurrent;
        ps.Leanf = (next.Leanf - prev.Leanf) * f + prev.Leanf;
        if (((next.EFlags ^ prev.EFlags) & 0x4000) == 0)
            ps.FWeaponPosFrac = (next.FWeaponPosFrac - prev.FWeaponPosFrac) * f + prev.FWeaponPosFrac;
    }

    /// <summary>CG_ProcessSnapshots' frameInterpolation (server 0x0049ca9e): (cg.time - snap) / (next - snap), 0 when
    /// the snapshots share a time or cg.time is before the older one.</summary>
    internal static float FrameInterpolation(int time, int prevTime, int nextTime)
    {
        int delta = nextTime - prevTime;
        if (delta == 0)
            return 0.0f;
        float f = (float)(time - prevTime) / (float)delta;
        return f < 0.0f ? 0.0f : f;
    }

    /// <summary>
    /// CG_GetWeaponViewFov (t6mp 0x00797220) for the viewmodel weapon. Weapon 0 (defaultweapon_mp, aimDownSight 1,
    /// inventoryType 0) hip-fired returns the view fov; any ADS fraction, deploy state or other weapon is a loud trap.
    /// </summary>
    internal static float GetWeaponViewFov(T6CgView cg, T6PlayerState ps, uint weapon, float viewFov, bool forWeapon = false,
        bool weaponBasedVariableZoom = true)
    {
        if (T6ViewWeaponDef.Source is { } defs) // G5a: the real weapon definitions
            return T6ViewWeaponFov.Get(defs, cg, ps, weapon, viewFov, forWeapon, weaponBasedVariableZoom);
        if ((ps.OtherFlags & 2) == 0 && weapon != 0 && (weapon & 0xff) != 0 && ps.Weaponstate == 0x2c)
            throw new NotSupportedException("CG_GetWeaponViewFov: the deploy fov is not ported (G5)");
        T6ViewWeaponDef def = T6ViewWeaponDef.For(weapon);
        if (!def.AimDownSight)
            return viewFov;
        if (def.InventoryType == 3)
            throw new NotSupportedException("CG_GetWeaponViewFov: alt-mode scopes are not ported (G5)");
        // The alt-scope fraction only moves while it is nonzero or for an alt-mode weapon; the update time is kept.
        if (cg.AltScopeFrac > 0.0f)
            throw new NotSupportedException("CG_GetWeaponViewFov: the alt-scope transition is not ported (G5)");
        cg.LastAltScopeFracUpdateTime = cg.Time;
        if (ps.FWeaponPosFrac != 0.0f)
            throw new NotSupportedException("CG_GetWeaponViewFov: the ADS zoom fov is not ported (G5)");
        return viewFov;
    }

    /// <summary>CG_GetViewFov (t6mp 0x00477520) on the player path: cg_fov through the weapon hook, scaled by
    /// cg_fovScale on x87, never below cg_fovMin.</summary>
    internal static float GetViewFov(T6CgView cg, T6PlayerState ps, T6ViewDvars d, bool forWeapon)
    {
        if ((ps.LinkFlags & 4) != 0)
            throw new NotSupportedException("CG_GetViewFov: remote-eyes linking is not ported");
        if ((ps.EFlags & 0x4000) != 0)
            throw new NotSupportedException("CG_GetViewFov: vehicle fovs are not ported");
        uint weapon = ps.WeaponData;
        if ((ps.EFlags & 0x300) != 0)
        {
            // t6mp 005b429e: the turret's weapon (Client/T6ClientTurretView.cs).
            if (cg.TurretView is null || T6ViewWeaponDef.Source is null)
                throw new NotSupportedException("CG_GetViewFov: the turret fov needs the cgame entities and the weapon definitions (CG_GetPlayerTurretWeapon 004db970)");
            weapon = cg.TurretView.ViewWeapon(weapon);
        }
        float viewFov = GetWeaponViewFov(cg, ps, weapon, d.CgFov, forWeapon, d.CgUseWeaponBasedVariableZoom); // G5a
        // t6mp 0047768d..004776bc: CG_GetTurretViewFov replaces it on a turret that is not remote-controlled.
        if ((ps.EFlags & 0x300) != 0 && (ps.EFlags2 & 0x10000000) == 0)
            viewFov = cg.TurretView!.GetTurretViewFov(T6ViewWeaponDef.Source!, cg, ps);
        float minimum = d.CgFovMin;
        double scaled = (double)d.CgFovScale * (double)viewFov;
        return (double)minimum - scaled < 0.0 ? (float)scaled : minimum;
    }

    /// <summary>The camera tween of CG_CalcFov's helper (t6mp 0x00797690) and its tan-half-fov pair.</summary>
    internal static float TweenFov(T6CgView cg, float fov, float viewAspect, out float tanX, out float tanY)
    {
        if (cg.TweenStartTime > cg.Time)
            cg.TweenStartTime = 0;
        float elapsed = (float)(cg.Time - cg.TweenStartTime) * 0.00100000005f;
        if (cg.TweenDuration > elapsed)
            fov = (fov - cg.TweenStartFov) * (elapsed / cg.TweenDuration) + cg.TweenStartFov;
        cg.LastFov = fov;
        float tan = MathF.Tan(fov * Deg2Rad * 0.5f);
        if (1.0f > viewAspect && viewAspect > 0.0f)
        {
            tanX = tan;
            tanY = tan / viewAspect;
        }
        else
        {
            tanY = tan * 0.75f;
            tanX = tanY * viewAspect;
        }
        return fov;
    }

    /// <summary>
    /// CG_CalcFov(localClientNum, fov) (t6mp 0x00646bd0): the weapon and the scene tan-half-fovs, fov_x and
    /// zoomSensitivity. A fov at or below zero (-1 from CG_CalcViewValues) is CG_GetViewFov's; the killcam entity
    /// cameras pass their own. r_dualPlay is not a PC feature (its halving is never taken).
    /// </summary>
    internal static void CalcFov(T6CgView cg, T6PlayerState ps, T6ViewDvars d, float viewAspect, float requestedFov = -1.0f)
    {
        TweenFov(cg, requestedFov <= 0.0f ? GetViewFov(cg, ps, d, true) : requestedFov, viewAspect,
            out cg.WeaponTanHalfFovX, out cg.WeaponTanHalfFovY);
        float fov = TweenFov(cg, requestedFov <= 0.0f ? GetViewFov(cg, ps, d, false) : requestedFov, viewAspect,
            out cg.TanHalfFovX, out cg.TanHalfFovY);
        cg.FovX = fov;
        // t6mp 0x00646d16..0x00646d39: fptan of cg_fov * pi/180 * 0.5 on x87, then fdivr of the scene tanHalfFovY.
        // (The server build divides the untransformed tan instead.)
        cg.ZoomSensitivity = (float)((double)cg.TanHalfFovY / Math.Tan((double)d.CgFov * (double)Deg2Rad * 0.5));
    }

    /// <summary>(a - b) as an angle in [-180, 180): ((a - b) / 360 - floorf((a - b) / 360 + 0.5)) * 360, in single precision
    /// (CG_LastStandSway's inlined AngleDelta; the floorf is the 2^23 add / subtract and the round-down correction).</summary>
    static float SwayAngleDelta(float a, float b)
    {
        float v = (a - b) * 0.00277777785f;                                                    // 0xbcc8c0 / 0xc673e8 (1/360)
        return (v - MathF.Floor(v + 0.5f)) * 360.0f;                                           // 0xbe308c 0.5, 0xbdca64 360
    }

    /// <summary>
    /// CG_LastStandSway (t6mp 0x007d5bc0, t6zm 0x007d5450; recovered 004a8a70). In last stand (pm_type 7 or 8), unless
    /// cl_paused or the demo time is stopped (no demo playback here): each sway angle steps by its angular velocity, and when
    /// that did not bring the angles nearer the target (the summed squared deltas after are not below those before) a new
    /// pitch / yaw target in [-1, 0) comes from random() - 1 (rand() / 32768 on x87); then each velocity accelerates toward
    /// the target by sign(delta) * 0.05 * frametime * 0.001 when the delta exceeds 0.001. Outside last stand the sway state
    /// clears. predictedPlayerState.viewangles then gains the sway angles.
    /// </summary>
    internal static void LastStandSway(T6CgView cg, T6ViewDvars d)
    {
        T6PlayerState ps = cg.Predicted;
        if ((ps.PmType == 7 || ps.PmType == 8) && d.ClPaused == 0)
        {
            Span<float> angles = [cg.LastStandSwayAngles.X, cg.LastStandSwayAngles.Y, cg.LastStandSwayAngles.Z];
            Span<float> avel = [cg.LastStandSwayAVel.X, cg.LastStandSwayAVel.Y, cg.LastStandSwayAVel.Z];
            Span<float> target = [cg.LastStandSwayTarget.X, cg.LastStandSwayTarget.Y, cg.LastStandSwayTarget.Z];
            float before = 0.0f, after = 0.0f;
            for (int i = 0; i < 3; ++i)
            {
                float delta = SwayAngleDelta(angles[i], target[i]);                             // 007d54c3..007d5523
                before = delta * delta + before;
                angles[i] = avel[i] + angles[i];                                                // 007d554b..007d5554
                delta = SwayAngleDelta(angles[i], target[i]);
                after = delta * delta + after;
            }
            if (after >= before)                                                                // 007d55c6 comiss, jb: not when after < before or unordered
            {
                target[0] = (float)((double)cg.Rand() * 3.0517578125e-05 - 1.0);              // 007d55cd 00573fd0, fsub 1.0
                target[1] = (float)((double)cg.Rand() * 3.0517578125e-05 - 1.0);              // 007d55de
            }
            for (int i = 0; i < 3; ++i)
            {
                float delta = SwayAngleDelta(target[i], angles[i]);                             // 007d5612..007d5673
                float magnitude = MathF.Abs(delta);
                if (magnitude > 0.001f)
                    avel[i] = delta / magnitude * 0.05f * (float)cg.Frametime * 0.001f + avel[i];   // 007d5692..007d56b5
            }
            cg.LastStandSwayAngles = new(angles[0], angles[1], angles[2]);
            cg.LastStandSwayAVel = new(avel[0], avel[1], avel[2]);
            cg.LastStandSwayTarget = new(target[0], target[1], target[2]);
        }
        else
            cg.LastStandSwayAngles = cg.LastStandSwayAVel = cg.LastStandSwayTarget = Vector3.Zero;   // 007d56c5..007d5711
        ps.ViewanglesPitch = cg.LastStandSwayAngles.X + ps.ViewanglesPitch;                    // 007d5719..007d5759
        ps.ViewanglesYaw = cg.LastStandSwayAngles.Y + ps.ViewanglesYaw;
        ps.ViewanglesRoll = cg.LastStandSwayAngles.Z + ps.ViewanglesRoll;
    }

    /// <summary>
    /// CG_CalcViewValues (t6mp 0x007d6970) on the normal first-person player path: the camera starts at
    /// ps.origin with ps.viewangles, then the step smoothing, the prediction error decay, CG_OffsetFirstPersonView
    /// and CG_CalcFov; adsZScale last. Camera modes other than the player's (vehicles, turrets, missiles, killcam,
    /// intermission, extra cams, third person) and the unported shake / view-animation / shellshock / last-stand
    /// callees are loud traps when their state is set.
    /// </summary>
    internal static void CalcViewValues(T6CgView cg, int nextSnapPmType, T6ViewDvars d, float viewAspect,
        Action? killcamEntityCamera = null, Action? applyVisionSetToRefdef = null)
    {
        cg.Dof = default;
        T6PlayerState ps = cg.Predicted;
        CalcFov(cg, ps, d, viewAspect);
        // CG_VisionSetApplyToRefdef(localClientNum, false) (t6mp 00446240), the first of CG_CalcViewValues' two calls
        // (recovered 004a9dc0: right after the first CG_CalcFov, before the intermission return).
        applyVisionSetToRefdef?.Invoke();
        if (ps.PmType == 6)
        {
            // PM_INTERMISSION (recovered 004a9f6f): the camera is the playerState itself, with no bob, smoothing, prediction
            // error or first-person offset: refdef.vieworg = ps.origin, refdefViewAngles = ps.viewangles, AnglesToAxis.
            cg.Vieworg = ps.Origin;
            cg.RefdefViewAngles = new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll);
            Span<float> intermissionAxis = stackalloc float[9];
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(
                [cg.RefdefViewAngles.X, cg.RefdefViewAngles.Y, cg.RefdefViewAngles.Z], intermissionAxis);
            cg.RefdefAxis0 = new(intermissionAxis[0], intermissionAxis[1], intermissionAxis[2]);
            cg.RefdefAxis1 = new(intermissionAxis[3], intermissionAxis[4], intermissionAxis[5]);
            cg.RefdefAxis2 = new(intermissionAxis[6], intermissionAxis[7], intermissionAxis[8]);
            return;
        }
        // CG_KillCamEntityEnabled (recovered 004a9ff7): the killcam entity's camera replaces the player's
        // (CG_UpdateKillCamEntity; T6ClientKillcamCamera). The caller passes it only while it is enabled.
        if (killcamEntityCamera is not null)
        {
            killcamEntityCamera();
            // The second call, right after CG_UpdateKillCamEntity (server CG_CalcViewValues 004a9dc0): the entity camera
            // has rewritten the refdef.
            applyVisionSetToRefdef?.Invoke();
            return;
        }
        if ((ps.EFlags & 0x4000) != 0 || (ps.LinkFlags & 4) != 0)
            throw new NotSupportedException("CG_CalcViewValues: vehicle / remote-eyes cameras are not ported");
        // CG_GetCameraMode's turret arm (t6mp 0049527a): camera mode 5 (Client/T6ClientTurretView.cs).
        if ((ps.EFlags & 0x300) != 0 && (cg.TurretView is null || T6ViewWeaponDef.Source is null))
            throw new NotSupportedException("CG_CalcViewValues: the turret camera needs the cgame entities and the weapon definitions (CG_CalcTurretViewValues 007d63f0)");
        bool turretCamera = (ps.EFlags & 0x300) != 0 && cg.TurretView!.CameraMode(ps);
        cg.FBobCycle = (float)BgGetBobCycle(ps);
        cg.Xyspeed = (float)BgGetSpeed(ps, cg.Time);
        LastStandSway(cg, d);                                                                   // t6mp 007d6a77, t6zm 007d5450
        cg.Vieworg = ps.Origin;
        if (!cg.PlayerTeleported && nextSnapPmType == 0 && cg.RenderingThirdPerson == 0)
            SmoothCameraZ(cg, d);
        cg.RefdefViewAngles = new(ps.ViewanglesPitch, ps.ViewanglesYaw, 0.0f);
        // The prediction error decay (100 ms).
        float e = (100.0f - (float)(cg.Time - cg.PredictedErrorTime)) * 0.00999999978f;
        if (e > 0.0f && 1.0f > e)
            cg.Vieworg = new(cg.PredictedError.X * e + cg.Vieworg.X, cg.PredictedError.Y * e + cg.Vieworg.Y,
                cg.PredictedError.Z * e + cg.Vieworg.Z);
        else
            cg.PredictedErrorTime = 0;
        if (turretCamera)
        {
            // t6mp 007d6ab9: refdefViewAngles is ps.viewangles whole; 007d6c03: mode 5 takes CG_CalcTurretViewValues
            // where the other first-person modes take CG_OffsetFirstPersonView.
            cg.RefdefViewAngles = new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll);
            cg.TurretView!.CalcTurretViewValues(T6ViewWeaponDef.Source!, cg);
        }
        else if (cg.RenderingThirdPerson != 1)
            OffsetFirstPersonView(cg, nextSnapPmType, d);
        // CG_ShakeCamera (t6mp 00694ae8), between the first-person offset and CG_CalcFov. cg.rumbleScale (cg + 0x69834)
        // is 0: CG_AddPacketEntities zeroes it every frame and its writers (the vehicle rumble paths) are not ported.
        if (cg.CameraShake is { } shake)
            cg.RefdefViewAngles = shake.ShakeCamera(cg.RefdefViewAngles, cg.Time, cg.Vieworg, 0.0f);
        CalcFov(cg, ps, d, viewAspect);
        // adsZScale (t6mp 0x007d6d01..0x007d6d54): cg_adsZScaleMax - fWeaponPosFrac^2 on x87, at most 1.
        double frac = ps.FWeaponPosFrac;
        double z = (double)d.CgAdsZScaleMax - frac * frac;
        cg.AdsZScale = z - 1.0 >= 0.0 ? 1.0f : (float)z;
        Span<float> axis=stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([cg.RefdefViewAngles.X,cg.RefdefViewAngles.Y,cg.RefdefViewAngles.Z],axis);
        cg.RefdefAxis0=new(axis[0],axis[1],axis[2]);cg.RefdefAxis1=new(axis[3],axis[4],axis[5]);cg.RefdefAxis2=new(axis[6],axis[7],axis[8]);
    }
}

/// <summary>
/// Diagnostic dvar overrides for live checks (T6_VIEW_DVARS="cg_fov=80;cg_fovScale=1.1"): the console-set values a
/// retail player would have. Only the scalar view dvars are accepted; an unknown name or a bad value throws.
/// </summary>
internal static class T6ViewDvarOverrides
{
    internal static T6ViewDvars Apply(T6ViewDvars d, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return d;
        foreach (string item in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = item.IndexOf('=');
            if (eq <= 0)
                throw new ArgumentException($"T6_VIEW_DVARS: '{item}' is not name=value");
            string name = item[..eq].Trim();
            float value = float.Parse(item[(eq + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            switch (name)
            {
                case "cg_fov": d.CgFov = value; break;
                case "cg_fovScale": d.CgFovScale = value; break;
                case "cg_fovMin": d.CgFovMin = value; break;
                case "cg_viewZSmoothingMin": d.CgViewZSmoothingMin = value; break;
                case "cg_viewZSmoothingMax": d.CgViewZSmoothingMax = value; break;
                case "cg_viewZSmoothingTime": d.CgViewZSmoothingTime = value; break;
                case "bg_bobMax": d.BgBobMax = value; break;
                case "g_synchronousClients": d.GSynchronousClients = value != 0.0f; break;
                default: throw new ArgumentException($"T6_VIEW_DVARS: '{name}' is not an overridable view dvar");
            }
        }
        return d;
    }
}
