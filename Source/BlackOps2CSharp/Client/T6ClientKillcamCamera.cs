using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The killcam entity camera (cg_killcam.obj). When the archived playerState names a killCamEntity the killcam does not
// show the attacker's view: the camera follows that entity (the grenade, the rocket, the scripted camera entity) and
// looks at the victim (killCamTargetEntity).
//
//   t6mp 00653240  CG_UpdateKillcamForEntity      the classifier CG_TransitionKillcam runs per snapshot
//   t6mp 0057f3f0  CG_UpdateKillCamEntityCache    the entity pose and the look-at point, before CG_CalcViewValues
//   t6mp 00561570  CG_UpdateKillCamEntity         CG_CalcViewValues' branch (CG_KillCamEntityEnabled 0056c870)
//   t6mp 007a9140  CG_UpdateExplosiveKillCam      grenades, projectiles, rockets, drones
//   t6mp 006dd5a0  CG_UpdateScriptedKillCam       every other entity (script models the level script designates)
//   t6mp 006b9380  CG_UpdateDogKillCam            dogs / hellhounds (server 00450c10)
//   t6mp 006e54d0  CG_UpdateArtilleryKillCam      ballistic artillery (server 0044fd30)
//   t6mp 00620570  CG_UpdateDestructibleKillCam   destructibles (server 0044ed00)
//   t6mp 004b1e80  CG_UpdateTurretKillCam         turrets (server 0044d800)
//   t6mp 006740e0  CG_UpdateVehicleKillCam        vehicles (server 0044dac0)
//   t6mp 007a8640  CG_UpdateHelicopterKillCam     helicopters (vehicle def killcam offsets + heli dvars)
//   t6mp 00411b20  CG_LerpKillCamView             the 300 ms blend when the killcam entity changes, after the view
//
// The addresses of the bodies the decompile names are the dedicated server's where a comment says "server".
//
// Camera shake (CG_ShakeCamera) is applied via view.CameraShake, and depth of field (refdef.dof) is populated on
// T6CgView.Dof for T6AdditionalPostFxPass. CG_PerturbCamera (shellshock view delta) is zero outside a shellshock and
// omitted the same way as the first-person path.
// ============================================================================

/// <summary>Killcam camera and DOF parameters read from a vehicle's <c>VehicleDef</c> asset.</summary>
internal readonly record struct T6KillcamVehicleDef(
    float Dist,
    float ZDist,
    float MinDist,
    float ZTargetOffset,
    float Fov,
    float NearBlur,
    float NearBlurStart,
    float NearBlurEnd,
    float FarBlur,
    float FarBlurStart,
    float FarBlurEnd)
{
    internal static readonly T6KillcamVehicleDef Default = new(
        Dist: 350.0f, ZDist: 100.0f, MinDist: 100.0f, ZTargetOffset: 0.0f, Fov: 65.0f,
        NearBlur: 4.0f, NearBlurStart: 0.0f, NearBlurEnd: 100.0f,
        FarBlur: 2.0f, FarBlurStart: 100.0f, FarBlurEnd: 300.0f);
}

/// <summary>The cgame entity state the killcam camera reads (cg_entitiesArray).</summary>
internal interface IT6KillcamEntities
{
    /// <summary>centity_t.nextState of an entity the newest snapshot holds (centity +0x378 bit 2), else null.</summary>
    byte[]? NextState(int entity);

    /// <summary>centity_t.pose.origin / angles of this frame (CG_CalcEntityLerpPositions' result).</summary>
    bool Pose(int entity, out Vector3 origin, out Vector3 angles);

    /// <summary>CG_DObjGetWorldTagPos(pose, Com_GetClientDObj(entity), tag).z - pose.origin.z; false without the DObj or
    /// the tag.</summary>
    bool TagHeight(int entity, string tag, out float height);

    /// <summary>CG_TraceCapsule (t6mp 00655450) with an empty collision context.</summary>
    T6Trace Trace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntity, uint mask);

    /// <summary>bg_weaponVariantDefs[weapon &amp; 0xff]->weapDef.</summary>
    T6WeaponDef WeaponDef(uint weapon);

    /// <summary>Dvar_GetFloat of a client dvar.</summary>
    float DvarFloat(string name);

    /// <summary>centity_t.pose.absmax.z - absmin.z for a destructible entity (0 when unavailable).</summary>
    float BoundsHeight(int entity) => 0.0f;

    /// <summary>Killcam parameters from the entity's VehicleDef (null when unavailable).</summary>
    T6KillcamVehicleDef? VehicleDef(int entity) => null;
}

internal sealed class T6ClientKillcamCamera(IT6KillcamEntities entities)
{
    // KillCamEntityType (cg.killCamEntityType, +0x6993c).
    internal const int KC_NO_ENTITY = 0, KC_HELICOPTER = 1, KC_DESTRUCTIBLE = 2, KC_SCRIPTED = 3, KC_EXPLOSIVE = 4,
        KC_FAST_EXPLOSIVE = 5, KC_ROCKET = 6, KC_DRONE = 7, KC_DOG = 8, KC_ARTILLERY = 9, KC_VEHICLE = 10, KC_TURRET = 11;
    // KillCamEntityRestState (cg.killCamEntityRestState, +0x6995c).
    internal const int KC_ENT_MOVING = 0, KC_ENT_AT_REST = 1, KC_ENT_STUCK_GROUND = 2, KC_ENT_STUCK_WALL = 3;

    const float OneOver360 = 0.0027777778f;             // 0x3b360b61
    static readonly Vector3 CamMins = new(-4.0f), CamMaxs = new(4.0f);      // CAM_MINS / CAM_MAXS (server 00ade6ac / 00ade6b8)

    readonly IT6KillcamEntities entities = entities ?? throw new ArgumentNullException(nameof(entities));

    // The cg_t killcam fields the plugin's cgame does not carry.
    internal int RestState;                             // +0x6995c
    internal Vector3 PrevBombOrigin;                    // +0x699a0
    internal Vector3 OldViewAngles, OldViewOrg;         // +0x699b0 / +0x699bc
    internal float StoppedDecelTime;                    // killCamStoppedDecelTime
    internal Vector3 StoppedVel, StoppedPos;            // killCamStoppedVel / killCamStoppedPos
    internal Vector3 LastDogOrigin;                     // cg_killcam.obj static last_origin
    // The C runtime's rand() state (CG_UpdateScriptedKillCam's noise phase). Retail shares it with every other caller on
    // the thread, so the position in the sequence is not a property of the killcam; the generator is the CRT's.
    uint crtRand = 1;

    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);
    static int I16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset));
    static uint U32(byte[] image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));

    /// <summary>CG_KillCamEntityEnabled (t6mp 0056c870): in a killcam with a classified entity (no demo playback).</summary>
    internal static bool Enabled(LuiCodCgame cg) => cg.inKillCam != 0 && cg.killCamEntityType != KC_NO_ENTITY;

    // ===== t6mp 00653240: CG_UpdateKillcamForEntity =====
    internal int UpdateKillcamForEntity(LuiCodCgame cg, int entity)
    {
        byte[]? state = entities.NextState(entity);
        if (state is null)
        {
            if (cg.killCamEntity == entity)
                cg.invalidKillCamEntity = cg.killCamEntity;
            return 0x3ff;
        }
        cg.killCamLastEntityNum = entity;
        cg.invalidKillCamEntity = 0x3ff;
        int type = I16(state, GL.entityState_s.eType) & 0xff;                  // pose.eType (a byte)
        if (type == 0xc)
        {
            cg.killCamEntityType = KC_HELICOPTER;
            return entity;
        }
        if (type == 0x10)
        {
            cg.killCamEntityType = KC_DOG;
            return entity;
        }
        if (type == 4)
        {
            T6WeaponDef def = entities.WeaponDef(U32(state, GL.entityState_s.weapon));
            if (def.weapClass == T6WeapClass.WEAPCLASS_ROCKETLAUNCHER)
                cg.killCamEntityType = def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_DRONE ? KC_DRONE : KC_ROCKET;
            else if (def.weapType == T6WeapType.WEAPTYPE_PROJECTILE || def.impactType == 0xf)       // IMPACT_TYPE_BLADE
                cg.killCamEntityType = KC_FAST_EXPLOSIVE;
            else
                cg.killCamEntityType = KC_EXPLOSIVE;
            RestState = KC_ENT_MOVING;
            if (def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_BALLISTIC && def.inventoryType != 0)
                cg.killCamEntityType = KC_ARTILLERY;
            else if (I16(state, GL.entityState_s.groundEntityNum) != 0x3ff)
            {
                RestState = KC_ENT_AT_REST;
                // WeapStickinessType (+0x730): 1 / 2 stick to everything, 3 / 4 to the ground.
                if (def.stickiness is 1 or 2)
                    RestState = KC_ENT_STUCK_WALL;
                else if (def.stickiness is 3 or 4)
                    RestState = KC_ENT_STUCK_GROUND;
            }
            // CG_EntGetLinkToParent (t6mp 005e2ce0): a missile riding a player or a corpse has no camera of its own.
            int parent = BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
            if (parent >= 0 && parent != 0x3ff && entities.NextState(parent) is { } parentState &&
                I16(parentState, GL.entityState_s.eType) is 1 or 2)
                return 0x3ff;
            return entity;
        }
        if (type == 0xe)
        {
            cg.killCamEntityType = KC_VEHICLE;
            return entity;
        }
        if (type == 0xb)
        {
            var ps = cg.nextSnap!.ps;
            bool playerUsing = (ps.eFlags & 0x300) != 0 && ps.viewlockedEntNum == entity;
            uint flags = U32(state, GL.entityState_s.lerp + GL.LerpEntityState.u);        // lerp.u.turret.flags
            if ((sbyte)flags >= 0 && ((flags & 0x28) != 0 || playerUsing))
            {
                cg.killCamEntityType = KC_NO_ENTITY;
                cg.killCamLastEntityNum = 0x3ff;
                return 0x3ff;
            }
            cg.killCamEntityType = KC_TURRET;
            return entity;
        }
        if (T6ClientDestructibleCensus.IsDestructible(state))                   // cent->destructible
        {
            cg.killCamEntityType = KC_DESTRUCTIBLE;
            return entity;
        }
        if (type == 6)
        {
            T6WeaponDef def = entities.WeaponDef(U32(state, GL.entityState_s.weapon));
            cg.killCamEntityType = def.weapType != T6WeapType.WEAPTYPE_GRENADE ? KC_SCRIPTED : KC_EXPLOSIVE;
            return entity;
        }
        cg.killCamEntityType = KC_SCRIPTED;
        return entity;
    }

    // ===== t6mp 0057f3f0: CG_UpdateKillCamEntityCache (CG_CacheKillCamEntityPose 007a8b80 + ...LookAtEntityOrigin 007a8c20) =====
    internal void UpdateEntityCache(LuiCodCgame cg)
    {
        if (cg.inKillCam == 0)
            return;
        // The centity's pose is read whether or not the entity is still in the snapshot: an entity that left keeps the
        // pose of its last frame, which is the value already cached.
        if (cg.killCamLastEntityNum != 0x3ff && entities.Pose(cg.killCamLastEntityNum, out Vector3 origin, out Vector3 angles))
        {
            cg.killCamLastEntityOrg = origin;
            cg.killCamLastEntityAngles = angles;
        }
        int lookAt = cg.killCamLookAtEntity;
        if (lookAt == 0x3ff || entities.NextState(lookAt) is null)
            return;
        if (!entities.Pose(lookAt, out origin, out _))
            throw new InvalidOperationException($"killcam look-at entity {lookAt} is in the snapshot without a cgame pose");
        // 50 (server 00ab6ae4) without the DObj or its j_head; else half the head's height above the origin. (A player's
        // pose pitch and roll are zeroed first, so the tag is read on the yawed model.)
        float offset = 50.0f;
        if (entities.TagHeight(lookAt, "j_head", out float height))
            offset = MathF.Abs(height) * 0.5f;
        cg.killCamLookAt = new(origin.X, origin.Y, offset + origin.Z);
    }

    // ===== t6mp 00561570: CG_UpdateKillCamEntity =====
    internal void UpdateEntity(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        switch (cg.killCamEntityType)
        {
            case KC_SCRIPTED:
                UpdateScripted(cg, view, dvars, viewAspect);
                return;
            case KC_EXPLOSIVE:
            case KC_FAST_EXPLOSIVE:
                UpdateExplosive(cg, view, dvars, viewAspect, entities.DvarFloat("cg_explosiveKillCamUpDist"),
                    entities.DvarFloat("cg_explosiveKillCamBackDist"));
                return;
            case KC_ROCKET:
                UpdateExplosive(cg, view, dvars, viewAspect, entities.DvarFloat("cg_rocketKillCamUpDist"),
                    entities.DvarFloat("cg_rocketKillCamBackDist"));
                return;
            case KC_DRONE:
                UpdateExplosive(cg, view, dvars, viewAspect, entities.DvarFloat("cg_droneKillCamUpDist"),
                    entities.DvarFloat("cg_droneKillCamBackDist"));
                return;
            case KC_HELICOPTER:
                UpdateHelicopter(cg, view, dvars, viewAspect);
                return;
            case KC_DESTRUCTIBLE:
                UpdateDestructible(cg, view, dvars, viewAspect);
                return;
            case KC_DOG:
                UpdateDog(cg, view, dvars, viewAspect);
                return;
            case KC_ARTILLERY:
                UpdateArtillery(cg, view, dvars, viewAspect);
                return;
            case KC_VEHICLE:
                UpdateVehicle(cg, view, dvars, viewAspect);
                return;
            case KC_TURRET:
                UpdateTurret(cg, view, dvars, viewAspect);
                return;
        }
    }

    static float Normalize(ref float x, ref float y, ref float z)
    {
        float length = MathF.Sqrt(y * y + x * x + z * z);
        float divisor = 0.0f <= -length ? 1.0f : length;
        float scale = 1.0f / divisor;
        x *= scale; y *= scale; z *= scale;
        return length;
    }

    static void SetAxis(T6CgView view, ReadOnlySpan<float> axis)
    {
        view.RefdefAxis0 = new(axis[0], axis[1], axis[2]);
        view.RefdefAxis1 = new(axis[3], axis[4], axis[5]);
        view.RefdefAxis2 = new(axis[6], axis[7], axis[8]);
    }

    static void AnglesFromAxis(T6CgView view, ReadOnlySpan<float> axis)
    {
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        view.RefdefViewAngles = new(angles[0], angles[1], angles[2]);
    }

    static void ApplyCameraShake(T6CgView view, Span<float> axis)
    {
        if (view.CameraShake is not { } shake) return;
        view.RefdefViewAngles = shake.ShakeCamera(view.RefdefViewAngles, view.Time, view.Vieworg, 0.0f);
        GscBuiltinsCommon.AnglesToAxis([view.RefdefViewAngles.X, view.RefdefViewAngles.Y, view.RefdefViewAngles.Z], axis);
        SetAxis(view, axis);
    }

    // Populates refdef.dof from the <prefix>{NearBlur,FarBlur,NearBlurStart,NearBlurEnd,FarBlurStart,FarBlurDist} dvars
    // (CG_UpdateScriptedKillCamDof / CG_UpdateDestructibleKillCamDof / CG_UpdateTurretKillCam / CG_UpdateHeliKillCamDof).
    void UpdateDofFromDvars(float distance, T6CgView view, string prefix)
    {
        float nearBlur = entities.DvarFloat(prefix + "NearBlur");
        float farBlur = entities.DvarFloat(prefix + "FarBlur");
        float nearBlurStart = entities.DvarFloat(prefix + "NearBlurStart");
        float nearBlurEnd = entities.DvarFloat(prefix + "NearBlurEnd");
        float farBlurStart = entities.DvarFloat(prefix + "FarBlurStart");
        float farBlurDist = entities.DvarFloat(prefix + "FarBlurDist");
        float nearEnd = MathF.Max(nearBlurStart, distance - nearBlurEnd);
        float farStart = distance + farBlurStart;
        float farEnd = farStart + farBlurDist;
        view.Dof = new T6DepthOfField(nearBlurStart, nearEnd, farStart, farEnd, nearBlur, farBlur);
    }

    // The right and up rows both look-at helpers finish with: right = normalize(-forward.y, forward.x, 0) (or (1, 0, 0)
    // for a vertical forward), up = right x forward as retail writes it.
    static void CompleteAxis(Span<float> axis)
    {
        float rx = -axis[1], ry = axis[0], rz = 0.0f;
        if (rx == 0.0f && ry == 0.0f)
            rx = 1.0f;
        float length = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        float divisor = 0.0f <= -length ? 1.0f : length;
        float scale = 1.0f / divisor;
        rx *= scale; ry *= scale; rz *= scale;
        axis[3] = rx; axis[4] = ry; axis[5] = rz;
        axis[6] = rz * axis[1] - ry * axis[2];
        axis[7] = axis[2] * rx - rz * axis[0];
        axis[8] = ry * axis[0] - axis[1] * rx;
    }

    // ===== server 0044cb20: LookAtAxisAndDistance =====
    internal static float LookAtAxisAndDistance(Vector3 origin, Vector3 lookAt, Span<float> axis)
    {
        float x = lookAt.X - origin.X, y = lookAt.Y - origin.Y, z = lookAt.Z - origin.Z;
        float distance = MathF.Sqrt(x * x + y * y + z * z);
        float divisor = 0.0f <= -distance ? 1.0f : distance;
        float scale = 1.0f / divisor;
        axis[0] = x * scale; axis[1] = y * scale; axis[2] = z * scale;
        CompleteAxis(axis);
        return distance;
    }

    // ===== server 006f61a0: PerpendicularVector =====
    static Vector3 PerpendicularVector(Vector3 src)
    {
        Span<float> v = [src.X, src.Y, src.Z];
        Span<float> squared = [src.X * src.X, src.Y * src.Y, src.Z * src.Z];
        int index = squared[1] < squared[0] ? 1 : 0;
        if (squared[2] < squared[index])
            index = 2;
        float negative = -v[index];
        Span<float> dst = [src.X * negative, src.Y * negative, src.Z * negative];
        dst[index] += 1.0f;
        float length = MathF.Sqrt(dst[0] * dst[0] + dst[1] * dst[1] + dst[2] * dst[2]);
        float divisor = 0.0f <= -length ? 1.0f : length;
        float scale = 1.0f / divisor;
        return new(dst[0] * scale, scale * dst[1], dst[2] * scale);
    }

    // ===== server 006f5850: RotatePointAroundVector (the sine and the cosine are x87 fsin / fcos) =====
    internal static Vector3 RotatePointAroundVector(Vector3 dir, Vector3 point, float degrees)
    {
        float dx = dir.X, dy = dir.Y, dz = dir.Z;
        Vector3 vr = PerpendicularVector(dir);
        float ux = vr.Y * dz - vr.Z * dy;
        float uy = vr.Z * dx - vr.X * dz;
        float uz = vr.X * dy - vr.Y * dx;
        float radians = degrees * 0.017453292f;
        float c = (float)Math.Cos(radians), s = (float)Math.Sin(radians);
        float ns = -s;
        float t00 = c * vr.X + ns * ux + dx * 0.0f;
        float t10 = s * vr.X + c * ux + dx * 0.0f;
        float t20 = vr.X * 0.0f + ux * 0.0f + 1.0f * dx;
        float t01 = ns * uy + c * vr.Y + dy * 0.0f;
        float t11 = c * uy + s * vr.Y + dy * 0.0f;
        float t21 = uy * 0.0f + vr.Y * 0.0f + 1.0f * dy;
        float t02 = ns * uz + c * vr.Z + dz * 0.0f;
        float t12 = c * uz + s * vr.Z + dz * 0.0f;
        float t22 = uz * 0.0f + vr.Z * 0.0f + 1.0f * dz;
        return new(
            (t10 * ux + t00 * vr.X + t20 * dx) * point.X + point.Y * (t00 * vr.Y + t10 * uy + t20 * dy) +
                (t10 * uz + t00 * vr.Z + t20 * dz) * point.Z,
            (t11 * ux + t01 * vr.X + t21 * dx) * point.X + point.Y * (t01 * vr.Y + t11 * uy + t21 * dy) +
                (t11 * uz + t01 * vr.Z + t21 * dz) * point.Z,
            (t12 * ux + t02 * vr.X + t22 * dx) * point.X + point.Y * (t02 * vr.Y + t12 * uy + t22 * dy) +
                (t12 * uz + t02 * vr.Z + t22 * dz) * point.Z);
    }

    // ===== server 0044ccf0: LookAtBothPoints =====
    // The camera looks along the bisector of the directions to the two points while they are within 10 degrees of it,
    // turns to the first point alone past 30 degrees (blending between), and backs off a bisector that looks almost
    // straight down (z below -0.95, fully the first point's direction below -0.98). Returns the distance to point1.
    internal static float LookAtBothPoints(Vector3 point1, Vector3 point2, Vector3 campos, Span<float> axis)
    {
        const float Cos10 = 0.98480779f, Cos30 = 0.86602539f;       // server 00ade698 / 00ade69c
        float ax = point1.X - campos.X, ay = point1.Y - campos.Y, az = point1.Z - campos.Z;
        float distance = Normalize(ref ax, ref ay, ref az);
        float bx = point2.X - campos.X, by = point2.Y - campos.Y, bz = point2.Z - campos.Z;
        Normalize(ref bx, ref by, ref bz);
        float hx = (bx + ax) * 0.5f, hy = (by + ay) * 0.5f, hz = (bz + az) * 0.5f;
        Normalize(ref hx, ref hy, ref hz);
        float dot = hy * ay + hx * ax + hz * az;
        float dirX = hx, dirY = hy, dirZ = hz;
        if (dot < Cos10)
        {
            dirX = ax; dirY = ay; dirZ = az;
            if (Cos30 <= dot)
            {
                float cx = bz * ay - by * az, cy = bx * az - bz * ax, cz = by * ax - bx * ay;
                Normalize(ref cx, ref cy, ref cz);
                Vector3 rotated = RotatePointAroundVector(new(cx, cy, cz), new(ax, ay, az), 10.0f);
                float blend = (dot - Cos10) * Bits(unchecked((int)0xc106b339));      // 1 / (cos 30 - cos 10)
                dirZ = (az - rotated.Z) * blend + rotated.Z;
                dirX = (ax - rotated.X) * blend + rotated.X;
                dirY = (ay - rotated.Y) * blend + rotated.Y;
            }
        }
        float fx = dirX, fy = dirY, fz = dirZ;
        if (dirZ < -0.95f)
        {
            fx = ax; fy = ay; fz = az;
            if (-0.98f <= dirZ)
            {
                float blend = (dirZ - -0.98f) * Bits(0x4205554c);      // 1 / 0.03
                fx = (dirX - ax) * blend + ax;
                fy = (dirY - ay) * blend + ay;
                fz = (dirZ - az) * blend + az;
            }
        }
        Normalize(ref fx, ref fy, ref fz);
        axis[0] = fx; axis[1] = fy; axis[2] = fz;
        CompleteAxis(axis);
        return distance;
    }

    // ===== server 0044f110: CG_KillcamCameraTrace =====
    // The camera box from the entity to the desired position. A start in solid is lifted off the surface (three tries);
    // a blocked path slides the camera along the blocking plane (three tries). False: no clear start was found and
    // campos is the last start.
    internal bool KillcamCameraTrace(Vector3 originalBombOrigin, Vector3 desiredCamPos, int passEntity, out Vector3 campos)
    {
        Vector3 start = originalBombOrigin;
        campos = desiredCamPos;
        T6Trace trace = entities.Trace(start, CamMins, CamMaxs, campos, passEntity, 0x280b001);
        bool clear = false;
        for (int i = 0; i < 3; ++i)
        {
            if (!trace.StartSolid) { clear = true; break; }
            trace = entities.Trace(start, Vector3.Zero, Vector3.Zero, campos, passEntity, 0x2818011);
            float lift = 6.0f;
            if (trace.Fraction != 1.0f)
            {
                start.X = trace.Normal.X * 6.0f + start.X;
                start.Y = trace.Normal.Y * 6.0f + start.Y;
                lift = trace.Normal.Z * 6.0f;
            }
            start.Z += lift;
            trace = entities.Trace(start, CamMins, CamMaxs, campos, passEntity, 0x2818011);
        }
        if (!clear && trace.StartSolid)
        {
            campos = start;
            return false;
        }
        if (trace.Fraction < 1.0f)
        {
            float cx = campos.X, cy = campos.Y, cz = campos.Z;
            Vector3 hit = new((cx - start.X) * trace.Fraction + start.X, (cy - start.Y) * trace.Fraction + start.Y,
                (cz - start.Z) * trace.Fraction + start.Z);
            for (int i = 0; i < 3; ++i)
            {
                float dx = cx - hit.X, dy = cy - hit.Y, dz = cz - hit.Z;
                float along = dy * trace.Normal.Y + dx * trace.Normal.X + dz * trace.Normal.Z;
                float push = 0.1f - along;
                campos = new(trace.Normal.X * push + dx + hit.X, trace.Normal.Y * push + dy + hit.Y,
                    trace.Normal.Z * push + dz + hit.Z);
                trace = entities.Trace(hit, CamMins, CamMaxs, campos, passEntity, 0x280b001);
                if (trace.Fraction == 1.0f)
                    break;
                cx = campos.X; cy = campos.Y; cz = campos.Z;
                hit = new((cx - hit.X) * trace.Fraction + hit.X, (cy - hit.Y) * trace.Fraction + hit.Y,
                    hit.Z + (cz - hit.Z) * trace.Fraction);
            }
            campos = new((campos.X - hit.X) * trace.Fraction + hit.X, (campos.Y - hit.Y) * trace.Fraction + hit.Y,
                (campos.Z - hit.Z) * trace.Fraction + hit.Z);
        }
        return true;
    }

    // ===== t6mp 007a9140: CG_UpdateExplosiveKillCam =====
    void UpdateExplosive(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect, float upDist, float backDist)
    {
        int type = cg.killCamEntityType;
        Vector3 entity = cg.killCamLastEntityOrg, lookAt = cg.killCamLookAt, bomb = entity;
        int stopped = cg.killCamStoppedTime;
        if (stopped != 0 && stopped < view.Time)
        {
            // A fast entity that came close to its target is replaced by a point that decelerates to a stop.
            float decel = StoppedDecelTime;
            float vx = StoppedVel.X, vy = StoppedVel.Y, vz = StoppedVel.Z;
            float elapsed = (float)(view.Time - stopped);
            if (elapsed < decel)
            {
                float slope = -0.5f / decel;
                vx = StoppedVel.X * slope * elapsed + StoppedVel.X;
                vy = vy * slope * elapsed + StoppedVel.Y;
                vz = vz * slope * elapsed + StoppedVel.Z;
            }
            else
                elapsed = decel * 0.5f;
            bomb = new(vx * elapsed + StoppedPos.X, vy * elapsed + StoppedPos.Y, vz * elapsed + StoppedPos.Z);
        }
        // The direction to the target, never above 1 unit downward before it is normalized (the camera sits behind and
        // above the entity).
        float dx = lookAt.X - bomb.X, dy = lookAt.Y - bomb.Y, dz = lookAt.Z - bomb.Z;
        if (-1.0f < lookAt.Z - bomb.Z)
            dz = -1.0f;
        Normalize(ref dx, ref dy, ref dz);
        float rx = -dy;
        if (rx == 0.0f && dx == 0.0f)
            rx = 1.0f;
        float rightLength = MathF.Sqrt(rx * rx + dx * dx);
        float rightDivisor = 0.0f <= -rightLength ? 1.0f : rightLength;
        float rightScale = 1.0f / rightDivisor;
        float rightX = rx * rightScale;
        Vector3 up = new(rightScale * 0.0f * dy - dx * rightScale * dz, rightX * dz - rightScale * 0.0f * dx,
            dx * rightScale * dx - rightX * dy);
        Vector3 desired;
        if (RestState == KC_ENT_STUCK_GROUND)
        {
            float groundUp = entities.DvarFloat("cg_explosiveKillCamGroundUpDist");
            desired = new(up.X * groundUp + bomb.X, up.Y * groundUp + bomb.Y, up.Z * groundUp + bomb.Z);
            backDist = entities.DvarFloat("cg_explosiveKillCamGroundBackDist");
        }
        else
            desired = new(up.X * upDist + bomb.X, up.Y * upDist + bomb.Y, up.Z * upDist + bomb.Z);
        float back = -backDist;
        desired = new(dx * back + desired.X, dy * back + desired.Y, dz * back + desired.Z);
        bool found = KillcamCameraTrace(bomb, desired, cg.killCamEntity, out Vector3 vieworg);
        if (!found && RestState is KC_ENT_STUCK_GROUND or KC_ENT_STUCK_WALL)
            vieworg = new(up.X * 5.0f + bomb.X, up.Y * 5.0f + bomb.Y, up.Z * 5.0f + bomb.Z);       // originCorrection
        view.Vieworg = vieworg;
        Span<float> axis = stackalloc float[9];
        float distance = LookAtBothPoints(lookAt, entity, vieworg, axis);
        SetAxis(view, axis);
        if (type is KC_ROCKET or KC_FAST_EXPLOSIVE or KC_DRONE)
        {
            float ex = entity.X - lookAt.X, ey = entity.Y - lookAt.Y, ez = entity.Z - lookAt.Z;
            float distanceSquared = ey * ey + ex * ex + ez * ez;
            float stopDist = entities.DvarFloat("cg_explosiveKillCamStopDist");
            if (distanceSquared < stopDist * stopDist && cg.killCamStoppedTime == 0 && cg.killCamFirstFrameRan)
            {
                cg.killCamStoppedTime = view.Time;
                StoppedPos = entity;
                float speed;
                Vector3 direction;
                if (view.Frametime < 1)
                {
                    StoppedVel = Vector3.Zero;
                    direction = Vector3.Zero;
                    speed = 0.0f;
                }
                else
                {
                    float perMsec = 1.0f / (float)view.Frametime;
                    StoppedVel = new(perMsec * (entity.X - PrevBombOrigin.X), perMsec * (entity.Y - PrevBombOrigin.Y),
                        perMsec * (entity.Z - PrevBombOrigin.Z));
                    float nx = StoppedVel.X, ny = StoppedVel.Y, nz = StoppedVel.Z;
                    speed = Normalize(ref nx, ref ny, ref nz);                  // Vec3NormalizeTo
                    direction = new(nx, ny, nz);
                }
                float decelDist = entities.DvarFloat("cg_explosiveKillCamStopDecelDist");
                if (0.0f < speed)
                {
                    Vector3 end = new(direction.X * decelDist + entity.X, direction.Y * decelDist + entity.Y,
                        direction.Z * decelDist + entity.Z);
                    T6Trace trace = entities.Trace(entity, Vector3.Zero, Vector3.Zero, end, cg.predictedPlayerState.clientNum, 0x811);
                    StoppedDecelTime = trace.Fraction * decelDist * 2.0f / speed;
                }
                else
                    StoppedDecelTime = 0.0f;
            }
        }
        UpdateDofFromDvars(distance, view, "cg_scriptedKillCam");
        AnglesFromAxis(view, axis);
        ApplyCameraShake(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_scriptedKillCamFov"));
    }

    // The C runtime's rand(): holdrand = holdrand * 214013 + 2531011; (holdrand >> 16) & 0x7fff.
    int Rand()
    {
        crtRand = unchecked(crtRand * 214013u + 2531011u);
        return (int)(crtRand >> 16 & 0x7fff);
    }

    // ===== t6mp 006dd5a0: CG_UpdateScriptedKillCam =====
    void UpdateScripted(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        Vector3 lookAt = cg.killCamLookAt, origin = cg.killCamLastEntityOrg, angles = cg.killCamLastEntityAngles;
        Span<float> axis = stackalloc float[9];
        float distance;
        if (angles.X == 0.0f && angles.Y == 0.0f && angles.Z == 0.0f)
        {
            // An unrotated camera entity looks at the target.
            distance = LookAtAxisAndDistance(origin, lookAt, axis);
            AnglesFromAxis(view, axis);
        }
        else
        {
            // A rotated one keeps its angles, with a hand-held tremor: three sines of the time on a random phase.
            float t = (float)view.Time * Bits(0x3ada740e);                                   // 1 / 600
            float phase = ((float)Rand() * 3.0517578e-05f * 2.0f - 1.0f) * 3.1415927f;
            float pitch = MathF.Sin(t * Bits(0x41c90fdb) + phase) * 1.8f * 0.002f + angles.X;      // 8 pi
            float yaw = MathF.Sin(t * Bits(0x423c7edd) + phase) * 1.6f * 0.002f + angles.Y;        // 15 pi
            float roll = MathF.Sin(t * Bits(0x4216cbe4) + phase) * 0.002f + angles.Z;              // 12 pi
            view.RefdefViewAngles = new(pitch, yaw, roll);
            GscBuiltinsCommon.AnglesToAxis([pitch, yaw, roll], axis);
            distance = Vector3.Distance(origin, lookAt);
        }
        SetAxis(view, axis);
        // The camera entity's own field of view (nextState.un2's first byte), else cg_scriptedKillCamFov.
        byte[]? state = entities.NextState(cg.killCamEntity);
        byte entityFov = state is null ? (byte)0 : state[GL.entityState_s.un2];
        float fov = entityFov == 0 ? entities.DvarFloat("cg_scriptedKillCamFov") : (float)entityFov;
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, fov);
        UpdateDofFromDvars(distance, view, "cg_scriptedKillCam");
        view.Vieworg = origin;
    }

    // ===== t6mp 006b9380 (server 00450c10): CG_UpdateDogKillCam =====
    void UpdateDog(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        Vector3 lookAt = cg.killCamLookAt, entityOrg = cg.killCamLastEntityOrg, entityAngles = cg.killCamLastEntityAngles;
        Span<float> entityAxis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([entityAngles.X, entityAngles.Y, entityAngles.Z], entityAxis);

        float forwardDist = entities.DvarFloat("cg_dogKillCamForwardDist");
        Vector3 eye = new(
            entityAxis[0] * forwardDist + entityOrg.X,
            entityAxis[1] * forwardDist + entityOrg.Y,
            entityAxis[2] * forwardDist + entityOrg.Z);
        float sideDist = entities.DvarFloat("cg_dogKillCamSideDist");
        eye = new(
            entityAxis[3] * sideDist + eye.X,
            entityAxis[4] * sideDist + eye.Y,
            entityAxis[5] * sideDist + eye.Z);
        float upDist = entities.DvarFloat("cg_dogKillCamUpDist");
        float dx = lookAt.X - (entityAxis[6] * upDist + eye.X);
        float dy = lookAt.Y - (entityAxis[7] * upDist + eye.Y);
        float dz = lookAt.Z - (entityAxis[8] * upDist + eye.Z);

        float dist = Normalize(ref dx, ref dy, ref dz);
        float camDist = entities.DvarFloat("cg_dogKillCamDistFromEyes") + dist;
        float negCamDist = -camDist;                                        // DCONSTr_polygonOffsetScale == -1.0f
        Vector3 camPos = new(dx * negCamDist + lookAt.X, dy * negCamDist + lookAt.Y, dz * negCamDist + lookAt.Z);

        float minDist = entities.DvarFloat("cg_dogKillMinDistFromTarget");
        float fx = dx, fy = dy, fz = dz;
        if (camDist < minDist)
        {
            dx = lookAt.X - OldViewOrg.X;
            dy = lookAt.Y - OldViewOrg.Y;
            dz = lookAt.Z - OldViewOrg.Z;
            float oldDist = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            float invOldDist = 1.0f / (0.0f <= -oldDist ? 1.0f : oldDist);
            float negMinDist = -minDist;
            camPos = new(
                dx * invOldDist * negMinDist + lookAt.X,
                dy * invOldDist * negMinDist + lookAt.Y,
                invOldDist * dz * negMinDist + lookAt.Z);
            fx = lookAt.X - camPos.X;
            fy = lookAt.Y - camPos.Y;
            fz = lookAt.Z - camPos.Z;
            Normalize(ref fx, ref fy, ref fz);
        }

        Span<float> axis = stackalloc float[9];
        axis[0] = fx; axis[1] = fy; axis[2] = fz;
        CompleteAxis(axis);
        SetAxis(view, axis);
        view.Vieworg = camPos;
        LastDogOrigin = camPos;
        UpdateDofFromDvars(Vector3.Distance(lookAt, camPos), view, "cg_scriptedKillCam");
        AnglesFromAxis(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_dogKillCamFov"));
    }

    // ===== t6mp 006e54d0 (server 0044fd30): CG_UpdateArtilleryKillCam =====
    void UpdateArtillery(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        Vector3 lookAt = cg.killCamLookAt;
        Vector3 origOrg = cg.killCamLastEntityOrg;
        Vector3 org = origOrg;
        Vector3 entityAngles = cg.killCamLastEntityAngles;

        float dx = lookAt.X - org.X, dy = lookAt.Y - org.Y, dz = lookAt.Z - org.Z;
        Normalize(ref dx, ref dy, ref dz);
        float rx = -dy;
        if (rx == 0.0f && dx == 0.0f) rx = 1.0f;
        float rightLen = MathF.Sqrt(rx * rx + dx * dx);
        float rightScale = 1.0f / (0.0f <= -rightLen ? 1.0f : rightLen);
        float rightX = rx * rightScale;
        Vector3 up = new(-dx * rightScale * dz, rightX * dz, dx * rightScale * dx - rightX * dy);

        Vector3 desired;
        if (RestState == KC_ENT_STUCK_WALL)
        {
            Span<float> entAxis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([entityAngles.X, entityAngles.Y, entityAngles.Z], entAxis);
            Vector3 normal = new(entAxis[6], entAxis[7], entAxis[8]);
            float dot = dx * normal.X + dy * normal.Y + dz * normal.Z;
            dx -= normal.X * dot;
            dy -= normal.Y * dot;
            dz -= normal.Z * dot;
            float sideDist = entities.DvarFloat("cg_artilleryKillCamWallSideDist");
            float projLen = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            float sideScale = projLen > 0.0f ? -(sideDist / projLen) : 0.0f;
            float outDist = entities.DvarFloat("cg_artilleryKillCamWallOutDist");
            desired = new(
                dx * sideScale + org.X + normal.X * outDist,
                dy * sideScale + org.Y + normal.Y * outDist,
                dz * sideScale + org.Z + normal.Z * outDist);
        }
        else
        {
            float upDist = RestState == KC_ENT_STUCK_GROUND
                ? entities.DvarFloat("cg_artilleryKillCamGroundUpDist")
                : entities.DvarFloat("cg_artilleryKillCamUpDist");
            float backDist = RestState == KC_ENT_STUCK_GROUND
                ? entities.DvarFloat("cg_artilleryKillCamGroundBackDist")
                : entities.DvarFloat("cg_artilleryKillCamBackDist");
            desired = new(
                up.X * upDist + org.X - dx * backDist,
                up.Y * upDist + org.Y - dy * backDist,
                up.Z * upDist + org.Z - dz * backDist);
        }

        int passEntity = cg.predictedPlayerState.clientNum;
        Vector3 traceMins = CamMins, traceMaxs = CamMaxs;
        T6Trace trace = entities.Trace(org, traceMins, traceMaxs, desired, passEntity, 0x11);
        Vector3 vieworg;
        bool fallbackOrigin = false;
        if (trace.StartSolid)
        {
            const float WallLift = 4.1f; // __real_40833333
            if (RestState is KC_ENT_AT_REST or KC_ENT_STUCK_GROUND)
            {
                org.Z += WallLift;
                trace = entities.Trace(org, traceMins, traceMaxs, desired, passEntity, 0x11);
            }
            else if (RestState == KC_ENT_STUCK_WALL)
            {
                Span<float> entAxis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis([entityAngles.X, entityAngles.Y, entityAngles.Z], entAxis);
                org = new(entAxis[6] * WallLift + org.X, entAxis[7] * WallLift + org.Y, entAxis[8] * WallLift + org.Z);
                trace = entities.Trace(org, traceMins, traceMaxs, desired, passEntity, 0x11);
            }
            else
            {
                T6Trace pull = entities.Trace(lookAt, traceMins, traceMaxs, org, passEntity, 0x11);
                org = new(
                    (org.X - lookAt.X) * pull.Fraction + lookAt.X,
                    (org.Y - lookAt.Y) * pull.Fraction + lookAt.Y,
                    (org.Z - lookAt.Z) * pull.Fraction + lookAt.Z);
                trace = entities.Trace(org, traceMins, traceMaxs, desired, passEntity, 0x11);
            }

            if (trace.StartSolid)
            {
                org = origOrg;
                traceMins = Vector3.Zero;
                traceMaxs = Vector3.Zero;
                trace = entities.Trace(org, traceMins, traceMaxs, desired, passEntity, 0x11);
                if (trace.StartSolid)
                    fallbackOrigin = true;
            }
        }

        if (fallbackOrigin)
        {
            vieworg = origOrg;
        }
        else
        {
            if (trace.Fraction < 1.0f)
            {
                Vector3 hit = new(
                    (desired.X - org.X) * trace.Fraction + org.X,
                    (desired.Y - org.Y) * trace.Fraction + org.Y,
                    (desired.Z - org.Z) * trace.Fraction + org.Z);
                float push = -(trace.Normal.X * (desired.X - hit.X) +
                               trace.Normal.Y * (desired.Y - hit.Y) +
                               trace.Normal.Z * (desired.Z - hit.Z));
                desired = new(
                    trace.Normal.X * push + desired.X,
                    trace.Normal.Y * push + desired.Y,
                    trace.Normal.Z * push + desired.Z);
                trace = entities.Trace(hit, traceMins, traceMaxs, desired, passEntity, 0x11);
                org = hit;
            }
            vieworg = new(
                (desired.X - org.X) * trace.Fraction + org.X,
                (desired.Y - org.Y) * trace.Fraction + org.Y,
                (desired.Z - org.Z) * trace.Fraction + org.Z);
        }

        view.Vieworg = vieworg;
        Span<float> axis = stackalloc float[9];
        float distance = LookAtAxisAndDistance(vieworg, lookAt, axis);
        SetAxis(view, axis);
        UpdateDofFromDvars(distance, view, "cg_scriptedKillCam");
        AnglesFromAxis(view, axis);
        ApplyCameraShake(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_artilleryKillCamFov"));
    }

    // ===== t6mp 00620570 (server 0044ed00): CG_UpdateDestructibleKillCam =====
    void UpdateDestructible(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        Vector3 lookAt = cg.killCamLookAt;
        Vector3 entityOrg = cg.killCamLastEntityOrg;
        float boundsHeight = entities.BoundsHeight(cg.killCamEntity);
        float zIncrease = entities.DvarFloat("cg_destructibleKillCamZIncrease");
        Vector3 camPos = new(entityOrg.X, entityOrg.Y, entityOrg.Z + boundsHeight + zIncrease);

        Span<float> axis = stackalloc float[9];
        float distance = LookAtAxisAndDistance(camPos, lookAt, axis);
        SetAxis(view, axis);
        AnglesFromAxis(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_destructibleKillCamFov"));
        UpdateDofFromDvars(distance, view, "cg_destructibleKillCam");
        view.Vieworg = camPos;
    }

    // ===== t6mp 004b1e80 (server 0044d800): CG_UpdateTurretKillCam =====
    void UpdateTurret(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        Vector3 lookAt = cg.killCamLookAt;
        Vector3 org = cg.killCamLastEntityOrg;
        Vector3 angles = cg.killCamLastEntityAngles;

        float yawRad = angles.Y * 0.017453292f;
        float sideYawRad = (angles.Y + 90.0f) * 0.017453292f;
        float backOffset = entities.DvarFloat("cg_turretKillCamBackOffset");
        float sideOffset = entities.DvarFloat("cg_turretKillCamSideOffset");
        float heightIncrease = entities.DvarFloat("cg_turretKillCamHeightIncrease");

        Vector3 start = new(org.X, org.Y, org.Z + heightIncrease);
        Vector3 desired = new(
            org.X + MathF.Cos(yawRad) * backOffset + MathF.Cos(sideYawRad) * sideOffset,
            org.Y + MathF.Sin(yawRad) * backOffset + MathF.Sin(sideYawRad) * sideOffset,
            org.Z + heightIncrease);

        KillcamCameraTrace(start, desired, cg.killCamEntity, out Vector3 vieworg);
        view.Vieworg = vieworg;
        float distance = Vector3.Distance(lookAt, vieworg);
        UpdateDofFromDvars(distance, view, "cg_turretKillCam");

        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        SetAxis(view, axis);
        view.RefdefViewAngles = angles;
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_turretKillCamFov"));
    }

    // ===== t6mp 006740e0 (server 0044dac0): CG_UpdateVehicleKillCam =====
    void UpdateVehicle(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        T6KillcamVehicleDef vdef = entities.VehicleDef(cg.killCamEntity) ?? T6KillcamVehicleDef.Default;
        Vector3 target = new(cg.killCamLookAt.X, cg.killCamLookAt.Y, cg.killCamLookAt.Z + vdef.ZTargetOffset);
        Vector3 start = new(cg.killCamLastEntityOrg.X, cg.killCamLastEntityOrg.Y, cg.killCamLastEntityOrg.Z + vdef.ZDist);

        float dx = target.X - start.X, dy = target.Y - start.Y, dz = target.Z - start.Z;
        float dist = Normalize(ref dx, ref dy, ref dz);
        if (dist < vdef.MinDist)
        {
            float yawRad = OldViewAngles.Y * 0.017453292f;
            float pitchRad = OldViewAngles.X * 0.017453292f;
            float cosPitch = MathF.Cos(pitchRad);
            start = new(
                cosPitch * MathF.Cos(yawRad) * vdef.Dist + OldViewOrg.X,
                cosPitch * MathF.Sin(yawRad) * vdef.Dist + OldViewOrg.Y,
                -MathF.Sin(pitchRad) * vdef.Dist + OldViewOrg.Z);
            dx = target.X - start.X;
            dy = target.Y - start.Y;
            dz = target.Z - start.Z;
            dist = Normalize(ref dx, ref dy, ref dz);
        }

        Span<float> axis = stackalloc float[9];
        axis[0] = dx; axis[1] = dy; axis[2] = dz;
        CompleteAxis(axis);
        float ux = axis[6], uy = axis[7], uz = axis[8];
        Normalize(ref ux, ref uy, ref uz);
        axis[6] = ux; axis[7] = uy; axis[8] = uz;
        SetAxis(view, axis);

        view.Vieworg = new(
            start.X - dx * vdef.Dist,
            start.Y - dy * vdef.Dist,
            start.Z - dz * vdef.Dist);

        float focusDist = dist + vdef.Dist;
        view.Dof = new T6DepthOfField(
            NearStart: vdef.NearBlurStart,
            NearEnd: focusDist - vdef.NearBlurEnd,
            FarStart: focusDist + vdef.FarBlurStart,
            FarEnd: focusDist + vdef.FarBlurStart + vdef.FarBlurEnd,
            NearBlur: vdef.NearBlur,
            FarBlur: vdef.FarBlur);

        AnglesFromAxis(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, vdef.Fov > 0.0f ? vdef.Fov : entities.DvarFloat("cg_scriptedKillCamFov"));
    }

    // ===== t6mp 007a8640: CG_UpdateHelicopterKillCam =====
    void UpdateHelicopter(LuiCodCgame cg, T6CgView view, T6ViewDvars dvars, float viewAspect)
    {
        T6KillcamVehicleDef vdef = entities.VehicleDef(cg.killCamEntity) ?? T6KillcamVehicleDef.Default;
        Vector3 target = new(cg.killCamLookAt.X, cg.killCamLookAt.Y, cg.killCamLookAt.Z + vdef.ZTargetOffset);
        Vector3 start = new(cg.killCamLastEntityOrg.X, cg.killCamLastEntityOrg.Y, cg.killCamLastEntityOrg.Z + vdef.ZDist);

        float dx = target.X - start.X, dy = target.Y - start.Y, dz = target.Z - start.Z;
        float dist = Normalize(ref dx, ref dy, ref dz);
        if (dist < vdef.MinDist)
        {
            float yawRad = OldViewAngles.Y * 0.017453292f;
            float pitchRad = OldViewAngles.X * 0.017453292f;
            float cosPitch = MathF.Cos(pitchRad);
            start = new(
                cosPitch * MathF.Cos(yawRad) * vdef.Dist + OldViewOrg.X,
                cosPitch * MathF.Sin(yawRad) * vdef.Dist + OldViewOrg.Y,
                -MathF.Sin(pitchRad) * vdef.Dist + OldViewOrg.Z);
            dx = target.X - start.X;
            dy = target.Y - start.Y;
            dz = target.Z - start.Z;
            Normalize(ref dx, ref dy, ref dz);
        }

        Vector3 desired = new(
            start.X - dx * vdef.Dist,
            start.Y - dy * vdef.Dist,
            start.Z - dz * vdef.Dist);
        KillcamCameraTrace(start, desired, cg.killCamEntity, out Vector3 vieworg);
        view.Vieworg = vieworg;

        Span<float> axis = stackalloc float[9];
        float distance = LookAtAxisAndDistance(vieworg, target, axis);
        SetAxis(view, axis);
        UpdateDofFromDvars(distance, view, "cg_heliKillCam");
        AnglesFromAxis(view, axis);
        T6View.CalcFov(view, view.Predicted, dvars, viewAspect, entities.DvarFloat("cg_heliKillCamFov"));
    }

    // ===== t6mp 00411b20: CG_LerpKillCamView (after CG_CalcViewValues, every frame) =====
    internal void LerpView(LuiCodCgame cg, T6CgView view)
    {
        if (cg.inKillCam != 0)
        {
            if (view.Time < cg.killCamLerpEndTime)
            {
                int oldTime = view.Time - view.Frametime;
                float fraction = (float)view.Frametime / (float)(cg.killCamLerpEndTime - oldTime);
                float vx = 0.0f, vy = 0.0f, vz = 0.0f;
                // The camera leads the entity it is blending away from by the entity's own velocity.
                if (cg.killCamEntity != 0x3ff && cg.killCamFirstFrameRan && entities.NextState(cg.killCamEntity) is not null &&
                    0 < view.Frametime && entities.Pose(cg.killCamEntity, out Vector3 pose, out _))
                {
                    float perMsec = 1.0f / (float)view.Frametime;
                    vy = (pose.Y - PrevBombOrigin.Y) * perMsec;
                    vz = (pose.Z - PrevBombOrigin.Z) * perMsec;
                    vx = (pose.X - PrevBombOrigin.X) * perMsec;
                }
                float remaining = (float)(cg.killCamLerpEndTime - view.Time);
                Vector3 org = view.Vieworg;
                Vector3 target = new(vx * remaining + org.X, vy * remaining + org.Y, vz * remaining + org.Z);
                T6Trace trace = entities.Trace(org, CamMins, CamMaxs, target, cg.predictedPlayerState.clientNum, 0x811);
                Vector3 reached = trace.StartSolid ? org : new((target.X - org.X) * trace.Fraction + org.X,
                    (target.Y - org.Y) * trace.Fraction + org.Y, (target.Z - org.Z) * trace.Fraction + org.Z);
                view.Vieworg = new((reached.X - OldViewOrg.X) * fraction + OldViewOrg.X,
                    (reached.Y - OldViewOrg.Y) * fraction + OldViewOrg.Y, (reached.Z - OldViewOrg.Z) * fraction + OldViewOrg.Z);
                static float Turn(float current, float old, float fraction)
                {
                    float turn = (current - old) * OneOver360;
                    return (turn - MathF.Floor(turn + 0.5f)) * 360.0f * fraction + old;
                }
                view.RefdefViewAngles = new(Turn(view.RefdefViewAngles.X, OldViewAngles.X, fraction),
                    Turn(view.RefdefViewAngles.Y, OldViewAngles.Y, fraction), Turn(view.RefdefViewAngles.Z, OldViewAngles.Z, fraction));
                Span<float> axis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis([view.RefdefViewAngles.X, view.RefdefViewAngles.Y, view.RefdefViewAngles.Z], axis);
                SetAxis(view, axis);
                view.RenderingThirdPerson = 1;                                     // TP_FOR_MODEL
            }
            if (cg.killCamEntityType != KC_NO_ENTITY)
            {
                PrevBombOrigin = cg.killCamLastEntityOrg;
                cg.killCamFirstFrameRan = true;
            }
        }
        OldViewAngles = view.RefdefViewAngles;
        OldViewOrg = view.Vieworg;
    }
}
