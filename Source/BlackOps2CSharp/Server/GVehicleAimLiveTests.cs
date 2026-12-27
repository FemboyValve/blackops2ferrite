using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle-aim" (BlackOps2CSharpTests hud <install> <map> vehicle-aim): the escort drone (heli_guard_mp) and the
// VTOL (heli_player_gunner_mp) as the killstreak scripts spawn them. The main turret and the gunner turret turn to a
// script target at the def's rate and end on it (VEH_UpdateAim 0085ef00, VEH_UpdateGunnerAim 0085f950), the bone
// controller (Scr_Vehicle_Controller 00579830) poses the server DObj from the entity state, and the target script
// methods with their script errors. Expected values are the t6mp bodies' arithmetic and the level's own VehicleDef;
// Tests/VehicleOracle/aim_oracle.py (suite vehicle-aim-oracle) holds the bit-exact comparison of the aim functions.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>spawnhelicopter(owner, origin, (0, 0, 0), def, model) as the killstreak scripts call it, and the first think
    /// (Scr_Vehicle_Init); the entity number, -1 when the call failed.</summary>
    internal static int TestSpawnHelicopter(T6HudRig rig, int owner, string def, string model, Vector3 at)
    {
        T6ServerGame g = rig.Game;
        var before = new HashSet<int>();
        for (int i = 0x3e; i < 0x4e; ++i)
        {
            if (g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0)
                before.Add(i);
        }
        var r = rig.CallFn(0x008487e0, new T6HudRig.EntityArg(owner), new T6HudRig.VectorArg(at.X, at.Y, at.Z), new T6HudRig.VectorArg(0, 0, 0), def, model);
        rig.Check(r.Error == null && r.Pushed == 1, $"spawnhelicopter({def}, {model}) returns the entity: {r}");
        for (int i = 0x3e; i < 0x4e; ++i)
        {
            if (g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0 && !before.Contains(i))
            {
                g.TestVehRunThink(T6GameMemory.Ent(i));
                return i;
            }
        }
        return -1;
    }

    /// <summary>A rig player standing at a point: origin (entity and playerState), a 30 x 30 x 70 box, linked.</summary>
    internal static void TestPlacePlayer(T6HudRig rig, int number, Vector3 at)
    {
        T6ServerGame g = rig.Game;
        uint ent = T6GameMemory.Ent(number), client = g.mem.U32(ent + GE.client);
        for (uint i = 0; i < 3; ++i)
        {
            g.mem.F32(ent + GE.r_currentOrigin + i * 4) = i == 0 ? at.X : i == 1 ? at.Y : at.Z;
            g.mem.F32(client + GL.playerState_s.origin + i * 4) = g.mem.F32(ent + GE.r_currentOrigin + i * 4);
            g.mem.F32(client + GL.playerState_s.velocity + i * 4) = 0.0f;
        }
        g.mem.F32(ent + GE.r_mins) = -15.0f;
        g.mem.F32(ent + GE.r_mins + 4) = -15.0f;
        g.mem.F32(ent + GE.r_mins + 8) = 0.0f;
        g.mem.F32(ent + GE.r_maxs) = 15.0f;
        g.mem.F32(ent + GE.r_maxs + 4) = 15.0f;
        g.mem.F32(ent + GE.r_maxs + 8) = 70.0f;
        g.mem.U32(ent + GE.r_contents) = 0x2000000;
        g.mem.U8(ent + GE.takedamage) = 1;
        g.SV_LinkEntity(ent);
    }

    internal static Vector3 TestAngleDir(float pitch, float yaw)
    {
        Span<float> angles = [pitch, yaw, 0.0f], forward = stackalloc float[3];
        GscVmMath.AngleVectors(angles, forward, default, default);
        return new Vector3(forward[0], forward[1], forward[2]);
    }

    internal static string TestVec(Vector3 v)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return $"vector:({v.X.ToString("R", c)}, {v.Y.ToString("R", c)}, {v.Z.ToString("R", c)})";
    }

    internal static string TestFloat(float value) => "float:" + value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    internal static T6HudRig.VectorArg TestArg(Vector3 v) => new(v.X, v.Y, v.Z);

    [HudSuite("vehicle-aim")]
    static void CheckVehicleAim(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();
        GVehicleSpawnTests.Prepare(rig);
        rig.RegisterServerDvars();
        rig.ConnectPlayer(0, 2);
        rig.ConnectPlayer(2, 1);
        var mem = g.mem;
        XMemory z = g.Database.Memory;
        int number = TestSpawnHelicopter(rig, 2, GVehicleAimTests.GuardDef, GVehicleAimTests.GuardModel, new Vector3(0, 0, 6000));
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number), veh = g.VehicleOf(ent), def = g.VehDefOf(veh);
        var self = new T6HudRig.EntityArg(number);
        uint tags = veh + VH.boneIndex;
        int barrel = mem.I32(tags + VT.barrel), turretBone = mem.I32(tags + VT.turret), flash = mem.I32(tags + VT.flash);
        int gunnerTurret = mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.turret), gunnerBarrel = mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.barrel);
        int gunnerFlash = mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.flash);
        rig.Check(barrel >= 0 && turretBone >= 0 && flash >= 0, $"the escort drone model has tag_turret {turretBone}, tag_barrel {barrel}, tag_flash {flash}");
        rig.Check(gunnerTurret >= 0 && gunnerBarrel >= 0 && gunnerFlash >= 0, $"and tag_gunner_turret1 {gunnerTurret}, tag_gunner_barrel1 {gunnerBarrel}, tag_flash_gunner1 {gunnerFlash}");
        if (barrel < 0 || gunnerBarrel < 0 || flash < 0 || gunnerFlash < 0)
            return;
        float rate = z.F32(def + VD.turretRotRate), gunnerRate = z.F32(def + VD.gunnerRotRate);
        uint limits = def + VD.turretViewLimits;
        rig.Check(rate > 0 && z.I32(def + VD.remoteControl) == 0, $"heli_guard_mp: turretRotRate {rate}, gunnerRotRate {gunnerRate}, view limits left {z.F32(limits)} right {z.F32(limits + 4)} up {z.F32(limits + 8)} down {z.F32(limits + 0xc)}");
        var notifies = new List<string>();
        g.VehicleNotifyHook = (_, name, count) => notifies.Add(count == 0 ? name : $"{name}/{count}");
        try
        {
            float PitchOf() => (float)mem.I16(ent + VehGunPitch) * VehShortToAngle;
            float YawOf() => (float)mem.I16(ent + VehGunYaw) * VehShortToAngle;
            int step = VehAngleToShortF(rate * 0.05f);

            // ---- the prologue of the methods ----
            rig.CheckResult(rig.CallMethod(0x005363e0, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(1, 2, 3)), "error:entity 0 is not a script_vehicle\n", "setturrettargetvec on a player");

            // ---- no target: nothing turns, no notify ----
            for (int i = 0; i < 5; ++i)
                g.TestVehRunThink(ent);
            rig.Check(mem.I16(ent + VehGunPitch) == 0 && mem.I16(ent + VehGunYaw) == 0 && notifies.Count == 0, $"a turret without a target stays at rest: {string.Join(", ", notifies)}");

            // ---- setturrettargetvec (005363e0) and VEH_UpdateAim (0085ef00): a point to the left and below ----
            g.G_DObjGetWorldBoneIndexPos(ent, barrel, out Vector3 barrelPos);
            float wantPitch = MathF.Min(30.0f, z.F32(limits + 0xc) - 5.0f), wantYaw = MathF.Min(10.0f, z.F32(limits) - 2.0f);
            Vector3 point = barrelPos + TestAngleDir(wantPitch, wantYaw) * 20000.0f;
            rig.CheckResult(rig.CallMethod(0x005363e0, self, TestArg(point)), "none", "setturrettargetvec(point)");
            rig.CheckEqual(mem.I32(veh + VH.hasTarget), 1, "setturrettargetvec: hasTarget");
            rig.CheckEqual(mem.I32(veh + VH.targetEnt), 0x3ff, "setturrettargetvec: no target entity");
            rig.Check(GVehicleAimTests.Vec(g, veh + VH.targetOrigin) == point, "setturrettargetvec: targetOrigin");
            g.TestVehRunThink(ent);
            rig.Check(Math.Abs(mem.I16(ent + VehGunPitch) - step) <= 1, $"the first think turns the pitch by turretRotRate * 0.05 ({rate * 0.05f} degrees = {step}): {mem.I16(ent + VehGunPitch)}");
            rig.Check(Math.Abs(mem.I16(ent + VehGunYaw) - step) <= 1, $"and the yaw: {mem.I16(ent + VehGunYaw)}");
            rig.Check(notifies.Contains("turret_rotate_moving") && notifies.Contains("turret_not_on_target") && notifies.Contains("turret_no_vis"),
                $"a turning turret notifies turret_rotate_moving, turret_not_on_target, turret_no_vis: {string.Join(", ", notifies)}");
            rig.CheckEqual(mem.I32(veh + VH.turret + VTU.turretState), 2, "turret state 2 (moving)");
            bool bounded = true;
            float lastPitch = PitchOf(), lastYaw = YawOf();
            int thinks = 1;
            notifies.Clear();
            for (; thinks < 60 && !notifies.Contains("turret_rotate_stopped"); ++thinks)
            {
                g.TestVehRunThink(ent);
                if (MathF.Abs(PitchOf() - lastPitch) > rate * 0.05f + 0.01f || MathF.Abs(YawOf() - lastYaw) > rate * 0.05f + 0.01f)
                    bounded = false;
                lastPitch = PitchOf();
                lastYaw = YawOf();
            }
            rig.Check(bounded, "no think turns an axis by more than turretRotRate * 0.05");
            rig.Check(MathF.Abs(PitchOf() - wantPitch) < 0.5f && MathF.Abs(YawOf() - wantYaw) < 0.5f, $"the turret ends on the point: pitch {PitchOf()} (wanted {wantPitch}), yaw {YawOf()} (wanted {wantYaw}) after {thinks} thinks");
            rig.Check(thinks >= (int)(wantPitch / (rate * 0.05f)) && thinks <= (int)(wantPitch / (rate * 0.05f)) + 4, $"in pitch / step thinks (+ the two of the stop state): {thinks}");
            rig.Check(notifies.Contains("turret_on_target") && notifies[^1] == "turret_no_vis" && notifies.Count(n => n == "turret_rotate_stopped") == 1,
                $"turret_on_target, one turret_rotate_stopped, turret_no_vis for a vector target: {string.Join(", ", notifies.TakeLast(6))}");
            rig.CheckEqual(mem.I32(veh + VH.turret + VTU.turretState), 0, "turret state 0 (stopped)");
            // The server DObj is posed from the entity state: the flash tag points at the target.
            Span<float> m = stackalloc float[12];
            g.G_DObjGetWorldBoneIndexMatrix(ent, flash, m);
            Vector3 flashPos = new(m[9], m[10], m[11]), flashDir = new(m[0], m[1], m[2]);
            float dot = Vector3.Dot(flashDir, Vector3.Normalize(point - flashPos));
            rig.Check(dot > 0.9999f, $"the posed tag_flash points at the target (cos {dot})");

            // ---- Scr_Vehicle_Controller (00579830) ----
            mem.I16(ent + VehLerp + 0x18) = (short)VehAngleToShortF(7.0f);
            mem.F32(ent + VehLerp + 4) = -4.0f;
            mem.I16(ent + VehGunnerAngles) = (short)VehAngleToShortF(12.0f);
            mem.I16(ent + VehGunnerAngles + 2) = (short)VehAngleToShortF(-33.0f);
            T6DObjControl[]? controls = g.ServerDObjControllers(g.Com_GetServerDObj(number)!);
            rig.Check(controls != null, "a vehicle (handler 0x1a) has a bone controller");
            if (controls != null)
            {
                void Tag(int bone, float pitch, float yaw, float roll, string what) =>
                    rig.Check(controls[bone].Kind == T6DObjControl.LocalTag && controls[bone].Quat == T6DObjControlMath.DObjSetAngles([pitch, yaw, roll]) && controls[bone].Trans == Vector3.Zero, what);
                Tag(mem.I32(tags + VT.body), (float)mem.I16(ent + VehLerp + 0x18) * VehShortToAngle, 0.0f, -4.0f, "tag_body takes (bodyPitch, 0, bodyRoll) as a local tag");
                Tag(turretBone, 0.0f, YawOf(), 0.0f, "tag_turret takes the gun yaw");
                Tag(barrel, PitchOf(), 0.0f, 0.0f, "tag_barrel takes the gun pitch");
                Tag(gunnerTurret, 0.0f, (float)mem.I16(ent + VehGunnerAngles + 2) * VehShortToAngle, 0.0f, "tag_gunner_turret1 takes the gunner yaw");
                Tag(gunnerBarrel, (float)mem.I16(ent + VehGunnerAngles) * VehShortToAngle, 0.0f, 0.0f, "tag_gunner_barrel1 takes the gunner pitch");
                int playerTag = mem.I32(tags + VT.player);
                bool offset = z.F32(def + VD.tagPlayerOffset) != 0.0f || z.F32(def + VD.tagPlayerOffset + 4) != 0.0f || z.F32(def + VD.tagPlayerOffset + 8) != 0.0f;
                if (playerTag >= 0)
                    rig.Check(controls[playerTag].Kind == (offset ? T6DObjControl.LocalTag : T6DObjControl.None), "tag_player is moved only by a def with a tagPlayerOffset");
                int written = controls.Count(c => c.Kind != T6DObjControl.None);
                rig.CheckEqual(written, 5 + (offset && playerTag >= 0 ? 1 : 0), "no other bone is controlled");
            }
            mem.I16(ent + VehLerp + 0x18) = 0;
            mem.F32(ent + VehLerp + 4) = 0.0f;
            mem.I16(ent + VehGunnerAngles) = 0;
            mem.I16(ent + VehGunnerAngles + 2) = 0;

            // ---- the view limits: a point far to the left ----
            notifies.Clear();
            g.G_DObjGetWorldBoneIndexPos(ent, barrel, out barrelPos);
            rig.CheckResult(rig.CallMethod(0x005363e0, self, TestArg(barrelPos + TestAngleDir(0.0f, z.F32(limits) + 45.0f) * 20000.0f)), "none", "setturrettargetvec(a point outside the yaw limit)");
            for (int i = 0; i < 40; ++i)
                g.TestVehRunThink(ent);
            rig.CheckEqual((int)mem.I16(ent + VehGunYaw), VehAngleToShortF(z.F32(limits)), "the yaw stops at turretViewLimits.horizSpanLeft");
            rig.Check(notifies[^2] == "turret_not_on_target" && notifies[^1] == "turret_no_vis", $"a turret at its limit is not on target: {string.Join(", ", notifies.TakeLast(3))}");
            rig.CheckEqual(mem.I32(veh + VH.turret + VTU.turretState), 0, "and does not count as moving (the clamp limited the axis)");

            // ---- setturrettargetent (00685ca0): a player in the open below the helicopter ----
            g.G_DObjGetWorldBoneIndexPos(ent, barrel, out barrelPos);
            TestPlacePlayer(rig, 0, barrelPos + TestAngleDir(25.0f, 0.0f) * 900.0f);
            uint player = T6GameMemory.Ent(0);
            notifies.Clear();
            rig.CheckResult(rig.CallMethod(0x00685ca0, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35)), "none", "setturrettargetent(player, (0, 0, 35))");
            rig.CheckEqual(mem.I32(veh + VH.targetEnt), 0, "setturrettargetent: targetEnt");
            rig.Check(GVehicleAimTests.Vec(g, veh + VH.targetOffset) == new Vector3(0, 0, 35) && GVehicleAimTests.Vec(g, veh + VH.targetOrigin) == Vector3.Zero, "setturrettargetent: the offset parameter, targetOrigin zeroed");
            rig.CheckEqual(mem.I32(player + GE.flags) & 0x80000, 0x80000, "setturrettargetent flags the target entity 0x80000");
            mem.I32(veh + VH.turretHitNum) = 7;
            for (int i = 0; i < 40; ++i)
                g.TestVehRunThink(ent);
            rig.Check(notifies.Contains("turret_on_target") && notifies[^1] == "turret_on_vistarget", $"an entity target in sight: turret_on_target, turret_on_vistarget: {string.Join(", ", notifies.TakeLast(3))}");
            rig.CheckEqual(mem.I32(veh + VH.turretHitNum), 0, "turretHitNum 0 (the locational trace reached the target)");
            g.G_DObjGetWorldBoneIndexMatrix(ent, flash, m);
            Vector3 chest = GVehicleAimTests.Vec(g, player + GE.r_currentOrigin) + new Vector3(0, 0, 35);
            dot = Vector3.Dot(new Vector3(m[0], m[1], m[2]), Vector3.Normalize(chest - new Vector3(m[9], m[10], m[11])));
            rig.Check(dot > 0.999f, $"tag_flash points at the player's chest (cos {dot})");
            // Without an offset: the eye of a sentient (5 lower for a client), else the entity's shoot-at height.
            var noOffset = rig.CallMethod(0x00685ca0, self, new T6HudRig.EntityArg(0));
            uint sentient = mem.U32(player + (uint)GL.gentity_t.sentient);
            float expectedZ = sentient != 0 ? g.Sentient_GetEye(sentient)[2] - mem.F32(player + GE.r_currentOrigin + 8) - 5.0f
                : g.Entity_GetShootAtPos(player)[2] - mem.F32(player + GE.r_currentOrigin + 8);
            rig.Check(noOffset.Error == null && GVehicleAimTests.Vec(g, veh + VH.targetOffset) == new Vector3(0, 0, expectedZ), $"setturrettargetent(player): the offset is the aim height {expectedZ}: {noOffset} {GVehicleAimTests.Vec(g, veh + VH.targetOffset)}");

            // ---- clearturrettarget (0045fff0) ----
            rig.CheckResult(rig.CallMethod(0x0045fff0, self), "none", "clearturrettarget");
            rig.Check(mem.I32(veh + VH.hasTarget) == 0 && mem.I32(veh + VH.targetEnt) == 0x3ff && GVehicleAimTests.Vec(g, veh + VH.targetOffset) == Vector3.Zero, "clearturrettarget: no target, zero vectors");
            mem.U8(ent + VehUn2) |= 1;
            mem.I32(veh + VH.hasTarget) = 1;
            rig.CheckResult(rig.CallMethod(0x0045fff0, self), "none", "clearturrettarget on a player-driven vehicle");
            rig.CheckEqual(mem.I32(veh + VH.hasTarget), 1, "a player-driven vehicle (s.un2 bit 1) keeps hasTarget");
            mem.U8(ent + VehUn2) &= 0xfe;
            mem.I32(veh + VH.hasTarget) = 0;
            notifies.Clear();
            short yawBefore = mem.I16(ent + VehGunYaw);
            for (int i = 0; i < 5; ++i)
                g.TestVehRunThink(ent);
            rig.Check(notifies.Count == 0 && mem.I16(ent + VehGunYaw) == yawBefore, "a cleared turret keeps its angles and notifies nothing");
            mem.I32(veh + VH.flags) |= VEH_FLAG_NO_TURRET_TARGET;
            rig.CheckResult(rig.CallMethod(0x005363e0, self, new T6HudRig.VectorArg(1, 2, 3)), "none", "setturrettargetvec with vehicle flag 0x20");
            rig.CheckResult(rig.CallMethod(0x00685ca0, self, new T6HudRig.EntityArg(0)), "none", "setturrettargetent with vehicle flag 0x20");
            rig.Check(mem.I32(veh + VH.hasTarget) == 0 && mem.I32(veh + VH.targetEnt) == 0x3ff, "vehicle flag 0x20: the turret takes no script target");
            mem.I32(veh + VH.flags) &= ~VEH_FLAG_NO_TURRET_TARGET;

            // ---- the gunner turret: setgunnertargetvec (006749d0), VEH_UpdateGunnerAim (0085f950) ----
            g.G_DObjGetWorldBoneIndexPos(ent, gunnerBarrel, out Vector3 gunnerPos);
            Vector3 gunnerPoint = gunnerPos + TestAngleDir(25.0f, -20.0f) * 20000.0f;
            uint gunnerTarget = VehGunnerTarget(veh, 0), gunnerState = VehGunnerTurret(veh, 0);
            rig.CheckResult(rig.CallMethod(0x006749d0, self, TestArg(gunnerPoint)), "none", "setgunnertargetvec(point)");
            rig.Check(mem.I32(gunnerTarget + VGT_valid) == 1 && mem.I32(gunnerTarget + VGT_targetEnt) == 0x3ff && GVehicleAimTests.Vec(g, gunnerTarget + VGT_targetOrigin) == gunnerPoint,
                "setgunnertargetvec: gunner 0 valid, no entity, the point");
            rig.CheckResult(rig.CallMethod(0x00521ec0, self, 0), TestVec(gunnerPoint), "getgunnertargetvec(0)");
            rig.CheckResult(rig.CallMethod(0x006749d0, self, new T6HudRig.VectorArg(4, 5, 6), 3), "none", "setgunnertargetvec(point, 3)");
            rig.Check(GVehicleAimTests.Vec(g, VehGunnerTarget(veh, 3) + VGT_targetOrigin) == new Vector3(4, 5, 6), "the second parameter is the gunner");
            rig.CheckResult(rig.CallMethod(0x006eca80, self, 3), "none", "cleargunnertarget(3)");
            rig.Check(mem.I32(VehGunnerTarget(veh, 3) + VGT_valid) == 0 && GVehicleAimTests.Vec(g, VehGunnerTarget(veh, 3) + VGT_targetOrigin) == Vector3.Zero, "cleargunnertarget: not valid, zero vectors");
            notifies.Clear();
            g.TestVehRunThink(ent);
            int gunnerStep = VehAngleToShortF(gunnerRate * 0.05f);
            rig.Check(Math.Abs(mem.I16(ent + VehGunnerAngles) - gunnerStep) <= 1 && Math.Abs(mem.I16(ent + VehGunnerAngles + 2) + gunnerStep) <= 1,
                $"the first think turns the gunner by gunnerRotRate * 0.05 ({gunnerStep}): pitch {mem.I16(ent + VehGunnerAngles)}, yaw {mem.I16(ent + VehGunnerAngles + 2)}");
            rig.CheckEqual(mem.I32(gunnerState + VTU.turretState), 2, "gunner turret state 2 (moving)");
            for (thinks = 1; thinks < 60 && !notifies.Contains("turret_rotate_stopped/1"); ++thinks)
                g.TestVehRunThink(ent);
            float gunnerPitch = (float)mem.I16(ent + VehGunnerAngles) * VehShortToAngle, gunnerYaw = (float)mem.I16(ent + VehGunnerAngles + 2) * VehShortToAngle;
            rig.Check(MathF.Abs(gunnerPitch - 25.0f) < 0.5f && MathF.Abs(gunnerYaw + 20.0f) < 0.5f, $"the gunner turret ends on the point: pitch {gunnerPitch}, yaw {gunnerYaw} after {thinks} thinks");
            rig.Check(notifies.Count(n => n == "turret_rotate_stopped/1") == 1 && !notifies.Contains("gunner_turret_on_target/1"),
                $"turret_rotate_stopped with the gunner index; no on-target notify without a range: {string.Join(", ", notifies.Where(n => n.Contains('/')))}");
            g.G_DObjGetWorldBoneIndexMatrix(ent, gunnerFlash, m);
            dot = Vector3.Dot(new Vector3(m[0], m[1], m[2]), Vector3.Normalize(gunnerPoint - new Vector3(m[9], m[10], m[11])));
            rig.Check(dot > 0.9999f, $"the posed tag_flash_gunner1 points at the gunner's target (cos {dot})");

            // ---- setgunnerturretontargetrange (004f5390), the anim angles ----
            rig.CheckResult(rig.CallMethod(0x004f5390, self, 0, 3.0f), "none", "setgunnerturretontargetrange(0, 3)");
            rig.CheckEqual(mem.F32(gunnerState + VTU.turretOnTargetRange), 3.0f, "the gunner's turretOnTargetRange");
            notifies.Clear();
            g.TestVehRunThink(ent);
            rig.Check(notifies.Contains("gunner_turret_on_target/1"), $"inside the range: gunner_turret_on_target with the gunner index: {string.Join(", ", notifies)}");
            rig.CheckResult(rig.CallMethod(0x004f5390, self, 0), "none", "setgunnerturretontargetrange(0)");
            rig.CheckEqual(mem.F32(gunnerState + VTU.turretOnTargetRange), 0.0f, "without a range parameter: 0");
            float rest0 = z.F32(def + VD.gunnerRestAngles), rest1 = z.F32(def + VD.gunnerRestAngles + 4);
            rig.CheckResult(rig.CallMethod(0x006dff70, self, 0), TestFloat(VehAngleNormalize180Sse((float)mem.I16(ent + VehGunnerAngles) * VehShortToAngle - rest0)), "getgunneranimpitch(0) = the pitch short - the rest pitch, wrapped");
            rig.CheckResult(rig.CallMethod(0x00570650, self, 0), TestFloat(VehAngleNormalize180Sse((float)mem.I16(ent + VehGunnerAngles + 2) * VehShortToAngle - rest1)), "getgunneranimyaw(0)");

            // ---- setgunnertargetent (00469430) / getgunnertargetent (004081b0) ----
            rig.CheckResult(rig.CallMethod(0x004081b0, self, 0), "undefined", "getgunnertargetent(0) of a vector target");
            rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35)), "none", "setgunnertargetent(player, (0, 0, 35))");
            rig.Check(mem.I32(gunnerTarget + VGT_valid) == 1 && mem.I32(gunnerTarget + VGT_targetEnt) == 0 && GVehicleAimTests.Vec(g, gunnerTarget + VGT_targetOffset) == new Vector3(0, 0, 35)
                && GVehicleAimTests.Vec(g, gunnerTarget + VGT_targetOrigin) == Vector3.Zero, "setgunnertargetent: gunner 0 valid, the entity, the offset, the origin zeroed");
            rig.Check(rig.CallMethod(0x004081b0, self, 0) is { Error: null, Pushed: 1, Value: var value } && value.StartsWith("object"), "getgunnertargetent(0) is the entity");
            rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(1, 2, 3), 2), "none", "setgunnertargetent(player, offset, 2)");
            rig.Check(mem.I32(VehGunnerTarget(veh, 2) + VGT_targetEnt) == 0 && GVehicleAimTests.Vec(g, VehGunnerTarget(veh, 2) + VGT_targetOffset) == new Vector3(1, 2, 3), "the third parameter is the gunner");
            rig.CheckResult(rig.CallMethod(0x006eca80, self, 2), "none", "cleargunnertarget(2)");
            for (int i = 0; i < 40; ++i)
                g.TestVehRunThink(ent);
            g.G_DObjGetWorldBoneIndexMatrix(ent, gunnerFlash, m);
            dot = Vector3.Dot(new Vector3(m[0], m[1], m[2]), Vector3.Normalize(chest - new Vector3(m[9], m[10], m[11])));
            rig.Check(dot > 0.999f, $"the gunner turret follows its target entity: tag_flash_gunner1 points at the player's chest (cos {dot})");
            // Without an offset: the aim height; retail takes the client's 5 units off the MAIN turret's target offset (004694da).
            float mainZ = mem.F32(veh + VH.targetOffset + 8);
            rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0)), "none", "setgunnertargetent(player)");
            rig.CheckEqual(mem.F32(gunnerTarget + VGT_targetOffset + 8), expectedZ + (sentient != 0 ? 5.0f : 0.0f), "setgunnertargetent(player): the gunner offset is the aim height (not lowered)");
            rig.CheckEqual(mem.F32(veh + VH.targetOffset + 8), sentient != 0 ? mainZ - 5.0f : mainZ, "a client target with a sentient lowers the main turret's target offset by 5 (retail's quirk)");
            rig.CheckResult(rig.CallMethod(0x006eca80, self), "none", "cleargunnertarget()");
            rig.Check(mem.I32(gunnerTarget + VGT_valid) == 0 && mem.I32(gunnerTarget + VGT_targetEnt) == 0x3ff, "cleargunnertarget(): gunner 0");

            // ---- the gunner index errors ----
            rig.CheckResult(rig.CallMethod(0x006749d0, self, new T6HudRig.VectorArg(1, 2, 3), 4), "error:Invalid gunner index set in SetGunnerTargetVec", "setgunnertargetvec(point, 4)");
            rig.CheckResult(rig.CallMethod(0x00521ec0, self, -1), "error:Invalid gunner index set in GetGunnerTargetVec", "getgunnertargetvec(-1)");
            rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(1, 2, 3), 7), "error:Invalid gunner index set in SetGunnerTargetEnt", "setgunnertargetent(player, offset, 7)");
            rig.CheckResult(rig.CallMethod(0x006eca80, self, 4), "error:Invalid gunner index set in ClearGunnerTarget", "cleargunnertarget(4)");
            rig.CheckResult(rig.CallMethod(0x004f5390, self, 4, 1.0f), "error:Invalid gunner index set in SetGunnerTurretOnTargetRange", "setgunnerturretontargetrange(4, 1)");
            rig.CheckResult(rig.CallMethod(0x004081b0, self, 4), "error:Invalid gunner index set in GetGunnerTargetEnt", "getgunnertargetent(4)");
            rig.CheckResult(rig.CallMethod(0x006dff70, self, 4), "error:Invalid gunner index set in GetGunnerAnimPitch", "getgunneranimpitch(4)");
            rig.CheckResult(rig.CallMethod(0x00570650, self, -2), "error:Invalid gunner index set in GetGunnerAnimYaw", "getgunneranimyaw(-2)");

            // ---- a dead vehicle: the turret states step down, nothing turns ----
            mem.I32(veh + VH.turret + VTU.turretState) = 2;
            mem.I32(gunnerState + VTU.turretState) = 2;
            mem.I32(veh + VH.hasTarget) = 1;
            mem.I32(ent + GE.health) = 0;
            g.VEH_UpdateAim(ent);
            g.VEH_UpdateGunnerAim(ent, 0);
            rig.Check(mem.I32(veh + VH.turret + VTU.turretState) == 1 && mem.I32(gunnerState + VTU.turretState) == 1, "a dead vehicle's turret states step 2 -> 1");
            g.VEH_UpdateAim(ent);
            g.VEH_UpdateGunnerAim(ent, 0);
            rig.Check(mem.I32(veh + VH.turret + VTU.turretState) == 0 && mem.I32(gunnerState + VTU.turretState) == 0, "then 1 -> 0");
            mem.I32(ent + GE.health) = 100;
            mem.I32(veh + VH.hasTarget) = 0;

            // ---- the VTOL: a remote-controlled def has no view limits; its gunner is the driver-controlled gun ----
            int vtol = TestSpawnHelicopter(rig, 2, GVehicleAimTests.GunnerDef, GVehicleAimTests.GunnerModel, new Vector3(3000, 0, 6000));
            if (vtol >= 0)
            {
                uint vent = T6GameMemory.Ent(vtol), vveh = g.VehicleOf(vent), vdef = g.VehDefOf(vveh);
                var vself = new T6HudRig.EntityArg(vtol);
                int vbarrel = mem.I32(vveh + VH.boneIndex + VT.barrel);
                float vrate = z.F32(vdef + VD.turretRotRate);
                rig.Check(vbarrel >= 0 && z.I32(vdef + VD.remoteControl) != 0, $"heli_player_gunner_mp: remote controlled, tag_barrel {vbarrel}, turretRotRate {vrate}, driver-controlled gun {z.I32(vdef + VD.driverControlledGunPos)}, gunnerRotRate {z.F32(vdef + VD.gunnerRotRate)}");
                g.G_DObjGetWorldBoneIndexPos(vent, vbarrel, out Vector3 vpos);
                Vector3 behind = vpos + TestAngleDir(40.0f, 150.0f) * 20000.0f;
                rig.CheckResult(rig.CallMethod(0x005363e0, vself, TestArg(behind)), "none", "the VTOL: setturrettargetvec(a point behind and below)");
                notifies.Clear();
                for (thinks = 0; thinks < 80 && !notifies.Contains("turret_on_target"); ++thinks)
                    g.TestVehRunThink(vent);
                float vyaw = (float)mem.I16(vent + VehGunYaw) * VehShortToAngle, vpitch = (float)mem.I16(vent + VehGunPitch) * VehShortToAngle;
                rig.Check(notifies.Contains("turret_on_target") && MathF.Abs(vyaw - 150.0f) < 1.0f && MathF.Abs(vpitch - 40.0f) < 1.0f,
                    $"a remote-controlled turret is not clamped: yaw {vyaw}, pitch {vpitch} after {thinks} thinks");
                // The driver-controlled gun with a script target: turned at gunnerRotRate, clamped to its weapon's arcs.
                int vgunBarrel = mem.I32(vveh + VH.boneIndex + VT.gunnerTags + GL.VehicleGunnerTags.barrel);
                if (vgunBarrel >= 0)
                {
                    g.G_DObjGetWorldBoneIndexPos(vent, vgunBarrel, out Vector3 vgunPos);
                    rig.CheckResult(rig.CallMethod(0x006749d0, vself, TestArg(vgunPos + TestAngleDir(10.0f, 15.0f) * 20000.0f)), "none", "the VTOL: setgunnertargetvec(point)");
                    string? trap = null;
                    try
                    {
                        for (int i = 0; i < 40; ++i)
                            g.TestVehRunThink(vent);
                    }
                    catch (T6GameTrap e)
                    {
                        trap = $"{e.Address:x8} {e.Message}";
                    }
                    float gunRate = z.F32(vdef + VD.gunnerRotRate);
                    T6WeaponDef gunDef = g.WeaponDefs.Def((uint)(z.U16(vdef + VD.gunnerWeaponIndex) & 0xff));
                    float gp = (float)mem.I16(vent + VehGunnerAngles) * VehShortToAngle, gy = (float)mem.I16(vent + VehGunnerAngles + 2) * VehShortToAngle;
                    rig.Check(trap == null, $"the driver-controlled gun aims at a script target without a trap: {trap}");
                    Console.WriteLine($"vehicle-aim: the VTOL's driver-controlled gun: pitch {gp}, yaw {gy} (gunnerRotRate {gunRate}, rest {z.F32(vdef + VD.gunnerRestAngles)} {z.F32(vdef + VD.gunnerRestAngles + 4)}, weapon arcs left {gunDef.leftArc} right {gunDef.rightArc} top {gunDef.topArc} bottom {gunDef.bottomArc})");
                }
            }
        }
        finally
        {
            g.VehicleNotifyHook = null;
        }
    }
}
