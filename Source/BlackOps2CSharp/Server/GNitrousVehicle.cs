using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using VD = T6.Content.Loader.L.VehicleDef;
using VDP = T6.Content.Loader.L.VehicleParameter;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// Deterministic server-side Nitrous wheeled / tracked vehicle simulation
// (rc_car_medium_mp, ai_tank_drone_mp, ai_tank_drone_nondrivable_mp, etc.).
//
// Transcribed from retail:
//   - Engine/src/Physics/nitrous_vehicle.cpp (init, _setup_wheels, update_parms,
//     frame_prolog_all_systems, update_steering, update_braking_and_acceleration,
//     _update_gravity, pause_physics, remove_vehicle)
//   - Engine/src/Physics/nitrous_vehicle_controller.cpp (UpdateControls,
//     UpdateControlsDefault, UpdateControlsTank, UpdateScriptVehicleControl)
//   - Game/Server/src/Vehicle/g_vehicle_part02.cpp (VEH_UpdateNitrousPosition 006162f0)
//   - Engine/src/Physics/phys_main.cpp (Phys_ObjAddForce)
//
// Each active Nitrous vehicle owns a backing slot in `mem` at
// NitrousVehiclePoolAddress + slot * NitrousVehicleSlotSize so existing server
// readers that inspect `veh->nitrousVehicle` directly (e.g. GVehicleDamage.cs
// reading `m_vehicle_def` at +0x25c, or flags at +0x26c) observe valid retail
// offsets without modifying any existing file.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- Backing memory layout for veh->nitrousVehicle ----
    /// <summary>Synthetic server memory region for NitrousVehicle[16] structs (outside retail 0x02xxxxxx globals).</summary>
    internal const uint NitrousVehiclePoolAddress = 0x7fc00000;
    internal const int NitrousVehicleSlotSize = 0x300;
    /// <summary>NitrousVehicle.m_vehicle_def (+0x25c, read by GVehicleDamage.cs:60).</summary>
    internal const uint NitrousOffsetVehicleDef = 0x25c;
    /// <summary>NitrousVehicle.m_flags (+0x26c, bit 0 = paused).</summary>
    internal const uint NitrousOffsetFlags = 0x26c;

    // ---- NitrousVehicle.m_flags bits (retail nitrous_vehicle.cpp) ----
    internal const uint NitrousFlagPaused = 0x0001;
    internal const uint NitrousFlagScriptGoal = 0x0004;
    internal const uint NitrousFlagPathConstraint = 0x0080;
    internal const uint NitrousFlagOnPath = 0x0100;
    internal const uint NitrousFlagLaunched = 0x0800;
    internal const uint NitrousFlagInitialized = 0x2000;
    internal const uint NitrousFlagBoost = 0x10000;

    // ---- NitrousVehicle.m_server_notify_flags bits (g_vehicle_part02.cpp:2766-2808) ----
    internal const uint NitrousNotifyCollision = 0x01;
    internal const uint NitrousNotifyInAir = 0x02;
    internal const uint NitrousNotifyLanded = 0x04;
    internal const uint NitrousNotifySuspLimit = 0x08;
    internal const uint NitrousNotifyEngineStutter = 0x10;
    internal const uint NitrousNotifyGoal = 0x20;
    internal const uint NitrousNotifyStuck = 0x40;

    // ---- rigid_body_constraint_wheel.m_wheel_flags bits (nitrous_vehicle.cpp:3475-3512) ----
    internal const uint WheelFlagColliding = 0x01;
    internal const uint WheelFlagWallHit = 0x02;
    internal const uint WheelFlagSteerable = 0x08;
    internal const uint WheelFlagDriven = 0x10;
    internal const uint WheelFlagHandbrake = 0x20;
    internal const uint WheelFlagBraking = 0x40;
    internal const uint WheelFlagSpiderBot = 0x80;

    // ---- TractionType (VehicleParameter.m_traction_type) ----
    const int TractionFront = 0, TractionBack = 1, TractionAllWd = 2;

    // ---- Trace mask for wheel raycasts & chassis sweeps ----
    const uint NitrousTraceMask = 0x00810211u;
    const float NitrousRadToDeg = 57.2957795f;
    const float NitrousDegToRad = 0.0174532925f;
    const float NitrousDefaultGravity = 800.0f;

    /// <summary>Per-wheel runtime state for a Nitrous vehicle (up to 6 wheels).</summary>
    internal struct NitrousWheelState
    {
        public bool Active;
        public uint Flags;
        public Vector3 LocalAttach;
        public Vector3 WorldContact;
        public Vector3 HitNormal;
        public float Compression;
        public float PrevCompression;
        public float SuspensionLength;
        public bool OnGround;
        public int SurfaceType;
        public float WheelYaw;
        public float SteerAngleRad;
        public float SpinAngle;
    }

    /// <summary>Managed simulation state for one active Nitrous vehicle slot.</summary>
    internal sealed class NitrousVehicleState
    {
        public int SlotIndex;
        public uint MemAddress;
        public int EntNum;
        public uint VehAddr;
        public uint DefAddr;
        public int VehicleType;
        public int CameraMode;
        public bool IsFourWheelSteering;

        public uint Flags;
        public uint ServerNotifyFlags;

        // Cached VehicleParameter (def + VD.nitrousVehParams + VDP.*)
        public float SpeedMax;
        public float AccelMax;
        public float ReverseScale;
        public float SteerAngleMax;
        public float SteerAngleSpeedScale;
        public float SteerSpeed;
        public float WheelRadius;
        public float SuspSpringK;
        public float SuspDampK;
        public float SuspAdj;
        public float SuspHardLimit;
        public float SuspMinHeight;
        public float TireFricFwd;
        public float TireFricSide;
        public float TireFricSideMax;
        public float TireFricBrake;
        public float TireFricHandBrake;
        public float BodyMass;
        public float RollStability;
        public float PitchStability;
        public float PitchRollResistance;
        public float YawResistance;
        public float UprightStrength;
        public float TireDampCoast;
        public float TireDampBrake;
        public float TireDampHand;
        public float AutoHandBrakeMinSpeed;
        public int TractionType;
        public Vector3 BBoxMin;
        public Vector3 BBoxMax;
        public Vector3 MassCenterOffset;
        public float JumpForce;
        public bool DriveOnWalls;
        public float LinearDragScale;
        public float AngularDragScale;
        public float DefRotRateDeg;

        // Rigid-body kinematics
        public Vector3 Position;
        public Vector3 Angles;          // pitch, yaw, roll (degrees)
        public Vector3 Velocity;        // world linear velocity (inches/sec)
        public Vector3 AngularVelocity; // pitch, yaw, roll angular velocity (rad/sec)
        public Vector3 Gravity;         // world gravity acceleration vector
        public Vector3 Inertia;
        public Vector3 InvInertia;
        public float Wheelbase;
        public float TrackWidth;

        // Control & state
        public float ForwardVel;
        public float SteerFactor;
        public float SteerScale;
        public float SteerCurrentAngle; // radians
        public float Throttle;
        public float Brake;
        public float HandBrake;
        public float ScriptBrake;
        public float SpeedScale;
        public float StoppedTime;
        public float StuckTime;
        public Vector3 StuckPosition;

        // Script goal state (NitrousVehicleController)
        public Vector3 ScriptGoalPos;
        public float ScriptGoalRadius;
        public float ScriptGoalSpeed;
        public bool StopAtGoal;

        // Wheels (up to 6: FL, FR, BL, BR, ML, MR)
        public int WheelCount;
        public int NumCollidingWheels;
        public int PrevCollidingWheels;
        public readonly NitrousWheelState[] Wheels = new NitrousWheelState[6];

        // Last collision event info
        public int CollisionEntNum;
        public int CollisionSurfType;
        public float CollisionIntensity;
        public Vector3 CollisionHitPos;
        public Vector3 CollisionHitNormal;
    }

    readonly NitrousVehicleState?[] nitrousVehicles_ = new NitrousVehicleState?[MaxVehicles];
    bool nitrousPoolMapped_;
    Dvar? vehGravityMultDvar_;

    /// <summary>
    /// Optional test seam: overrides world trace queries for Nitrous wheel raycasts and chassis sweeps.
    /// Signature: (start, mins, maxs, end, passEntityNum, mask) -> T6Trace.
    /// </summary>
    internal Func<Vector3, Vector3, Vector3, Vector3, int, uint, T6Trace>? NitrousTraceOverride { get; set; }

    void MapNitrousPool()
    {
        if (nitrousPoolMapped_)
            return;
        mem.MapGlobal(NitrousVehiclePoolAddress, MaxVehicles * NitrousVehicleSlotSize, "g_nitrous_vehicles[16]");
        nitrousPoolMapped_ = true;
    }

    /// <summary>Looks up the managed NitrousVehicleState for an entity (null if not a Nitrous vehicle).</summary>
    internal NitrousVehicleState? NitrousStateOf(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (veh == 0)
            return null;
        uint addr = mem.U32(veh + VH.nitrousVehicle);
        if (addr == 0)
            return null;
        return NitrousStateByAddress(addr);
    }

    NitrousVehicleState? NitrousStateByAddress(uint addr)
    {
        if (addr < NitrousVehiclePoolAddress)
            return null;
        uint offset = addr - NitrousVehiclePoolAddress;
        if (offset % (uint)NitrousVehicleSlotSize != 0)
            return null;
        int slot = (int)(offset / (uint)NitrousVehicleSlotSize);
        return (uint)slot < (uint)MaxVehicles ? nitrousVehicles_[slot] : null;
    }

    void SyncNitrousMemHeader(NitrousVehicleState st)
    {
        mem.U32(st.MemAddress + NitrousOffsetVehicleDef) = st.DefAddr;
        mem.U32(st.MemAddress + NitrousOffsetFlags) = st.Flags;
    }

    // ===== t6mp 0048a5a0 / server 00732030 + 0072eb80: NitrousVehicle::add_vehicle + init =====
    /// <summary>
    /// Allocates and initializes a Nitrous rigid-body vehicle for <paramref name="ent"/> using
    /// <c>VehicleDef.nitrousVehParams</c> from <paramref name="defIndex"/>. Stores the backing
    /// address into <c>veh->nitrousVehicle</c> and returns it.
    /// </summary>
    internal uint NitrousAddVehicle(uint ent, int defIndex)
    {
        MapNitrousPool();
        uint veh = VehicleOf(ent);
        uint existing = mem.U32(veh + VH.nitrousVehicle);
        if (existing != 0 && NitrousStateByAddress(existing) != null)
            return existing;

        int slot = -1;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            if (nitrousVehicles_[i] == null)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            throw Com_Error(1, $"NitrousAddVehicle: hit max Nitrous vehicle count [{MaxVehicles}]\n");

        uint memAddr = NitrousVehiclePoolAddress + (uint)(slot * NitrousVehicleSlotSize);
        mem.Clear(memAddr, NitrousVehicleSlotSize);

        XMemory z = Database.Memory;
        uint def = VehDef(defIndex);
        uint p = def + VD.nitrousVehParams;

        var st = new NitrousVehicleState
        {
            SlotIndex = slot,
            MemAddress = memAddr,
            EntNum = mem.I32(ent + GE.s_number),
            VehAddr = veh,
            DefAddr = def,
            VehicleType = z.I16(def + VD.type),
            CameraMode = z.I16(def + VD.cameraMode),
            IsFourWheelSteering = z.I32(def + VD.isFourWheelSteering) != 0,
            Flags = NitrousFlagInitialized,
            SpeedScale = 1.0f,
            SteerScale = 1.0f,
            CollisionEntNum = EntityNone,
        };

        // Read VehicleParameter from zone memory (def + VD.nitrousVehParams) with safe defaults for zeroed fields.
        st.SpeedMax = z.F32(p + VDP.m_speed_max);
        if (st.SpeedMax <= 0.0f)
            st.SpeedMax = z.F32(def + VD.maxSpeed);
        if (st.SpeedMax <= 0.0f)
            st.SpeedMax = 352.0f; // 20 mph fallback

        st.AccelMax = z.F32(p + VDP.m_accel_max);
        if (st.AccelMax <= 0.0f)
            st.AccelMax = z.F32(def + VD.accel);
        if (st.AccelMax <= 0.0f)
            st.AccelMax = 250.0f;

        st.ReverseScale = z.F32(p + VDP.m_reverse_scale);
        if (st.ReverseScale <= 0.0f)
            st.ReverseScale = 0.5f;

        st.SteerAngleMax = z.F32(p + VDP.m_steer_angle_max);
        if (st.SteerAngleMax <= 0.0f)
            st.SteerAngleMax = 0.55f;
        // Retail stores m_steer_angle_max in radians (typical 0.3..1.0); if authored in degrees (> pi), convert.
        if (st.SteerAngleMax > MathF.PI)
            st.SteerAngleMax *= NitrousDegToRad;

        st.SteerAngleSpeedScale = z.F32(p + VDP.m_steer_angle_speed_scale);
        st.SteerSpeed = z.F32(p + VDP.m_steer_speed);
        if (st.SteerSpeed <= 0.0f)
            st.SteerSpeed = 4.0f;

        st.WheelRadius = z.F32(p + VDP.m_wheel_radius);
        if (st.WheelRadius <= 0.0f)
            st.WheelRadius = 8.0f;

        st.SuspSpringK = z.F32(p + VDP.m_susp_spring_k);
        if (st.SuspSpringK <= 0.0f)
            st.SuspSpringK = 80.0f;

        st.SuspDampK = z.F32(p + VDP.m_susp_damp_k);
        if (st.SuspDampK <= 0.0f)
            st.SuspDampK = 12.0f;

        st.SuspAdj = z.F32(p + VDP.m_susp_adj);
        st.SuspHardLimit = z.F32(p + VDP.m_susp_hard_limit);
        if (st.SuspHardLimit <= 0.0f)
            st.SuspHardLimit = st.WheelRadius * 1.5f;

        st.SuspMinHeight = z.F32(p + VDP.m_susp_min_height);
        st.TireFricFwd = z.F32(p + VDP.m_tire_fric_fwd);
        if (st.TireFricFwd <= 0.0f)
            st.TireFricFwd = 1.5f;

        st.TireFricSide = z.F32(p + VDP.m_tire_fric_side);
        if (st.TireFricSide <= 0.0f)
            st.TireFricSide = 4.0f;

        st.TireFricSideMax = z.F32(p + VDP.m_tire_fric_side_max);
        if (st.TireFricSideMax <= 0.0f)
            st.TireFricSideMax = 1e6f;

        st.TireFricBrake = z.F32(p + VDP.m_tire_fric_brake);
        if (st.TireFricBrake <= 0.0f)
            st.TireFricBrake = 2.0f;

        st.TireFricHandBrake = z.F32(p + VDP.m_tire_fric_hand_brake);
        if (st.TireFricHandBrake <= 0.0f)
            st.TireFricHandBrake = 1.0f;

        st.BodyMass = z.F32(p + VDP.m_body_mass);
        if (st.BodyMass <= 0.0f)
            st.BodyMass = 100.0f;

        st.RollStability = z.F32(p + VDP.m_roll_stability);
        st.PitchStability = z.F32(p + VDP.m_pitch_stability);
        if (st.PitchStability <= 0.0f)
            st.PitchStability = st.RollStability;

        st.PitchRollResistance = z.F32(p + VDP.m_pitch_roll_resistance);
        st.YawResistance = z.F32(p + VDP.m_yaw_resistance);
        st.UprightStrength = z.F32(p + VDP.m_upright_strength);
        st.TireDampCoast = z.F32(p + VDP.m_tire_damp_coast);
        if (st.TireDampCoast <= 0.0f)
            st.TireDampCoast = 0.35f;

        st.TireDampBrake = z.F32(p + VDP.m_tire_damp_brake);
        if (st.TireDampBrake <= 0.0f)
            st.TireDampBrake = 2.5f;

        st.TireDampHand = z.F32(p + VDP.m_tire_damp_hand);
        if (st.TireDampHand <= 0.0f)
            st.TireDampHand = 3.0f;

        st.AutoHandBrakeMinSpeed = z.F32(p + VDP.m_auto_hand_brake_min_speed);
        st.TractionType = z.I32(p + VDP.m_traction_type);
        st.BBoxMin = new Vector3(z.F32(p + VDP.m_bbox_min), z.F32(p + VDP.m_bbox_min + 4), z.F32(p + VDP.m_bbox_min + 8));
        st.BBoxMax = new Vector3(z.F32(p + VDP.m_bbox_max), z.F32(p + VDP.m_bbox_max + 4), z.F32(p + VDP.m_bbox_max + 8));
        if (st.BBoxMin == Vector3.Zero && st.BBoxMax == Vector3.Zero)
        {
            uint phys = veh + VH.phys;
            st.BBoxMin = new Vector3(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8));
            st.BBoxMax = new Vector3(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8));
            if (st.BBoxMin == Vector3.Zero && st.BBoxMax == Vector3.Zero)
            {
                st.BBoxMin = new Vector3(-20.0f, -14.0f, 0.0f);
                st.BBoxMax = new Vector3(20.0f, 14.0f, 18.0f);
            }
        }
        st.MassCenterOffset = new Vector3(z.F32(p + VDP.m_mass_center_offset), z.F32(p + VDP.m_mass_center_offset + 4), z.F32(p + VDP.m_mass_center_offset + 8));
        st.JumpForce = z.F32(p + VDP.m_jump_force);
        st.DriveOnWalls = z.U8(p + VDP.m_drive_on_walls) != 0;
        st.LinearDragScale = z.F32(p + VDP.m_linear_drag_scale);
        st.AngularDragScale = z.F32(p + VDP.m_angular_drag_scale);
        st.DefRotRateDeg = z.F32(def + VD.rotRate);
        if (st.DefRotRateDeg <= 0.0f)
            st.DefRotRateDeg = 120.0f;

        // Compute box inertia tensor (matching nuge::calc_box_inertia in update_parms).
        Vector3 dims = Vector3.Max(st.BBoxMax - st.BBoxMin, new Vector3(4.0f, 4.0f, 4.0f));
        float m12 = st.BodyMass / 12.0f;
        float ix = MathF.Max(m12 * (dims.Y * dims.Y + dims.Z * dims.Z), 1.0f);
        float iy = MathF.Max(m12 * (dims.X * dims.X + dims.Z * dims.Z), 1.0f);
        float iz = MathF.Max(m12 * (dims.X * dims.X + dims.Y * dims.Y), 1.0f);
        st.Inertia = new Vector3(ix, iy, iz);
        st.InvInertia = new Vector3(1.0f / ix, 1.0f / iy, 1.0f / iz);

        // Initial pose from entity.
        st.Position = new Vector3(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
        st.Angles = new Vector3(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8));
        st.StuckPosition = st.Position;
        st.Gravity = new Vector3(0.0f, 0.0f, -NitrousGetGravityMagnitude());

        NitrousSetupWheels(ent, veh, st);

        nitrousVehicles_[slot] = st;
        mem.U32(veh + VH.nitrousVehicle) = memAddr;
        SyncNitrousMemHeader(st);
        return memAddr;
    }

    float NitrousGetGravityMagnitude()
    {
        float mult = Dvars.Dvar_GetFloat(vehGravityMultDvar_ ??= Dvar("phys_vehicleGravityMultiplier"));
        if (mult <= 0.0f)
            mult = 1.0f;
        return NitrousDefaultGravity * mult;
    }

    // ===== NitrousVehicle::_setup_wheels + update_parms wheel flag setup =====
    void NitrousSetupWheels(uint ent, uint veh, NitrousVehicleState st)
    {
        int expectedWheels = st.VehicleType == VEH_TYPE_TANK ? 6 : 4;
        uint wheelBones = veh + VH.boneIndex + VT.wheel;
        bool hasDobj = Com_GetServerDObj(st.EntNum) != null;
        int activeCount = 0;

        float halfL = MathF.Max((st.BBoxMax.X - st.BBoxMin.X) * 0.4f, 8.0f);
        float halfW = MathF.Max((st.BBoxMax.Y - st.BBoxMin.Y) * 0.45f, 6.0f);
        float wheelZ = st.BBoxMin.Z + st.WheelRadius;

        for (int i = 0; i < 6; ++i)
        {
            int bone = mem.I32(wheelBones + (uint)i * 4);
            bool active = false;
            Vector3 localPos = Vector3.Zero;

            if (hasDobj && bone >= 0)
            {
                localPos = G_DObjGetLocalBoneIndexMatrix(ent, bone).Translation;
                active = true;
            }
            else if (i < expectedWheels)
            {
                // Fallback synthetic wheel layout when the DObj lacks wheel bones.
                float x = i is 0 or 1 ? halfL : i is 2 or 3 ? -halfL : 0.0f;
                float y = (i & 1) == 0 ? halfW : -halfW; // even = left (+Y), odd = right (-Y)
                localPos = new Vector3(x, y, wheelZ);
                active = true;
            }

            if (!active)
            {
                st.Wheels[i] = default;
                continue;
            }

            // Wheel flags from NitrousVehicle::update_parms (nitrous_vehicle.cpp:3475-3512).
            uint flags = WheelFlagBraking;
            if (st.VehicleType == VEH_TYPE_TANK || st.IsFourWheelSteering || i is 0 or 1 or 4 or 5)
                flags |= WheelFlagSteerable;
            if (st.CameraMode == 6)
                flags |= WheelFlagSpiderBot;
            if (i is 2 or 3)
                flags |= WheelFlagHandbrake;

            if (st.TractionType == TractionFront)
            {
                if (i is 0 or 1)
                    flags |= WheelFlagDriven;
            }
            else if (st.TractionType == TractionBack)
            {
                if (i is 2 or 3)
                    flags |= WheelFlagDriven;
            }
            else
            {
                // TRACTION_TYPE_ALL_WD (2) or tank default: all wheels driven.
                flags |= WheelFlagDriven;
            }

            st.Wheels[i] = new NitrousWheelState
            {
                Active = true,
                Flags = flags,
                LocalAttach = new Vector3(localPos.X, localPos.Y, localPos.Z - st.SuspAdj + st.WheelRadius),
                HitNormal = Vector3.UnitZ,
                SuspensionLength = st.SuspHardLimit,
            };
            ++activeCount;
        }

        st.WheelCount = activeCount;
        if (st.Wheels[0].Active && st.Wheels[2].Active)
            st.Wheelbase = MathF.Max(MathF.Abs(st.Wheels[0].LocalAttach.X - st.Wheels[2].LocalAttach.X), 8.0f);
        else
            st.Wheelbase = MathF.Max(halfL * 2.0f, 8.0f);

        if (st.Wheels[0].Active && st.Wheels[1].Active)
            st.TrackWidth = MathF.Max(MathF.Abs(st.Wheels[0].LocalAttach.Y - st.Wheels[1].LocalAttach.Y), 6.0f);
        else
            st.TrackWidth = MathF.Max(halfW * 2.0f, 6.0f);
    }

    // ===== t6mp 006f5990 / server 007320e0: NitrousVehicle::remove_vehicle =====
    /// <summary>Releases the Nitrous vehicle slot owned by <paramref name="ent"/> and clears <c>veh->nitrousVehicle</c>.</summary>
    internal void NitrousRemoveVehicle(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (veh == 0)
            return;
        uint addr = mem.U32(veh + VH.nitrousVehicle);
        if (addr == 0)
            return;
        NitrousVehicleState? st = NitrousStateByAddress(addr);
        if (st != null)
        {
            nitrousVehicles_[st.SlotIndex] = null;
            mem.Clear(st.MemAddress, NitrousVehicleSlotSize);
        }
        mem.U32(veh + VH.nitrousVehicle) = 0;
    }

    // ===== t6mp 00577a30 / server 0072f650: NitrousVehicle::pause_physics =====
    /// <summary>Pauses or unpauses Nitrous simulation for <paramref name="ent"/>.</summary>
    internal void NitrousPausePhysics(uint ent, bool pause)
    {
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null)
            return;
        if (pause)
        {
            st.Flags |= NitrousFlagPaused;
            st.Velocity = Vector3.Zero;
            st.AngularVelocity = Vector3.Zero;
            st.ForwardVel = 0.0f;
        }
        else
        {
            st.Flags &= ~NitrousFlagPaused;
        }
        SyncNitrousMemHeader(st);
    }

    /// <summary>Sets driver throttle / steering / brake / handbrake inputs on a Nitrous vehicle.</summary>
    internal void NitrousSetDriverInput(uint ent, float throttle, float steer, float brake = 0.0f, float handBrake = 0.0f)
    {
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null)
            return;
        st.Throttle = Math.Clamp(throttle, -1.0f, 1.0f);
        st.SteerFactor = Math.Clamp(steer, -1.0f, 1.0f);
        st.Brake = Math.Clamp(brake, 0.0f, 1.0f);
        st.HandBrake = Math.Clamp(handBrake, 0.0f, 1.0f);
    }

    /// <summary>
    /// Applies a retail usercmd-style tank tread input (forwardMove/rightMove in [-127, 127]), matching
    /// NitrousVehicleController::UpdateControlsTank (nitrous_vehicle_controller.cpp:896).
    /// </summary>
    internal void NitrousSetTankControls(uint ent, sbyte forwardMove, sbyte rightMove)
    {
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null)
            return;

        const float deadzone = 15.0f;
        const float invRange = 1.0f / (127.0f - deadzone);

        float fwd = -forwardMove;
        float absFwd = MathF.Abs(fwd);
        float f3 = absFwd >= deadzone ? (absFwd - deadzone) * invRange * (fwd > 0.0f ? 1.0f : -1.0f) : 0.0f;

        float rgt = rightMove;
        float absRgt = MathF.Abs(rgt);
        float f4 = absRgt >= deadzone ? (absRgt - deadzone) * invRange * (rgt > 0.0f ? 1.0f : -1.0f) : 0.0f;

        float mag = MathF.Sqrt(f4 * f4 + f3 * f3);
        float steer = 0.0f;
        if (mag > 0.0f)
        {
            float ratio = f4 / mag;
            float sign = ratio < 0.0f ? -1.0f : 1.0f;
            steer = -(ratio * ratio * sign);
            if (MathF.Abs(steer) < 0.98f)
                steer *= 0.5f;
        }

        float throttle = Math.Clamp(-f3, -1.0f, 1.0f);
        if ((st.ForwardVel < 0.0f && throttle > 0.0f) || (st.ForwardVel > 0.0f && throttle < 0.0f))
            steer = -steer;

        st.SteerFactor = Math.Clamp(steer, -1.0f, 1.0f);
        st.SteerScale = 1.0f;
        st.Throttle = throttle;
        st.Brake = 0.0f;
        st.HandBrake = 0.0f;
    }

    // ===== Phys_ObjAddForce / CG_PhysLaunch -> NitrousApplyImpulse =====
    /// <summary>
    /// Applies a linear and optional off-center angular impulse to a Nitrous vehicle.
    /// Matches <c>Phys_ObjAddForce</c> (<c>phys_main.cpp:1605</c>): unpauses if paused,
    /// transforms impulse &amp; offset from vehicle local space when <paramref name="isRelative"/> is true,
    /// and adds <c>J / mass</c> to linear velocity and <c>I^-1 * (r x J)</c> to angular velocity.
    /// </summary>
    internal void NitrousApplyImpulse(uint ent, Vector3 impulse, Vector3 hitOffset, bool isRelative)
    {
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null)
            return;

        if ((st.Flags & NitrousFlagPaused) != 0)
        {
            st.Flags &= ~NitrousFlagPaused;
            SyncNitrousMemHeader(st);
        }

        T6View.AngleVectors(st.Angles, out Vector3 forward, out Vector3 right, out Vector3 up);
        Vector3 left = -right;

        Vector3 worldImpulse = impulse;
        Vector3 worldArm = hitOffset;
        if (isRelative)
        {
            worldImpulse = forward * impulse.X + left * impulse.Y + up * impulse.Z;
            worldArm = forward * hitOffset.X + left * hitOffset.Y + up * hitOffset.Z;
        }

        float invMass = 1.0f / MathF.Max(st.BodyMass, 1.0f);
        // Scale impulse by inverse mass (clamped so light/heavy defs stay numerically stable).
        st.Velocity += worldImpulse * invMass;
        st.ForwardVel = Vector3.Dot(st.Velocity, forward);
        st.Flags |= NitrousFlagLaunched;

        if (worldArm.LengthSquared() > 1e-6f)
        {
            Vector3 worldTorqueImpulse = Vector3.Cross(worldArm, worldImpulse);
            // Project torque impulse into local frame (roll = forward, pitch = left, yaw = up).
            float rollImp = Vector3.Dot(worldTorqueImpulse, forward) * st.InvInertia.X;
            float pitchImp = Vector3.Dot(worldTorqueImpulse, left) * st.InvInertia.Y;
            float yawImp = Vector3.Dot(worldTorqueImpulse, up) * st.InvInertia.Z;
            st.AngularVelocity += new Vector3(pitchImp, yawImp, rollImp);
        }

        // Mirror immediate velocity change into vehicle_t.phys so same-frame readers see it immediately.
        uint phys = st.VehAddr + VH.phys;
        mem.F32(phys + VP.vel) = st.Velocity.X;
        mem.F32(phys + VP.vel + 4) = st.Velocity.Y;
        mem.F32(phys + VP.vel + 8) = st.Velocity.Z;
        mem.F32(st.VehAddr + VH.speed) = st.ForwardVel;
        SyncNitrousMemHeader(st);
    }

    /// <summary>Reads the current wheel contact / suspension / surface state for a Nitrous vehicle.</summary>
    internal bool NitrousGetWheelState(uint ent, int wheelIndex, out NitrousWheelState state)
    {
        state = default;
        if ((uint)wheelIndex >= 6u)
            return false;
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null || !st.Wheels[wheelIndex].Active)
            return false;
        state = st.Wheels[wheelIndex];
        return true;
    }

    T6Trace NitrousTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntNum)
    {
        if (NitrousTraceOverride is { } ov)
            return ov(start, mins, maxs, end, passEntNum, NitrousTraceMask);
        return GTraceWorld.HandlerTrace(start, mins, maxs, end, passEntNum, NitrousTraceMask);
    }

    // ===== Deterministic Nitrous rigid-body + suspension step =====
    /// <summary>
    /// Advances a Nitrous vehicle by <paramref name="dt"/> seconds using deterministic sub-stepping,
    /// raycast wheel suspension springs/dampers, steering, throttle/brake/handbrake/drift,
    /// tank tread turning (VEH_TYPE_TANK), gravity, drag, and chassis sweep collision.
    /// </summary>
    internal void NitrousStepVehicle(uint ent, float dt = VehFrameTime)
    {
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null || (st.Flags & NitrousFlagPaused) != 0 || dt <= 0.0f)
            return;

        const int substeps = 2;
        float subDt = dt / substeps;
        float gravMag = NitrousGetGravityMagnitude();
        float maxYawVelRad = st.DefRotRateDeg * NitrousDegToRad;

        for (int step = 0; step < substeps; ++step)
        {
            T6View.AngleVectors(st.Angles, out Vector3 forward, out Vector3 right, out Vector3 up);
            Vector3 left = -right;

            // 1. Update steering angle toward target (NitrousVehicle::update_steering).
            float speedFrac = Math.Clamp(st.Velocity.Length() / MathF.Max(st.SpeedMax, 1.0f), 0.0f, 1.0f);
            st.SteerScale = (1.0f - speedFrac) * st.SteerAngleSpeedScale + (1.0f - st.SteerAngleSpeedScale);
            if (st.VehicleType == VEH_TYPE_TANK)
                st.SteerScale = 1.0f;

            float targetSteerNorm = Math.Clamp(st.SteerFactor * st.SteerScale, -1.0f, 1.0f);
            float targetSteerRad = targetSteerNorm * st.SteerAngleMax;
            float steerDelta = targetSteerRad - st.SteerCurrentAngle;
            float maxSteerStep = st.SteerSpeed * subDt;
            st.SteerCurrentAngle += Math.Clamp(steerDelta, -maxSteerStep, maxSteerStep);

            // 2. Raycast wheel traces & suspension spring/damper forces.
            st.PrevCollidingWheels = st.NumCollidingWheels;
            int colliding = 0;
            Vector3 avgNormal = Vector3.Zero;
            Vector3 totalForce = Vector3.Zero;
            Vector3 totalTorqueLocal = Vector3.Zero; // (pitch, yaw, roll)
            float restLength = MathF.Max(st.SuspHardLimit, 2.0f);
            float traceExtend = restLength + st.WheelRadius;
            float perWheelMassShare = st.BodyMass / MathF.Max(st.WheelCount, 1);

            for (int i = 0; i < 6; ++i)
            {
                ref NitrousWheelState w = ref st.Wheels[i];
                if (!w.Active)
                    continue;

                Vector3 worldOffset = forward * w.LocalAttach.X + left * w.LocalAttach.Y + up * w.LocalAttach.Z;
                Vector3 wheelOrigin = st.Position + worldOffset;
                Vector3 traceStart = wheelOrigin + up * st.WheelRadius;
                Vector3 traceEnd = wheelOrigin - up * traceExtend;

                T6Trace tr = NitrousTrace(traceStart, Vector3.Zero, Vector3.Zero, traceEnd, st.EntNum);
                w.PrevCompression = w.Compression;

                if (tr.Fraction < 1.0f && !tr.AllSolid)
                {
                    float totalTraceDist = st.WheelRadius + traceExtend;
                    float hitDist = tr.Fraction * totalTraceDist - st.WheelRadius;
                    float suspLen = Math.Clamp(hitDist - st.WheelRadius, 0.0f, restLength);
                    float comp = Math.Clamp(restLength - suspLen, 0.0f, restLength);
                    float compVel = (comp - w.PrevCompression) / subDt;

                    w.OnGround = true;
                    w.Flags |= WheelFlagColliding;
                    w.Compression = comp;
                    w.SuspensionLength = suspLen;
                    w.WorldContact = traceStart + (traceEnd - traceStart) * tr.Fraction;
                    w.HitNormal = tr.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(tr.Normal) : Vector3.UnitZ;
                    w.SurfaceType = (int)((tr.Sflags >> 20) & 63u);

                    if (comp >= restLength * 0.98f)
                        st.ServerNotifyFlags |= NitrousNotifySuspLimit;

                    // Spring + damper force supporting the vehicle weight.
                    float springForce = st.SuspSpringK * comp * perWheelMassShare * 0.02f;
                    float dampForce = st.SuspDampK * compVel * perWheelMassShare * 0.02f;
                    // Baseline equilibrium support so vehicles rest cleanly without sinking on stiff or soft defs.
                    float supportBias = perWheelMassShare * gravMag * (comp / MathF.Max(restLength * 0.5f, 1.0f));
                    float normalForce = Math.Clamp(MathF.Max(springForce + dampForce, supportBias * 0.65f + dampForce), 0.0f, perWheelMassShare * gravMag * 3.5f);

                    Vector3 suspForceVec = w.HitNormal * normalForce;
                    totalForce += suspForceVec;

                    // Suspension pitch/roll torque from wheel lever arm.
                    Vector3 torqueWorld = Vector3.Cross(worldOffset, suspForceVec);
                    totalTorqueLocal.X += Vector3.Dot(torqueWorld, left) * 0.25f;
                    totalTorqueLocal.Z += Vector3.Dot(torqueWorld, forward) * 0.25f;

                    avgNormal += w.HitNormal;
                    ++colliding;
                }
                else
                {
                    w.OnGround = false;
                    w.Flags &= ~WheelFlagColliding;
                    w.Compression = 0.0f;
                    w.SuspensionLength = restLength;
                    w.WorldContact = traceEnd;
                    w.HitNormal = Vector3.UnitZ;
                    w.SurfaceType = 0;
                }

                // Visual wheel yaw for steerable wheels.
                if ((w.Flags & WheelFlagSteerable) != 0)
                {
                    float sign = (st.IsFourWheelSteering && i is 2 or 3) ? -1.0f : 1.0f;
                    w.SteerAngleRad = st.SteerCurrentAngle * sign;
                    w.WheelYaw = w.SteerAngleRad * NitrousRadToDeg;
                }
                else
                {
                    w.SteerAngleRad = 0.0f;
                    w.WheelYaw = 0.0f;
                }

                mem.I32(st.VehAddr + VH.phys + VP.wheelSurfType + (uint)i * 4) = w.SurfaceType;
            }

            st.NumCollidingWheels = colliding;
            if (st.PrevCollidingWheels > 0 && colliding == 0)
                st.ServerNotifyFlags |= NitrousNotifyInAir;
            else if (st.PrevCollidingWheels == 0 && colliding > 0)
                st.ServerNotifyFlags |= NitrousNotifyLanded;

            // 3. Update gravity (wall-driving aligns gravity to average wheel hit normal).
            if (st.DriveOnWalls && colliding > 0 && avgNormal.LengthSquared() > 1e-4f)
            {
                Vector3 desiredGrav = -Vector3.Normalize(avgNormal) * gravMag;
                st.Gravity = Vector3.Lerp(st.Gravity, desiredGrav, Math.Clamp(10.0f * subDt, 0.0f, 1.0f));
            }
            else
            {
                st.Gravity = new Vector3(0.0f, 0.0f, -gravMag);
            }

            // 4. Longitudinal drive, braking, handbrake/drift, lateral friction, and steering/tread yaw.
            float effectiveMaxSpeed = st.SpeedMax * st.SpeedScale;
            float fwdVel = Vector3.Dot(st.Velocity, forward);
            float sideVel = Vector3.Dot(st.Velocity, left);
            st.ForwardVel = fwdVel;

            bool scriptBraking = st.ScriptBrake > 0.0f;
            float effectiveThrottle = scriptBraking ? 0.0f : st.Throttle;
            float effectiveBrake = scriptBraking ? MathF.Max(st.Brake, st.ScriptBrake) : st.Brake;
            float effectiveHandBrake = st.HandBrake;

            if (colliding > 0)
            {
                float groundRatio = Math.Clamp((float)colliding / MathF.Max(st.WheelCount, 1), 0.25f, 1.0f);

                // Drive acceleration along hull forward.
                if (MathF.Abs(effectiveThrottle) > 0.01f && effectiveBrake <= 0.01f)
                {
                    float accel = st.AccelMax * effectiveThrottle;
                    float cap = effectiveMaxSpeed;
                    if (effectiveThrottle < 0.0f)
                    {
                        accel *= st.ReverseScale;
                        cap *= st.ReverseScale;
                    }
                    bool underCap = (effectiveThrottle > 0.0f && fwdVel < cap) || (effectiveThrottle < 0.0f && fwdVel > -cap);
                    if (underCap)
                        totalForce += forward * (accel * st.BodyMass * groundRatio);
                }

                // Braking / handbrake / coasting longitudinal damping.
                float longDamp = effectiveHandBrake > 0.01f ? st.TireDampHand * effectiveHandBrake
                    : effectiveBrake > 0.01f ? st.TireDampBrake * effectiveBrake
                    : MathF.Abs(effectiveThrottle) <= 0.01f ? st.TireDampCoast
                    : 0.0f;
                if (longDamp > 0.0f)
                {
                    float brakeAccel = Math.Clamp(-fwdVel * longDamp * 3.0f, -st.AccelMax * 2.5f, st.AccelMax * 2.5f);
                    totalForce += forward * (brakeAccel * st.BodyMass * groundRatio);
                }

                // Lateral tire grip (reduced under handbrake for controlled drifting).
                float sideGrip = effectiveHandBrake > 0.01f ? st.TireFricSide * 0.35f : st.TireFricSide;
                float sideForceMag = Math.Clamp(-sideVel * sideGrip * st.BodyMass * groundRatio, -st.TireFricSideMax * st.BodyMass, st.TireFricSideMax * st.BodyMass);
                totalForce += left * sideForceMag;

                // Steering / tank tread yaw response.
                if (st.VehicleType == VEH_TYPE_TANK)
                {
                    // AGR / tracked vehicle: differential tread turning works even at zero forward speed.
                    float targetYawRate = st.SteerFactor * maxYawVelRad;
                    float yawRateErr = targetYawRate - st.AngularVelocity.Y;
                    st.AngularVelocity.Y += yawRateErr * Math.Clamp(10.0f * subDt, 0.0f, 1.0f);
                }
                else
                {
                    // Ackermann kinematic yaw rate blended with drift under handbrake.
                    float tanSteer = MathF.Tan(st.SteerCurrentAngle);
                    float driftBoost = effectiveHandBrake > 0.01f ? 1.35f : 1.0f;
                    float kinematicYawRate = (fwdVel / MathF.Max(st.Wheelbase, 8.0f)) * tanSteer * driftBoost;
                    kinematicYawRate = Math.Clamp(kinematicYawRate, -maxYawVelRad, maxYawVelRad);
                    st.AngularVelocity.Y += (kinematicYawRate - st.AngularVelocity.Y) * Math.Clamp(12.0f * subDt, 0.0f, 1.0f);
                }

                // Align pitch/roll gently toward average ground normal so vehicle sits flat on slopes.
                Vector3 groundUp = Vector3.Normalize(avgNormal);
                Vector3 alignForward = Vector3.Cross(left, groundUp);
                if (alignForward.LengthSquared() > 1e-4f)
                {
                    alignForward = Vector3.Normalize(alignForward);
                    float desiredPitch = MathF.Asin(Math.Clamp(-alignForward.Z, -0.95f, 0.95f)) * NitrousRadToDeg;
                    Vector3 alignLeft = Vector3.Normalize(Vector3.Cross(groundUp, alignForward));
                    float desiredRoll = MathF.Asin(Math.Clamp(alignLeft.Z, -0.95f, 0.95f)) * NitrousRadToDeg;
                    float pitchDiff = VehAngleNormalize180(desiredPitch - st.Angles.X);
                    float rollDiff = VehAngleNormalize180(desiredRoll - st.Angles.Z);
                    st.Angles.X = VehAngleNormalize180(st.Angles.X + pitchDiff * Math.Clamp(8.0f * subDt, 0.0f, 1.0f));
                    st.Angles.Z = VehAngleNormalize180(st.Angles.Z + rollDiff * Math.Clamp(8.0f * subDt, 0.0f, 1.0f));
                }
            }
            else if (st.UprightStrength > 0.0f)
            {
                // Airborne uprighting torque (m_upright_strength).
                float pitchRestore = -VehAngleNormalize180(st.Angles.X) * NitrousDegToRad * st.UprightStrength * 0.02f;
                float rollRestore = -VehAngleNormalize180(st.Angles.Z) * NitrousDegToRad * st.UprightStrength * 0.02f;
                st.AngularVelocity.X += pitchRestore * subDt;
                st.AngularVelocity.Z += rollRestore * subDt;
            }

            // 5. Integrate linear & angular velocities with gravity and drag.
            float invMass = 1.0f / MathF.Max(st.BodyMass, 1.0f);
            st.Velocity += (st.Gravity + totalForce * invMass) * subDt;

            float linDrag = st.LinearDragScale > 0.0f ? st.LinearDragScale * 0.03f : 0.03f;
            st.Velocity *= MathF.Max(0.0f, 1.0f - linDrag * subDt);

            st.AngularVelocity.X += totalTorqueLocal.X * st.InvInertia.X * subDt;
            st.AngularVelocity.Z += totalTorqueLocal.Z * st.InvInertia.Z * subDt;

            float angDrag = st.AngularDragScale > 0.0f ? st.AngularDragScale * 0.5f : 0.5f;
            float prDamp = MathF.Max(angDrag, st.PitchRollResistance * 0.05f);
            float yawDamp = MathF.Max(angDrag, st.YawResistance * 0.05f);
            st.AngularVelocity.X *= MathF.Max(0.0f, 1.0f - prDamp * subDt);
            st.AngularVelocity.Y *= MathF.Max(0.0f, 1.0f - yawDamp * subDt);
            st.AngularVelocity.Z *= MathF.Max(0.0f, 1.0f - prDamp * subDt);

            // Clamp angular velocity.
            st.AngularVelocity.X = Math.Clamp(st.AngularVelocity.X, -maxYawVelRad, maxYawVelRad);
            st.AngularVelocity.Y = Math.Clamp(st.AngularVelocity.Y, -maxYawVelRad, maxYawVelRad);
            st.AngularVelocity.Z = Math.Clamp(st.AngularVelocity.Z, -maxYawVelRad, maxYawVelRad);

            // 6. Sweep chassis box through world collision and integrate position & angles.
            Vector3 desiredEnd = st.Position + st.Velocity * subDt;
            T6Trace bodyTrace = NitrousTrace(st.Position, st.BBoxMin, st.BBoxMax, desiredEnd, st.EntNum);
            if (bodyTrace.Fraction < 1.0f && !bodyTrace.AllSolid)
            {
                Vector3 hitPos = st.Position + (desiredEnd - st.Position) * bodyTrace.Fraction;
                Vector3 hitN = bodyTrace.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(bodyTrace.Normal) : Vector3.UnitZ;
                float vn = Vector3.Dot(st.Velocity, hitN);
                if (vn < 0.0f)
                {
                    float impactSpeed = -vn;
                    st.Velocity -= hitN * vn; // slide along surface
                    if (impactSpeed > 40.0f)
                    {
                        st.ServerNotifyFlags |= NitrousNotifyCollision;
                        st.CollisionEntNum = bodyTrace.HitType == T6TraceHitType.Entity ? bodyTrace.HitId : EntityNone;
                        st.CollisionSurfType = (int)((bodyTrace.Sflags >> 20) & 63u);
                        st.CollisionIntensity = impactSpeed;
                        st.CollisionHitPos = hitPos;
                        st.CollisionHitNormal = hitN;
                    }
                }
                // Finish remaining slide fraction cleanly.
                float remDt = subDt * (1.0f - bodyTrace.Fraction);
                Vector3 slideEnd = hitPos + st.Velocity * remDt;
                T6Trace slideTrace = NitrousTrace(hitPos, st.BBoxMin, st.BBoxMax, slideEnd, st.EntNum);
                st.Position = hitPos + (slideEnd - hitPos) * slideTrace.Fraction;
            }
            else if (!bodyTrace.AllSolid)
            {
                st.Position = desiredEnd;
            }

            // Integrate orientation (angles are in degrees, AngularVelocity in rad/sec).
            st.Angles.X = Math.Clamp(VehAngleNormalize180(st.Angles.X + st.AngularVelocity.X * NitrousRadToDeg * subDt), -85.0f, 85.0f);
            st.Angles.Y = VehAngleNormalize180(st.Angles.Y + st.AngularVelocity.Y * NitrousRadToDeg * subDt);
            st.Angles.Z = Math.Clamp(VehAngleNormalize180(st.Angles.Z + st.AngularVelocity.Z * NitrousRadToDeg * subDt), -85.0f, 85.0f);

            // Recompute forward speed & wheel spin.
            T6View.AngleVectors(st.Angles, out forward, out _, out _);
            st.ForwardVel = Vector3.Dot(st.Velocity, forward);
            float spinDelta = (st.ForwardVel / MathF.Max(st.WheelRadius, 1.0f)) * subDt;
            for (int i = 0; i < 6; ++i)
            {
                if (st.Wheels[i].Active)
                    st.Wheels[i].SpinAngle += spinDelta;
            }
        }

        SyncNitrousMemHeader(st);
    }

    // ===== t6mp 0063ec30 / server 006162f0: VEH_UpdateNitrousPosition(ent) =====
    /// <summary>
    /// Steps the Nitrous vehicle for one server frame (0.05s), copies pose / velocity / steering /
    /// throttle back to <c>vehicle_t.phys</c> and <c>entityState_s</c>, calls <c>VEH_SetPosition</c>,
    /// and dispatches pending Nitrous script notifies (<c>veh_collision</c>, <c>veh_inair</c>,
    /// <c>veh_landed</c>, <c>veh_suspension_limit_activated</c>, <c>veh_engine_stutter</c>,
    /// <c>goal</c>, <c>near_goal</c>, <c>veh_stuck</c>).
    /// </summary>
    internal void VEH_UpdateNitrousPositionImpl(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (veh == 0)
            return;
        NitrousVehicleState? st = NitrousStateOf(ent);
        if (st == null)
            return;

        // Step simulation when not paused.
        if ((st.Flags & NitrousFlagPaused) == 0)
            NitrousStepVehicle(ent, VehFrameTime);

        uint phys = veh + VH.phys;
        uint def = st.DefAddr;

        // Copy pose and velocities to vehicle_t.phys (g_vehicle_part02.cpp:2690-2712).
        if ((st.Flags & NitrousFlagPathConstraint) == 0)
        {
            mem.F32(veh + VH.speed) = st.ForwardVel;
            mem.F32(phys + VP.origin) = st.Position.X;
            mem.F32(phys + VP.origin + 4) = st.Position.Y;
            mem.F32(phys + VP.origin + 8) = st.Position.Z;
            mem.F32(phys + VP.angles) = st.Angles.X;
            mem.F32(phys + VP.angles + 4) = st.Angles.Y;
        }
        else
        {
            st.Position.X = mem.F32(phys + VP.origin);
            st.Position.Y = mem.F32(phys + VP.origin + 4);
            mem.F32(phys + VP.origin + 8) = st.Position.Z;
            st.Angles.Y = mem.F32(phys + VP.angles + 4);
            mem.F32(phys + VP.angles) = st.Angles.X;
        }
        mem.F32(phys + VP.angles + 8) = st.Angles.Z;

        mem.F32(phys + VP.vel) = st.Velocity.X;
        mem.F32(phys + VP.vel + 4) = st.Velocity.Y;
        mem.F32(phys + VP.vel + 8) = st.Velocity.Z;

        mem.F32(phys + VP.rotVel) = st.AngularVelocity.X;
        mem.F32(phys + VP.rotVel + 4) = st.AngularVelocity.Y;
        mem.F32(phys + VP.rotVel + 8) = st.AngularVelocity.Z;

        // Body-space velocity.
        T6View.AngleVectors(st.Angles, out Vector3 forward, out Vector3 right, out Vector3 up);
        mem.F32(phys + VP.bodyVel) = Vector3.Dot(st.Velocity, forward);
        mem.F32(phys + VP.bodyVel + 4) = Vector3.Dot(st.Velocity, right);
        mem.F32(phys + VP.bodyVel + 8) = Vector3.Dot(st.Velocity, up);

        // Steer yaw & throttle in s.lerp.u.vehicle (g_vehicle_part02.cpp:2713-2740).
        bool clientSideVehicles = DvarInt("sv_clientSideVehicles") != 0;
        if (clientSideVehicles)
        {
            mem.U16(ent + VehLerp + 0x18) = (ushort)(short)MathF.Floor(st.Throttle * 32767.0f + 0.5f);
            mem.F32(ent + VehLerp) = st.SteerFactor;
        }
        else
        {
            int type = Database.Memory.I16(def + VD.type);
            mem.F32(ent + VehLerp) = type is VEH_TYPE_WHEELS_4 or 1 ? st.SteerFactor : 0.0f;
        }

        // Update entity origin/angles/trajectories (g_vehicle_part02.cpp:2741-2762).
        Span<float> origin = [st.Position.X, st.Position.Y, st.Position.Z];
        Span<float> vel = [st.Velocity.X, st.Velocity.Y, st.Velocity.Z];
        Span<float> angles = [st.Angles.X, st.Angles.Y, st.Angles.Z];
        VEH_SetPosition(ent, origin, vel, angles);

        uint posDelta = ent + GE.s_pos + (uint)GL.trajectory_t.trDelta;
        mem.F32(posDelta) = (int)st.Velocity.X;
        mem.F32(posDelta + 4) = (int)st.Velocity.Y;
        mem.F32(posDelta + 8) = (int)st.Velocity.Z;

        uint aposDelta = ent + GE.s_apos + (uint)GL.trajectory_t.trDelta;
        float avelSq = st.AngularVelocity.LengthSquared();
        if (avelSq >= 0.001f)
        {
            mem.F32(aposDelta) = st.AngularVelocity.X;
            mem.F32(aposDelta + 4) = st.AngularVelocity.Y;
            mem.F32(aposDelta + 8) = st.AngularVelocity.Z;
        }
        else
        {
            mem.F32(aposDelta) = 0.0f;
            mem.F32(aposDelta + 4) = 0.0f;
            mem.F32(aposDelta + 8) = 0.0f;
        }
        mem.I32(ent + GE.s_pos + (uint)GL.trajectory_t.trTime) = level_time;

        // Dispatch server notifies (g_vehicle_part02.cpp:2763-2808).
        uint notifyFlags = st.ServerNotifyFlags;
        st.ServerNotifyFlags = 0;
        if (notifyFlags == 0 || !Scr_IsSystemActive())
            return;

        if ((notifyFlags & NitrousNotifyCollision) != 0)
        {
            if (st.CollisionEntNum == T6CmTrace.WorldEntityNum || st.CollisionEntNum == EntityNone ||
                (uint)st.CollisionEntNum >= T6GameMemory.MAX_GENTITIES ||
                mem.U8(T6GameMemory.Ent(st.CollisionEntNum) + GE.r_inuse) == 0)
            {
                GscVm.Scr_AddUndefined(inst);
            }
            else
            {
                Scr_AddEntity(T6GameMemory.Ent(st.CollisionEntNum));
            }
            AddString("default");
            GscVm.Scr_AddFloat(inst, st.CollisionIntensity);
            Span<float> hitN = [st.CollisionHitNormal.X, st.CollisionHitNormal.Y, st.CollisionHitNormal.Z];
            Span<float> hitP = [st.CollisionHitPos.X, st.CollisionHitPos.Y, st.CollisionHitPos.Z];
            GscVm.Scr_AddVector(inst, hitN);
            GscVm.Scr_AddVector(inst, hitP);
            VehNotify(ent, "veh_collision", 5);
        }

        if ((notifyFlags & NitrousNotifyInAir) != 0 && (notifyFlags & NitrousNotifyLanded) == 0)
            VehNotify(ent, "veh_inair", 0);
        if ((notifyFlags & NitrousNotifyLanded) != 0)
            VehNotify(ent, "veh_landed", 0);
        if ((notifyFlags & NitrousNotifySuspLimit) != 0)
            VehNotify(ent, "veh_suspension_limit_activated", 0);
        if ((notifyFlags & NitrousNotifyEngineStutter) != 0)
            VehNotify(ent, "veh_engine_stutter", 0);
        if ((notifyFlags & NitrousNotifyGoal) != 0)
        {
            VehNotify(ent, "goal", 0);
            VehNotify(ent, "near_goal", 0);
        }
        if ((notifyFlags & NitrousNotifyStuck) != 0)
            VehNotify(ent, "veh_stuck", 0);
    }
}
