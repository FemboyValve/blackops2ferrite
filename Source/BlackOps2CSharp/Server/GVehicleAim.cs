using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// Vehicle turret and gunner turret aim (Docs/T6VehiclePort.md, group 4): VEH_UpdateAim and VEH_UpdateGunnerAim as
// Scr_Vehicle_Think runs them every think, with the bone matrix and angle helpers they call. Transcribed from the t6mp
// bodies; the dedicated server's CIL_library\source_part132.cpp names them.
//
// The aim state lives in the entity state the client poses the model from: s.lerp.u.vehicle.gunPitch / gunYaw (shorts at
// entity +0x6e / +0x70, angle * 65536 / 360) for the main turret and gunnerAngles[4] (pitch, yaw short pairs at entity
// +0x5c) for the gunners. The server poses its own DObj from the same shorts (Scr_Vehicle_Controller, GVehicleWeapons.cs),
// which is what the barrel and flash tag positions below read.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>SHORT2ANGLE (t6mp 00c1f394: 0x3bb40168 = 360 / 65536).</summary>
    static readonly float VehShortToAngle = BitConverter.UInt32BitsToSingle(0x3bb40168);

    /// <summary>s.lerp.u.vehicle: gunnerAngles[4] (pitch, yaw shorts; entity +0x5c), gunPitch (+0x6e), gunYaw (+0x70).</summary>
    const uint VehGunnerAngles = VehLerp + 8, VehGunPitch = VehLerp + 0x1a, VehGunYaw = VehLerp + 0x1c;

    /// <summary>vehicle_t.gunnerTargets[4] (+0x594, 0x2c each): valid (+0), targetEnt (+8), targetOrigin (+0x10), targetOffset (+0x1c).</summary>
    const int VehGunnerTargetSize = 0x2c, VGT_valid = 0, VGT_targetEnt = 8, VGT_targetOrigin = 0x10, VGT_targetOffset = 0x1c;

    static uint VehGunnerTarget(uint veh, int gunner) => veh + VH.gunnerTargets + (uint)(gunner * VehGunnerTargetSize);
    static uint VehGunnerTurret(uint veh, int gunner) => veh + VH.gunnerTurrets + (uint)(gunner * VTU.Size);

    /// <summary>ANGLE2SHORT as the aim code computes it (t6mp 00401750; inlined at 0085f5f8): the single-precision floor of
    /// angle * (65536 / 360) + 0.5, truncated to an int.</summary>
    static int VehAngleToShortF(float angle) => (int)T6Angles.SseFloor(angle * AngleToShortScale + 0.5f);

    /// <summary>AngleNormalize180, the function (t6mp 004def60): the product a * (1 / 360) stays on the x87 stack for the
    /// floor while its float copy is what the floor is subtracted from; the result is still on the stack (the caller stores
    /// it as a float).</summary>
    static double VehAngleNormalize180X87(float angle)
    {
        double p = (double)angle * (double)T6PmoveShared.Inv360;
        float x = (float)p;
        return ((double)x - Math.Floor(p + 0.5)) * 360.0;
    }

    /// <summary>The SSE AngleNormalize180 the aim code inlines (e.g. t6mp 0085f514..0085f56a): t = a * (1 / 360);
    /// (t - floor(t + 0.5)) * 360 with the 2^23 floor.</summary>
    static float VehAngleNormalize180Sse(float angle)
    {
        float t = angle * T6PmoveShared.Inv360;
        return (t - T6Angles.SseFloor(t + 0.5f)) * 360.0f;
    }

    // ===== t6mp 004b9ac0: MatrixTranspose(in, out) =====
    static void VehMatrixTranspose(ReadOnlySpan<float> m, Span<float> result)
    {
        result[0] = m[0]; result[1] = m[3]; result[2] = m[6];
        result[3] = m[1]; result[4] = m[4]; result[5] = m[7];
        result[6] = m[2]; result[7] = m[5]; result[8] = m[8];
    }

    // ===== t6mp 005b11f0: MatrixMultiply(in1, in2, out) =====
    // out[i][j] = (in1[i][0] * in2[0][j] + in1[i][1] * in2[1][j]) + in1[i][2] * in2[2][j].
    static void VehMatrixMultiply(ReadOnlySpan<float> in1, ReadOnlySpan<float> in2, Span<float> result)
    {
        for (int i = 0; i < 3; ++i)
        {
            for (int j = 0; j < 3; ++j)
                result[i * 3 + j] = in1[i * 3] * in2[j] + in1[i * 3 + 1] * in2[3 + j] + in1[i * 3 + 2] * in2[6 + j];
        }
    }

    // ===== t6mp 0041d1f0: G_DObjGetWorldBoneIndexMatrix(ent, boneIndex, mat, 0) =====
    // The bone's model-space matrix (the quaternion with its transWeight, G_DObjCalcBone 00573d70) through the entity's
    // axis (AnglesToAxis 004d01f0) and origin: the same composition as G_DObjGetWorldTagMatrix (00527810), by bone index.
    void G_DObjGetWorldBoneIndexMatrix(uint ent, int boneIndex, Span<float> result)
    {
        T6DObjAnimMat bone = ServerDObjBoneSample(ent, boneIndex);
        Quaternion q = bone.Rotation;
        float xw = q.X * bone.TransWeight, xx = q.X * xw, yw = q.Y * bone.TransWeight;
        float zw = q.Z * bone.TransWeight, zz = q.Z * zw, wz = q.W * zw;
        float xy = q.Y * xw, wx = q.W * xw, yz = q.Z * yw, yy = q.Y * yw;
        Span<float> local = stackalloc float[12], world = stackalloc float[12], angles = stackalloc float[3];
        local[0] = 1f - (zz + yy); local[1] = wz + xy; local[2] = q.Z * xw - q.W * yw;
        local[3] = xy - wz; local[4] = 1f - (zz + xx); local[5] = yz + wx;
        local[6] = q.W * yw + q.Z * xw; local[7] = yz - wx; local[8] = 1f - (yy + xx);
        local[9] = bone.Translation.X; local[10] = bone.Translation.Y; local[11] = bone.Translation.Z;
        for (int i = 0; i < 3; ++i)
            angles[i] = mem.F32(ent + GE.r_currentAngles + (uint)i * 4);
        GscBuiltinsCommon.AnglesToAxis(angles, world);
        for (int i = 0; i < 3; ++i)
            world[9 + i] = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
        LinkMultiply43(local, world, result);
    }

    /// <summary>TEST SEAM (GVehicleAimTests.cs replaying Tests/VehicleOracle/aim_oracle.py): the barrel position (3 floats) and
    /// the turret base matrix (12 floats) the aim code reads, instead of the entity's DObj.</summary>
    internal float[]? TestVehAimBarrel, TestVehAimBase;

    void VehAimBonePos(uint ent, int bone, out Vector3 position)
    {
        if (TestVehAimBarrel is { } seam)
            position = new Vector3(seam[0], seam[1], seam[2]);
        else
            G_DObjGetWorldBoneIndexPos(ent, bone, out position);                                // 00693470
    }

    void VehAimBoneMatrix(uint ent, int bone, Span<float> matrix)
    {
        if (TestVehAimBase is { } seam)
            seam.CopyTo(matrix);
        else
            G_DObjGetWorldBoneIndexMatrix(ent, bone, matrix);                                   // 0041d1f0
    }

    // ===== t6mp 0085ee80: VEH_PredictPlayerPosition(ent in ecx, ps in eax, out) (server 00608f20) =====
    // Where the player is one server frame ahead: BG_EvaluateTrajectory (0047f7a0) of the linear trajectory
    // {trBase = the entity origin, trDelta = ps.velocity, trTime = now} at now + 50.
    void VEH_PredictPlayerPosition(uint ent, uint client, Span<float> result)
    {
        Span<float> start = [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)];
        Span<float> delta = [mem.F32(client + GL.playerState_s.velocity), mem.F32(client + GL.playerState_s.velocity + 4),
            mem.F32(client + GL.playerState_s.velocity + 8)];
        Linear(start, delta, (float)50 * TrajectoryDeltaMin, result);
    }

    /// <summary>The owner entity of a vehicle (r.ownerNum, entity +0x14c), 0 when it has none (e.g. t6mp 0085f0a6).</summary>
    uint VehOwnerEntity(uint ent)
    {
        ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
        return ownerNum == 0 ? 0 : T6GameMemory.Ent(ownerNum - 1);
    }

    /// <summary>owner->client for the reads that follow an owner test: retail dereferences it without a test (a vehicle
    /// owned by a non-client entity reads a NULL client there).</summary>
    uint VehOwnerClient(uint owner, uint address)
    {
        uint client = mem.U32(owner + GE.client);
        if (client == 0)
            throw Trap(address, $"the owner (entity {mem.I32(owner + GE.s_number)}) of a vehicle is not a client (retail reads its NULL client)");
        return client;
    }

    // ===== t6mp 0085ef00: VEH_UpdateAim(ent) (server 00608fa0) =====
    // Without a turret target (vehicle_t.hasTarget), or dead without a sentient, the turret state steps down. Else the
    // target point is the target vector, or the target entity's origin (a client's: predicted one frame ahead) plus the
    // target offset. A model without tag_barrel has nothing to turn.
    //
    // The wanted direction from the barrel is taken into the frame of the turret base (tag_turret_base's world matrix,
    // else the vehicle's angles). The yaw and pitch then move toward it at turretRotRate * turretRotScale degrees a second
    // (LinearTrackAngle 005a6ed0 over the 50 ms think); a driver in the vehicle (the owner client in seat 0) aiming a
    // target vector snaps instead: the yaw for a def that locks the turret to the view, both angles for a helicopter.
    // Unless the def is remote controlled the angles are clamped to the def's turret view limits. The result is stored
    // in the entity state shorts. Then the notifies: "turret_rotate_moving" while the turret is 2 degrees or more away
    // on an axis the clamp did not limit, "turret_rotate_stopped" two thinks after it stopped; "turret_on_target" inside
    // the on-target range (turretOnTargetRange, 1 degree when unset), followed by "turret_on_vistarget" when nothing
    // stands between the barrel and a target entity, else "turret_no_vis"; outside the range "turret_not_on_target" and
    // "turret_no_vis".
    void VEH_UpdateAim(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        if (mem.I32(veh + VH.hasTarget) == 0 || (mem.I32(ent + GE.health) <= 0 && mem.U32(ent + (uint)GL.gentity_t.sentient) == 0))
        {
            VehTurretStateDecay(veh + VH.turret);                                               // 0085f916
            return;
        }
        Span<float> targetPos = stackalloc float[3];
        int targetNum = mem.I32(veh + VH.targetEnt);
        uint targetEnt = 0;
        if (targetNum == 0x3ff)
        {
            for (uint i = 0; i < 3; ++i)
                targetPos[(int)i] = mem.F32(veh + VH.targetOrigin + i * 4);
        }
        else
        {
            targetEnt = T6GameMemory.Ent(targetNum);
            uint targetClient = mem.U32(targetEnt + GE.client);
            if (targetClient != 0)
            {
                Span<float> predicted = stackalloc float[3];
                VEH_PredictPlayerPosition(targetEnt, targetClient, predicted);                  // 0085efa8 0085ee80
                for (uint i = 0; i < 3; ++i)
                    targetPos[(int)i] = mem.F32(veh + VH.targetOffset + i * 4) + predicted[(int)i];
            }
            else
            {
                for (uint i = 0; i < 3; ++i)
                    targetPos[(int)i] = mem.F32(veh + VH.targetOffset + i * 4) + mem.F32(targetEnt + GE.r_currentOrigin + i * 4);
            }
        }
        int barrel = mem.I32(veh + VH.boneIndex + VT.barrel);
        if (barrel < 0)
            return;                                                                             // 0085f032
        VehAimBonePos(ent, barrel, out Vector3 barrelPos);                                      // 0085f03f 00693470
        Span<float> baseAngles = stackalloc float[3];
        int turretBase = mem.I32(veh + VH.boneIndex + VT.turret_base);
        if (turretBase != -1)
        {
            Span<float> baseMatrix = stackalloc float[12];
            VehAimBoneMatrix(ent, turretBase, baseMatrix);                                      // 0085f05d 0041d1f0
            GscBuiltinsCommon.AxisToAngles(baseMatrix[..9], baseAngles);                        // 0085f072 005f4590
        }
        else
        {
            for (uint i = 0; i < 3; ++i)
                baseAngles[(int)i] = mem.F32(veh + VH.phys + VP.angles + i * 4);
        }
        uint owner = VehOwnerEntity(ent);
        // 0085f0dd: the owner client drives from seat 0 (ps.vehiclePos, client + 0x478) and the target is a vector: the
        // direction is the vector's, the yaw of a def that is no helicopter is the driver's view yaw. (g_vehicleDebug 2
        // draws lines here and at the end, 0062b460: both end in 00909e90, t6mp's empty stub, and change nothing.)
        Span<float> dir = stackalloc float[3];
        Span<float> angles = stackalloc float[3];
        bool driverAims = owner != 0 && mem.I32(VehOwnerClient(owner, 0x0085f0e5) + GL.playerState_s.vehiclePos) == 0 && targetNum == 0x3ff;
        if (driverAims)
        {
            dir[0] = mem.F32(veh + VH.targetOrigin) - barrelPos.X;
            dir[1] = mem.F32(veh + VH.targetOrigin + 4) - barrelPos.Y;
            dir[2] = mem.F32(veh + VH.targetOrigin + 8) - barrelPos.Z;
            VehVec3Normalize(dir);                                                              // 0085f149 004299a0
            GscVmMath.vectoangles(dir, angles);                                                 // 0085f15a 005cd2a0
            if (z.I16(def + VD.type) != VEH_TYPE_HELICOPTER)
                angles[1] = mem.F32(mem.U32(owner + GE.client) + GL.playerState_s.viewangles + 4);   // 0085f195
            angles[2] = 0.0f;
        }
        else
        {
            // 0085f1d4: the same normalisation inline ((y * y + x * x) + z * z, a zero length divides by 1).
            float dx = targetPos[0] - barrelPos.X, dy = targetPos[1] - barrelPos.Y, dz = targetPos[2] - barrelPos.Z;
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            float scale = 1.0f / (-length >= 0.0f ? 1.0f : length);
            dir[0] = dx * scale;
            dir[1] = dy * scale;
            dir[2] = dz * scale;
            GscVmMath.vectoangles(dir, angles);                                                 // 0085f26d
        }
        // 0085f275: the wanted axis in the base's frame: target * transpose(base).
        Span<float> targetAxis = stackalloc float[9], baseAxis = stackalloc float[9], transposed = stackalloc float[9], localAxis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, targetAxis);                                     // 0085f282 004d01f0
        GscBuiltinsCommon.AnglesToAxis(baseAngles, baseAxis);                                   // 0085f297
        VehMatrixTranspose(baseAxis, transposed);                                               // 0085f2ac 004b9ac0
        VehMatrixMultiply(targetAxis, transposed, localAxis);                                   // 0085f2c9 005b11f0
        GscBuiltinsCommon.AxisToAngles(localAxis, angles);                                      // 0085f2db 005f4590
        uint phys = veh + VH.phys;
        float currentYaw = (float)mem.I16(ent + VehGunYaw) * VehShortToAngle - mem.F32(phys + VP.angles + 4) + mem.F32(phys + VP.prevAngles + 4);
        float rate = z.F32(def + VD.turretRotRate) * mem.F32(veh + VH.turretRotScale);
        float newPitch = LinearTrackAngle(angles[0], (float)mem.I16(ent + VehGunPitch) * VehShortToAngle, rate, 0.05f);   // 0085f358 005a6ed0
        float newYaw = LinearTrackAngle(angles[1], currentYaw, z.F32(def + VD.turretRotRate) * mem.F32(veh + VH.turretRotScale), 0.05f);   // 0085f3a0
        bool ownerDrives = owner != 0 && mem.I32(VehOwnerClient(owner, 0x0085f3d4) + GL.playerState_s.vehiclePos) == 0;
        bool afterLock = true;
        if (z.I32(def + VD.turretLockTurretToPlayerView) != 0 || VehLockTurretToPlayerViewDvar())   // 0085f3b0, 0085f3c0 00478710
        {
            if (owner == 0)
                afterLock = false;                                                              // 0085f3d2 -> 0085f449
            else if (ownerDrives)
                newYaw = (float)VehAngleNormalize180X87(angles[1]);                             // 0085f3ef 004def60
        }
        if (afterLock && ownerDrives && z.I16(def + VD.type) == VEH_TYPE_HELICOPTER)
        {
            newPitch = (float)VehAngleNormalize180X87(angles[0]);                               // 0085f425
            newYaw = (float)VehAngleNormalize180X87(angles[1]);                                 // 0085f439
        }
        float trackedPitch = newPitch, trackedYaw = newYaw;
        if (z.I32(def + VD.remoteControl) == 0)
        {
            // 0085f468: pitch in [-vertSpanUp, vertSpanDown], yaw in [-horizSpanRight, horizSpanLeft] (the upper test first).
            uint limits = def + VD.turretViewLimits;
            newPitch = VehClamp(newPitch, -z.F32(limits + 8), z.F32(limits + 0xc));
            newYaw = VehClamp(newYaw, -z.F32(limits + 4), z.F32(limits));
        }
        float clampedPitchBy = VehAngleNormalize180Sse(trackedPitch - newPitch);                // 0085f510..0085f572
        float clampedYawBy = VehAngleNormalize180Sse(trackedYaw - newYaw);                      // 0085f578..0085f5e2
        // 0085f4f1 / 0085f5e8: a def that drives on walls (nitrousVehParams.m_drive_on_walls, def + 0x62c) keeps yaw 0.
        float storedYaw = z.U8(def + VD.nitrousVehParams + L.VehicleParameter.m_drive_on_walls) != 0 ? 0.0f : newYaw;
        mem.I16(ent + VehGunYaw) = (short)VehAngleToShortF(storedYaw);                          // 0085f6a0
        mem.I16(ent + VehGunPitch) = (short)VehAngleToShortF(newPitch);                         // 0085f6b4
        // 0085f6d9: AnglesSubtract (00403b30) of the wanted angles and the stored ones; the absolute pitch and yaw errors.
        float errPitch = MathF.Abs(VehAngleNormalize180Sse(angles[0] - newPitch));
        float errYaw = MathF.Abs(VehAngleNormalize180Sse(angles[1] - storedYaw));
        uint turret = veh + VH.turret;
        if ((!(2.0f > errPitch) && clampedPitchBy == 0.0f) || (!(2.0f > errYaw) && clampedYawBy == 0.0f))
        {
            VehNotify(ent, "turret_rotate_moving", 0);                                          // 0085f74a
            mem.I32(turret + VTU.turretState) = 2;
        }
        else
        {
            int state = mem.I32(turret + VTU.turretState);
            if (state == 2)
                mem.I32(turret + VTU.turretState) = 1;
            else if (state == 1)
            {
                VehNotify(ent, "turret_rotate_stopped", 0);                                     // 0085f782
                mem.I32(turret + VTU.turretState) = 0;
            }
        }
        float range = mem.F32(turret + VTU.turretOnTargetRange);
        if (range == 0.0f)
            range = 1.0f;                                                                       // 0085f7b5
        if (!(range > errPitch) || !(range > errYaw))
        {
            VehNotify(ent, "turret_not_on_target", 0);                                          // 0085f8e0
            VehNotify(ent, "turret_no_vis", 0);                                                 // 0085f8f0
            return;
        }
        VehNotify(ent, "turret_on_target", 0);                                                  // 0085f7f1
        if (targetEnt == 0)
        {
            VehNotify(ent, "turret_no_vis", 0);                                                 // 0085f8cb
            return;
        }
        // 0085f81a: turretHitNum = -1; with any visibility through the smoke (SV_FX_GetVisibility 00466730 above 0) the
        // locational trace (0058fc10, mask 0x2809c03, the bullet priority map 00d4cff4) from the barrel to the target point:
        // nothing hit, or the target entity itself, is 0.
        mem.I32(veh + VH.turretHitNum) = -1;
        var start = barrelPos;
        var end = new Vector3(targetPos[0], targetPos[1], targetPos[2]);
        if (SV_FX_GetVisibility(start, end) > 0.0f)
        {
            T6Trace trace = G_LocationalTrace(start, end, mem.I32(ent + GE.s_number), 0x2809c03, priorityMap: true, allowChildren: true);   // 0085f855 0058fc10
            if (trace.Fraction >= 1.0f || (trace.HitType == T6TraceHitType.Entity && trace.HitId == mem.I32(targetEnt + GE.s_number)))
                mem.I32(veh + VH.turretHitNum) = 0;
        }
        VehNotify(ent, mem.I32(veh + VH.turretHitNum) == 0 ? "turret_on_vistarget" : "turret_no_vis", 0);   // 0085f8a3 / 0085f8b6
    }

    Dvar? vehLockTurretDvar_;
    /// <summary>vehLockTurretToPlayerView (t6mp 0324d62c).</summary>
    bool VehLockTurretToPlayerViewDvar() => Dvars.Dvar_GetBool(vehLockTurretDvar_ ??= Dvar("vehLockTurretToPlayerView"));

    // ===== t6mp 0085f950: VEH_UpdateGunnerAim(ent, gunner in esi) (server 00609a70) =====
    // Nothing while connecting paths. A dead vehicle's gunner turret state steps down. The gunner's target point is its
    // target vector, or its target entity's origin plus the offset; a gunner without a barrel bone has nothing to aim.
    //
    // The player on the gun is the occupant of seat gunner + 1, or the driver for the def's driver-controlled gun. A
    // client there who is not leaning, on a gun without a script target, aims with his view angles (the gunner rest
    // angles while ps.eFlags 0x10000 is set); a gun with a script target aims from its barrel at the target point; any
    // other gun keeps its angles. View and target angles are taken into the vehicle's frame. A player's angles are
    // taken as they are (the pitch wrapped), any other gun turns at gunnerRotRate; the driver-controlled gun is clamped
    // to its weapon's arcs around the rest angles. The entity state shorts take the result (for a player on a gun that
    // is not the driver's: the rest angles plus his view angles). The turret state is "moving" while an axis the clamp
    // did not limit is 0.05 degrees or more away; two thinks after it stopped "turret_rotate_stopped" is notified with
    // the gunner index; inside the gunner's on-target range (when set) "gunner_turret_on_target".
    void VEH_UpdateGunnerAim(uint ent, int gunner)
    {
        if (DvarInt("g_connectpaths") != 0)
            return;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        uint turret = VehGunnerTurret(veh, gunner);
        if (mem.I32(ent + GE.health) <= 0)
        {
            VehTurretStateDecay(turret);                                                        // 0085f9ae
            return;
        }
        uint pitchShort = ent + VehGunnerAngles + (uint)gunner * 4, yawShort = pitchShort + 2;
        Span<float> current = [(float)mem.I16(pitchShort) * VehShortToAngle, (float)mem.I16(yawShort) * VehShortToAngle, 0.0f];
        uint target = VehGunnerTarget(veh, gunner);
        Span<float> targetPos = stackalloc float[3];
        int targetNum = mem.I32(target + VGT_targetEnt);
        if (targetNum == 0x3ff)
        {
            for (uint i = 0; i < 3; ++i)
                targetPos[(int)i] = mem.F32(target + VGT_targetOrigin + i * 4);
        }
        else
        {
            uint targetEnt = T6GameMemory.Ent(targetNum);
            for (uint i = 0; i < 3; ++i)
                targetPos[(int)i] = mem.F32(targetEnt + GE.r_currentOrigin + i * 4) + mem.F32(target + VGT_targetOffset + i * 4);
        }
        int barrel = mem.I32(veh + VH.boneIndex + VT.gunnerTags + (uint)(gunner * GL.VehicleGunnerTags.Size) + GL.VehicleGunnerTags.barrel);
        if (barrel < 0)
            return;                                                                             // 0085fabc
        uint restAngles = def + VD.gunnerRestAngles + (uint)gunner * 8;
        bool driverGun = z.I32(def + VD.driverControlledGunPos) == gunner;
        uint occupant = VEH_GetSeatOccupantEntity(veh, gunner + 1);                             // 0085fac7 004156a0
        if (occupant == 0 && driverGun)
            occupant = VEH_GetSeatOccupantEntity(veh, 0);                                       // 0085fae3
        uint client = occupant == 0 ? 0 : mem.U32(occupant + GE.client);
        bool scriptTarget = mem.I32(target + VGT_valid) != 0;
        Span<float> desired = stackalloc float[3];
        bool toVehicleFrame;
        if (client != 0 && mem.F32(client + GL.playerState_s.leanf) == 0.0f && !scriptTarget)
        {
            if ((mem.U32(client + GL.playerState_s.eFlags) & 0x10000) != 0)
            {
                desired[0] = z.F32(restAngles);                                                 // 0085fc7e
                desired[1] = z.F32(restAngles + 4);
                desired[2] = 0.0f;
                toVehicleFrame = false;
            }
            else
            {
                desired[0] = mem.F32(client + GL.playerState_s.viewangles);                     // 0085fb35
                desired[1] = mem.F32(client + GL.playerState_s.viewangles + 4);
                desired[2] = 0.0f;
                toVehicleFrame = true;
            }
        }
        else if (scriptTarget)
        {
            VehAimBonePos(ent, barrel, out Vector3 barrelPos);                                  // 0085fcc6 00693470
            Span<float> dir = [targetPos[0] - barrelPos.X, targetPos[1] - barrelPos.Y, targetPos[2] - barrelPos.Z];
            VehVec3Normalize(dir);                                                              // 0085fd06 004299a0
            GscVmMath.vectoangles(dir, desired);                                                // 0085fd17 005cd2a0
            toVehicleFrame = true;
        }
        else
        {
            desired[0] = current[0];                                                            // 0085fd54
            desired[1] = current[1];
            desired[2] = 0.0f;
            toVehicleFrame = false;
        }
        if (toVehicleFrame)
        {
            // 0085fb5d: desired * transpose(vehicle axis).
            Span<float> vehAngles = [mem.F32(veh + VH.phys + VP.angles), mem.F32(veh + VH.phys + VP.angles + 4), mem.F32(veh + VH.phys + VP.angles + 8)];
            Span<float> vehAxis = stackalloc float[9], transposed = stackalloc float[9], desiredAxis = stackalloc float[9], localAxis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(vehAngles, vehAxis);                                 // 0085fb94
            VehMatrixTranspose(vehAxis, transposed);                                            // 0085fba9
            GscBuiltinsCommon.AnglesToAxis(desired, desiredAxis);                               // 0085fbbb
            VehMatrixMultiply(desiredAxis, transposed, localAxis);                              // 0085fbd8
            GscBuiltinsCommon.AxisToAngles(localAxis, desired);                                 // 0085fbea
        }
        // 0085fbf2: AnglesSubtract (00403b30) of the wanted and the current angles.
        float errPitch = MathF.Abs(VehAngleNormalize180Sse(desired[0] - current[0]));
        float errYaw = MathF.Abs(VehAngleNormalize180Sse(desired[1] - current[1]));
        float newPitch, newYaw;
        if (client != 0 && !scriptTarget)
        {
            newPitch = (float)VehAngleNormalize180X87(desired[0]);                              // 0085fc61 004def60
            newYaw = desired[1];
        }
        else
        {
            float rate = z.F32(def + VD.gunnerRotRate);
            newPitch = LinearTrackAngle(desired[0], current[0], rate, 0.05f);                   // 0085fda1 005a6ed0
            newYaw = LinearTrackAngle(desired[1], current[1], rate, 0.05f);                     // 0085fddd
        }
        float trackedPitch = newPitch, trackedYaw = newYaw;
        if (driverGun)
        {
            // 0085fe10: around the rest angles, the pitch in [-topArc, bottomArc] and the yaw in [-rightArc, leftArc] of the
            // gunner weapon (the clamp 00679250 between two AngleNormalize180 calls, all on the x87 stack up to each store).
            T6WeaponDef weapDef = WeaponDefs.Def((uint)(z.U16(def + VD.gunnerWeaponIndex + (uint)gunner * 2) & 0xff));   // 0085f999 005846f0
            float rest0 = z.F32(restAngles), rest1 = z.F32(restAngles + 4);
            float pitchOff = (float)VehAngleNormalize180X87(newPitch - rest0);
            newPitch = (float)VehAngleNormalize180X87((float)((double)VehClamp(pitchOff, -weapDef.topArc, weapDef.bottomArc) + (double)rest0));
            float yawOff = (float)VehAngleNormalize180X87(newYaw - rest1);
            newYaw = (float)VehAngleNormalize180X87((float)((double)VehClamp(yawOff, -weapDef.rightArc, weapDef.leftArc) + (double)rest1));
        }
        // 0085ff02: a player on a gun that is not the driver's (the byte 00d519c8 is 1 in the image and has no writer).
        if (client != 0 && !driverGun)
        {
            mem.I16(pitchShort) = (short)VehAngleToShortF(z.F32(restAngles) + mem.F32(client + GL.playerState_s.viewangles));          // 0085ff44 00401750
            mem.I16(yawShort) = (short)VehAngleToShortF(z.F32(restAngles + 4) + mem.F32(client + GL.playerState_s.viewangles + 4));    // 0085ff71
        }
        else
        {
            mem.I16(pitchShort) = (short)VehAngleToShortF(newPitch);                            // 00860063
            mem.I16(yawShort) = (short)VehAngleToShortF(newYaw);                                // 00860068
        }
        float clampedPitchBy = VehAngleNormalize180Sse(trackedPitch - newPitch);                // 0086006f..008600de
        float clampedYawBy = VehAngleNormalize180Sse(trackedYaw - newYaw);                      // 00860085..00860149
        if ((!(0.05f > errPitch) && clampedPitchBy == 0.0f) || (!(0.05f > errYaw) && clampedYawBy == 0.0f))
            mem.I32(turret + VTU.turretState) = 2;                                              // 0086017a
        else
        {
            int state = mem.I32(turret + VTU.turretState);
            if (state == 2)
                mem.I32(turret + VTU.turretState) = 1;
            else if (state == 1)
            {
                GscVm.Scr_AddInt(inst, gunner);                                                 // 008601ac 00523b50
                VehNotify(ent, "turret_rotate_stopped", 1);                                     // 008601bc
                mem.I32(turret + VTU.turretState) = 0;
            }
        }
        float range = mem.F32(turret + VTU.turretOnTargetRange);
        if (range != 0.0f && range > errPitch && range > errYaw)
        {
            GscVm.Scr_AddInt(inst, gunner);                                                     // 008601f4
            VehNotify(ent, "gunner_turret_on_target", 1);                                       // 00860204
        }
    }
}
