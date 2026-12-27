using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suite "turret-fire" (BlackOps2CSharpTests hud <install> <map> turret-fire): GTurretFire.cs / GDObjControllers.cs
// against the t6mp bodies: the barrel table, the bone controller, a shot (shootturret -> Fire_Lead), the heat and the
// sound state machine. Expected values are computed here from the bodies' arithmetic and the zone's weapon / model.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The sentry gun's model (maps/mp/killstreaks/_turret_killstreak: level.auto_turret_settings["sentry"].modelbase).</summary>
    internal const string TurretTestModelName = "t6_wpn_turret_sentry_gun";

    /// <summary>Gives the turret the sentry gun model (the script's setmodel) and its server DObj.</summary>
    static string TurretTestModel(T6ServerGame g, uint ent)
    {
        g.G_SetModel(ent, TurretTestModelName);
        g.G_DObjUpdate(ent);
        return TurretTestModelName;
    }

    [HudSuite("turret-fire")]
    static void CheckTurretFire(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.Dvars.Dvar_RegisterFloat("bulletrange"u8, 8192.0f, 0.0f, 65536.0f, 0x100, "");
        g.Dvars.Dvar_RegisterInt("penetrationCount"u8, 5, 0, 5, 0x100, "");
        g.Dvars.Dvar_RegisterBool("sv_clientSideBullets"u8, true, 0x100, "");
        rig.ConnectPlayer(0, 1);

        // ---- BG_GetWeaponFireBarrelInfo (005cac40) ----
        (int First, int Count)[] barrels = [(0, 1), (0, 2), (0, 1), (0, 4), (2, 1), (2, 2)];
        for (int type = 0; type < 6; ++type)
        {
            BG_GetWeaponFireBarrelInfo(new T6WeaponDef { barrelType = type }, 1, out int first, out int count);
            rig.Check(first == barrels[type].First && count == barrels[type].Count, $"barrel type {type} after barrel 1: first {first}, count {count}");
        }
        BG_GetWeaponFireBarrelInfo(new T6WeaponDef { barrelType = 4 }, 3, out int wrapped, out _);
        rig.CheckEqual(wrapped, 0, "barrel type 4 wraps after barrel 3");

        // ---- DObjSetAngles (server 00718250) ----
        Quaternion yaw90 = T6DObjControlMath.DObjSetAngles([0.0f, 90.0f, 0.0f]);
        rig.Check(MathF.Abs(yaw90.Z - 0.70710677f) < 1e-6f && MathF.Abs(yaw90.W - 0.70710677f) < 1e-6f && yaw90.X == 0 && yaw90.Y == 0, $"yaw 90 is a quarter turn about z: {yaw90}");
        Quaternion pitch30 = T6DObjControlMath.DObjSetAngles([30.0f, 0.0f, 0.0f]);
        rig.Check(MathF.Abs(pitch30.Y - 0.25881904f) < 1e-6f && MathF.Abs(pitch30.W - 0.9659258f) < 1e-6f && pitch30.X == 0 && pitch30.Z == 0, $"pitch 30 is a turn about y: {pitch30}");

        // ---- the turret, its model and the controller (006c6310) ----
        // Above a floor of mp_raid, looking down the world x axis.
        int number = GTurretTests.SpawnTurret(rig, 1644.5f, 1414.72f, 300.0f);
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number), info = g.TurretInfoOf(ent);
        string model = TurretTestModel(g, ent);
        int flash = g.SV_DObjGetBoneIndex(ent, g.scr_const["tag_flash"]);
        int aim = g.SV_DObjGetBoneIndex(ent, g.scr_const["tag_aim"]);
        int aimPitch = g.SV_DObjGetBoneIndex(ent, g.scr_const["tag_aim_pitch"]);
        rig.Check(flash >= 0, $"the turret model {model} has tag_flash (tag_aim {aim}, tag_aim_pitch {aimPitch})");
        if (flash < 0)
            return;
        Span<float> rest = stackalloc float[12], posed = stackalloc float[12];
        rig.Check(g.G_DObjGetWorldTagMatrix(ent, g.scr_const["tag_flash"], rest), "tag_flash at rest");

        // The controller's writes: tag_aim (pitch, yaw, 0) as control angles, unless tag_aim_pitch takes the pitch as a local tag.
        g.mem.F32(ent + TurretGunAngles) = 20.0f;
        g.mem.F32(ent + TurretGunAngles + 4) = 35.0f;
        g.mem.F32(ent + TurretGunAngles + 8) = 0.0f;
        var dobj = g.Com_GetServerDObj(number)!;
        T6DObjControl[] controls = g.ServerDObjControllers(dobj)!;
        rig.Check(controls != null, "a turret has a controller");
        if (aim >= 0)
        {
            Quaternion expected = T6DObjControlMath.DObjSetAngles([aimPitch >= 0 ? 0.0f : 20.0f, 35.0f, 0.0f]);
            rig.Check(controls![aim].Kind == T6DObjControl.ControlAngles && controls[aim].Quat == expected, "tag_aim takes (pitch, yaw, 0) as control angles");
        }
        if (aimPitch >= 0)
            rig.Check(controls![aimPitch].Kind == T6DObjControl.LocalTag && controls[aimPitch].Quat == T6DObjControlMath.DObjSetAngles([20.0f, 0.0f, 0.0f]),
                "tag_aim_pitch takes the pitch as a local tag");
        rig.Check(controls![flash].Kind == T6DObjControl.ControlAngles && controls[flash].Quat == T6DObjControlMath.DObjSetAngles([0.0f, 0.0f, 0.0f]),
            "tag_flash takes the third gun angle");

        // The posed flash tag: the rest direction turned by the gun angles (the model's aim bones have the model's axes).
        rig.Check(g.G_DObjGetWorldTagMatrix(ent, g.scr_const["tag_flash"], posed), "tag_flash posed");
        Span<float> angles = [20.0f, 35.0f, 0.0f], forward = stackalloc float[3];
        GscVmMath.AngleVectors(angles, forward, default, default);
        Vector3 restForward = new(rest[0], rest[1], rest[2]), posedForward = new(posed[0], posed[1], posed[2]);
        rig.Check(MathF.Abs(restForward.X - 1.0f) < 1e-3f, $"the rest flash direction is the model's x axis: {restForward}");
        rig.Check((posedForward - new Vector3(forward[0], forward[1], forward[2])).Length() < 2e-3f,
            $"the posed flash direction is AngleVectors(20, 35, 0): {posedForward} against ({forward[0]}, {forward[1]}, {forward[2]})");
        // Yaw 0, pitch 0: the controller's identity control angles give the rest pose back.
        g.mem.F32(ent + TurretGunAngles) = 0.0f;
        g.mem.F32(ent + TurretGunAngles + 4) = 0.0f;
        g.G_DObjGetWorldTagMatrix(ent, g.scr_const["tag_flash"], posed);
        float drift = 0;
        for (int i = 0; i < 12; ++i)
            drift = MathF.Max(drift, MathF.Abs(posed[i] - rest[i]));
        rig.Check(drift < 1e-3f, $"zero gun angles pose the rest matrix (largest difference {drift})");

        // ---- a shot without an owner (shootturret 0084af30 -> 004ab2a0 -> 0086e0e0 -> Fire_Lead 0086dee0) ----
        // The gun points 80 degrees down at the floor.
        g.mem.F32(ent + TurretGunAngles) = 80.0f;
        uint weapon = g.mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        T6WeaponDef def = g.WeaponDefs.Def(weapon);
        int fireTime = T6BgWeapons.GetFireTime(g.WeaponDefs, weapon);
        uint previousTime = T6GameMemory.Level(GL.level_locals_t.previousTime);
        g.mem.I32(previousTime) = g.level_time - 50;
        g.mem.I32(ent + TurretLerpFlags) |= 0x20;
        g.mem.F32(info + TI.heatVal) = 0.0f;
        int sequence = g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence);
        rig.CheckResult(rig.CallMethod(0x0084af30, new T6HudRig.EntityArg(number)), "none", "shootturret");
        BG_GetWeaponFireBarrelInfo(def, 0, out int firstBarrel, out int numBarrels);
        rig.CheckEqual(g.mem.I32(ent + GE.s_eFlags) & 0x40, 0x40, "the shot sets s.lerp.eFlags 0x40");
        rig.CheckEqual(g.mem.I32(info + TI.fireTime), fireTime, "fireTime = the weapon's fire time");
        rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), fireTime * 3, "fireSndDelay = three fire times");
        rig.CheckEqual(g.mem.I32(info + TI.fireBarrel), firstBarrel + numBarrels - 1, "fireBarrel is the last barrel fired");
        rig.CheckEqual(g.mem.I32(ent + TurretLerpFlags) & 0x20, 0, "an unmanned shot clears s.lerp.u.turret.flags 0x20");
        float heat = 50.0f * def.overheatRate * 0.001f + 0.0f;
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), heat >= 100.0f ? 100.0f : heat, "heat += dt * overheatRate * 0.001 (capped at 100)");
        rig.CheckEqual(g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - sequence, numBarrels, "one event per barrel");
        int slot = (sequence + numBarrels - 1) & 3;
        rig.CheckEqual((int)g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.events + (uint)slot), g.mem.I32(info + TI.fireBarrel) == 0 ? 0x38 : 0x39, "event 0x38 for barrel 0, else 0x39");
        rig.CheckEqual(g.mem.I32(ent + GL.gentity_t.s + GL.entityState_s.eventParms + (uint)slot * 4), number, "the event carries the shooter (the turret itself without an owner)");

        // Turret_FillWeaponParms without a client: the flash tag's axes and origin.
        var wp = new T6WeaponParms { Weapon = weapon, Variant = g.WeaponDefs.Variant(weapon), Def = def };
        g.Turret_FillWeaponParms(ent, ent, wp);
        g.G_DObjGetWorldTagMatrix(ent, g.scr_const["tag_flash"], posed);
        rig.Check(wp.Forward == new Vector3(posed[0], posed[1], posed[2]) && wp.GunForward == wp.Forward && wp.Right == new Vector3(posed[3], posed[4], posed[5])
            && wp.Up == new Vector3(posed[6], posed[7], posed[8]) && wp.MuzzleTrace == new Vector3(posed[9], posed[10], posed[11]), "weapon parms of an unmanned turret are the flash tag");
        rig.Check(wp.Forward.Z < -0.9f, $"the gun points down: {wp.Forward}");

        // A turret that must not shoot (flags 0x4000) does nothing.
        g.mem.I32(info + TI.flags) |= 0x4000;
        g.mem.I32(info + TI.fireSndDelay) = 0;
        g.turret_shoot(ent);
        rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), 0, "flags 0x4000: no shot");
        g.mem.I32(info + TI.flags) &= ~0x4000;

        // ---- turret_UpdateOverheating (0086fdb0) ----
        uint none = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE);
        g.mem.F32(info + TI.heatVal) = 60.0f;
        g.mem.U8(info + TI.overheating) = 1;
        g.turret_UpdateOverheating(ent, none);
        float cooled = 60.0f - 50.0f * def.cooldownRate * 0.001f;
        if (0.0f > cooled)
            cooled = 0.0f;
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), cooled, "an unmanned turret cools by dt * cooldownRate * 0.001");
        rig.CheckEqual((int)g.mem.U8(info + TI.overheating), def.overheatWeapon != 0 && def.overheatEndVal >= cooled ? 0 : 1, "overheating ends at or below overheatEndVal of an overheat weapon");
        rig.CheckEqual(g.mem.F32(ent + TurretLerpHeatVal), cooled * 0.01f, "s.lerp.u.turret.heatVal is the heat fraction");
        rig.CheckEqual(g.mem.I32(ent + TurretLerpOverheating), (int)g.mem.U8(info + TI.overheating), "s.lerp.u.turret.overheating");
        g.mem.F32(info + TI.heatVal) = 0.0001f;
        g.turret_UpdateOverheating(ent, none);
        rig.Check(g.mem.F32(info + TI.heatVal) >= 0.0f, "the heat never goes below 0");
        // A client's firing turret whose weapon does not cool while firing keeps its heat, and its lerp heat is not written here.
        uint playerEnt = T6GameMemory.Ent(0);
        g.mem.F32(info + TI.heatVal) = 40.0f;
        g.mem.F32(ent + TurretLerpHeatVal) = 0.125f;
        g.mem.I32(ent + GE.s_eFlags) |= 0x40;
        g.turret_UpdateOverheating(ent, playerEnt);
        float manned = def.coolWhileFiring ? 40.0f - 50.0f * def.cooldownRate * 0.001f : 40.0f;
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), manned, "a client's firing turret cools only with coolWhileFiring");
        rig.CheckEqual(g.mem.F32(ent + TurretLerpHeatVal), 0.125f, "a client's turret does not publish its heat here");

        // ---- turret_UpdateSound (0086e240) ----
        uint loopSoundId = ent + GL.gentity_t.s + GL.entityState_s.loopSoundId;
        bool minigun = T6BgWeapons.GetFireType(g.WeaponDefs, weapon) == 7;
        uint fireSnd = g.mem.U32(info + TI.fireSnd), fireSndPlayer = g.mem.U32(info + TI.fireSndPlayer), loopEnd = g.mem.U32(info + TI.loopFireEnd);
        g.mem.I32(info + TI.fireSndDelay) = 100;
        g.mem.I32(info + TI.sndIsFiring) = 0;
        g.mem.U32(loopSoundId) = 0x1234;
        g.turret_UpdateSound(ent);
        if (minigun)
        {
            rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), 100, "a minigun turret's fire sound delay is not run here");
            rig.CheckEqual(g.mem.U32(loopSoundId), fireSnd != 0 || fireSndPlayer != 0 ? 0u : 0x1234u, "a minigun turret with a fire alias is silent");
        }
        else
        {
            rig.CheckEqual(g.mem.I32(info + TI.sndIsFiring), 1, "the fire sound starts");
            rig.CheckEqual(g.mem.U32(loopSoundId), fireSnd, "an unmanned turret loops the world fire alias");
            rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), 50, "the delay runs down 50 ms a think");
            g.turret_UpdateSound(ent);
            rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), 0, "the delay ends");
            rig.CheckEqual(g.mem.U32(loopSoundId), loopEnd != 0 ? 0u : fireSnd, "the loop stops at the end of the delay when there is a loop-end alias");
            rig.CheckEqual(g.mem.I32(info + TI.sndIsFiring), loopEnd != 0 ? 0 : 1, "sndIsFiring ends with the loop-end alias");
            // With a client owner the player alias loops when the weapon has one.
            g.EntHandle_SetEnt(ent + GE.r_ownerNum, playerEnt);
            g.mem.I32(info + TI.fireSndDelay) = 200;
            g.turret_UpdateSound(ent);
            rig.CheckEqual(g.mem.U32(loopSoundId), fireSndPlayer != 0 ? fireSndPlayer : fireSnd, "a client's turret loops the player fire alias");
            g.EntHandle_SetEnt(ent + GE.r_ownerNum, 0);
            g.mem.I32(info + TI.fireSndDelay) = 0;
        }
        // The delay over: a turret with a fire alias is silent.
        g.mem.U32(loopSoundId) = 0x1234;
        g.turret_UpdateSound(ent);
        rig.CheckEqual(g.mem.U32(loopSoundId), fireSnd != 0 || fireSndPlayer != 0 ? 0u : 0x1234u, "no delay: a turret with a fire alias is silent");
        // A turret that stopped rotating: state 1 -> 0, s.lerp.u.turret.flags 0x40 cleared.
        g.mem.I32(info + TI.turretRotateState) = 1;
        g.mem.I32(ent + TurretLerpFlags) |= 0x40;
        g.turret_UpdateSound(ent);
        rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), 0, "the rotate-stop state is consumed");
        rig.CheckEqual(g.mem.I32(ent + TurretLerpFlags) & 0x40, 0, "s.lerp.u.turret.flags 0x40 cleared");

        // ---- Weapon_Overheat_Update's turret arm (005ca7f6) ----
        uint client = g.mem.U32(playerEnt + GE.client);
        uint savedFlags = g.mem.U32(client + GL.playerState_s.eFlags);
        short savedLocked = g.mem.I16(client + GL.playerState_s.viewlocked_entNum);
        g.mem.U32(client + GL.playerState_s.eFlags) |= 0x300;
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)number;
        g.mem.I32(ent + GE.s_eFlags) |= 0x40;
        g.mem.F32(info + TI.heatVal) = 10.0f;
        g.mem.U8(info + TI.overheating) = 0;
        g.Weapon_Overheat_Update(playerEnt);
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), MathF.Min(50.0f * def.overheatRate * 0.001f + 10.0f, 100.0f), "a turret user's firing turret heats by dt * overheatRate * 0.001");
        g.mem.F32(info + TI.heatVal) = 100.0f;
        g.Weapon_Overheat_Update(playerEnt);
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), 100.0f, "the heat is capped at 100");
        rig.CheckEqual((int)g.mem.U8(info + TI.overheating), def.overheatWeapon != 0 ? 1 : 0, "an overheat weapon at 100 overheats");
        g.mem.I32(ent + GE.s_eFlags) &= ~0x40;
        g.mem.F32(info + TI.heatVal) = 10.0f;
        g.Weapon_Overheat_Update(playerEnt);
        rig.CheckEqual(g.mem.F32(info + TI.heatVal), 10.0f, "a turret that is not firing takes no heat from its user");
        g.mem.U32(client + GL.playerState_s.eFlags) = savedFlags;
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = savedLocked;
    }
}
