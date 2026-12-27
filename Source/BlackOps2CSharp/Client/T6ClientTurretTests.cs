using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// hud suites "client-turret" / "client-turret-packet" (BlackOps2CSharpTests hud <install> <map> client-turret ...): the
// cgame turret owner (T6ClientTurret.cs) against the t6mp bodies named there. Expected values are worked from the
// bodies (the constants are the image's), not taken from the port.
// ============================================================================

internal static class T6ClientTurretTests
{
    const int LerpU = GL.entityState_s.lerp + GL.LerpEntityState.u;

    static byte[] Turret(int number, float pitch, float yaw, float third, uint eFlags = 0, uint turretFlags = 0, int otherEntityNum = 0x3ff,
        float pivotOffset = 0, uint eFlags2 = 0)
    {
        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 0xb);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum), (ushort)otherEntityNum);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), eFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2), eFlags2);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.gunAngles), pitch);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.gunAngles + 4), yaw);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.gunAngles + 8), third);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.pivotOffset), pivotOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.flags), turretFlags);
        return image;
    }

    static byte[] PlayerState(int clientNum, uint eFlags = 0, int viewlocked = 0x3ff, float pitch = 0, float yaw = 0)
    {
        byte[] ps = new byte[GL.playerState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), clientNum);
        BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.eFlags), eFlags);
        BinaryPrimitives.WriteInt16LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked_entNum), (short)viewlocked);
        BinaryPrimitives.WriteSingleLittleEndian(ps.AsSpan(GL.playerState_s.viewangles), pitch);
        BinaryPrimitives.WriteSingleLittleEndian(ps.AsSpan(GL.playerState_s.viewangles + 4), yaw);
        return ps;
    }

    [HudSuite("client-turret")]
    static void Owner(T6HudRig rig)
    {
        // The offsets the t6mp bodies use: nextState at centity +0x1dc, lerp.u.turret at +0x230 (0040d495), the turret
        // flags at +0x24c (0079ff30), otherEntityNum at +0x2ba (0079ff21).
        rig.CheckEqual(LerpU, 0x230 - 0x1dc, "lerp.u is entityState +0x54");
        rig.CheckEqual(LerpU + GL.LerpEntityStateTurret.flags, 0x24c - 0x1dc, "lerp.u.turret.flags is entityState +0x70");
        rig.CheckEqual(GL.entityState_s.otherEntityNum, 0x2ba - 0x1dc, "otherEntityNum is entityState +0xde");

        // ---- CG_ShouldDelayEntityPacketPostPS / CG_IsCarriedTurretEnt ----
        byte[] free = PlayerState(3);
        byte[] onTurret = PlayerState(3, 0x300, 80);
        rig.Check(!T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(80, 0, 0, 0), free), "a turret nobody uses is processed in the packet pass");
        rig.Check(T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(80, 0, 0, 0), onTurret), "the turret the player is on waits for the player state");
        rig.Check(!T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(81, 0, 0, 0), onTurret), "another turret does not");
        rig.Check(!T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(80, 0, 0, 0), PlayerState(3, 0, 80)), "a view lock without eFlags 0x300 is no turret use");
        rig.Check(T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(82, 0, 0, 0, turretFlags: 8, otherEntityNum: 3), free), "the turret the player carries waits too");
        rig.Check(!T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(82, 0, 0, 0, turretFlags: 8, otherEntityNum: 4), free), "one somebody else carries does not");
        rig.Check(!T6ClientTurret.ShouldDelayEntityPacketPostPS(Turret(82, 0, 0, 0, turretFlags: 0, otherEntityNum: 3), free), "nor one that is not carried");
        rig.Check(T6ClientTurret.IsCarriedTurretEnt(Turret(82, 0, 0, 0, turretFlags: 8, otherEntityNum: 3), free)
            && !T6ClientTurret.IsCarriedTurretEnt(Turret(82, 0, 0, 0, turretFlags: 8, otherEntityNum: 4), free), "CG_IsCarriedTurretEnt");

        // ---- CG_Turret's gates and model choice ----
        rig.Check(T6ClientTurret.Hidden(Turret(80, 0, 0, 0, eFlags: 0x20), false) && !T6ClientTurret.Hidden(Turret(80, 0, 0, 0), true)
            && T6ClientTurret.Hidden(Turret(80, 0, 0, 0, eFlags2: 0x20000), true) && !T6ClientTurret.Hidden(Turret(80, 0, 0, 0, eFlags2: 0x20000), false),
            "hidden: eFlags 0x20, or eFlags2 0x20000 in a demo");
        byte[] enemy = Turret(80, 0, 0, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(enemy.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction), (5 << 4) | 2);
        rig.Check(T6ClientTurret.UsesAlternateModel(enemy, true, true, 0, 3, 1), "an enemy turret seen with perk 0x36 uses the alternate model");
        rig.Check(!T6ClientTurret.UsesAlternateModel(enemy, false, true, 0, 3, 1) && !T6ClientTurret.UsesAlternateModel(enemy, true, false, 0, 3, 1)
            && !T6ClientTurret.UsesAlternateModel(enemy, true, true, 0x40, 3, 1), "not without the model, the perk, or with otherFlags 0x40");
        rig.Check(!T6ClientTurret.UsesAlternateModel(enemy, true, true, 0, 3, 2), "not a turret of the viewer's team");
        byte[] ffa = Turret(80, 0, 0, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ffa.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction), 3 << 4);
        rig.Check(!T6ClientTurret.UsesAlternateModel(ffa, true, true, 0, 3, 0) && T6ClientTurret.UsesAlternateModel(ffa, true, true, 0, 4, 0),
            "without teams: not the viewer's own turret, but another player's");

        // ---- CG_Turret_PreControllers ----
        var pose = new T6ClientTurretPose();
        T6ClientTurret.PreControllers(ref pose, Turret(80, 10, 350, -4), Turret(80, 20, 10, 4, pivotOffset: 12.5f), free, 1000, 0.25f);
        rig.Check(!pose.PlayerUsing && pose.FiringOffset == 0, "an idle turret: not used, no firing offset");
        rig.CheckEqual(pose.Pitch, (10 * 0.0027777778f - MathF.Floor(10 * 0.0027777778f + 0.5f)) * 360.0f * 0.25f + 10, "pitch: prev + short arc * frameInterpolation");
        float yawArc = ((10f - 350f) * 0.0027777778f - MathF.Floor((10f - 350f) * 0.0027777778f + 0.5f)) * 360.0f;
        rig.Check(MathF.Abs(yawArc - 20) < 0.001f, $"the yaw arc 350 -> 10 is the short way (+20): {yawArc}");
        rig.CheckEqual(pose.Yaw, yawArc * 0.25f + 350, "yaw over the short arc");
        rig.CheckEqual(pose.BarrelPitch, (8 * 0.0027777778f - MathF.Floor(8 * 0.0027777778f + 0.5f)) * 360.0f * 0.25f + -4, "barrel pitch from the third gun angle");
        rig.CheckEqual(pose.PivotOffset, 12.5f, "pivotOffset from nextState");
        // Firing: (cos((time * 0.001 * 360 / 0.15 - 180) degrees) + 1) * -1 * 0.5; at time 0 the cosine is -1 (offset 0),
        // at 75 ms (half a period) it is +1 (offset -1).
        T6ClientTurret.PreControllers(ref pose, Turret(80, 0, 0, 0), Turret(80, 0, 0, 0, eFlags: 0x40), free, 75, 0);
        float phase = (75f * 0.001f * 360.0f / 0.15f - 180.0f) * 0.017453292f;
        rig.CheckEqual(pose.FiringOffset, ((float)Math.Cos(phase) + 1.0f) * -1.0f * 0.5f, "the firing offset at 75 ms");
        rig.Check(MathF.Abs(pose.FiringOffset + 1) < 0.0001f, $"is -1 at half a period: {pose.FiringOffset}");
        // A used turret takes the view angles and no barrel pitch.
        T6ClientTurret.PreControllers(ref pose, Turret(80, 10, 20, 30), Turret(80, 10, 20, 30), PlayerState(3, 0x300, 80, -7, 123), 0, 0.5f);
        rig.Check(pose.PlayerUsing && pose.Pitch == -7 && pose.Yaw == 123 && pose.BarrelPitch == 0, "a used turret takes the player's view angles");

        // ---- CG_Turret_UpdateMinigun ----
        var spin = new T6ClientTurretPose { MinigunRotation = 5 };
        T6ClientTurret.UpdateMinigun(ref spin, Turret(80, 0, 0, 0), false, 500, 1000, 30, 16);
        rig.CheckEqual(spin.MinigunRotation, 0f, "a turret that is no minigun has no rotation");
        spin = default;
        T6ClientTurret.UpdateMinigun(ref spin, Turret(80, 0, 0, 0, eFlags: 0x40), true, 500, 1000, 30, 16);
        rig.CheckEqual(spin.MinigunRotationSpeed, 16f * (1.0f / 500f) + 0f, "firing spins up by frametime / spinUpTime");
        rig.CheckEqual(spin.MinigunRotation, 30f * spin.MinigunRotationSpeed, "and turns by spinRate * speed");
        spin.MinigunRotationSpeed = 0.99f;
        T6ClientTurret.UpdateMinigun(ref spin, Turret(80, 0, 0, 0, eFlags2: 0x400000), true, 500, 1000, 30, 16);
        rig.CheckEqual(spin.MinigunRotationSpeed, 1f, "the speed is capped at 1 (eFlags2 0x400000 spins up too)");
        spin.MinigunRotationSpeed = 0.01f;
        T6ClientTurret.UpdateMinigun(ref spin, Turret(80, 0, 0, 0), true, 500, 1000, 30, 16);
        rig.CheckEqual(spin.MinigunRotationSpeed, 0f, "an idle minigun spins down to 0, never below");

        // ---- CG_Turret_DoControllers ----
        Span<T6DObjControl> controls = stackalloc T6DObjControl[16];
        var tags = new T6ClientTurretTags { Aim = 2, AimAnimated = 0xff, Flash = 5, Spin = 6, AimPivot = 3, Weapon = 0xff };
        var aim = new T6ClientTurretPose { Pitch = 15, Yaw = 40, BarrelPitch = 6, MinigunRotation = 90 };
        T6ClientTurret.DoControllers(aim, default, tags, controls);
        Span<float> a = stackalloc float[3] { 15, 0, 0 };
        rig.Check(controls[3].Kind == T6DObjControl.LocalTag && controls[3].Quat == T6DObjControlMath.DObjSetAngles(a) && controls[3].Trans == default,
            "with a pivot: tag_aim_pitch takes (pitch, 0, 0) as a local tag");
        a[0] = 0; a[1] = 40;
        rig.Check(controls[2].Kind == T6DObjControl.LocalTag && controls[2].Quat == T6DObjControlMath.DObjSetAngles(a) && controls[2].Trans == default,
            "tag_aim takes (0, yaw, 0) and no offset");
        a[0] = 6; a[1] = 0;
        rig.Check(controls[5].Kind == T6DObjControl.ControlAngles && controls[5].Quat == T6DObjControlMath.DObjSetAngles(a), "tag_flash takes the barrel pitch as control angles");
        a[0] = 0; a[2] = 90;
        rig.Check(controls[6].Kind == T6DObjControl.LocalTag && controls[6].Quat == T6DObjControlMath.DObjSetAngles(a), "tag_spin takes the barrel rotation");
        rig.Check(controls[0].Kind == 0 && controls[1].Kind == 0 && controls[4].Kind == 0, "no other bone is written");

        // Without a pivot: (pitch, yaw, 0) on the aim bones with the swing offset; pitch 0 / yaw 0 leaves (off, 0, -0).
        controls.Clear();
        tags = new T6ClientTurretTags { Aim = 2, AimAnimated = 4, Flash = 0xff, Spin = 0xfe, AimPivot = 0xff, Weapon = 7 };
        T6ClientTurret.DoControllers(new T6ClientTurretPose { PivotOffset = 10 }, default, tags, controls);
        rig.Check(controls[2].Kind == T6DObjControl.LocalTag && controls[2].Trans == new Vector3(10, 0, 0) && controls[4].Trans == new Vector3(10, 0, 0),
            $"no pivot, level gun: the aim bones sit pivotOffset ahead: {controls[2].Trans}");
        rig.Check(controls[7].Kind == 0, "no firing offset: tag_weapon is not written");
        controls.Clear();
        aim = new T6ClientTurretPose { Pitch = 30, Yaw = 0, PivotOffset = 10 };
        T6ClientTurret.DoControllers(aim, default, tags, controls);
        float cp = (float)Math.Cos(30 * 0.017453292f), sp = (float)Math.Sin(30 * 0.017453292f);
        rig.Check(controls[2].Trans == new Vector3((1.0f - cp) * 10 * -1.3f * 0.0f + 0.0f * 10 * 1.0f + (cp * 10 + 0.0f), 0, -(sp * 10) + 0.0f),
            $"pitched 30 degrees: (cos * off, 0, -sin * off): {controls[2].Trans}");
        // Firing: the aim bones move along the gun's forward axis, tag_weapon back.
        controls.Clear();
        aim = new T6ClientTurretPose { Pitch = 0, Yaw = 90, PivotOffset = 0, FiringOffset = -0.5f };
        T6ClientTurret.DoControllers(aim, default, tags, controls);
        Span<float> axis = stackalloc float[9];
        Span<float> yaw90 = stackalloc float[3] { 0, 90, 0 };
        GscBuiltinsCommon.AnglesToAxis(yaw90, axis);
        Vector3 push = new(axis[0] * -0.5f, axis[1] * -0.5f, axis[2] * -0.5f);
        rig.Check(controls[7].Kind == T6DObjControl.LocalTag && controls[7].Trans == -push, "tag_weapon takes the opposite of the firing push");
        rig.Check(Vector3.Distance(controls[2].Trans, push) < 1e-6f, $"the aim bones take the push: {controls[2].Trans} / {push}");
        // A used turret aims relative to the entity's angles.
        controls.Clear();
        tags = new T6ClientTurretTags { Aim = 2, AimAnimated = 0xff, Flash = 0xff, Spin = 0xfe, AimPivot = 3, Weapon = 0xff };
        T6ClientTurret.DoControllers(new T6ClientTurretPose { PlayerUsing = true, Pitch = 10, Yaw = 100 }, new Vector3(4, 70, 0), tags, controls);
        a[0] = (6 * 0.0027777778f - MathF.Floor(6 * 0.0027777778f + 0.5f)) * 360.0f; a[1] = 0; a[2] = 0;
        rig.Check(controls[3].Quat == T6DObjControlMath.DObjSetAngles(a), "a used turret: pitch relative to the entity");
        a[0] = 0; a[1] = (30 * 0.0027777778f - MathF.Floor(30 * 0.0027777778f + 0.5f)) * 360.0f;
        rig.Check(controls[2].Quat == T6DObjControlMath.DObjSetAngles(a), "and yaw relative to the entity");

        // ---- the sentry gun model: its tags, and the controlled locals composed like the server's DObj pose ----
        XAssetDatabase database = rig.Game.Database;
        var asset = database.Find(XAssetType.XModel, "t6_wpn_turret_sentry_gun");
        rig.Check(asset != null, "the sentry gun model is loaded");
        if (asset == null)
            return;
        var zone = database.Zones.First(z => z.IsLoaded && z.Complete);
        T6SkeletalModel model = T6SkeletalExtractor.Extract(zone, asset.Header);
        T6ClientTurretTags sentry = T6ClientTurretTags.Find([model]);
        rig.Check(sentry.Aim != 0xff && sentry.Flash != 0xff, $"the sentry gun has tag_aim ({sentry.Aim}) and tag_flash ({sentry.Flash})");
        var sampler = new T6PlayerPoseSampler(database, rig.ClientEngine.Weapons);
        T6BoneSample[] locals = sampler.BaseLocals(asset.Header);
        var sentryControls = new T6DObjControl[160];
        T6ClientTurret.DoControllers(new T6ClientTurretPose { Pitch = 12, Yaw = 35, BarrelPitch = 5 }, default, sentry, sentryControls);
        var flat = new T6DObjAnimMat[locals.Length];
        T6BoneSample[] controlled = (T6BoneSample[])locals.Clone();
        T6ClientTurret.ApplyControls(model, controlled, sentryControls, flat, 0);
        // The scene composes parent * local for every bone: it must arrive at the matrices retail's control composition gives.
        var scene = new T6DObjAnimMat[locals.Length];
        float worst = 0, worstTranslation = 0;
        for (int b = 0; b < locals.Length; ++b)
        {
            int parent = model.Bones[b].Parent;
            scene[b] = parent < 0 ? T6DObjPose.Root(controlled[b]) : T6DObjPose.Child(scene[parent], controlled[b]);
            Quaternion q = scene[b].Rotation, r = flat[b].Rotation;
            worst = MathF.Max(worst, MathF.Abs(q.X - r.X) + MathF.Abs(q.Y - r.Y) + MathF.Abs(q.Z - r.Z) + MathF.Abs(q.W - r.W));
            worstTranslation = MathF.Max(worstTranslation, Vector3.Distance(scene[b].Translation, flat[b].Translation));
        }
        rig.Check(worst < 1e-5f && worstTranslation < 1e-3f, $"parent-times-local composition of the controlled locals matches the control composition (rotation {worst}, translation {worstTranslation})");
        int aimBone = sentry.AimPivot != 0xff ? sentry.AimPivot : sentry.Aim;
        rig.Check(controlled[aimBone] != locals[aimBone], "the aim bone's local is the controller's");
        int untouched = Enumerable.Range(0, locals.Length).Count(b => sentryControls[b].Kind == 0 && controlled[b] == locals[b]);
        rig.CheckEqual(untouched, locals.Length - sentryControls.Count(c => c.Kind != 0), "every bone without a control keeps its local");
    }

    // The packet pass over a world: a turret is processed like any entity; the one the player is on is processed after the
    // predicted player entity (CG_ShouldDelayEntityPacketPostPS).
    [HudSuite("client-turret-packet")]
    static void Packet(T6HudRig rig)
    {
        var instance = rig.Game.clientInst;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 0 };
        rig.ClientEngine.clientUIActiveFlags = 1;
        var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        world.DObjs.BindExistence(_ => false);
        uint weapon = 0;
        bool onTurret = false;
        try
        {
            if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
            runtime.Load(rig.Game.Database.LevelZone!.Name, "tdm");
            runtime.Start();
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");
            world.AdmitPrediction(State());
            Admit(100);
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(80) && world.EntityHasScriptThread(81), "turret packet entities take entityspawned in the packet pass (no trap)");
            // The player mounts turret 82: it is new in this snapshot, and is still spawned this frame (after the player).
            onTurret = true;
            world.AdmitPrediction(State());
            Admit(150, 82);
            rig.Check(!world.EntityHasScriptThread(82), "the new turret has no thread before the frame");
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(82), "the turret the player is on is processed after the player state, in the same frame");
            rig.Check(world.PostPlayerStateEntityForTest == 0x3ff, "the delayed entity is consumed");
            // CG_Turret gives the entity a client DObj: hasdobj asks the DObj owner instead of trapping, the received-model
            // composition describes every turret (these have no model: an empty DObj), and the resolver poses them.
            rig.Check(!world.HasClientDObj(80), "hasdobj on a turret asks the DObj owner");
            var described = new List<T6ClientModelScene.Description>();
            world.CaptureOwnedReceivedModels(described.Add, _ => default);
            rig.Check(described.Count(d => d.Type == T6ClientTurret.EntityType) == 3 && described.All(d => d.Models.Length == 0),
                "the received-model composition describes the three turrets");
            var same = world.TurretControllers(described[0], _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
            rig.Check(ReferenceEquals(same, described[0]), "a turret without a model has no bones to control");
            rig.Check(world.CentPose(81).Origin == default, "the resolver poses a turret (these sit at the origin)");
        }
        finally
        {
            world.DObjs.Unbind();
            runtime.Dispose();
            world.ClearLevel();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
        }

        byte[] State()
        {
            byte[] ps = PlayerState(0, onTurret ? 0x300u : 0, onTurret ? 82 : 0x3ff);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), weapon);
            return ps;
        }

        void Admit(int serverTime, params int[] extra)
        {
            int[] slots = [80, 81, .. extra];
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(slots.Length);
                foreach (int slot in slots)
                {
                    byte[] image = Turret(slot, 0, 0, 0);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), 1);
                    writer.Write(slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            var snapshot = new ServerSnapshot { ServerTime = serverTime, PlayerState = State(),
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
            world.AdmitSnapshot(snapshot, _ => null);
            rig.ClientEngine.cgArray!.nextSnap ??= new();
            rig.ClientEngine.cgArray!.time = serverTime;
        }
    }
}

internal sealed partial class T6ClientScriptWorld
{
    internal int PostPlayerStateEntityForTest => postPlayerStateEntity;
}
