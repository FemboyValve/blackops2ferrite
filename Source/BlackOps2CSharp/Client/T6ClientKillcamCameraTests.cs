using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientKillcamCameraTests
{
    sealed class Entities(IT6WeaponDefs defs) : IT6KillcamEntities
    {
        internal readonly Dictionary<int, byte[]> States = [];
        internal readonly Dictionary<int, (Vector3 Origin, Vector3 Angles)> Poses = [];
        internal readonly Dictionary<int, float> Heads = [];
        internal readonly Dictionary<int, float> BoundsHeights = [];
        internal readonly Dictionary<int, T6KillcamVehicleDef> VehicleDefs = [];
        internal readonly Dictionary<string, float> Dvars = new()
        {
            ["cg_explosiveKillCamUpDist"] = 30, ["cg_explosiveKillCamBackDist"] = 100, ["cg_rocketKillCamUpDist"] = 10,
            ["cg_rocketKillCamBackDist"] = 200, ["cg_droneKillCamUpDist"] = 12, ["cg_droneKillCamBackDist"] = 220,
            ["cg_explosiveKillCamGroundUpDist"] = 8, ["cg_explosiveKillCamGroundBackDist"] = 40,
            ["cg_explosiveKillCamStopDist"] = 350, ["cg_explosiveKillCamStopDecelDist"] = 150, ["cg_scriptedKillCamFov"] = 50,
            ["cg_scriptedKillCamNearBlur"] = 4, ["cg_scriptedKillCamFarBlur"] = 2,
            ["cg_scriptedKillCamNearBlurStart"] = 0, ["cg_scriptedKillCamNearBlurEnd"] = 100,
            ["cg_scriptedKillCamFarBlurStart"] = 100, ["cg_scriptedKillCamFarBlurDist"] = 300,
            ["cg_artilleryKillCamFov"] = 30, ["cg_artilleryKillCamUpDist"] = 3, ["cg_artilleryKillCamBackDist"] = 30,
            ["cg_artilleryKillCamWallOutDist"] = 10, ["cg_artilleryKillCamWallSideDist"] = 30,
            ["cg_artilleryKillCamGroundUpDist"] = 15, ["cg_artilleryKillCamGroundBackDist"] = 30,
            ["cg_destructibleKillCamFov"] = 50, ["cg_destructibleKillCamZIncrease"] = 15,
            ["cg_destructibleKillCamNearBlur"] = 4, ["cg_destructibleKillCamFarBlur"] = 2,
            ["cg_destructibleKillCamNearBlurStart"] = 0, ["cg_destructibleKillCamNearBlurEnd"] = 100,
            ["cg_destructibleKillCamFarBlurStart"] = 100, ["cg_destructibleKillCamFarBlurDist"] = 300,
            ["cg_turretKillCamFov"] = 65, ["cg_turretKillCamBackOffset"] = -75, ["cg_turretKillCamSideOffset"] = 0,
            ["cg_turretKillCamHeightIncrease"] = 75,
            ["cg_turretKillCamNearBlur"] = 4, ["cg_turretKillCamFarBlur"] = 2,
            ["cg_turretKillCamNearBlurStart"] = 0, ["cg_turretKillCamNearBlurEnd"] = 25,
            ["cg_turretKillCamFarBlurStart"] = 100, ["cg_turretKillCamFarBlurDist"] = 300,
            ["cg_heliKillCamFov"] = 15,
            ["cg_heliKillCamNearBlur"] = 4, ["cg_heliKillCamFarBlur"] = 2,
            ["cg_heliKillCamNearBlurStart"] = 0, ["cg_heliKillCamNearBlurEnd"] = 100,
            ["cg_heliKillCamFarBlurStart"] = 100, ["cg_heliKillCamFarBlurDist"] = 300,
            ["cg_dogKillCamFov"] = 90, ["cg_dogKillCamForwardDist"] = -40, ["cg_dogKillCamUpDist"] = 30,
            ["cg_dogKillCamSideDist"] = 0, ["cg_dogKillCamDistFromEyes"] = 20, ["cg_dogKillMinDistFromTarget"] = 100,
        };
        internal readonly List<(Vector3 Start, Vector3 Mins, Vector3 End, int Pass, uint Mask)> Traces = [];
        internal Func<Vector3, Vector3, Vector3, uint, T6Trace> World = (_, _, _, _) => T6Trace.Clear;

        public byte[]? NextState(int entity) => States.GetValueOrDefault(entity);
        public bool Pose(int entity, out Vector3 origin, out Vector3 angles)
        {
            bool found = Poses.TryGetValue(entity, out var pose);
            (origin, angles) = pose;
            return found;
        }
        public bool TagHeight(int entity, string tag, out float height) => Heads.TryGetValue(entity, out height) && tag == "j_head";
        public T6Trace Trace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntity, uint mask)
        {
            Traces.Add((start, mins, end, passEntity, mask));
            return World(start, mins, end, mask);
        }
        public T6WeaponDef WeaponDef(uint weapon) => defs.Def(weapon);
        public float DvarFloat(string name) => Dvars[name];
        public float BoundsHeight(int entity) => BoundsHeights.GetValueOrDefault(entity);
        public T6KillcamVehicleDef? VehicleDef(int entity) => VehicleDefs.TryGetValue(entity, out var def) ? def : null;
    }

    static byte[] State(int number, int type, uint weapon = 0, int ground = 0x3ff, int parent = -1, uint flags = 0)
    {
        var image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)type);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon), weapon);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.groundEntityNum), (short)ground);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo), (ushort)(parent + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), flags);
        return image;
    }

    static bool Near(Vector3 a, Vector3 b, float epsilon = 1e-3f) => Vector3.Distance(a, b) < epsilon;

    static uint Trap(Action body)
    {
        try { body(); }
        catch (HksTrapException trap) { return trap.Address; }
        return 0;
    }

    [HudSuite("killcam-entity-classifier")]
    static void Classifier(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        var entities = new Entities(g.WeaponDefs);
        var camera = new T6ClientKillcamCamera(entities);
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        var fragDef = g.WeaponDefs.Def(frag);
        rig.Check(frag != 0 && fragDef.weapClass != T6WeapClass.WEAPCLASS_ROCKETLAUNCHER &&
            fragDef.weapType != T6WeapType.WEAPTYPE_PROJECTILE, "frag_grenade_mp is a thrown grenade");

        var cg = new LuiCodCgame { killCamEntity = 40 };
        rig.Check(camera.UpdateKillcamForEntity(cg, 40) == 0x3ff && cg.invalidKillCamEntity == 40,
            "00653288: the current killcam entity missing from the snapshot is remembered as invalid");
        cg = new LuiCodCgame { killCamEntity = 0x3ff };
        rig.Check(camera.UpdateKillcamForEntity(cg, 40) == 0x3ff && cg.invalidKillCamEntity == 0x3ff &&
            cg.killCamLastEntityNum == 0x3ff, "another missing entity leaves the state alone");

        entities.States[40] = State(40, 4, frag);
        camera.RestState = 9;
        rig.Check(camera.UpdateKillcamForEntity(cg, 40) == 40 && cg.killCamEntityType == T6ClientKillcamCamera.KC_EXPLOSIVE &&
            cg.killCamLastEntityNum == 40 && camera.RestState == T6ClientKillcamCamera.KC_ENT_MOVING,
            "a flying grenade is KC_EXPLOSIVE, moving");
        entities.States[40] = State(40, 4, frag, ground: 0x3fe);
        int expectedRest = fragDef.stickiness is 1 or 2 ? T6ClientKillcamCamera.KC_ENT_STUCK_WALL :
            fragDef.stickiness is 3 or 4 ? T6ClientKillcamCamera.KC_ENT_STUCK_GROUND : T6ClientKillcamCamera.KC_ENT_AT_REST;
        camera.UpdateKillcamForEntity(cg, 40);
        rig.Check(camera.RestState == expectedRest && expectedRest == T6ClientKillcamCamera.KC_ENT_AT_REST,
            "a grenade with a ground entity is at rest (the frag sticks to nothing)");

        entities.States[3] = State(3, 1);
        entities.States[40] = State(40, 4, frag, parent: 3);
        cg.killCamEntityType = 0;
        rig.Check(camera.UpdateKillcamForEntity(cg, 40) == 0x3ff && cg.invalidKillCamEntity == 0x3ff &&
            cg.killCamEntityType == T6ClientKillcamCamera.KC_EXPLOSIVE,
            "006533f5: a missile linked to a player has no camera (the type is still classified)");
        entities.States[40] = State(40, 4, frag, parent: 77);
        rig.Check(camera.UpdateKillcamForEntity(cg, 40) == 40, "a parent that is not in the snapshot does not count");

        foreach (string name in new[] { "smaw_mp", "usrpg_mp", "fhj18_mp" })
        {
            uint weapon = g.G_GetWeaponForFullName(name);
            if (weapon == 0) continue;
            var def = g.WeaponDefs.Def(weapon);
            entities.States[41] = State(41, 4, weapon);
            camera.UpdateKillcamForEntity(cg, 41);
            int expected = def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_BALLISTIC && def.inventoryType != 0
                ? T6ClientKillcamCamera.KC_ARTILLERY
                : def.weapClass == T6WeapClass.WEAPCLASS_ROCKETLAUNCHER
                    ? def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_DRONE ? T6ClientKillcamCamera.KC_DRONE : T6ClientKillcamCamera.KC_ROCKET
                    : def.weapType == T6WeapType.WEAPTYPE_PROJECTILE || def.impactType == 0xf
                        ? T6ClientKillcamCamera.KC_FAST_EXPLOSIVE : T6ClientKillcamCamera.KC_EXPLOSIVE;
            rig.Check(cg.killCamEntityType == expected && (name != "smaw_mp" || expected == T6ClientKillcamCamera.KC_ROCKET),
                $"{name} missile classifies from its weapon definition (type {cg.killCamEntityType})");
        }

        entities.States[50] = State(50, 0);
        rig.Check(camera.UpdateKillcamForEntity(cg, 50) == 50 && cg.killCamEntityType == T6ClientKillcamCamera.KC_SCRIPTED,
            "a general entity is a scripted camera");
        entities.States[51] = State(51, 6, frag);
        rig.Check(camera.UpdateKillcamForEntity(cg, 51) == 51 && cg.killCamEntityType == T6ClientKillcamCamera.KC_EXPLOSIVE,
            "a script mover carrying a grenade weapon is KC_EXPLOSIVE");
        entities.States[51] = State(51, 6, frag, flags: 0x20000);
        rig.Check(camera.UpdateKillcamForEntity(cg, 51) == 51 && cg.killCamEntityType == T6ClientKillcamCamera.KC_DESTRUCTIBLE,
            "a destructible script mover is KC_DESTRUCTIBLE");
        entities.States[52] = State(52, 0x10);
        rig.Check(camera.UpdateKillcamForEntity(cg, 52) == 52 && cg.killCamEntityType == T6ClientKillcamCamera.KC_DOG, "an actor is KC_DOG");
        entities.States[53] = State(53, 0xe);
        rig.Check(camera.UpdateKillcamForEntity(cg, 53) == 53 && cg.killCamEntityType == T6ClientKillcamCamera.KC_VEHICLE, "a vehicle is KC_VEHICLE");
        entities.States[54] = State(54, 0xc);
        rig.Check(camera.UpdateKillcamForEntity(cg, 54) == 54 && cg.killCamEntityType == T6ClientKillcamCamera.KC_HELICOPTER, "a helicopter entity classifies as KC_HELICOPTER");

        // The turret: an occupied or flagged turret has no camera.
        cg.nextSnap = new LuiCodSnapshot();
        entities.States[55] = State(55, 0xb);
        rig.Check(camera.UpdateKillcamForEntity(cg, 55) == 55 && cg.killCamEntityType == T6ClientKillcamCamera.KC_TURRET, "a free turret is KC_TURRET");
        cg.nextSnap.ps.eFlags = 0x100; cg.nextSnap.ps.viewlockedEntNum = 55;
        rig.Check(camera.UpdateKillcamForEntity(cg, 55) == 0x3ff && cg.killCamEntityType == 0 && cg.killCamLastEntityNum == 0x3ff,
            "the turret the followed player uses is no killcam entity");
        cg.nextSnap.ps.eFlags = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(entities.States[55].AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u), 0x8);
        rig.Check(camera.UpdateKillcamForEntity(cg, 55) == 0x3ff, "turret flags 0x28 without 0x80 are no killcam entity");
        BinaryPrimitives.WriteUInt32LittleEndian(entities.States[55].AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u), 0x88);
        rig.Check(camera.UpdateKillcamForEntity(cg, 55) == 55, "turret flag 0x80 keeps the camera");

        // All 5 previously trapped killcam entity cameras now run cleanly without trapping.
        cg.inKillCam = 1;
        cg.killCamLastEntityOrg = new(0, 0, 100);
        cg.killCamLookAt = new(400, 0, 100);
        foreach (int type in new[] { T6ClientKillcamCamera.KC_HELICOPTER, T6ClientKillcamCamera.KC_DESTRUCTIBLE,
            T6ClientKillcamCamera.KC_ARTILLERY, T6ClientKillcamCamera.KC_VEHICLE, T6ClientKillcamCamera.KC_TURRET })
        {
            cg.killCamEntityType = type;
            var view = new T6CgView { Time = 5000, Frametime = 16 };
            rig.Check(Trap(() => camera.UpdateEntity(cg, view, new T6ViewDvars(), 1.7f)) == 0 && view.Dof.IsActive,
                $"killcam entity type {type} runs without trapping and populates DOF");
        }
    }

    [HudSuite("killcam-entity-lookat")]
    static void LookAt(T6HudRig rig)
    {
        Span<float> axis = stackalloc float[9];
        float distance = T6ClientKillcamCamera.LookAtAxisAndDistance(new(10, 0, 0), new(10, 30, 40), axis);
        rig.Check(distance == 50.0f && Near(new(axis[0], axis[1], axis[2]), new(0, .6f, .8f)) &&
            Near(new(axis[3], axis[4], axis[5]), new(-1, 0, 0)) && Near(new(axis[6], axis[7], axis[8]), new(0, -.8f, .6f)),
            "LookAtAxisAndDistance: forward to the target, a horizontal right row, up = right x forward");
        T6ClientKillcamCamera.LookAtAxisAndDistance(default, new(0, 0, 5), axis);
        rig.Check(Near(new(axis[3], axis[4], axis[5]), new(1, 0, 0)), "a vertical forward takes (1, 0, 0) for its right row");

        Vector3 rotated = T6ClientKillcamCamera.RotatePointAroundVector(new(0, 0, 1), new(1, 0, 0), 90.0f);
        rig.Check(Near(rotated, new(0, 1, 0), 1e-5f), "RotatePointAroundVector turns counter-clockwise about its axis");
        rotated = T6ClientKillcamCamera.RotatePointAroundVector(Vector3.Normalize(new(1, 2, 3)), new(4, 5, 6), 360.0f);
        rig.Check(Near(rotated, new(4, 5, 6), 1e-4f), "a full turn is the identity");

        // The two points 8 degrees apart: the bisector.
        static Vector3 Direction(float degrees) => new(MathF.Cos(degrees * MathF.PI / 180), MathF.Sin(degrees * MathF.PI / 180), 0);
        Vector3 Forward(float apart)
        {
            Span<float> a = stackalloc float[9];
            float d = T6ClientKillcamCamera.LookAtBothPoints(Direction(0) * 100, Direction(apart) * 300, default, a);
            rig.Check(MathF.Abs(d - 100) < 1e-3f, "LookAtBothPoints returns the distance to the first point");
            return new(a[0], a[1], a[2]);
        }
        rig.Check(Near(Forward(8), Direction(4)), "points within 20 degrees: the camera looks along their bisector");
        rig.Check(Near(Forward(80), Direction(0)), "points more than 60 degrees apart: the camera looks at the first");
        // At a bisector 20 degrees off (cos between cos 30 and cos 10) the forward is between the first point's direction
        // turned 10 degrees towards the second and the first point itself.
        Vector3 blended = Forward(40);
        float angle = MathF.Atan2(blended.Y, blended.X) * 180 / MathF.PI;
        rig.Check(angle > 0.5f && angle < 9.5f && MathF.Abs(blended.Z) < 1e-4f, $"between, the forward blends back to the first point ({angle:F2} degrees)");
        float limit = MathF.Atan2(Forward(20.02f).Y, Forward(20.02f).X) * 180 / MathF.PI;
        rig.Check(MathF.Abs(limit - 10.0f) < 0.1f, "at the 10 degree limit the blend starts from the first direction turned 10 degrees");

        // A bisector that looks almost straight down falls back to the first point.
        Span<float> down = stackalloc float[9];
        T6ClientKillcamCamera.LookAtBothPoints(new(1, 0, -100), new(-1, 0, -100), default, down);
        rig.Check(Near(new(down[0], down[1], down[2]), Vector3.Normalize(new(1, 0, -100)), 1e-4f),
            "a bisector below z -0.98 is replaced by the first point's direction");
    }

    [HudSuite("killcam-entity-camera")]
    static void Camera(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        var entities = new Entities(g.WeaponDefs);
        var camera = new T6ClientKillcamCamera(entities);
        var dvars = new T6ViewDvars();

        // ---- the cache ----
        var cg = new LuiCodCgame { inKillCam = 0, killCamLastEntityNum = 40, killCamLookAtEntity = 3 };
        entities.States[40] = State(40, 4); entities.Poses[40] = (new(100, 0, 500), new(1, 2, 3));
        entities.States[3] = State(3, 1); entities.Poses[3] = (new(100, 400, 0), default);
        camera.UpdateEntityCache(cg);
        rig.Check(cg.killCamLastEntityOrg == default, "0057f3f0: outside a killcam nothing is cached");
        cg.inKillCam = 1;
        camera.UpdateEntityCache(cg);
        rig.Check(cg.killCamLastEntityOrg == new Vector3(100, 0, 500) && cg.killCamLastEntityAngles == new Vector3(1, 2, 3),
            "the killcam entity's pose is cached");
        rig.Check(cg.killCamLookAt == new Vector3(100, 400, 50), "the look-at point is 50 above an entity without a head tag");
        entities.Heads[3] = -64;
        camera.UpdateEntityCache(cg);
        rig.Check(cg.killCamLookAt == new Vector3(100, 400, 32), "with j_head it is half the head's height above the origin");
        entities.States.Remove(40); entities.Poses.Remove(40); entities.States.Remove(3);
        entities.Poses[3] = (new(9, 9, 9), default);
        camera.UpdateEntityCache(cg);
        rig.Check(cg.killCamLastEntityOrg == new Vector3(100, 0, 500) && cg.killCamLookAt == new Vector3(100, 400, 32),
            "an entity that left the snapshot keeps its last pose; a look-at entity that left keeps the last point");

        // ---- the explosive camera in open space ----
        cg = new LuiCodCgame { inKillCam = 1, killCamEntity = 40, killCamEntityType = T6ClientKillcamCamera.KC_EXPLOSIVE };
        cg.killCamLastEntityOrg = new(0, 0, 500); cg.killCamLookAt = new(300, 0, 100);
        var view = new T6CgView { Time = 10000, Frametime = 16 };
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        Vector3 dir = Vector3.Normalize(new(300, 0, -400)), up = new(.8f, 0, .6f);
        rig.Check(Near(view.Vieworg, new Vector3(0, 0, 500) + up * 30 - dir * 100, 1e-2f),
            "007a9140: the camera is cg_explosiveKillCamUpDist above and ...BackDist behind the entity, on the line to the target");
        rig.Check(entities.Traces[0].Mask == 0x280b001 && entities.Traces[0].Pass == 40 && entities.Traces[0].Mins == new Vector3(-4),
            "the camera box is traced from the entity, passing the killcam entity (mask 0x280b001)");
        rig.Check(Near(view.RefdefAxis0, Vector3.Normalize(Vector3.Normalize(new Vector3(300, 0, 100) - view.Vieworg) +
            Vector3.Normalize(new Vector3(0, 0, 500) - view.Vieworg)), 1e-3f), "it looks between the target and the entity");
        rig.Check(MathF.Abs(view.FovX - 50) < 1e-3f, "the field of view is cg_scriptedKillCamFov");
        rig.Check(cg.killCamStoppedTime == 0, "a slow explosive never takes the stopping path");

        // A target above the entity still puts the camera above it (the direction's z is forced to -1 before normalizing).
        cg.killCamLookAt = new(300, 0, 900);
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        Vector3 forced = Vector3.Normalize(new(300, 0, -1));
        rig.Check(Near(view.Vieworg, new Vector3(0, 0, 500) + new Vector3(-forced.Z, 0, forced.X) * 30 - forced * 100, 1e-2f),
            "a target above the entity: the offset direction is clamped downward");

        // ---- stuck to the ground: the ground distances; no clear start: 5 units off the surface ----
        cg.killCamLookAt = new(300, 0, 100);
        camera.RestState = T6ClientKillcamCamera.KC_ENT_STUCK_GROUND;
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(Near(view.Vieworg, new Vector3(0, 0, 500) + up * 8 - dir * 40, 1e-2f), "a ground-stuck explosive uses the ground distances");
        entities.World = (_, _, _, _) => T6Trace.Clear with { StartSolid = true, Fraction = 1.0f };
        entities.Traces.Clear();
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(entities.Traces.Count == 7 && entities.Traces[1].Mins == Vector3.Zero && entities.Traces[1].Mask == 0x2818011 &&
            entities.Traces[2].Start == new Vector3(0, 0, 506), "a start in solid is lifted 6 units three times");
        rig.Check(Near(view.Vieworg, new Vector3(0, 0, 500) + up * 5, 1e-3f), "with no clear start a stuck explosive's camera is 5 units along its up");
        camera.RestState = T6ClientKillcamCamera.KC_ENT_MOVING;
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(view.Vieworg == new Vector3(0, 0, 518), "a moving one keeps the last lifted start");

        // A blocked path slides along the blocking plane.
        entities.World = (start, _, end, _) => start == new Vector3(0, 0, 500)
            ? T6Trace.Clear with { Fraction = 0.5f, Normal = new(0, 0, -1) } : T6Trace.Clear;
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        Vector3 desired = new Vector3(0, 0, 500) + up * 30 - dir * 100, hit = Vector3.Lerp(new(0, 0, 500), desired, 0.5f);
        rig.Check(Near(view.Vieworg, new Vector3(desired.X, desired.Y, hit.Z - 0.1f), 1e-2f),
            "a blocked camera path continues along the plane, 0.1 off it");
        entities.World = (_, _, _, _) => T6Trace.Clear;

        // ---- a rocket near its target stops: the stopping point decelerates ----
        cg = new LuiCodCgame { inKillCam = 1, killCamEntity = 41, killCamEntityType = T6ClientKillcamCamera.KC_ROCKET };
        cg.killCamLastEntityOrg = new(0, 0, 500); cg.killCamLookAt = new(300, 0, 100);
        camera = new T6ClientKillcamCamera(entities);
        view = new T6CgView { Time = 10000, Frametime = 20 };
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(cg.killCamStoppedTime == 0, "the stop needs a previous frame (killCamFirstFrameRan)");
        rig.Check(Near(view.Vieworg, new Vector3(0, 0, 500) + up * 10 - dir * 200, 1e-2f), "the rocket camera uses the rocket distances");
        camera.LerpView(cg, view);
        rig.Check(cg.killCamFirstFrameRan && camera.PrevBombOrigin == new Vector3(0, 0, 500), "00411b20 records the entity origin of the frame");
        view.Time = 10020; cg.killCamLastEntityOrg = new(60, 0, 420);
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(cg.killCamStoppedTime == 0, "400 units from the target is outside cg_explosiveKillCamStopDist");
        camera.LerpView(cg, view);
        view.Time = 10040; cg.killCamLastEntityOrg = new(120, 0, 340);
        entities.World = (_, mins, _, mask) => mask == 0x811 && mins == Vector3.Zero ? T6Trace.Clear with { Fraction = 0.5f } : T6Trace.Clear;
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(cg.killCamStoppedTime == 10040 && camera.StoppedPos == new Vector3(120, 0, 340) &&
            Near(camera.StoppedVel, new(3, 0, -4), 1e-4f), "inside the stop distance the entity's position and velocity (per ms) are taken");
        rig.Check(MathF.Abs(camera.StoppedDecelTime - 0.5f * 150 * 2 / 5) < 1e-3f,
            "the deceleration time is twice the clear distance along the velocity over the speed");
        entities.World = (_, _, _, _) => T6Trace.Clear;
        camera.LerpView(cg, view);
        view.Time = 10050; cg.killCamLastEntityOrg = new(150, 0, 300);
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        // 10 ms into a 30 ms deceleration: v * (1 - 10 / 60) * 10 from the stopped position.
        Vector3 bomb = new Vector3(120, 0, 340) + new Vector3(3, 0, -4) * (1 - 10f / 60f) * 10;
        Vector3 bombDir = Vector3.Normalize(new Vector3(300, 0, 100) - bomb);
        rig.Check(Near(view.Vieworg, bomb + new Vector3(-bombDir.Z, 0, bombDir.X) * 10 - bombDir * 200, 2e-2f),
            "after the stop the camera follows the decelerating point, not the entity");

        // ---- the scripted camera ----
        cg = new LuiCodCgame { inKillCam = 1, killCamEntity = 50, killCamEntityType = T6ClientKillcamCamera.KC_SCRIPTED };
        cg.killCamLastEntityOrg = new(10, 0, 0); cg.killCamLookAt = new(10, 30, 40);
        entities.States[50] = State(50, 0);
        view = new T6CgView { Time = 5000, Frametime = 16 };
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(view.Vieworg == new Vector3(10, 0, 0) && Near(view.RefdefAxis0, new(0, .6f, .8f)) && MathF.Abs(view.FovX - 50) < 1e-3f,
            "006dd5a0: an unrotated camera entity looks at the target from its origin with cg_scriptedKillCamFov");
        entities.States[50][GL.entityState_s.un2] = 35;
        cg.killCamLastEntityAngles = new(10, 90, 0);
        camera.UpdateEntity(cg, view, dvars, 16f / 9f);
        rig.Check(MathF.Abs(view.FovX - 35) < 1e-3f, "the camera entity's own field of view wins");
        rig.Check(MathF.Abs(view.RefdefViewAngles.X - 10) <= 0.0037f && MathF.Abs(view.RefdefViewAngles.Y - 90) <= 0.0033f &&
            MathF.Abs(view.RefdefViewAngles.Z) <= 0.0021f && view.RefdefViewAngles != new Vector3(10, 90, 0),
            "a rotated camera entity keeps its angles, with the tremor (at most 0.0036 / 0.0032 / 0.002 degrees)");

        // ---- CG_LerpKillCamView ----
        camera = new T6ClientKillcamCamera(entities);
        cg = new LuiCodCgame { inKillCam = 0, killCamEntity = 0x3ff, killCamLerpEndTime = 10300 };
        view = new T6CgView { Time = 10000, Frametime = 0, Vieworg = new(0, 0, 0), RefdefViewAngles = new(0, 170, 0) };
        camera.LerpView(cg, view);                                  // the frame before the killcam: only the old view is recorded
        rig.Check(camera.OldViewOrg == default && camera.OldViewAngles == new Vector3(0, 170, 0), "every frame ends by recording the view");
        cg.inKillCam = 1;
        view.Time = 10100; view.Frametime = 100; view.Vieworg = new(300, 0, 0); view.RefdefViewAngles = new(0, -170, 0);
        camera.LerpView(cg, view);
        rig.Check(Near(view.Vieworg, new(100, 0, 0), 1e-3f), "inside the blend the view moves frametime / (end - oldTime) of the way");
        float yaw = view.RefdefViewAngles.Y;
        rig.Check(MathF.Abs(yaw - (170 + 20f / 3f)) < 1e-3f && view.RenderingThirdPerson == 1,
            "the angles take the short way; the blend renders third person");
        rig.Check(camera.OldViewOrg == view.Vieworg && !cg.killCamFirstFrameRan, "the blended view is the next frame's old view");
        view.Time = 10300; view.Vieworg = new(300, 0, 0);
        camera.LerpView(cg, view);
        rig.Check(view.Vieworg == new Vector3(300, 0, 0), "at the end time the blend is over");
        cg.inKillCam = 0; cg.killCamLerpEndTime = 99999; view.Vieworg = new(7, 7, 7);
        camera.LerpView(cg, view);
        rig.Check(view.Vieworg == new Vector3(7, 7, 7) && camera.OldViewOrg == new Vector3(7, 7, 7), "outside a killcam nothing blends");
        rig.Check(!T6ClientKillcamCamera.Enabled(cg) && T6ClientKillcamCamera.Enabled(new LuiCodCgame { inKillCam = 1, killCamEntityType = 4 }),
            "0056c870: the entity camera is enabled in a killcam with a classified entity");
    }

    [HudSuite("killcam-entity-states")]
    static void EntityStates(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        int time = 1000;
        var entities = new T6ClientKillcamEntities(() => time, _ => 800.0f, weapon => rig.Game.WeaponDefs.Def(weapon),
            (_, _, _, _, _, _) => T6Trace.Clear);
        static ServerSnapshot Snapshot(int serverTime, int snapFlags, params byte[][] images)
        {
            using var stream = new MemoryStream(); using var output = new BinaryWriter(stream);
            output.Write(1); output.Write(images.Length);
            foreach (var image in images)
            {
                output.Write(BinaryPrimitives.ReadInt32LittleEndian(image)); output.Write(1);
                output.Write(image.Length); output.Write(image);
            }
            return new ServerSnapshot
            {
                ServerTime = serverTime, SnapFlags = snapFlags, PlayerState = [], ClientStates = [], MatchState = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = stream.ToArray() }
            };
        }
        static byte[] Mover(int number, Vector3 origin, int parent = -1)
        {
            var image = State(number, 0, parent: parent);
            int pos = GL.entityState_s.lerp + GL.LerpEntityState.pos;
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + 12), origin.X);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + 16), origin.Y);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + 20), origin.Z);
            return image;
        }
        rig.Check(entities.NextState(60) is null && !entities.Pose(60, out _, out _), "no snapshot: no entity");
        entities.Admit(Snapshot(1000, 0, Mover(60, new(0, 0, 0)), State(5, 1)));
        entities.Admit(Snapshot(1100, 0, Mover(60, new(100, 0, 0)), State(5, 1)));
        time = 1050;
        rig.Check(entities.NextState(60) is { } next && BinaryPrimitives.ReadInt32LittleEndian(next) == 60, "the newest snapshot's state is nextState");
        rig.Check(entities.Pose(60, out Vector3 origin, out _) && origin == new Vector3(50, 0, 0),
            "a general entity's pose is interpolated between its two states at the cgame time");
        rig.Check(!entities.Pose(5, out _, out _), "a player has no pose without a presentation or a snapshot pose owner");
        entities.SnapshotPose = n => n == 5 ? (new Vector3(1, 2, 3), new Vector3(0, 90, 0)) : null;
        rig.Check(entities.Pose(5, out origin, out Vector3 angles) && origin == new Vector3(1, 2, 3) && angles.Y == 90, "the snapshot pose serves a headless client");
        entities.PresentationPose = n => n == 5 ? (new Vector3(4, 5, 6), default) : null;
        rig.Check(entities.Pose(5, out origin, out _) && origin == new Vector3(4, 5, 6), "the presentation's lerped pose wins");
        entities.TagHeightOwner = (n, tag) => n == 5 && tag == "j_head" ? 60.0f : null;
        rig.Check(entities.TagHeight(5, "j_head", out float height) && height == 60 && !entities.TagHeight(60, "j_head", out _), "the tag height comes from the DObj owner");
        // Linked general entity resolves its world pose via CG_LinkTransformForEntity (no trap).
        byte[] linkedMover = Mover(60, new(0, 0, 0), parent: 5);
        int deltaPos = GL.entityState_s.lerp + GL.LerpEntityState.pos + 24;
        BinaryPrimitives.WriteSingleLittleEndian(linkedMover.AsSpan(deltaPos), 10.0f);
        entities.Admit(Snapshot(1200, 0, linkedMover, State(5, 1)));
        rig.Check(entities.Pose(60, out origin, out _) && Near(origin, new(14, 5, 6), 1e-3f),
            "a linked general entity resolves its world pose relative to its parent");
        entities.Admit(Snapshot(1300, 0, State(5, 1)));
        rig.Check(entities.NextState(60) is null, "an entity that left the snapshot is not valid");
        entities.Admit(Snapshot(1400, 4, Mover(60, new(500, 0, 0))));
        time = 1350;
        rig.Check(entities.Pose(60, out origin, out _) && origin == new Vector3(500, 0, 0), "a map restart forgets the previous states");
    }

    [HudSuite("killcam-engine-features")]
    static void EngineFeatures(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        var entities = new Entities(g.WeaponDefs);
        var camera = new T6ClientKillcamCamera(entities);
        var dvars = new T6ViewDvars();

        // 1. Camera shake in explosive and artillery killcams.
        var cg = new LuiCodCgame
        {
            inKillCam = 1, killCamEntity = 40, killCamEntityType = T6ClientKillcamCamera.KC_EXPLOSIVE,
            killCamLastEntityOrg = new(0, 0, 200), killCamLookAt = new(300, 0, 100),
        };
        var calmView = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, calmView, dvars, 16f / 9f);
        var shakenView = new T6CgView { Time = 10050, Frametime = 16, CameraShake = new T6CameraShakeSet(new byte[4 * 0x24]) };
        shakenView.CameraShake.StartShakeCamera(10000, calmView.Vieworg, 0.8f, 500, calmView.Vieworg, 500.0f);
        camera.UpdateEntity(cg, shakenView, dvars, 16f / 9f);
        rig.Check(shakenView.RefdefViewAngles != calmView.RefdefViewAngles && shakenView.RefdefAxis0 != calmView.RefdefAxis0,
            "CG_ShakeCamera perturbs RefdefViewAngles and RefdefAxis in UpdateExplosive");

        cg.killCamEntityType = T6ClientKillcamCamera.KC_ARTILLERY;
        var artCalm = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, artCalm, dvars, 16f / 9f);
        var artShaken = new T6CgView { Time = 10050, Frametime = 16, CameraShake = new T6CameraShakeSet(new byte[4 * 0x24]) };
        artShaken.CameraShake.StartShakeCamera(10000, artCalm.Vieworg, 0.8f, 500, artCalm.Vieworg, 500.0f);
        camera.UpdateEntity(cg, artShaken, dvars, 16f / 9f);
        rig.Check(artShaken.RefdefViewAngles != artCalm.RefdefViewAngles && MathF.Abs(artCalm.FovX - 30.0f) < 1e-3f,
            "KC_ARTILLERY applies cg_artilleryKillCamFov and CG_ShakeCamera");

        // 2. Destructible killcam uses bounds height + ZIncrease + destructible DOF.
        entities.BoundsHeights[51] = 80.0f;
        cg.killCamEntity = 51;
        cg.killCamEntityType = T6ClientKillcamCamera.KC_DESTRUCTIBLE;
        cg.killCamLastEntityOrg = new(0, 0, 10);
        cg.killCamLookAt = new(200, 0, 105);
        var destView = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, destView, dvars, 16f / 9f);
        rig.Check(Near(destView.Vieworg, new(0, 0, 105), 1e-3f) && destView.Dof.IsActive && destView.Dof.FarStart > 200.0f,
            "KC_DESTRUCTIBLE raises camera by boundsHeight + cg_destructibleKillCamZIncrease and populates DOF");

        // 3. Turret killcam offsets back and up from turret yaw.
        cg.killCamEntity = 55;
        cg.killCamEntityType = T6ClientKillcamCamera.KC_TURRET;
        cg.killCamLastEntityOrg = new(100, 50, 20);
        cg.killCamLastEntityAngles = new(0, 0, 0);
        cg.killCamLookAt = new(500, 50, 95);
        var turretView = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, turretView, dvars, 16f / 9f);
        rig.Check(Near(turretView.Vieworg, new(25, 50, 95), 1e-2f) && MathF.Abs(turretView.FovX - 65.0f) < 1e-3f && turretView.Dof.IsActive,
            "KC_TURRET positions camera using back/side/height offsets, cg_turretKillCamFov, and turret DOF");

        // 4. Vehicle and Helicopter killcams use VehicleDef.killcam* parameters and populate DOF.
        entities.VehicleDefs[53] = new T6KillcamVehicleDef(
            Dist: 250, ZDist: 80, MinDist: 50, ZTargetOffset: 20, Fov: 55,
            NearBlur: 5, NearBlurStart: 0, NearBlurEnd: 60, FarBlur: 3, FarBlurStart: 120, FarBlurEnd: 240);
        cg.killCamEntity = 53;
        cg.killCamEntityType = T6ClientKillcamCamera.KC_VEHICLE;
        cg.killCamLastEntityOrg = new(0, 0, 0);
        cg.killCamLookAt = new(400, 0, 60);
        var vehView = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, vehView, dvars, 16f / 9f);
        rig.Check(Near(vehView.Vieworg, new(-250, 0, 80), 1e-2f) && MathF.Abs(vehView.FovX - 55.0f) < 1e-3f &&
            MathF.Abs(vehView.Dof.NearBlur - 5.0f) < 1e-3f && MathF.Abs(vehView.Dof.FarBlur - 3.0f) < 1e-3f,
            "KC_VEHICLE uses VehicleDef killcamDist/ZDist/FOV and populates VehicleDef DOF");

        entities.VehicleDefs[54] = entities.VehicleDefs[53];
        cg.killCamEntity = 54;
        cg.killCamEntityType = T6ClientKillcamCamera.KC_HELICOPTER;
        var heliView = new T6CgView { Time = 10050, Frametime = 16 };
        camera.UpdateEntity(cg, heliView, dvars, 16f / 9f);
        rig.Check(Near(heliView.Vieworg, new(-250, 0, 80), 1e-2f) && MathF.Abs(heliView.FovX - 15.0f) < 1e-3f && heliView.Dof.IsActive,
            "KC_HELICOPTER uses VehicleDef offsets with cg_heliKillCamFov and heli DOF");

        // 5. AdditionalPostFx evaluates active killcam DOF and packs EffectDepthOfField constants.
        var postFxState = T6ClientAdditionalPostFx.Evaluate(
            new LuiCodCgame(), new T6ClientVisionSets.RefdefVision(), 1.0f, 1280.0f, 720.0f,
            dvars: new Dvars(), depthOfField: vehView.Dof, nearClip: 4.0f, farClip: 10000.0f);
        var published = T6PostFxParameters.Build(postFxState, 1.0f);
        rig.Check(postFxState.PrimaryOverlay == AdditionalPostFxFlags.DepthOfField &&
            published.EffectId == T6PostFxParameters.EffectDepthOfField &&
            MathF.Abs(published.FilterTap1.X - 5.0f) < 1e-3f && MathF.Abs(published.FilterTap1.Y - 3.0f) < 1e-3f,
            "T6ClientAdditionalPostFx selects DepthOfField pass and publishes refdef.dof distances and blur radii");

        // 6. Slow-motion time dilation updates CodeTimeScale and feeds T6ClientClock.SetCGameTime.
        var slowMo = new T6SlowMotion { FrameTime = 1000 };
        slowMo.CG_ParseTimeScale("1000 500 1.0 0.25", 1000);
        slowMo.UpdateSlowMotion(250);
        rig.Check(slowMo.CodeTimeScale < 0.7f && slowMo.CodeTimeScale > 0.5f && slowMo.CgSlowMotionModified,
            "T6SlowMotion dilates CodeTimeScale during final killcam slow-mo lerp");
        var clock = new T6ClientClock();
        clock.ParseSnapshot(1000, 0);
        clock.SetCGameTime(1000, new T6ClientClock.Frame(TimeScale: slowMo.CodeTimeScale, SlowMotionModified: true), out bool consumed);
        rig.Check(consumed && clock.Active, "T6ClientClock consumes SlowMotionModified with dilated TimeScale");
    }
}
