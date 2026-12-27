using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suites "turret-player-use", "turret-player-think" and "turret-player-methods" (BlackOps2CSharpTests hud <install>
// <map> ...): a player on a turret (GTurretPlayer.cs) against the t6mp bodies: turret_use 004085a0,
// G_ClientStopUsingTurret 006d0980, turret_think_client 00625350 / turret_track 00870d40 / turret_clientaim 00870a80,
// G_IsTurretUsable 004d0c30, Player_IsPlayerUsingTurretNearby 005e1390 and the player methods. The expected values are
// derived from those bodies' arithmetic, not from the port.
// ============================================================================

internal static class GTurretPlayerTests
{
    const uint TurretGunAngles = (uint)(GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateTurret.gunAngles);
    const uint TurretLerpFlags = (uint)(GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateTurret.flags);
    const uint TurretLerpHeat = (uint)(GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateTurret.heatVal);
    const uint TurretLerpOverheating = (uint)(GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateTurret.overheating);

    static void SetVec(T6ServerGame g, uint a, float x, float y, float z)
    {
        g.mem.F32(a) = x;
        g.mem.F32(a + 4) = y;
        g.mem.F32(a + 8) = z;
    }

    static bool Near(float a, float b, float eps = 1e-3f) => MathF.Abs(a - b) <= eps;

    /// <summary>A connected player with its entity's client pointer, standing at the origin with the view / entity angles.</summary>
    static (uint Ent, uint Client) Player(T6HudRig rig, int n, int team, Vector3 origin, Vector3 angles)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(n, team);
        uint ent = T6GameMemory.Ent(n), client = T6GameMemory.Client(n);
        g.mem.U32(ent + GE.client) = client;
        SetVec(g, client + GL.playerState_s.origin, origin.X, origin.Y, origin.Z);
        SetVec(g, ent + GE.r_currentOrigin, origin.X, origin.Y, origin.Z);
        SetVec(g, client + GL.playerState_s.viewangles, angles.X, angles.Y, angles.Z);
        SetVec(g, ent + GE.r_currentAngles, angles.X, angles.Y, angles.Z);
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        g.mem.I32(client + GL.playerState_s.groundEntityNum) = 0x3fe;
        // A held weapon: BG_PlayerStateToEntityState (TeleportPlayer 007022d1) reads its variant def.
        g.mem.U32(client + GL.playerState_s.weapon) = g.G_GetWeaponForFullName("fiveseven_mp");
        return (ent, client);
    }

    static void World(T6ServerGame g)
    {
        g.CM_ClearWorldSectors([-8192, -8192, -4096], [8192, 8192, 4096]);                     // the rig does not run SV_SpawnServer
        uint world = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);
        g.mem.I32(world + GE.s_number) = T6GameMemory.ENTITYNUM_WORLD;
        g.mem.U8(world + GE.r_inuse) = 1;
        g.level_time = 5000;
        g.LevelI32(GL.level_locals_t.previousTime) = 4950;
    }

    [HudSuite("turret-player-use")]
    static void Use(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        World(g);
        var (player, client) = Player(rig, 0, 1, new Vector3(1000, 2000, 300), new Vector3(10, 30, 0));
        int number = GTurretTests.SpawnTurret(rig, 1100, 2000, 300);
        if (number < 0)
            return;
        uint turret = T6GameMemory.Ent(number);
        uint info = g.mem.U32(turret + (uint)GL.gentity_t.pTurretInfo);
        // Known arcs and a scrambled yaw arc that turret_use must restore from the spawn values.
        g.mem.F32(info + TI.arcmin) = -20;
        g.mem.F32(info + TI.arcmax) = 25;
        g.mem.F32(info + TI.initialYawmin) = -40;
        g.mem.F32(info + TI.initialYawmax) = 50;
        g.mem.F32(info + TI.arcmin + 4) = -1;
        g.mem.F32(info + TI.arcmax + 4) = 1;
        g.mem.I32(info + TI.stance) = 0;
        g.mem.I32(info + TI.flags) = 0x1003;
        uint teleportBit = g.mem.U32(client + GL.playerState_s.eFlags) & 2;

        // useby(user) runs entityHandlers[0x11].use = turret_use (004085a0).
        var used = rig.CallMethod(0x008497e0, new T6HudRig.EntityArg(number), new T6HudRig.EntityArg(0));
        rig.Check(used.Error == null, $"useby on a turret runs turret_use: {used}");
        rig.CheckEqual((int)g.mem.U8(turret + (uint)GL.gentity_t.active), 1, "the turret is active");
        rig.CheckEqual((int)g.mem.U8(player + (uint)GL.gentity_t.active), 1, "the user is active");
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 1, "r.ownerNum names the user (entity 0 + 1)");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.viewlocked), 1, "ps.viewlocked = 1");
        rig.CheckEqual((int)g.mem.I16(client + GL.playerState_s.viewlocked_entNum), number, "ps.viewlocked_entNum = the turret");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1803, "TurretInfo.flags |= 0x800");
        rig.CheckEqual(g.mem.F32(info + TI.arcmin + 4), -40.0f, "arcmin[1] = initialYawmin");
        rig.CheckEqual(g.mem.F32(info + TI.arcmax + 4), 50.0f, "arcmax[1] = initialYawmax");
        // userOrigin = origin - forward(angles 10, 30): forward = (cos p cos y, cos p sin y, -sin p).
        float p = 10 * MathF.PI / 180, y = 30 * MathF.PI / 180;
        rig.Check(Near(g.mem.F32(info + TI.userOrigin), 1000 - MathF.Cos(p) * MathF.Cos(y)) && Near(g.mem.F32(info + TI.userOrigin + 4), 2000 - MathF.Cos(p) * MathF.Sin(y))
            && Near(g.mem.F32(info + TI.userOrigin + 8), 300 + MathF.Sin(p)), "userOrigin = the user's origin less his forward vector");
        rig.CheckEqual(g.mem.I32(info + TI.prevStance), 0, "prevStance 0 (standing)");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, 0x300u, "stance 0: ps.eFlags |= 0x300");
        rig.Check(Near(g.mem.F32(turret + TurretGunAngles), 10) && Near(g.mem.F32(turret + TurretGunAngles + 4), 30) && g.mem.F32(turret + TurretGunAngles + 8) == 0,
            "the gun angles are the view relative to the turret (10, 30, 0)");
        rig.Check(Near(g.mem.F32(client + GL.playerState_s.viewAngleClampRange), 22.5f) && Near(g.mem.F32(client + GL.playerState_s.viewAngleClampRange + 4), 45.0f),
            "viewAngleClampRange = half the arcs (22.5, 45)");
        // base = AngleNormalize360(turret angle + arcmax - range): pitch 0 + 25 - 22.5 = 2.5, yaw 0 + 50 - 45 = 5.
        rig.Check(Near(g.mem.F32(client + GL.playerState_s.viewAngleClampBase), 2.5f) && Near(g.mem.F32(client + GL.playerState_s.viewAngleClampBase + 4), 5.0f),
            "viewAngleClampBase = AngleNormalize360(angle + arcmax - range) (2.5, 5)");

        // A turret in use is left alone.
        var (other, otherClient) = Player(rig, 1, 2, new Vector3(1200, 2000, 300), Vector3.Zero);
        g.turret_use(turret, other, other);
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 1, "a second user does not take a turret in use");
        rig.CheckEqual((int)g.mem.U8(other + (uint)GL.gentity_t.active), 0, "and stays inactive");

        // G_ClientStopUsingTurret: the stand event (8), the teleport to userOrigin (z + 1) facing the turret, everything released.
        g.mem.I32(info + TI.fireSndDelay) = 77;
        g.mem.I32(turret + GL.gentity_t.s + GL.entityState_s.loopSoundId) = 5;
        float ux = g.mem.F32(info + TI.userOrigin), uy = g.mem.F32(info + TI.userOrigin + 4), uz = g.mem.F32(info + TI.userOrigin + 8);
        int sequence = g.mem.I16(client + GL.playerState_s.unpredictableEventSequence);
        g.G_ClientStopUsingTurret(turret);
        rig.CheckEqual(g.mem.I32(info + TI.fireSndDelay), 0, "stop: fireSndDelay 0");
        rig.CheckEqual(g.mem.I32(turret + GL.gentity_t.s + GL.entityState_s.loopSoundId), 0, "stop: the loop sound is cleared");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.unpredictableEvents + (uint)(sequence & 3) * 4), 8, "stop: prevStance 0 raises event 8 (stand)");
        rig.CheckEqual(g.mem.I32(info + TI.prevStance), -1, "stop: prevStance -1");
        rig.Check(g.mem.F32(client + GL.playerState_s.origin) == ux && g.mem.F32(client + GL.playerState_s.origin + 4) == uy
            && g.mem.F32(client + GL.playerState_s.origin + 8) == uz + 1.0f, "stop: the user is teleported to userOrigin, z + 1");
        rig.Check(g.mem.F32(player + GE.r_currentOrigin) == ux && g.mem.F32(player + GE.r_currentOrigin + 8) == uz + 1.0f, "stop: r.currentOrigin follows");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 2, teleportBit ^ 2, "stop: the teleport bit toggles");
        rig.Check(g.mem.F32(client + GL.playerState_s.viewangles) == 0 && g.mem.F32(client + GL.playerState_s.viewangles + 4) == 0, "stop: the view takes the turret's angles");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, 0u, "stop: the turret eFlags are cleared");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.viewlocked), 0, "stop: ps.viewlocked 0");
        rig.CheckEqual((int)g.mem.I16(client + GL.playerState_s.viewlocked_entNum), 0x3ff, "stop: ps.viewlocked_entNum none");
        rig.CheckEqual((int)g.mem.U8(player + (uint)GL.gentity_t.active), 0, "stop: the user is inactive");
        rig.CheckEqual((int)g.mem.U8(turret + (uint)GL.gentity_t.active), 0, "stop: the turret is inactive");
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 0, "stop: the owner handle is released");
        rig.CheckEqual(g.mem.I32(info + TI.flags) & 0x800, 0, "stop: flag 0x800 cleared");
        rig.CheckEqual((int)g.mem.U8(turret + GE.r_inuse), 1, "stop: the turret stays (its classname is not scr_const member 25)");

        // The turret's stance picks the eFlags; pm_flags pick prevStance and the event on the way out.
        (int Stance, uint PmFlags, uint EFlags, int PrevStance, int Event)[] cases =
            [(2, 1, 0x100, 2, 0xa), (1, 2, 0x200, 1, 9), (0, 0, 0x300, 0, 8)];
        foreach (var c in cases)
        {
            g.mem.I32(info + TI.stance) = c.Stance;
            g.mem.U32(client + GL.playerState_s.pm_flags) = c.PmFlags;
            g.mem.U32(client + GL.playerState_s.eFlags) |= 0x300;                                // the stance arms clear the other bit
            if (c.Stance == 0)
                g.mem.U32(client + GL.playerState_s.eFlags) &= ~0x300u;
            g.turret_use(turret, player, player);
            rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, c.EFlags, $"stance {c.Stance}: ps.eFlags turret bits {c.EFlags:x}");
            rig.CheckEqual(g.mem.I32(info + TI.prevStance), c.PrevStance, $"pm_flags {c.PmFlags}: prevStance {c.PrevStance}");
            sequence = g.mem.I16(client + GL.playerState_s.unpredictableEventSequence);
            g.mem.U32(client + GL.playerState_s.pm_flags) = 0;                                  // SetClientViewAngle's prone clamp is not this suite's
            g.G_ClientStopUsingTurret(turret);
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.unpredictableEvents + (uint)(sequence & 3) * 4), c.Event, $"prevStance {c.PrevStance}: event {c.Event:x} on the way out");
        }

        // The view outside the arcs is clamped: pitch 60 against arcmax 25, yaw -100 against arcmin -40.
        g.mem.I32(info + TI.stance) = 0;
        SetVec(g, client + GL.playerState_s.viewangles, 60, -100, 0);
        g.turret_use(turret, player, player);
        rig.Check(g.mem.F32(turret + TurretGunAngles) == 25.0f && g.mem.F32(turret + TurretGunAngles + 4) == -40.0f, "gun angles clamp to the arcs (25, -40)");

        // Freeing a turret a client uses releases the client first (G_FreeTurret 00573b10 -> 006d0980).
        g.G_FreeEntity(turret);
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, 0u, "freeing the turret releases its user");
        rig.CheckEqual((int)g.mem.U8(player + (uint)GL.gentity_t.active), 0, "and the user is inactive");
    }

    [HudSuite("turret-player-think")]
    static void Think(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        World(g);
        var (player, client) = Player(rig, 0, 1, new Vector3(1000, 2000, 300), new Vector3(5, 10, 0));
        int number = GTurretTests.SpawnTurret(rig, 1100, 2000, 300);
        if (number < 0)
            return;
        uint turret = T6GameMemory.Ent(number);
        uint info = g.mem.U32(turret + (uint)GL.gentity_t.pTurretInfo);
        g.mem.F32(info + TI.arcmin) = -20;
        g.mem.F32(info + TI.arcmax) = 25;
        g.mem.F32(info + TI.initialYawmin) = -40;
        g.mem.F32(info + TI.initialYawmax) = 50;
        g.mem.F32(info + TI.arcmin + 4) = -40;
        g.mem.F32(info + TI.arcmax + 4) = 50;

        // turret_behind / G_IsTurretUsable: the arc's centre line is yaw 0 + (-40) + 45 = 5 degrees; half the arc is 45.
        // A player on the -x side looks along the centre line at the turret (angle about 5 degrees): behind. On the +x side: 175.
        rig.Check(g.turret_behind(turret, player), "a player on the far side of the arc's centre line is behind the turret");
        SetVec(g, player + GE.r_currentOrigin, 1200, 2000, 300);
        rig.Check(!g.turret_behind(turret, player), "a player in front of the turret is not behind it");
        // 44 and 46 degrees off the centre line (5 degrees): the edge is half the arc (45).
        float edge = (5 + 180 + 44) * MathF.PI / 180;
        SetVec(g, player + GE.r_currentOrigin, 1100 + 100 * MathF.Cos(edge), 2000 + 100 * MathF.Sin(edge), 300);
        rig.Check(g.turret_behind(turret, player), "44 degrees off the centre line is inside the arc");
        edge = (5 + 180 + 46) * MathF.PI / 180;
        SetVec(g, player + GE.r_currentOrigin, 1100 + 100 * MathF.Cos(edge), 2000 + 100 * MathF.Sin(edge), 300);
        rig.Check(!g.turret_behind(turret, player), "46 degrees off the centre line is outside it");
        SetVec(g, player + GE.r_currentOrigin, 1000, 2000, 300);
        rig.Check(g.G_IsTurretUsable(turret, player), "a usable idle turret, the player behind it on the ground");
        g.mem.I32(client + GL.playerState_s.groundEntityNum) = 0x3ff;
        rig.Check(!g.G_IsTurretUsable(turret, player), "not usable in the air");
        g.mem.I32(client + GL.playerState_s.groundEntityNum) = 0x3fe;
        g.mem.I32(client + GL.playerState_s.grenadeTimeLeft) = 100;
        rig.Check(!g.G_IsTurretUsable(turret, player), "not usable while cooking a grenade");
        g.mem.I32(client + GL.playerState_s.grenadeTimeLeft) = 0;
        foreach (uint flag in new uint[] { 0x1000000, 2, 0x40000, 0x100000 })
        {
            g.mem.U32(client + GL.playerState_s.weapFlags) = flag;
            rig.Check(!g.G_IsTurretUsable(turret, player), $"not usable with ps.weapFlags {flag:x}");
        }
        g.mem.U32(client + GL.playerState_s.weapFlags) = 0x40000000;
        rig.Check(g.G_IsTurretUsable(turret, player), "another weapFlags bit does not matter");
        g.mem.U32(client + GL.playerState_s.weapFlags) = 0;
        g.mem.I32(info + TI.flags) &= ~0x1000;
        rig.Check(!g.G_IsTurretUsable(turret, player), "not usable without flag 0x1000");
        g.mem.I32(info + TI.flags) |= 0x1000;
        rig.Check(!g.G_IsTurretUsable(player, player), "an entity without turret info is not a usable turret");

        // Player_IsPlayerUsingTurretNearby (005e1390): a connected client on a turret / with weapFlags 0x1000 / in weapon
        // state 0x2c within 128 units; the player himself counts.
        rig.Check(!g.Player_IsPlayerUsingTurretNearby(player), "nobody near uses a turret");
        var (other, otherClient) = Player(rig, 1, 2, new Vector3(1000, 2128, 300), Vector3.Zero);
        g.mem.U32(otherClient + GL.playerState_s.weapFlags) = 0x1000;
        rig.Check(g.Player_IsPlayerUsingTurretNearby(player), "a client with weapFlags 0x1000 exactly 128 units away counts");
        g.mem.F32(otherClient + GL.playerState_s.origin + 4) = 2129;
        rig.Check(!g.Player_IsPlayerUsingTurretNearby(player), "129 units away does not");
        g.mem.U32(otherClient + GL.playerState_s.weapFlags) = 0;
        g.mem.I32(client + GL.playerState_s.weaponstate) = 0x2c;
        rig.Check(g.Player_IsPlayerUsingTurretNearby(player), "the player himself in weapon state 0x2c counts");
        g.mem.I32(client + GL.playerState_s.weaponstate) = 0;

        // Remote control (remotecontrolturret 008266f0 -> 006f4d30): turret_use, eFlags2 0x10000000 on both, the gun on the raw view.
        SetVec(g, client + GL.playerState_s.viewangles, 60, 10, 0);
        var remote = rig.CallMethod(0x008266f0, new T6HudRig.EntityArg(0), new T6HudRig.EntityArg(number));
        rig.Check(remote.Error == null, $"remotecontrolturret: {remote}");
        rig.Check((g.mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) != 0 && (g.mem.U32(turret + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) != 0,
            "remote control sets eFlags2 0x10000000 on the player and the turret");
        rig.Check(g.mem.F32(turret + TurretGunAngles) == 60.0f && g.mem.F32(turret + TurretGunAngles + 4) == 10.0f, "the gun starts on the raw view angles (60, 10), past the clamp of turret_use");
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 1, "the player owns the turret");

        // turret_clientaim (00870a80): the clamp, the heat copied to the entity state, flag 0x800 consumed with the teleport bit.
        g.mem.F32(info + TI.heatVal) = 50;
        g.mem.U8(info + TI.overheating) = 1;
        g.mem.I32(client + GL.playerState_s.viewlocked) = 2;
        g.mem.I32(info + TI.fireTime) = 0;
        uint teleport = g.mem.U32(turret + GE.s_eFlags) & 2;
        g.mem.U32(client + GL.playerState_s.otherFlags) = 0;
        g.turret_clientaim(turret, player);
        rig.Check(g.mem.F32(turret + TurretGunAngles) == 25.0f && Near(g.mem.F32(turret + TurretGunAngles + 4), 10), "clientaim: the gun follows the view inside the arcs (25, 10)");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.viewlocked), 1, "clientaim: the jitter view lock ends without fire time");
        rig.CheckEqual(g.mem.F32(turret + TurretLerpHeat), 50 * 0.01f, "clientaim: s.lerp.u.turret.heatVal = heatVal * 0.01");
        rig.CheckEqual(g.mem.I32(turret + TurretLerpOverheating), 1, "clientaim: s.lerp.u.turret.overheating");
        rig.CheckEqual(g.mem.I32(info + TI.flags) & 0x800, 0, "clientaim: flag 0x800 is consumed");
        rig.CheckEqual(g.mem.U32(turret + GE.s_eFlags) & 2, teleport ^ 2, "clientaim: the turret's teleport bit toggles once");
        g.turret_clientaim(turret, player);
        rig.CheckEqual(g.mem.U32(turret + GE.s_eFlags) & 2, teleport ^ 2, "clientaim: and not again");
        // The jitter lock stays while fireTime >= the weapon's fire time - 200.
        int fireTime = T6BgWeapons.GetFireTime(g.WeaponDefs, g.mem.U32(turret + GL.gentity_t.s + GL.entityState_s.weapon));
        g.mem.I32(client + GL.playerState_s.viewlocked) = 2;
        g.mem.I32(info + TI.fireTime) = Math.Max(fireTime - 200, 1);
        g.turret_clientaim(turret, player);
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.viewlocked), 2, "clientaim: the jitter view lock stays within 200 ms of the fire time");
        g.mem.I32(info + TI.fireTime) = 0;
        // The rotation state (otherFlags 4): moving -> 2 with flag 0x40; still -> 1 (flag kept) -> 0 (flag dropped).
        g.mem.U32(client + GL.playerState_s.otherFlags) = 4;
        SetVec(g, info + TI.previousAngles, 0, 0, 0);
        g.turret_clientaim(turret, player);
        rig.Check(g.mem.I32(info + TI.turretRotateState) == 2 && (g.mem.I32(turret + TurretLerpFlags) & 0x40) != 0, "clientaim: a moving gun is rotate state 2, turret flag 0x40");
        SetVec(g, info + TI.previousAngles, g.mem.F32(turret + TurretGunAngles), g.mem.F32(turret + TurretGunAngles + 4), 0);
        g.turret_clientaim(turret, player);
        rig.Check(g.mem.I32(info + TI.turretRotateState) == 1 && (g.mem.I32(turret + TurretLerpFlags) & 0x40) != 0, "clientaim: a still gun winds down to 1, the flag stays");
        g.turret_clientaim(turret, player);
        rig.Check(g.mem.I32(info + TI.turretRotateState) == 0 && (g.mem.I32(turret + TurretLerpFlags) & 0x40) == 0, "clientaim: then to 0 and the flag drops");

        // turret_track (00870d40): the trigger is bit 31 of client->button_bits; a remote turret is not posed (no blend).
        uint buttons = client + (uint)GC.AfterSess(GL.gclient_t.button_bits);
        rig.CheckEqual(GC.AfterSess(GL.gclient_t.button_bits), 0x568c, "client->button_bits is client + 0x568c (t6mp 00870d91)");
        rig.CheckEqual(GC.AfterSess(GL.gclient_t.flags), 0x5684, "client->flags is client + 0x5684 (t6mp 006f4d3b)");
        g.mem.I32(info + TI.triggerDown) = 1;
        g.mem.U32(buttons) = 0;
        g.turret_track(turret, player);
        rig.CheckEqual(g.mem.I32(info + TI.triggerDown), 0, "track: a released trigger clears triggerDown");
        g.mem.U32(buttons) = 0x80000000;
        g.mem.I32(info + TI.fireTime) = 100;
        g.turret_track(turret, player);
        rig.CheckEqual(g.mem.I32(info + TI.triggerDown), 0, "track: nothing fires while the fire time runs");
        g.mem.I32(info + TI.fireTime) = 0;
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0x800;
        g.mem.I32(info + TI.triggerDown) = 1;
        g.turret_track(turret, player);
        rig.CheckEqual(g.mem.I32(info + TI.triggerDown), 0, "track: a mantling user (pm_flags 0x800) does not fire");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
        // The fixture turret has no model: the shot ends in Fire_Lead's ERR_DROP "Couldn't find tag_flash on turret", as in retail.
        string? shot = null;
        try
        {
            g.turret_track(turret, player);
        }
        catch (T6ComError e)
        {
            shot = e.Message;
        }
        rig.Check(shot != null && shot.Contains("tag_flash", StringComparison.Ordinal), $"track: the trigger reaches turret_shoot_internal / Fire_Lead: {shot}");
        rig.CheckEqual(g.mem.I32(info + TI.triggerDown), 1, "track: triggerDown is set before the shot");

        // turret_think_client (00625350): a live active user tracks; a dead one (not remote) leaves the turret.
        g.mem.U32(buttons) = 0;
        Tolerate(0x0086e240, () => g.turret_think_client(turret));
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 1, "think_client: a live user keeps the turret");
        g.mem.I32(player + GE.health) = 0;
        Tolerate(0x0086e240, () => g.turret_think_client(turret));
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 1, "think_client: a dead user who controls it remotely keeps it too");

        // remotecontrolturretoff (00826790 -> 004a7fa0): another player is the script error; the owner leaves.
        var wrong = rig.CallMethod(0x00826790, new T6HudRig.EntityArg(1), new T6HudRig.EntityArg(number));
        rig.CheckResult(wrong, "error:Calling StopRemoteUse on a turret that's not owned by that player.", "remotecontrolturretoff by a player who does not own the turret");
        g.mem.I32(player + GE.health) = 100;
        var off = rig.CallMethod(0x00826790, new T6HudRig.EntityArg(0), new T6HudRig.EntityArg(number));
        rig.Check(off.Error == null, $"remotecontrolturretoff: {off}");
        rig.Check((g.mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) == 0 && (g.mem.U32(turret + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) == 0,
            "remote control off clears eFlags2 0x10000000 on both");
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 0, "and the player has left the turret");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, 0u, "with the turret eFlags cleared");

        // A manned (not remote) turret whose user dies is left through turret_think_client.
        g.turret_use(turret, player, player);
        g.mem.I32(player + GE.health) = 0;
        g.turret_think_client(turret);
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 0, "think_client: a dead user leaves a manned turret");
        g.mem.I32(player + GE.health) = 100;

        // remotecontrolturret with client->flags 4 does nothing.
        g.mem.U8(client + (uint)GC.AfterSess(GL.gclient_t.flags)) |= 4;
        rig.CallMethod(0x008266f0, new T6HudRig.EntityArg(0), new T6HudRig.EntityArg(number));
        rig.CheckEqual((int)g.mem.U16(turret + GE.r_ownerNum), 0, "remotecontrolturret is refused for a client with flags 4");
        g.mem.U8(client + (uint)GC.AfterSess(GL.gclient_t.flags)) &= 0xfb;
    }

    /// <summary>Runs the body; a trap at the given address (a function of a neighbouring file that is still a placeholder) is the
    /// expected end of the call.</summary>
    static void Tolerate(uint address, Action body)
    {
        try
        {
            body();
        }
        catch (T6GameTrap e) when (e.Address == address)
        {
        }
    }

    [HudSuite("turret-player-methods")]
    static void Methods(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        World(g);
        var (player, client) = Player(rig, 0, 1, new Vector3(1000, 2000, 300), Vector3.Zero);
        int number = GTurretTests.SpawnTurret(rig, 1100, 2000, 300);
        if (number < 0)
            return;
        uint turret = T6GameMemory.Ent(number);
        var self = new T6HudRig.EntityArg(0);
        var turretArg = new T6HudRig.EntityArg(number);

        // Every method is a player method: another entity is the object error.
        foreach (uint method in new uint[] { 0x004983e0, 0x00445a60, 0x0061ace0, 0x004b9450, 0x008266f0, 0x00826790, 0x00829b30 })
            rig.CheckResult(rig.CallMethod(method, turretArg, turretArg, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 0, 0)),
                $"error:entity {number} is not a player", $"method {method:x8} on a non-player");

        // carryturret(turret, originOffset, anglesOffset) / iscarryingturret / stopcarryturret(turret [, origin [, angles]]).
        rig.CheckResult(rig.CallMethod(0x0061ace0, self), "int:0", "iscarryingturret before carrying");
        g.mem.I32(turret + GE.flags) |= 0x1000;
        var carry = rig.CallMethod(0x004983e0, self, turretArg, new T6HudRig.VectorArg(30, 0, 10), new T6HudRig.VectorArg(0, 90, 0));
        rig.Check(carry.Error == null, $"carryturret: {carry}");
        rig.CheckEqual(g.mem.U8(turret + GE.r_svFlags) & 4, 0, "carryturret clears svFlags 4");
        rig.CheckEqual(g.mem.I32(turret + GE.r_contents), 0, "carryturret clears the contents");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.weapFlags) & 0x1000000, 0x1000000u, "carryturret sets ps.weapFlags 0x1000000");
        uint tag = g.mem.U32(turret + (uint)GL.gentity_t.tagInfo);
        rig.Check(tag != 0 && g.mem.U32(tag) == player, "the turret is linked to the player");
        if (tag != 0)
        {
            // tagInfo.axis (+0x14): the axis of the angles offset (yaw 90: forward = +y), then the origin offset (+0x38).
            rig.Check(Near(g.mem.F32(tag + 0x14), 0) && Near(g.mem.F32(tag + 0x18), 1) && Near(g.mem.F32(tag + 0x20), -1) && Near(g.mem.F32(tag + 0x34), 1),
                "the link axis is the angles offset's (yaw 90)");
            rig.Check(g.mem.F32(tag + 0x38) == 30 && g.mem.F32(tag + 0x3c) == 0 && g.mem.F32(tag + 0x40) == 10, "the link origin is the origin offset");
        }
        rig.CheckResult(rig.CallMethod(0x0061ace0, self), "int:1", "iscarryingturret while carrying");
        var drop = rig.CallMethod(0x00445a60, self, turretArg, new T6HudRig.VectorArg(1500, 1600, 170), new T6HudRig.VectorArg(0, 45, 0));
        rig.Check(drop.Error == null, $"stopcarryturret: {drop}");
        rig.CheckEqual(g.mem.U32(turret + (uint)GL.gentity_t.tagInfo), 0u, "stopcarryturret unlinks the turret");
        rig.Check(g.mem.F32(turret + GE.r_currentOrigin) == 1500 && g.mem.F32(turret + GE.r_currentOrigin + 4) == 1600 && g.mem.F32(turret + GE.r_currentOrigin + 8) == 170,
            "stopcarryturret places it at the origin");
        rig.CheckEqual(g.mem.F32(turret + GE.r_currentAngles + 4), 45.0f, "and the angles");
        rig.CheckEqual(g.mem.U8(turret + GE.r_svFlags) & 4, 4, "stopcarryturret sets svFlags 4");
        rig.CheckEqual(g.mem.I32(turret + GE.r_contents), 0x376c0, "stopcarryturret sets contents 0x376c0");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.weapFlags) & 0x1000000, 0u, "stopcarryturret clears ps.weapFlags 0x1000000");
        // Without the optional parameters the turret stays where it is.
        rig.CallMethod(0x00445a60, self, turretArg);
        rig.Check(g.mem.F32(turret + GE.r_currentOrigin) == 1500 && g.mem.F32(turret + GE.r_currentAngles + 4) == 45.0f, "stopcarryturret(turret) keeps origin and angles");

        // relinktoturret(turret).
        rig.CallMethod(0x004b9450, self, turretArg);
        rig.CheckEqual((int)g.mem.I16(client + GL.playerState_s.viewlocked_entNum), number, "relinktoturret: ps.viewlocked_entNum = the turret");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.eFlags) & 0x300, 0x300u, "relinktoturret: ps.eFlags |= 0x300");
        g.mem.U32(client + GL.playerState_s.eFlags) &= ~0x300u;
        g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;

        // remotecontrolturret / remotecontrolturretoff of an entity that is not a turret.
        rig.CallFn(0x00848190, "script_origin", new T6HudRig.VectorArg(-321, 654, 987));          // spawn
        int plain = -1;
        for (int i = 0x6e; i < T6GameMemory.MAX_GENTITIES && plain < 0; ++i)
            if (g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0 && g.mem.F32(T6GameMemory.Ent(i) + GE.r_currentOrigin) == -321 && g.mem.F32(T6GameMemory.Ent(i) + GE.r_currentOrigin + 8) == 987)
                plain = i;
        rig.Check(plain >= 0, "a script_origin to offer as a turret");
        if (plain >= 0)
        {
            rig.CheckResult(rig.CallMethod(0x008266f0, self, new T6HudRig.EntityArg(plain)), "error:entity type 'script_origin' is not a turret", "remotecontrolturret of a non-turret");
            rig.CheckResult(rig.CallMethod(0x00826790, self, new T6HudRig.EntityArg(plain)), "error:entity type 'script_origin' is not a turret", "remotecontrolturretoff of a non-turret");
        }

        // canplayerplaceturret returns the struct { result, origin, angles }.
        var place = rig.CallMethod(0x00829b30, self);
        rig.Check(place.Error == null && place.Pushed == 1 && place.Value.StartsWith("object", StringComparison.Ordinal), $"canplayerplaceturret() returns a struct: {place}");
        place = rig.CallMethod(0x00829b30, self, turretArg);
        rig.Check(place.Error == null && place.Pushed == 1 && place.Value.StartsWith("object", StringComparison.Ordinal), $"canplayerplaceturret(turret) returns a struct: {place}");
    }
}
