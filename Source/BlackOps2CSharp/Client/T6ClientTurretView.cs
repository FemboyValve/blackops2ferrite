using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;

namespace T6.Game;

// ============================================================================
// The camera of a player on a turret (Docs/T6VehiclePort.md "Still needed before a player can mount or remote-control
// a turret"): a mounted turret (ps.eFlags 0x100 / 0x200) and a remote-controlled sentry (remotecontrolturret: the same
// view lock plus eFlags2 0x10000000). Transcribed from the t6mp bodies.
//
//   t6mp 00495110  CG_GetCameraMode               the turret arm (0049527a..004952a5): camera mode 5
//   t6mp 007d63f0  CG_CalcTurretViewValues        CG_CalcViewValues' mode 5 arm (007d6c03), where the first-person
//                                                 offset (CG_OffsetFirstPersonView 007d5ee0) runs on foot
//   t6mp 00491830  the turret view sway           the weapon sway (006e7ea0: the weapon's hip sway settings) of the view
//                                                 angles, scaled by 2, kept per local client
//   t6mp 00466e30  CG_GetTurretViewFov            CG_GetViewFov's turret arm (0047768d..004776bc)
//   t6mp 005b4280  the weapon CG_GetViewFov reads the turret's weapon (CG_GetPlayerTurretWeapon 004db970) on a turret
//
// The cgame entity data (the turret's centity, its client DObj's tag_player) comes from the client entity owner
// through IT6TurretViewSource; T6View.cs calls in from CG_CalcViewValues and CG_GetViewFov.
// ============================================================================

/// <summary>The cgame data the turret camera reads besides cg_t's view state.</summary>
internal interface IT6TurretViewSource
{
    /// <summary>cg.predictedPlayerState.viewlocked (ps +0x470).</summary>
    int Viewlocked { get; }

    /// <summary>cg.predictedPlayerState.viewlocked_entNum (ps +0x474).</summary>
    int ViewlockedEntNum { get; }

    /// <summary>cg_entitiesArray[entity].nextState; null for an entity the client does not hold.</summary>
    byte[]? NextState(int entity);

    /// <summary>
    /// Com_GetClientDObj(cent->nextState.number) (005d2590) and CG_DObjGetWorldTagPos(cent, obj, scr_const.tag_player,
    /// out) (00664930). <paramref name="hasDObj"/>: the entity has a client DObj. Returns false when the DObj has no
    /// tag_player.
    /// </summary>
    bool TagPlayer(int entity, out bool hasDObj, out Vector3 position);
}

/// <summary>The turret camera of one local client: the sway state at t6mp 0115110c..01151130 and the functions over it.</summary>
internal sealed class T6ClientTurretView(IT6TurretViewSource source)
{
    readonly IT6TurretViewSource source = source ?? throw new ArgumentNullException(nameof(source));

    // t6mp 0115110c + lc * 12: the sway angles (written, never read by the camera).
    internal Vector3 SwayAngles;
    // t6mp 01151118 + lc * 12: the sway offset along the view axes (forward is never written: it stays 0).
    internal Vector3 SwayOrigin;
    // t6mp 01151124 + lc * 12: the view angles of the last sway step.
    internal Vector3 SwayViewAngles;
    // t6mp 01151130 + lc * 4: cg.time of the last sway step.
    internal int SwayTime;
    /// <summary>cg +0x64a25, written by CG_GetCameraMode's turret arm: eFlags2 0x10000000 (a remote-controlled turret).</summary>
    internal bool RemoteControlled;

    internal IT6TurretViewSource Source => source;
    /// <summary>The CRT's rand() (t6mp 00a75028) behind the view jitter; the oracle suite replays retail's values through it.</summary>
    internal Func<int> Rand = HksCrt.rand;

    // ===== t6mp 00495110: CG_GetCameraMode, the turret arm (0049527a..004952a5) =====
    // Not in a vehicle (eFlags 0x4000 is tested first), eFlags 0x300 and a view-locked entity: camera mode 5; the
    // remote-control bit is latched at cg +0x64a25. (The demo free camera 006e2cc0 is not ported: no demo playback.)
    internal bool CameraMode(T6PlayerState ps)
    {
        if ((ps.EFlags & 0x4000) != 0 || (ps.EFlags & 0x300) == 0 || source.ViewlockedEntNum == 0x3ff)
            return false;
        RemoteControlled = (ps.EFlags2 >> 0x1c & 1) != 0;                                       // 0049528f..0049529f
        return true;
    }

    /// <summary>CG_GetPlayerTurretWeapon (t6mp 004db970): nextState.weapon of the view-locked centity while ps.viewlocked
    /// is set, else 0.</summary>
    internal uint TurretWeapon()
    {
        if (source.Viewlocked == 0)
            return 0;
        byte[]? state = source.NextState(source.ViewlockedEntNum);
        return state is null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(GL.entityState_s.weapon));
    }

    /// <summary>t6mp 005b4280 on a turret (005b429e..005b42bd): the turret's weapon when it has one, else the
    /// player's own (<paramref name="playerWeapon"/>, 00625770).</summary>
    internal uint ViewWeapon(uint playerWeapon)
    {
        uint weapon = TurretWeapon();
        return weapon != 0 && (weapon & 0xff) != 0 ? weapon : playerWeapon;
    }

    // ===== t6mp 00466e30: CG_GetTurretViewFov(localClientNum, ps, fov) =====
    // The fov argument is overwritten: 55 degrees. A turret weapon with aimDownSight (weapDef +0x638) zooms to its first
    // ADS zoom fov (BG_GetADSZoomFOV 004b3630, at most 55) over the weapon position fraction, with the zoom-in /
    // zoom-out fraction of the transition's direction (cg +0x4ae38: 004debe0 / 006b4b80) as CG_GetWeaponViewFov does.
    internal float GetTurretViewFov(IT6WeaponDefs defs, T6CgView cg, T6PlayerState ps)
    {
        const float TurretFov = 55.0f;                                                          // 00c2b4e4
        uint weapon = TurretWeapon();
        if ((weapon & 0xff) == 0 || !defs.Def(weapon).aimDownSight)                             // 00466e55 00591260 (weapon 0: the null def)
            return TurretFov;
        float zoomFov = T6BgWeapons.GetADSZoomFOV(defs, weapon).Fov1;
        float zoomed = zoomFov - TurretFov >= 0.0f ? TurretFov : zoomFov;                       // 00466ead..00466ec2
        float frac = ps.FWeaponPosFrac;
        if (frac == 1.0f)
            return zoomed;
        if (frac == 0.0f)
            return TurretFov;
        float zoomFrac = cg.PositionToAds ? T6BgWeapons.GetADSZoomInFrac(defs, weapon) : T6BgWeaponsView.GetADSZoomOutFrac(defs, weapon);
        float adjusted = frac - (1.0f - zoomFrac);
        if (!(adjusted > 0.0f))
            return TurretFov;
        adjusted /= zoomFrac;
        if (!(adjusted > 0.0f))
            return TurretFov;
        return TurretFov - (TurretFov - zoomed) * adjusted;
    }

    // ===== t6mp 007d63f0: CG_CalcTurretViewValues(localClientNum) =====
    // The camera sits on the turret's tag_player (the client DObj's world tag position), plus the turret weapon's
    // vProneOfs (weapDef +0x330) in first person; a view lock of 2 jitters pitch and yaw by the weapon's vertViewJitter /
    // horizViewJitter (weapDef +0x8d0 / +0x8cc) times a random -1..1 (006bbe60, the CRT's rand); then the sway offset of
    // the view angles along the view axes. Nothing without eFlags 0x300 or without the turret's DObj.
    internal void CalcTurretViewValues(IT6WeaponDefs defs, T6CgView cg)
    {
        T6PlayerState ps = cg.Predicted;
        if ((ps.EFlags & 0x300) == 0)
            return;
        int entity = source.ViewlockedEntNum;
        if (!source.TagPlayer(entity, out bool hasDObj, out Vector3 tag))
        {
            if (!hasDObj)
                return;                                                                         // 007d645c
            throw new T6ComError(1, "\u0015Turret has no bone: tag_player");                    // 007d6481 00c148bc
        }
        cg.Vieworg = tag;
        byte[]? state = source.NextState(entity);
        uint weapon = state is null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(GL.entityState_s.weapon));
        // 007d6497: BG_GetWeaponDef (005846f0) of the turret's weapon, whatever its index (index 0 is the "none" weapon's
        // definition, read like any other).
        T6WeaponDef def = defs.Def(weapon);
        if (cg.RenderingThirdPerson == 0)                                                       // 007d649f..007d64e2
            cg.Vieworg = new(def.vProneOfs.X + cg.Vieworg.X, def.vProneOfs.Y + cg.Vieworg.Y, def.vProneOfs.Z + cg.Vieworg.Z);
        if (source.Viewlocked == 2 && cg.RenderingThirdPerson == 0)                             // 007d64ea..007d6524 (x87)
        {
            float vertical = def.vertViewJitter, horizontal = def.horizViewJitter;
            float pitch = (float)(Crandom() * (double)vertical + (double)cg.RefdefViewAngles.X);
            float yaw = (float)(Crandom() * (double)horizontal + (double)cg.RefdefViewAngles.Y);
            cg.RefdefViewAngles = new(pitch, yaw, cg.RefdefViewAngles.Z);
        }
        // 007d652a..007d657c: the sway history restarts when the last step is in the future or over 300 ms old.
        if (SwayTime > cg.Time || SwayTime < cg.Time - 300)
        {
            SwayViewAngles = new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll);
            SwayTime = cg.Time;
        }
        Sway(defs, new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll), weapon, 2.0f, cg.Time - SwayTime);   // 007d65cd 00491830
        SwayTime = cg.Time;
        Span<float> axis = stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([cg.RefdefViewAngles.X, cg.RefdefViewAngles.Y, cg.RefdefViewAngles.Z], axis);   // 007d65e7 004d01f0
        Vector3 org = cg.Vieworg;
        float forward = SwayOrigin.X, right = SwayOrigin.Y, up = -SwayOrigin.Z;                 // 007d65f6, 007d662e, 007d6670..007d6678
        org = new(axis[0] * forward + org.X, axis[1] * forward + org.Y, axis[2] * forward + org.Z);
        org = new(axis[3] * right + org.X, axis[4] * right + org.Y, axis[5] * right + org.Z);
        org = new(axis[6] * up + org.X, axis[7] * up + org.Y, axis[8] * up + org.Z);
        cg.Vieworg = org;
    }

    // t6mp 006bbe60: rand() * (1 / 32768) * 2 - 1 on the x87 stack.
    double Crandom() => (double)Rand() * 3.0517578125e-05 * 2.0 - 1.0;

    // ===== t6mp 00491830: (viewAngles, weapon, lastViewAngles, swayOrigin, swayAngles, scale, milliseconds) =====
    // The weapon sway of BG_CalculateWeaponMovement without its ADS blend and shellshock: the view angles' change per
    // 1/60 s, clamped to the sway's maximum angle, tracked into the origin (y from yaw, z from pitch) and the angles
    // (pitch, yaw) at the sway's lerp speed. The weapon's hip sway settings (006e7ea0) are scaled by `scale`; without a
    // weapon: maximum 30, speed 6 (2 above a scale of 25), every scale 2.
    void Sway(IT6WeaponDefs defs, Vector3 viewAngles, uint weapon, float scale, int milliseconds)
    {
        if (milliseconds == 0)
            return;
        float seconds = (float)milliseconds * 0.001f;
        float maxAngle, lerpSpeed, pitchScale, yawScale, horizScale, vertScale;
        if (weapon == 0 || (weapon & 0xff) == 0)                                                // 0049185d..004918a1
        {
            maxAngle = 30.0f;
            lerpSpeed = scale > 25.0f ? 2.0f : 6.0f;
            pitchScale = yawScale = horizScale = vertScale = 2.0f;
        }
        else
            SwayParams(defs, weapon, out maxAngle, out lerpSpeed, out pitchScale, out yawScale, out horizScale, out vertScale);
        pitchScale *= scale;
        yawScale *= scale;
        horizScale *= scale;
        vertScale *= scale;
        // AnglesSubtract (00403b30), then per 1/60 s.
        float inverse = 1.0f / (seconds * 60.0f);
        float pitch = Normalize180(viewAngles.X - SwayViewAngles.X) * inverse;
        float yaw = Normalize180(viewAngles.Y - SwayViewAngles.Y) * inverse;
        float negative = -maxAngle;
        float pitchClamped = pitch - maxAngle >= 0.0f ? maxAngle : pitch;                       // 00491971..004919a3
        if (negative - pitch >= 0.0f)
            pitchClamped = negative;
        float yawClamped = yaw - maxAngle >= 0.0f ? maxAngle : yaw;                             // 004919a6..004919c7
        if (negative - yaw >= 0.0f)
            yawClamped = negative;
        SwayOrigin.Y = DiffTrack(yawClamped * horizScale, SwayOrigin.Y, lerpSpeed, seconds);    // 00491a0b
        SwayOrigin.Z = DiffTrack(pitchClamped * vertScale, SwayOrigin.Z, lerpSpeed, seconds);   // 00491a41
        SwayAngles.X = DiffTrackAngle(pitchClamped * pitchScale, SwayAngles.X, lerpSpeed, seconds);   // 00491a98
        SwayAngles.Y = DiffTrackAngle(yawClamped * yawScale, SwayAngles.Y, lerpSpeed, seconds);       // 00491acd
        SwayViewAngles = viewAngles;
    }

    // ===== t6mp 006e7ea0: the weapon's hip sway settings =====
    // The first attachment with swayOverride (attachment +0x64; the list ends at the first empty slot), else the weapon
    // definition's (weapDef +0x604..+0x618).
    static void SwayParams(IT6WeaponDefs defs, uint weapon, out float maxAngle, out float lerpSpeed, out float pitchScale,
        out float yawScale, out float horizScale, out float vertScale)
    {
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (!a.swayOverride)
                continue;
            maxAngle = a.swayMaxAngle; lerpSpeed = a.swayLerpSpeed; pitchScale = a.swayPitchScale;
            yawScale = a.swayYawScale; horizScale = a.swayHorizScale; vertScale = a.swayVertScale;
            return;
        }
        var def = defs.Def(weapon);
        maxAngle = def.swayMaxAngle; lerpSpeed = def.swayLerpSpeed; pitchScale = def.swayPitchScale;
        yawScale = def.swayYawScale; horizScale = def.swayHorizScale; vertScale = def.swayVertScale;
    }

    // One component of AnglesSubtract (t6mp 00403b30): (t - floor(t + 0.5)) * 360 with t = d / 360, single precision.
    static float Normalize180(float d)
    {
        float turns = d * 0.0027777778f;
        return (turns - MathF.Floor(turns + 0.5f)) * 360.0f;
    }

    // t6mp 004ba190: DiffTrack. The sum is made on the x87 stack (fld step, fadd cur) and stored as a float by the caller.
    static float DiffTrack(float target, float current, float rate, float deltaTime)
    {
        float d = target - current;
        float step = d * rate * deltaTime;
        float distance = MathF.Abs(d);
        if (distance > 0.001f && !(MathF.Abs(step) > distance))
            return (float)((double)step + (double)current);
        return target;
    }

    // t6mp 006ec080: DiffTrackAngle. The target is brought within 180 degrees of the current angle, the DiffTrack step
    // (single precision), then on the x87 stack p = r * (1 / 360), (float)p - floor(p + 0.5), times 360.
    internal static float DiffTrackAngle(float target, float current, float rate, float deltaTime)
    {
        if (target - current > 180.0f)
        {
            do
                target -= 360.0f;
            while (target - current > 180.0f);
        }
        if (-180.0f > target - current)
        {
            do
                target += 360.0f;
            while (-180.0f > target - current);
        }
        float d = target - current;
        float step = d * rate * deltaTime;
        float distance = MathF.Abs(d);
        float result = distance > 0.001f && !(MathF.Abs(step) > distance) ? step + current : target;
        double p = (double)result * (double)0.0027777778f;
        float stored = (float)p;
        return (float)(((double)stored - Math.Floor(p + 0.5)) * 360.0);
    }
}
