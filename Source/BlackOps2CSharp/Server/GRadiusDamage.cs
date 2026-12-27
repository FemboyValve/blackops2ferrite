using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Radius damage: CanDamage (t6mp 00505330), G_GetRadiusDamageDistanceSquared (0082b610), G_RadiusDamage (0065c680) and the
// radiusdamage script function / method (0084f700, registered at 0084f840 / 0084f850). Ledger: Docs/T6Combat.md.
//
// A vehicle goes to Scr_VehicleRadiusDamage (GVehicleDamage.cs). Not ported (loud traps naming the retail function):
// a deployed riot shield between the blast and the
// target (G_GetShieldBlastDamageProtection 00661330 reads a DObj tag), and a player in a
// turret or on a vehicle (the body view origin from a tag / seat). Dynents and glass are not spawned: their radius damage
// passes (004fd3f0, 006cdc30) are PortOmitted.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterRadiusDamage()
    {
        Fn(0x0084f840, g => g.GScr_RadiusDamageInternal(0));
        Method(0x0084f850, (g, e) => g.GScr_RadiusDamageInternal(g.EntityOfEntref(e)));
    }

    /// <summary>TEST SEAM (GSpawnTests.cs): the player's eye position G_GetPlayerBodyViewOrigin returns (the retail one is the view model's).</summary>
    internal Func<uint, float[]>? PlayerBodyViewOriginHook { get; set; }

    static readonly uint AbsMinOffset = (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), AbsMaxOffset = (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
    const int ProjExplosionShrapnelSpan = 10;                                                   // WEAPPROJEXP_SHRAPNELSPAN

    const int PsBodyViewOverrideOffset = 0xbec;                                                 // playerState member read by G_GetPlayerBodyViewOrigin

    // ===== t6mp 004c7dd0: G_GetPlayerBodyViewOrigin(ps, origin) =====
    // The plain view origin (BG_GetPlayerViewOrigin 004b72f0 at level.time) except for a locked view (a turret's tag) and a
    // vehicle rider (the seat): loud traps.
    float[] G_GetPlayerBodyViewOrigin(uint ps)
    {
        if (PlayerBodyViewOriginHook is { } hook)
            return hook(ps);
        uint eFlags = mem.U32(ps + GL.playerState_s.eFlags);
        if (mem.U32(ps + PsBodyViewOverrideOffset) == 0)
        {
            if ((eFlags & 0x300) != 0)
            {
                System.Numerics.Vector3 turretView = G_GetPlayerTurretViewOrigin(ps);          // 004c7e01 (GSpectator.cs)
                return [turretView.X, turretView.Y, turretView.Z];
            }
            if ((eFlags & 0x4000) != 0 && (mem.U32(ps + GL.playerState_s.eFlags2) & 0x10000000) == 0)
            {
                System.Numerics.Vector3 vehicleView = G_GetPlayerVehicleViewOrigin(ps);         // 0054c770 (g_client_common.cpp 00578b70)
                return [vehicleView.X, vehicleView.Y, vehicleView.Z];
            }
        }
        System.Numerics.Vector3 v = BG_GetPlayerViewOrigin(ps, level_time);                     // 004b72f0
        return [v.X, v.Y, v.Z];
    }

    // ===== bg_weapons.cpp 00864ce0: BG_UsingVehicleWeapon(ps) =====
    bool BG_UsingVehicleWeapon(uint ps) =>
        ps != 0
        && (mem.U32(ps + GL.playerState_s.eFlags) & 0x4000u) != 0
        && DvarBoolOrFalse("player_disableWeaponsOnVehicle")
        && mem.I32(ps + GL.playerState_s.vehiclePos) < 5;

    // ===== g_weapon.cpp 0062d500: G_GetPlayerVehicleWeapon(ps) =====
    uint G_GetPlayerVehicleWeapon(uint ps)
    {
        if ((mem.U32(ps + GL.playerState_s.eFlags) & 0x4000u) == 0 || !DvarBoolOrFalse("player_disableWeaponsOnVehicle"))
            return 0;
        short viewlocked = mem.I16(ps + GL.playerState_s.viewlocked_entNum);
        int vehiclePos = mem.I32(ps + GL.playerState_s.vehiclePos);
        uint vehEnt = T6GameMemory.Ent(viewlocked);
        uint veh = mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
        if (veh == 0)
            return 0;
        uint vdef = VehDefOf(veh);
        var z = Database.Memory;
        if ((uint)(vehiclePos - 1) < 4)
            return (uint)(z.U16(vdef + (uint)T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + (uint)(vehiclePos - 1) * 2) & 0xff);
        if (vehiclePos == 0)
        {
            uint vehWeapon = mem.U32(vehEnt + GL.gentity_t.s + GL.entityState_s.weapon);
            int driverGun = z.I32(vdef + (uint)T6.Content.Loader.L.VehicleDef.driverControlledGunPos);
            if ((vehWeapon == 0 || (vehWeapon & 0xff) == 0) && driverGun >= 0)
                return (uint)(z.U16(vdef + (uint)T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + (uint)driverGun * 2) & 0xff);
            return vehWeapon;
        }
        return 0;
    }

    // ===== g_weapon.cpp 0062d5d0: G_GetPlayerWeapon(ps) =====
    uint G_GetPlayerWeapon(uint ps)
    {
        uint weapon = 0;
        if (BG_UsingVehicleWeapon(ps))
        {
            weapon = G_GetPlayerVehicleWeapon(ps);
        }
        else if ((mem.U32(ps + GL.playerState_s.eFlags) & 0x300u) != 0)
        {
            if (mem.I32(ps + GL.playerState_s.viewlocked) != 0)
                weapon = mem.U32(T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum)) + GL.gentity_t.s + GL.entityState_s.weapon);
        }
        if (weapon != 0 && (weapon & 0xff) != 0)
            return weapon;
        uint ent = T6GameMemory.Ent(mem.I32(ps + GL.playerState_s.clientNum));
        return T6BgWeaponsPs.GetViewmodelWeapon(WeaponDefs, LoadPlayerState(ent));
    }

    // ===== cg_camera.cpp 00578610: CG_Player3rdPersonVehicle_GetPitchOffsetRelativeToADirection(angles, direction) =====
    static float CG_Player3rdPersonVehicle_GetPitchOffsetRelativeToADirection(ReadOnlySpan<float> angles, ReadOnlySpan<float> direction)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        float len = MathF.Sqrt(direction[1] * direction[1] + direction[0] * direction[0]);
        float divisor = !(-len < 0.0f) ? 1.0f : len;
        float inv = 1.0f / divisor;
        float dot = axis[7] * (direction[1] * inv) + axis[6] * (direction[0] * inv);
        return 90.0f - MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f)) * (180.0f / MathF.PI);
    }

    // ===== source_part58.cpp 00578800: G_Player3rdPersonVehicle_GetLookAtPosition(vehicle, info, origin) =====
    System.Numerics.Vector3 G_Player3rdPersonVehicle_GetLookAtPosition(uint vehicle, uint vdef)
    {
        var z = Database.Memory;
        float h0 = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraHeight);
        float h1 = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraHeight + 4);
        float height = (h1 - h0) + h0;
        float ox = mem.F32(vehicle + GE.r_currentOrigin);
        float oy = mem.F32(vehicle + GE.r_currentOrigin + 4);
        float oz = mem.F32(vehicle + GE.r_currentOrigin + 8);
        if (z.I32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraHeightWorldRelative) == 0)
        {
            Span<float> angles = [mem.F32(vehicle + GE.r_currentAngles), mem.F32(vehicle + GE.r_currentAngles + 4), mem.F32(vehicle + GE.r_currentAngles + 8)];
            Span<float> axis = stackalloc float[9];
            Span<float> q = stackalloc float[4];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
            GscBuiltinsCommon.AxisToQuat(axis, q);
            float nxx = -(q[0] * q[0]);
            float nyy = -(q[1] * q[1]);
            float rx = ox + (q[2] * q[0] + q[1] * q[3]) * height * 2.0f;
            float ry = oy + (q[2] * q[1] - q[0] * q[3]) * height * 2.0f;
            float rz = oz + ((nyy + nxx) * height * 2.0f + height);
            return new System.Numerics.Vector3(rx, ry, rz);
        }
        return new System.Numerics.Vector3(ox, oy, oz + height);
    }

    // ===== source_part58.cpp 005786e0: G_Player3rdPersonVehicle_GetViewAngles(ps, vehicle, info, angles) =====
    System.Numerics.Vector3 G_Player3rdPersonVehicle_GetViewAngles(uint ps, uint vehicle, uint vdef)
    {
        Span<float> psAngles = [mem.F32(ps + GL.playerState_s.viewangles), mem.F32(ps + GL.playerState_s.viewangles + 4), mem.F32(ps + GL.playerState_s.viewangles + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(psAngles, axis);
        Span<float> forward = [axis[0], axis[1], axis[2]];
        Span<float> outAngles = stackalloc float[3];
        GscVmMath.vectoangles(forward, outAngles);
        var z = Database.Memory;
        float minPitch = -z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraMinPitchClamp);
        float maxPitch = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraMaxPitchClamp);
        if (z.I32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraPitchVehicleRelative) != 0)
        {
            Span<float> vehAngles = [mem.F32(vehicle + GE.r_currentAngles), mem.F32(vehicle + GE.r_currentAngles + 4), mem.F32(vehicle + GE.r_currentAngles + 8)];
            _ = CG_Player3rdPersonVehicle_GetPitchOffsetRelativeToADirection(vehAngles, forward);
        }
        float turns = outAngles[0] * (1.0f / 360.0f);
        float pitch = (turns - MathF.Floor(turns + 0.5f)) * 360.0f;
        const float DeltaMin = 0.001f;
        if (MathF.Abs(maxPitch - minPitch) > DeltaMin && pitch >= minPitch)
            outAngles[0] = pitch > maxPitch ? maxPitch : pitch;
        else
            outAngles[0] = minPitch;
        return new System.Numerics.Vector3(outAngles[0], outAngles[1], outAngles[2]);
    }

    // ===== source_part58.cpp 00577f00: G_Player3rdPersonVehicle_GetDampedSpringDistance(vehicle, info, camDefaultDist) =====
    float G_Player3rdPersonVehicle_GetDampedSpringDistance(uint vehicle, uint vdef, float camDefaultDist)
    {
        const float DeltaMin = 0.001f;
        const float MinLerp = 0.01f;
        var z = Database.Memory;
        int frametime = LevelI32(GL.level_locals_t.frametime);
        uint veh = mem.U32(vehicle + (uint)GL.gentity_t.vehicle);
        float maxSpeed = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.maxSpeed);
        float yawRad = mem.F32(vehicle + GE.r_currentAngles + 4) * (MathF.PI / 180.0f);
        float pitchRad = mem.F32(vehicle + GE.r_currentAngles) * (MathF.PI / 180.0f);
        float cy = MathF.Cos(yawRad), sy = MathF.Sin(yawRad);
        float cp = MathF.Cos(pitchRad), sp = MathF.Sin(pitchRad);
        uint trDelta = vehicle + GL.gentity_t.s + GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trDelta;
        float forwardVel = mem.F32(trDelta + 4) * cp * sy + cp * cy * mem.F32(trDelta) + mem.F32(trDelta + 8) * (-sp);

        float springDist = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraSpringDistance);
        float springTime = z.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraSpringTime);
        if ((springDist <= -DeltaMin || springDist >= DeltaMin) && springTime > 0.0f && maxSpeed > 0.0f && frametime > 0)
        {
            float absDist = MathF.Abs(springDist);
            float ratio = Math.Clamp(forwardVel / maxSpeed, 0.0f, 1.0f);
            float lerp = 0.0f;
            if (frametime > 0)
            {
                float step = ((absDist / (springTime * 1000.0f)) / (frametime * DeltaMin)) * ratio;
                lerp = Math.Clamp(step, MinLerp, 1.0f);
            }
            float target = Math.Clamp(springDist * ratio, -absDist, absDist);
            float lastOffset = mem.F32(veh + GL.vehicle_t.lastViewOffset);
            float nextOffset = (1.0f - lerp) * lastOffset + target * lerp;
            mem.F32(veh + GL.vehicle_t.lastViewOffset) = nextOffset;
            return nextOffset + camDefaultDist;
        }
        return camDefaultDist;
    }

    // ===== g_client_common.cpp 00578450: G_Player3rdPersonVehicle_ThirdPersonViewTrace(vehicle, start, end, contentMask, result) =====
    float G_Player3rdPersonVehicle_ThirdPersonViewTrace(uint vehicle, System.Numerics.Vector3 start, System.Numerics.Vector3 end, int contentMask, out System.Numerics.Vector3 result)
    {
        const float DeltaMin = 0.001f;
        var mins = new System.Numerics.Vector3(-4.0f, -4.0f, -4.0f);
        var maxs = new System.Numerics.Vector3(4.0f, 4.0f, 4.0f);
        var trace = GTraceWorld.HandlerTrace(start, mins, maxs, end, mem.I32(vehicle + GE.s_number), (uint)contentMask);
        if (trace.StartSolid)
        {
            System.Numerics.Vector3 delta = end - start;
            float lenSq = delta.LengthSquared();
            float invLen = lenSq > 0.0f ? 1.0f / MathF.Sqrt(lenSq) : 0.0f;
            result = start + delta * invLen;
            return 0.0f;
        }
        if (trace.Fraction == 1.0f)
        {
            result = end;
            return 1.0f;
        }
        result = trace.Fraction <= DeltaMin ? start : start + (end - start) * trace.Fraction;
        return trace.Fraction;
    }

    // ===== g_client_common.cpp 005789b0: G_GetPlayer3rdPersonVehicleViewOrigin(ps, origin) =====
    System.Numerics.Vector3 G_GetPlayer3rdPersonVehicleViewOrigin(uint ps)
    {
        const float DeltaMin = 0.001f;
        short viewlocked = mem.I16(ps + GL.playerState_s.viewlocked_entNum);
        uint vehicle = T6GameMemory.Ent(viewlocked);
        uint vdef = VehDefOf(mem.U32(vehicle + (uint)GL.gentity_t.vehicle));
        System.Numerics.Vector3 lookAt = G_Player3rdPersonVehicle_GetLookAtPosition(vehicle, vdef);
        System.Numerics.Vector3 angles = G_Player3rdPersonVehicle_GetViewAngles(ps, vehicle, vdef);
        float dist = G_Player3rdPersonVehicle_GetDampedSpringDistance(vehicle, vdef, Database.Memory.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraRange));
        float yawRad = angles.Y * (MathF.PI / 180.0f);
        float pitchRad = angles.X * (MathF.PI / 180.0f);
        float cy = MathF.Cos(yawRad), sy = MathF.Sin(yawRad);
        float cp = MathF.Cos(pitchRad), sp = MathF.Sin(pitchRad);
        float negDist = -dist;
        var desired = new System.Numerics.Vector3(
            cp * cy * negDist + lookAt.X,
            negDist * cp * sy + lookAt.Y,
            (-sp) * negDist + lookAt.Z);
        int contentMask = (Database.Memory.I16(vdef + (uint)T6.Content.Loader.L.VehicleDef.type) == 6 ? 0x280 : 0) + 0x280ea33;
        float frac = G_Player3rdPersonVehicle_ThirdPersonViewTrace(vehicle, lookAt, desired, contentMask, out System.Numerics.Vector3 result);
        if (frac < DeltaMin)
        {
            var vehOrigin = new System.Numerics.Vector3(
                mem.F32(vehicle + GE.r_currentOrigin),
                mem.F32(vehicle + GE.r_currentOrigin + 4),
                mem.F32(vehicle + GE.r_currentOrigin + 8));
            G_Player3rdPersonVehicle_ThirdPersonViewTrace(vehicle, vehOrigin, lookAt, contentMask, out result);
        }
        return result;
    }

    // ===== g_client_common.cpp 00578180: G_GetPlayerVehicleViewOrigin_Internal(ps, origin) =====
    System.Numerics.Vector3 G_GetPlayerVehicleViewOrigin_Internal(uint ps)
    {
        uint tagName = scr_const["tag_barrel"];
        int vehiclePos = mem.I32(ps + GL.playerState_s.vehiclePos);
        short viewlocked = mem.I16(ps + GL.playerState_s.viewlocked_entNum);
        if (vehiclePos >= 1 && vehiclePos <= 4)
            tagName = scr_const[s_vehGunnerBarrelTags[vehiclePos - 1]];
        else if (vehiclePos == 0)
            tagName = scr_const["tag_player"];

        uint vehEnt = T6GameMemory.Ent(viewlocked);
        Span<float> playerMtx = stackalloc float[12];
        if (!G_DObjGetWorldTagMatrix(vehEnt, (ushort)tagName, playerMtx)
            && !G_DObjGetWorldTagMatrix(vehEnt, (ushort)scr_const["tag_player"], playerMtx))
        {
            return new System.Numerics.Vector3(
                mem.F32(ps + GL.playerState_s.origin),
                mem.F32(ps + GL.playerState_s.origin + 4),
                mem.F32(ps + GL.playerState_s.origin + 8) + mem.F32(ps + GL.playerState_s.viewHeightCurrent));
        }

        uint weapon = G_GetPlayerWeapon(ps);
        T6WeaponDef? weapDef = (weapon & 0xff) != 0 ? WeaponDefs.VariantOrNull(weapon)?.WeapDef : null;
        var origin = new System.Numerics.Vector3(playerMtx[9], playerMtx[10], playerMtx[11]);
        if (vehiclePos == 0)
        {
            float height = (mem.U32(ps + GL.playerState_s.eFlags2) & 0x10000000u) == 0
                ? mem.F32(ps + GL.playerState_s.viewHeightCurrent)
                : 0.0f;
            origin = new System.Numerics.Vector3(
                playerMtx[6] * height + origin.X,
                playerMtx[7] * height + origin.Y,
                playerMtx[8] * height + origin.Z);
        }

        System.Numerics.Vector3 ofs = System.Numerics.Vector3.Zero;
        if (weapDef is not null && weapon != 0 && (weapon & 0xff) != 0)
            ofs = BG_CalcVehicleTurretWeaponPosOffset(mem.F32(ps + GL.playerState_s.fWeaponPosFrac), weapDef);
        origin = new System.Numerics.Vector3(
            playerMtx[0] * ofs.X + origin.X + playerMtx[3] * ofs.Y + playerMtx[6] * ofs.Z,
            playerMtx[1] * ofs.X + origin.Y + playerMtx[4] * ofs.Y + playerMtx[7] * ofs.Z,
            playerMtx[2] * ofs.X + origin.Z + playerMtx[5] * ofs.Y + playerMtx[8] * ofs.Z);

        uint veh = mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
        if (veh != 0)
        {
            uint vdef = VehDefOf(veh);
            if (Database.Memory.I32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonDriver) != 0)
            {
                Span<float> viewAngles = [mem.F32(ps + GL.playerState_s.viewangles), mem.F32(ps + GL.playerState_s.viewangles + 4), mem.F32(ps + GL.playerState_s.viewangles + 8)];
                Span<float> viewAxis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis(viewAngles, viewAxis);
                float negRange = -Database.Memory.F32(vdef + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonCameraRange);
                origin = new System.Numerics.Vector3(
                    viewAxis[0] * negRange + origin.X,
                    viewAxis[1] * negRange + origin.Y,
                    viewAxis[2] * negRange + origin.Z);
            }
        }
        return origin;
    }

    // ===== t6mp 0054c770: G_GetPlayerVehicleViewOrigin(ps, origin) (g_client_common.cpp 00578b70) =====
    internal System.Numerics.Vector3 G_GetPlayerVehicleViewOrigin(uint ps)
    {
        if (mem.I32(ps + GL.playerState_s.vehiclePos) == 0)
        {
            uint vehEnt = T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum));
            uint veh = mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
            if (veh != 0 && Database.Memory.I32(VehDefOf(veh) + (uint)T6.Content.Loader.L.VehicleDef.thirdPersonDriver) != 0)
                return G_GetPlayer3rdPersonVehicleViewOrigin(ps);
        }
        return G_GetPlayerVehicleViewOrigin_Internal(ps);
    }

    // ===== t6mp 00505330: CanDamage(targ, inflictor, centerPos, coneAngleCos, coneDirection, contentMask) =====
    // How much of the target the blast at centerPos reaches (0..1): five points of the target (a player: its body plane
    // facing the blast, 1/3 per visible point beyond ... ; anything else: its box centre and four corners) are each traced
    // from centerPos with SV_SightTracePoint, those outside the cone skipped. A player with 4 or 5 visible points takes the
    // full 1.0, with 1..3 a third each; anything else is 1.0 as soon as one point is visible. A missile stuck to the
    // target (tag parent) reaches it fully. radius_damage_debug runs every trace twice (the results of the first pass are
    // dropped).
    internal float CanDamage(uint targ, uint inflictor, float[] centerPos, float coneAngleCos, float[]? coneDirection, uint contentMask)
    {
        int pass1 = 0x3ff;
        if (inflictor != 0)
        {
            if (mem.U16(inflictor + GE.s_eType) == 4)
            {
                uint tagInfo = mem.U32(inflictor + (uint)GL.gentity_t.tagInfo);
                if (tagInfo != 0 && mem.U32(tagInfo) != 0 && mem.U32(tagInfo) == targ)
                    return 1.0f;                                                                // 00505365
            }
            pass1 = mem.I32(inflictor + GE.s_number);
        }
        var context = new SightContext(contentMask, mem.I32(targ + GE.s_number), pass1, StaticModels: true, Locational: true);   // 005704d0, 00558e60
        int hitnum = -1;
        bool debug = DvarBool("radius_damage_debug");                                           // 005053b2
        float[] dest = new float[15];                                                           // five points
        uint client = mem.U32(targ + GE.client);

        bool InCone(ReadOnlySpan<float> point)
        {
            if (coneAngleCos == -1.0f || coneDirection == null)
                return true;
            float dx = point[0] - centerPos[0], dy = point[1] - centerPos[1], dz = point[2] - centerPos[2];
            float len = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            float divisor = !(-len < 0.0f) ? 1.0f : len;
            float inv = 1.0f / divisor;
            float dot = coneDirection[1] * (dy * inv) + (dx * inv) * coneDirection[0] + coneDirection[2] * (dz * inv);
            return !(coneAngleCos > dot);
        }

        void DebugPass()
        {
            if (!debug)
                return;
            for (int i = 0; i < 5; ++i)
            {
                if (InCone(dest.AsSpan(i * 3, 3)))
                    SV_SightTracePoint(ref hitnum, centerPos, dest.AsSpan(i * 3, 3), context);
            }
        }

        uint origin = targ + GE.r_currentOrigin;
        float ox = mem.F32(origin), oy = mem.F32(origin + 4), oz = mem.F32(origin + 8);
        if (client != 0)
        {
            // ---- a player: five points on a vertical plane facing the blast ----
            float[] eye = mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) == 0x3ff
                ? G_GetPlayerBodyViewOrigin(client)                                             // 005053ff 004c7dd0
                : [mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4), mem.F32(client + GL.playerState_s.origin + 8)];
            float halfHeight = (eye[2] - oz) * 0.5f;
            float fx = centerPos[0] - ox, fy = centerPos[1] - oy;
            float len = MathF.Sqrt(fy * fy + fx * fx);
            float inv = !(-len < 0.0f) ? 1.0f : len;
            inv = 1.0f / inv;
            fx *= inv;
            fy *= inv;
            float rx = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(fy) ^ 0x80000000u), ry = fx, rz = inv * 0.0f;
            float cx = (eye[0] + ox) * 0.5f, cy = (eye[1] + oy) * 0.5f, cz = (oz + eye[2]) * 0.5f;
            const float Half = 15.0f;                                                           // ACTOR_NEAR_NODE_DIST (c3a6ec)
            dest[3] = rx * Half + cx;
            dest[4] = ry * Half + cy;
            dest[5] = (rz * Half + cz) + halfHeight;
            dest[0] = cx;
            dest[1] = cy;
            dest[2] = cz;
            dest[6] = dest[3];
            dest[7] = dest[4];
            dest[8] = (rz * Half + cz) - halfHeight;
            dest[9] = cx - rx * Half;
            dest[10] = cy - ry * Half;
            dest[11] = (cz - rz * Half) + halfHeight;
            dest[12] = dest[9];
            dest[13] = dest[10];
            dest[14] = (cz - rz * Half) - halfHeight;
            DebugPass();
            int hits = 0;
            for (int i = 0; i < 5; ++i)
            {
                if (InCone(dest.AsSpan(i * 3, 3)) && SV_SightTracePoint(ref hitnum, centerPos, dest.AsSpan(i * 3, 3), context))
                    ++hits;
            }
            if (hits == 0)
                return 0.0f;
            if (hits > 3)
                return 1.0f;
            return (float)hits * 0.33333334f;                                                   // 3eaaaaab
        }

        // ---- anything else: the box centre and four points around it ----
        float[] mins = new float[3], maxs = new float[3];
        if (mem.U16(targ + GE.classname) == scr_const["script_model"] && mem.U16(targ + GE.model) != 0)
        {
            var dobj=Com_GetServerDObj(mem.I32(targ+GE.s_number))
                ??throw Trap(0x005ca4d0,"CanDamage: script model has no server DObj");
            DObjPhysicsGetBounds(dobj,out var localMin,out var localMax);
            mins[0]=localMin.X;mins[1]=localMin.Y;mins[2]=localMin.Z;
            maxs[0]=localMax.X;maxs[1]=localMax.Y;maxs[2]=localMax.Z;
            for(uint i=0;i<3;++i)
            {
                float position=mem.F32(targ+GE.r_currentOrigin+i*4);
                mins[(int)i]+=position;maxs[(int)i]+=position;
            }
        }
        else
        {
            for(int i=0;i<3;++i)
            {
                mins[i]=mem.F32(targ+AbsMinOffset+(uint)i*4);
                maxs[i]=mem.F32(targ+AbsMaxOffset+(uint)i*4);
            }
        }
        float c0 = (maxs[0] + mins[0]) * 0.5f, c1 = (maxs[1] + mins[1]) * 0.5f, c2 = (maxs[2] + mins[2]) * 0.5f;
        dest[0] = c0;
        dest[1] = c1;
        dest[2] = c2;
        float gx = centerPos[0] - c0, gy = centerPos[1] - c1, gz = centerPos[2] - c2;
        float glen = MathF.Sqrt(gy * gy + gx * gx + gz * gz);
        float ginv = !(-glen < 0.0f) ? 1.0f : glen;
        ginv = 1.0f / ginv;
        gz *= ginv;
        gx *= ginv;
        gy *= ginv;
        if (0.0010000000474974513f > gy * gy + gx * gx)
        {
            gx = 1.0f;
            gy = 0.0f;
            gz = 0.0f;
        }
        float px = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(gy) ^ 0x80000000u);
        float plen = MathF.Sqrt(px * px + gx * gx);
        float pinv = !(-plen < 0.0f) ? 1.0f : plen;
        pinv = 1.0f / pinv;
        float rrx = px * pinv, rry = gx * pinv, rrz = pinv * 0.0f;
        float ux = rrz * gy - rry * gz, uy = rrx * gz - rrz * gx, uz = rry * gx - rrx * gy;
        float tx = maxs[0] - c0, ty = maxs[1] - c1, tz = maxs[2] - c2;
        float rightLen = Abs(tx * rrx) + Abs(ty * rry);
        float upLen = Abs(ty * uy) + Abs(tx * ux) + Abs(tz * uz);
        rrx *= rightLen;
        rry *= rightLen;
        rrz *= rightLen;
        ux *= upLen;
        uy *= upLen;
        uz *= upLen;
        dest[3] = (rrx + c0) + ux;
        dest[4] = (rry + c1) + uy;
        dest[5] = (rrz + c2) + uz;
        dest[6] = (c0 - rrx) + ux;
        dest[7] = (c1 - rry) + uy;
        dest[8] = (c2 - rrz) + uz;
        dest[9] = (rrx + c0) - ux;
        dest[10] = (rry + c1) - uy;
        dest[11] = (rrz + c2) - uz;
        dest[12] = (c0 - rrx) - ux;
        dest[13] = (c1 - rry) - uy;
        dest[14] = (c2 - rrz) - uz;
        DebugPass();
        for (int i = 0; i < 5; ++i)
        {
            if (InCone(dest.AsSpan(i * 3, 3)) && SV_SightTracePoint(ref hitnum, centerPos, dest.AsSpan(i * 3, 3), context))
                return 1.0f;
        }
        return 0.0f;
    }

    static float Abs(float f) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(f) & 0x7fffffffu);

    // ===== t6mp 0082b610: G_GetRadiusDamageDistanceSquared(ent, origin) (usercall: ent in eax, origin in esi) =====
    // A destructible: the nearest of six rotated box face centres; a non-brush entity: its origin; a brush model: the squared
    // distance from the point to its absolute box (each axis outside the box).
    float G_GetRadiusDamageDistanceSquared(ReadOnlySpan<float> origin, uint ent)
    {
        float x, y, z;
        if (mem.U32(ent + (uint)GL.gentity_t.destructible) != 0)
        {
            Span<float> closest=stackalloc float[3];
            G_EntityNearestBoxPoint(ent,origin,closest);
            x=closest[0]-origin[0];y=closest[1]-origin[1];z=closest[2]-origin[2];
        }
        else if (mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) == 0)
        {
            x = mem.F32(ent + GE.r_currentOrigin) - origin[0];                                  // 0082b658
            y = mem.F32(ent + GE.r_currentOrigin + 4) - origin[1];
            z = mem.F32(ent + GE.r_currentOrigin + 8) - origin[2];
        }
        else
        {
            x = AxisOutside(mem.F32(ent + AbsMinOffset), mem.F32(ent + AbsMaxOffset), origin[0]);   // 0082b683
            y = AxisOutside(mem.F32(ent + AbsMinOffset + 4), mem.F32(ent + AbsMaxOffset + 4), origin[1]);
            z = AxisOutside(mem.F32(ent + AbsMinOffset + 8), mem.F32(ent + AbsMaxOffset + 8), origin[2]);
        }
        return y * y + x * x + z * z;                                                           // 0082b718: (y^2 + x^2) + z^2 in this order
    }

    // t6mp 0060dfd0 / recovered g_utils_mp.cpp 00600140. The six-face sampling
    // and strict comparisons (including first-face ties) are retail gameplay.
    void G_EntityNearestBoxPoint(uint ent,ReadOnlySpan<float> origin,Span<float> closest)
    {
        Span<float> axis=stackalloc float[9],centre=stackalloc float[3],half=stackalloc float[3];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent+GE.r_currentAngles),axis);
        for(uint i=0;i<3;++i)
        {
            float min=mem.F32(ent+(uint)(GL.gentity_t.r+GL.entityShared_t.mins)+i*4);
            half[(int)i]=(mem.F32(ent+(uint)(GL.gentity_t.r+GL.entityShared_t.maxs)+i*4)-min)*0.5f;
            centre[(int)i]=min+half[(int)i];
        }
        float best=0;
        Span<float> point=stackalloc float[3];
        // Native order: +X, -X, +Z, -Z, +Y, -Y.
        for(int face=0;face<6;++face)
        {
            int dimension=face<2?0:face<4?2:1;
            float a=centre[0]+half[0]*0.0f,b=centre[1]+half[1]*0.0f,c=centre[2]+half[2]*0.0f;
            float value=(face&1)==0?centre[dimension]+half[dimension]:centre[dimension]-half[dimension];
            if(dimension==0)a=value;else if(dimension==1)b=value;else c=value;
            for(uint i=0;i<3;++i)
                point[(int)i]=(axis[3+(int)i]*b+axis[(int)i]*a)+axis[6+(int)i]*c+mem.F32(ent+GE.r_currentOrigin+i*4);
            float dx=point[0]-origin[0],dy=point[1]-origin[1],dz=point[2]-origin[2];
            float distance=(dy*dy+dx*dx)+dz*dz;
            if(face==0 || distance<best){point.CopyTo(closest);best=distance;}
        }
    }

    /// <summary>The distance of a coordinate outside [min, max] (min - v below it, v - max above it, else 0).</summary>
    static float AxisOutside(float min, float max, float v)
    {
        if (min > v)
            return min - v;
        if (v > max)
            return v - max;
        return 0.0f;
    }

    /// <summary>OnSameTeam (t6mp 00676c60): both are clients and the first one's team (clientState.team, not 0) is the other's.</summary>
    bool OnSameTeam(uint a, uint b)
    {
        uint ca = mem.U32(a + GE.client), cb = mem.U32(b + GE.client);
        if (ca == 0 || cb == 0)
            return false;
        int team = mem.I32(ca + GC.sess_cs + GL.clientState_s.team);
        return team != 0 && team == mem.I32(cb + GC.sess_cs + GL.clientState_s.team);
    }

    /// <summary>The "hit an enemy client" test of G_RadiusDamage (t6mp 00419ef0): the victim takes damage, is not the attacker,
    /// both are clients, the victim's movement type is a live one (&lt; 10), and they are not on the same team.</summary>
    bool RadiusHitsEnemyClient(uint ent, uint attacker)
    {
        if (mem.U8(ent + GE.takedamage) == 0 || ent == attacker)
            return false;
        uint client = mem.U32(ent + GE.client);
        if (client == 0 || mem.U32(attacker + GE.client) == 0)
            return false;
        if (mem.I32(client + GL.playerState_s.pm_type) >= 10)
            return false;
        return !OnSameTeam(ent, attacker);
    }

    // ===== t6mp 0065c680: G_RadiusDamage(origin, inflictor, attacker, innerDamage, outerDamage, radius, coneAngleCos, coneDirection, ignore, mod, weapon) =====
    // Every entity in the box around origin (radius * sqrt 2; a grenade of the shrapnel-span explosion type only 10 units
    // up and down) that takes damage, is not `ignore` and is within `radius` (a player is skipped while level.bPlayerIgnoreRadiusDamage;
    // a missile stuck to a player counts as distance^2 1) is hurt by interpolating from inner to outer damage over the
    // distance, scaled by CanDamage. Returns whether an enemy client was hit.
    internal int G_RadiusDamage(ReadOnlySpan<float> origin, uint inflictor, uint attacker, float innerDamage, float outerDamage, float radius,
        float coneAngleCos, float[]? coneDirection, uint ignore, int mod, uint weapon)
    {
        int hitClient = 0;
        if (attacker == 0)
            return 0;                                                                           // 0065c69a
        if (1.0f > radius)
            radius = 1.0f;                                                                      // 0065c6b9
        float radiusSquared = radius * radius;
        float boxRadius = radius * 1.4142135381698608f;                                         // c146fc
        Span<float> mins = [origin[0] - boxRadius, origin[1] - boxRadius, origin[2] - boxRadius];
        Span<float> maxs = [origin[0] + boxRadius, origin[1] + boxRadius, origin[2] + boxRadius];
        if (weapon != 0 && (weapon & 0xff) != 0 && (weapon & 0xff) <= WeaponDefs.LastParsedWeaponIndex + 1 &&
            WeaponDefs.VariantOrNull(weapon)?.WeapDef is { } def && def.weapType == T6WeapType.WEAPTYPE_GRENADE &&
            def.projExplosion == ProjExplosionShrapnelSpan)
        {
            mins[2] = origin[2] - 10.0f;                                                        // 0065c775 c73d0c
            maxs[2] = origin[2] + 10.0f;
        }
        List<int> list = SV_AreaEntities(mins, maxs, -1);                                       // 0065c7af 005ea190
        foreach (int number in list)
        {
            uint ent = T6GameMemory.Ent(number);
            if (ent == ignore || mem.U8(ent + GE.takedamage) == 0)
                continue;                                                                       // 0065c7ea..0065c7fe
            uint entClient = mem.U32(ent + GE.client);
            if (entClient != 0 && LevelI32(GL.level_locals_t.bPlayerIgnoreRadiusDamage) != 0)   // level.bPlayerIgnoreRadiusDamage (02367dc0)

                continue;                                                                       // 0065c80e
            float dist;
            if (entClient != 0 && inflictor != 0 && mem.U16(inflictor + GE.s_eType) == 4 &&
                mem.U32(inflictor + (uint)GL.gentity_t.tagInfo) is var tagInfo && tagInfo != 0 && mem.U32(tagInfo) != 0 && mem.U32(tagInfo) == ent)
                dist = 1.0f;                                                                    // 0065c841
            else
                dist = G_GetRadiusDamageDistanceSquared(origin, ent);                           // 0065c84d 0082b610
            if (!(dist < radiusSquared))
                continue;                                                                       // 0065c852
            float points = (1.0f - MathF.Sqrt(dist) / radius) * (innerDamage - outerDamage) + outerDamage;   // 0065c876..0065c8a2
            if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
            {
                // 0065c8aa..0065c8f4: the script scales and applies it (CodeCallback_VehicleRadiusDamage; GVehicleDamage.cs).
                Scr_VehicleRadiusDamage(ent, inflictor, attacker, (int)points, innerDamage, outerDamage, 5, mod, weapon, origin.ToArray(),
                    radius, coneAngleCos, coneDirection, 0);                                    // 0065c8f4 00627e40
                continue;                                                                       // 0065c8f9
            }
            float damageScale = CanDamage(ent, inflictor, origin.ToArray(), coneAngleCos, coneDirection, 0x802013);   // 0065c91d 00505330
            float shield = G_GetShieldBlastDamageProtection(ent, origin);                       // 0065c928 0069fc70
            if (shield > 0.0f)
            {
                G_AddShieldSplashDamageEvent(ent, points, damageScale);                         // 0065c965 004d6e30
                damageScale = (1.0f - shield) * damageScale;
            }
            if (!(damageScale > 0.0f))
                continue;                                                                       // 0065c98f
            if (RadiusHitsEnemyClient(ent, attacker))
                hitClient = 1;                                                                  // 0065c99e 00419ef0
            float[] dir =
            [
                mem.F32(ent + GE.r_currentOrigin) - origin[0],
                mem.F32(ent + GE.r_currentOrigin + 4) - origin[1],
                (mem.F32(ent + GE.r_currentOrigin + 8) - origin[2]) + 24.0f,                    // c73d10
            ];
            int damage = (int)(damageScale * points);
            if (mem.U32(ent + (uint)GL.gentity_t.destructible) != 0)
            {
                points = DestructibleRadiusDamage(ent, origin, innerDamage, outerDamage, radius, mod, attacker, weapon);
                if (DvarBool("tu12_destructible_entity_radius_damage_fix"))
                    damage = DestructibleCvtt(damageScale * points);
            }
            if (entClient != 0 && shield > 0.0f)
                G_ShieldNotifyAndDamage(ent, inflictor, attacker, dir, origin.ToArray(), damage, 0x85, mod, weapon, 0);   // 0065ca80..0065cac0 004ca570
            else
                G_Damage(ent, inflictor, attacker, dir, origin.ToArray(), damage, 5, mod, weapon, HitLocNone, 0, 0, 0, 0);   // 0065caf7 004bb630
        }
        PortOmitted(0x004fd3f0, "DynEntSv_RadiusDamage", "no dynamic entities are spawned");
        GlassSv_RadiusDamage(origin, radius, coneAngleCos, coneDirection, innerDamage, outerDamage, mod);   // 0065cbae 006cdc30 (t6zm 00427360)
        return hitClient;
    }

    // ===== t6mp 0069fc70: G_GetShieldBlastDamageProtection(ent, origin) =====
    // 0 for anything but a player with a deployed riot shield (otherFlags 0x80) without the perk 25 (and the weapon's perk). The
    // protection is a dvar picked by how squarely the shield faces the blast: within 30 degrees (cos 0.966), 60 (0.866), 120 (0.5),
    // 180 (0). The first comparison is on the x87 value 00661330 leaves; the others on its float.
    float G_GetShieldBlastDamageProtection(uint ent, ReadOnlySpan<float> origin)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0 || PlayerHasPerk(client, 0x19))
            return 0.0f;                                                                        // 0069fc7e..0069fca9
        if ((mem.U32(client + GL.playerState_s.otherFlags) & 0x80) == 0)
            return 0.0f;                                                                        // 0069fcb5
        double facing = ShieldFacingDot(ent, origin);                                           // 0069fcc5 00661330
        float facingFloat = (float)facing;                                                      // 0069fcca
        if (facing > (double)0.966f)
            return DvarFloat("shieldBlastDamageProtection_30");                                 // 0069fcce..0069fce6 [c77ce8]
        if (facingFloat > 0.866f)
            return DvarFloat("shieldBlastDamageProtection_60");                                 // 0069fcf7..0069fd07 [bd0e34]
        if (facingFloat > 0.5f)
            return DvarFloat("shieldBlastDamageProtection_120");                                // 0069fd12..0069fd21 [bd2234]
        if (facingFloat > 0.0f)
            return DvarFloat("shieldBlastDamageProtection_180");                                // 0069fd2c..0069fd3c
        return 0.0f;                                                                            // 0069fd47
    }

    // ===== t6mp 00661330: the shield tag's forward axis against the direction from the shield to the point =====
    // -1 without the shield tag. The direction is normalised in SSE floats; the three products and two sums are x87 (53 bits).
    double ShieldFacingDot(uint ent, ReadOnlySpan<float> point)
    {
        Span<float> m = stackalloc float[12];
        if (!G_GetShieldTagMatrix(ent, m))
            return (double)-1.0f;                                                               // 0066136f [c26a30]
        float dx = point[0] - m[9], dy = point[1] - m[10], dz = point[2] - m[11];               // 0066137d..00661397
        float inverse = T6PmoveShared.InverseLength((dx * dx + dy * dy) + dz * dz, out _);      // 0066139d..006613e0
        dx *= inverse;
        dy *= inverse;
        dz *= inverse;
        return ((double)m[0] * (double)dx + (double)m[1] * (double)dy) + (double)m[2] * (double)dz;   // 006613dc..00661419
    }

    // ===== t6mp 004d6e30: G_AddShieldSplashDamageEvent(ent, points, scale) =====
    // Event 0x42 on the shield bearer with the blast's damage (the x87 product truncated, at most 0x3ffffff as an unsigned value).
    void G_AddShieldSplashDamageEvent(uint ent, float points, float scale)
    {
        double product = (double)points * (double)scale;                                        // 004d6e33..004d6e37
        uint parm = double.IsNaN(product) || product >= 9.2233720368547758e18 || product < -9.2233720368547758e18
            ? 0u : unchecked((uint)(long)product);                                              // 004d6e51 fistp qword (truncating): the low dword
        if (parm > 0x3ffffff)
            parm = 0x3ffffff;                                                                   // 004d6e5b
        G_AddEvent(ent, 0x42, (int)parm);                                                       // 004d6e6f 005ce0f0
    }

    // ===== t6mp 0084f700: GScr_RadiusDamageInternal(inflictor) -- radiusdamage(origin, radius, innerDamage, outerDamage [, attacker [, mod [, weapon]]]) =====
    // The attacker defaults to the world entity, the means of death to MOD_EXPLOSIVE, the weapon to 0xff; the method form passes
    // the entity as inflictor and as the entity to ignore. level.bPlayerIgnoreRadiusDamage is set from its latch for the call.
    void GScr_RadiusDamageInternal(uint inflictor)
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 0084f714 006be970
        float radius = (float)GscVm.Scr_GetFloat(inst, 1);                                      // 0084f71d 00581e50
        float innerDamage = (float)GscVm.Scr_GetFloat(inst, 2);
        float outerDamage = (float)GscVm.Scr_GetFloat(inst, 3);
        uint attacker = WorldEntity;
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count > 4 && GscVm.Scr_GetType(inst, 4) != 0)
            attacker = SpawnScrGetEntity(4);                                                    // 0084f766 00443170
        int mod = Mod.Explosive;
        if (count > 5 && GscVm.Scr_GetType(inst, 5) != 0)
            mod = G_MeansOfDeathFromScriptParam(5);                                             // 0084f796 0059dd70
        uint weapon = 0xff;
        if (count > 6 && GscVm.Scr_GetType(inst, 6) != 0)
            weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 6)));                   // 0084f7c8 0054e990 -> 006f80f0
        LevelI32(GL.level_locals_t.bPlayerIgnoreRadiusDamage) = LevelI32(GL.level_locals_t.bPlayerIgnoreRadiusDamageLatched);   // 0084f81e
        try
        {
            G_RadiusDamage(origin, inflictor, attacker, innerDamage, outerDamage, radius, 1.0f, null, inflictor, mod, weapon);   // 0084f824 0065c680
        }
        finally
        {
            LevelI32(GL.level_locals_t.bPlayerIgnoreRadiusDamage) = 0;                           // 0084f82f
        }
    }
}
