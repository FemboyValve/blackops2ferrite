using System.Numerics;

namespace T6.Game;

// ============================================================================
// hud suite "use-list-mover" (BlackOps2CSharpTests hud <install> mp_raid use-list-mover): the Z-13 arms of the player's use
// system (Server/GPlayerUse.cs).
//   * Player_GetUseList's mover arm (t6zm 0086bb0e..0086bc4f, 0086c71a, 0086c829; t6mp 0086d06e..): a player whose
//     ps.moverEntityNum is a carrying mover is queried at level.time: ps.origin (scoped, 004f55d0 / 0059c630), the eye, the
//     player entity's r.currentOrigin / r.currentAngles and each sight point are carried by BG_AdjustPositionForMover from
//     ps.commandTime; the player entity and ps.origin are put back afterwards. A live frag that is only within the throwback
//     inner radius of the carried player becomes the cursor hint; without the mover it does not.
//   * Player_ActivateHoldCmd's mount arm (t6zm 0086b9d9..0086ba1b): Mount_CanPlayerDeployTurret (006ffc30), nobody near on
//     a turret (006bfe90), weapFlags 0x1000 and the predictable event 0x29 (BG_AddPredictableEventToPlayerstate 0049fe30).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TEST SEAM: Player_ActivateHoldCmd (t6zm 0086b960).</summary>
    internal void TestActivateHoldCmd(uint ent) => Player_ActivateHoldCmd(ent);
    /// <summary>TEST SEAM: Mount_CanPlayerDeployTurret (t6zm 006ffc30).</summary>
    internal bool TestMountCanPlayerDeployTurret(uint client) => Mount_CanPlayerDeployTurret(client);
    /// <summary>TEST SEAM: Scr_IsSystemActive (t6zm 006d6930).</summary>
    internal bool Scr_IsSystemActiveForTests => Scr_IsSystemActive();
}

internal static class GPlayerUseMoverTests
{
    static Vector3 Vec(T6ServerGame g, uint a) => new(g.mem.F32(a), g.mem.F32(a + 4), g.mem.F32(a + 8));
    static void SetVec(T6ServerGame g, uint a, Vector3 v) { g.mem.F32(a) = v.X; g.mem.F32(a + 4) = v.Y; g.mem.F32(a + 8) = v.Z; }
    static bool SameBits(Vector3 a, Vector3 b) =>
        BitConverter.SingleToUInt32Bits(a.X) == BitConverter.SingleToUInt32Bits(b.X) &&
        BitConverter.SingleToUInt32Bits(a.Y) == BitConverter.SingleToUInt32Bits(b.Y) &&
        BitConverter.SingleToUInt32Bits(a.Z) == BitConverter.SingleToUInt32Bits(b.Z);

    [HudSuite("use-list-mover")]
    static void UseListMover(T6HudRig rig)
    {
        var g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        rig.RegisterServerDvars();
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        using var isolation = rig.Isolate();
        rig.ConnectPlayer(0, 1);
        g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 4000f]);
        g.SvMoverInfoLevelInit();
        g.SvMoversReset();
        uint player = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);

        // ---- a carrying platform far from the player, sliding +y at 2000 units/s, recorded by G_RunMover ----
        const int T0 = 20000;
        uint platform = g.G_Spawn();
        g.mem.I16(platform + GE.s_eType) = 6;
        var at = new Vector3(3000, -3000, 3000);
        SetVec(g, platform + GE.r_currentOrigin, at);
        for (uint i = 0; i < 12; i += 4) { g.mem.F32(platform + GE.r_mins + i) = -32; g.mem.F32(platform + GE.r_maxs + i) = 32; }
        g.mem.I32(platform + GE.r_contents) = 1;
        g.mem.U32(platform + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x80000000;              // setmovingplatformenabled(1)
        uint pos = platform + GE.s_pos;
        g.mem.U8(pos) = 4;                                                                       // TR_LINEAR_STOP
        g.mem.I32(pos + 4) = T0;
        g.mem.I32(pos + 8) = 10000;
        SetVec(g, pos + 0xc, at);
        SetVec(g, pos + 0x18, new Vector3(0, 2000, 0));
        g.TestLinkEntity(platform);
        int time = T0;
        for (int frame = 0; frame <= 10; ++frame, time += 50)
        {
            g.SvMoversReset();
            g.level_time = time;
            g.TestRunMover(platform);
        }
        time -= 50;
        int number = g.mem.I32(platform + GE.s_number);
        rig.Check(g.EntityIsAMover(number) && g.SvGetMoverInfo(platform) != null, "the platform is a recorded carrying mover");

        // ---- the player, one 100 ms command behind level.time, standing 200 units short of where the platform carries him ----
        Vector3 standing = new(-30.5f, 2969.9f, 114.5966f);                                       // the grenade-pickup suite's open spot
        Vector3 behind = standing - new Vector3(0, 200, 0);
        g.mem.U32(client + GL.playerState_s.weapon) = frag;
        g.mem.U32(client + GL.playerState_s.offHandWeapon) = frag;
        g.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 60;
        SetVec(g, player + GE.r_currentOrigin, behind);
        SetVec(g, player + GE.r_currentAngles, new Vector3(0, 33.25f, 0));
        SetVec(g, client + GL.playerState_s.origin, behind);
        g.mem.I32(client + GL.playerState_s.commandTime) = time - 100;
        uint nade = g.G_FireGrenade(player, [standing.X + 30, standing.Y, standing.Z + 5], [0, 0, 0], frag, 0, false, 3000);
        g.TestLinkEntity(nade);
        int nadeNumber = g.mem.I32(nade + GE.s_number);

        // Without the mover the frag is 200 units away, outside the throwback inner radius: no hint.
        g.mem.I32(client + GL.playerState_s.moverEntityNum) = 0x3ff;
        g.mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
        g.Player_UpdateCursorHints(player);
        rig.Check(g.mem.I32(client + GL.playerState_s.cursorHintEntIndex) != nadeNumber, "off the platform the far frag is not hinted");

        // On the platform the player is carried 200 units to the frag at level.time: the frag is the throwback hint.
        g.mem.I32(client + GL.playerState_s.moverEntityNum) = number;
        g.mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
        Vector3 entOrigin = Vec(g, player + GE.r_currentOrigin), entAngles = Vec(g, player + GE.r_currentAngles);
        Vector3 psOrigin = Vec(g, client + GL.playerState_s.origin);
        g.Player_UpdateCursorHints(player);
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.cursorHintEntIndex), nadeNumber,
            "on the platform the use list carries the player from ps.commandTime to level.time: the frag is hinted");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.cursorHint), 7, "the throwback hint");
        rig.Check(SameBits(Vec(g, player + GE.r_currentOrigin), entOrigin) && SameBits(Vec(g, player + GE.r_currentAngles), entAngles),
            "the player entity's r.currentOrigin / r.currentAngles are put back (0086c829)");
        rig.Check(SameBits(Vec(g, client + GL.playerState_s.origin), psOrigin), "ps.origin is put back by the scope (0059c630)");

        // A command at level.time carries nothing: the frag is out of reach again.
        g.mem.I32(client + GL.playerState_s.commandTime) = time;
        g.mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
        g.Player_UpdateCursorHints(player);
        rig.Check(g.mem.I32(client + GL.playerState_s.cursorHintEntIndex) != nadeNumber, "a command at level.time is not carried");
        g.G_FreeEntity(nade);

        // ---- Mount_CanPlayerDeployTurret (006ffc30) and the mount arm of Player_ActivateHoldCmd ----
        g.mem.I32(client + GL.playerState_s.moverEntityNum) = 0x3ff;
        int slot = 0;
        g.mem.U32(client + GL.playerState_s.heldWeapons + GL.PlayerHeldWeapon.weapon) = frag;
        g.mem.I32(client + GL.playerState_s.ammoInClip + (uint)slot * 4) = 1;
        g.mem.I32(client + GL.playerState_s.weaponstate) = 0;
        g.mem.U32(client + GL.playerState_s.eFlags) = 0;
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
        rig.Check(g.TestMountCanPlayerDeployTurret(client), "a ready player with a loaded clip can deploy");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0x4000;
        rig.Check(!g.TestMountCanPlayerDeployTurret(client), "pm_flags 0x4000 blocks the deploy");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0x4001;
        rig.Check(g.TestMountCanPlayerDeployTurret(client), "a prone player (pm_flags 1) ignores 0x4000");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
        foreach (int state in new[] { 1, 5, 0xb, 0x22, 0x24, 0x26, 0x2c, 0x2e })
        {
            g.mem.I32(client + GL.playerState_s.weaponstate) = state;
            rig.Check(!g.TestMountCanPlayerDeployTurret(client), $"weapon state 0x{state:x} blocks the deploy");
        }
        foreach (int state in new[] { 6, 0xa, 0x23, 0x27, 0x2b, 0x2f })
        {
            g.mem.I32(client + GL.playerState_s.weaponstate) = state;
            rig.Check(g.TestMountCanPlayerDeployTurret(client), $"weapon state 0x{state:x} allows the deploy");
        }
        g.mem.I32(client + GL.playerState_s.weaponstate) = 0;
        g.mem.I32(client + GL.playerState_s.ammoInClip + (uint)slot * 4) = 0;
        rig.Check(!g.TestMountCanPlayerDeployTurret(client), "an empty clip blocks the deploy");
        g.mem.I32(client + GL.playerState_s.ammoInClip + (uint)slot * 4) = 1;

        g.mem.U8(client + GL.playerState_s.mountAvailable) = 1;
        g.mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity)) = 0;
        g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastSpawnTime)) = g.level_time - 100000;
        g.mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits)) = 1u << 28;             // usereload held, use up
        g.mem.U32(client + GL.playerState_s.weapFlags) = 0;
        short sequence = g.mem.I16(client + GL.playerState_s.predictableEventSequence);
        g.TestActivateHoldCmd(player);
        rig.Check(g.Scr_IsSystemActiveForTests, "the script system is active (Player_ActivateHoldCmd's first test)");
        if (g.Scr_IsSystemActiveForTests)
        {
            rig.Check((g.mem.U32(client + GL.playerState_s.weapFlags) & 0x1000) != 0, "the mount deploy sets weapFlags 0x1000");
            int eventSlot = sequence & 3;
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.predictableEvents + (uint)eventSlot * 4), 0x29, "and adds the predictable event 0x29");
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.predictableEventParms + (uint)eventSlot * 4), 0, "with parm 0");
            rig.CheckEqual((int)g.mem.U16(client + GL.playerState_s.predictableEventSequence), (sequence + 1) & 0xff, "the event sequence advances");
            // A second press: the player himself now has weapFlags 0x1000, so Player_IsPlayerUsingTurretNearby answers
            // true and nothing more is added.
            short again = g.mem.I16(client + GL.playerState_s.predictableEventSequence);
            g.TestActivateHoldCmd(player);
            rig.CheckEqual((int)g.mem.I16(client + GL.playerState_s.predictableEventSequence), (int)again, "a player already deploying (weapFlags 0x1000, 006bfe90) adds nothing");
        }
        g.mem.U8(client + GL.playerState_s.mountAvailable) = 0;
        g.mem.U32(client + GL.playerState_s.weapFlags) = 0;
    }
}
