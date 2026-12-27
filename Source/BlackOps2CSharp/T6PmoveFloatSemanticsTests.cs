namespace T6.Game;

// ============================================================================
// hud suite "pmove-float-semantics": the two x87 products the reference decomp restored in its commit b3f0f64, on the
// port's bodies. It mirrors that repository's test_pmove_reconstruction.py, case for case.
//   - PM_AirMove's zombies gravity (server 008491ac..008491c2): Dvar_GetFloat(bg_gravity) is multiplied (fmul
//     008491b6) by the client's rate from the table 0x00bb6170 BEFORE __ftol2_sse; the unrounded product is truncated.
//     Only with a rate below 1 and a client number below 62; otherFlags 0x20 takes bg_gravity * 0.3 instead.
//   - PM_HoldBreathFire (server 00864711..0086474e): player_breath_hold_time and player_breath_fire_delay are two
//     distinct values, each multiplied by 1000 (fmul 0x00aba2a8) before __ftol2_sse; the hold limit (edi) caps the
//     timer after the fire delay (eax) was added to it.
// ============================================================================

internal static class T6PmoveFloatSemanticsTests
{
    [HudSuite("pmove-float-semantics")]
    static void PmoveFloatSemantics(T6HudRig rig)
    {
        // ---- the air gravity ----
        float[] gravityValues = [800.0f, 799.75f, 123.5f, 1000.125f];
        float[] rates = [0.0f, 0.001f, 0.125f, 0.33333334f, 0.5f, 0.99999f, 1.0f, 1.5f];
        int tableReads = 0;
        foreach (float gravity in gravityValues)
            foreach (float rate in rates)
                foreach (bool flagged in new[] { false, true })
                {
                    var ps = new T6PlayerState { Gravity = 731, OtherFlags = flagged ? 0x20u : 0u };
                    T6PmoveAir.ZombieGravity(ps, gravity, _ => rate);
                    int expected = flagged ? (int)(gravity * 0.3f) : rate < 1.0f ? (int)((double)gravity * (double)rate) : 731;
                    rig.CheckEqual(ps.Gravity, expected, $"gravity {gravity} rate {rate} otherFlags {(flagged ? "0x20" : "0")}");
                }
        // The x87 stack keeps the exact product: 800 * 0.00125f is just below 1 (0.00125f < 1/800), a float product is 1.
        var exact = new T6PlayerState { Gravity = 731 };
        T6PmoveAir.ZombieGravity(exact, 800.0f, _ => 0.00125f);
        rig.CheckEqual(exact.Gravity, 0, "the product is not rounded to a float before the truncation");
        var outside = new T6PlayerState { Gravity = 731, ClientNum = 62 };
        T6PmoveAir.ZombieGravity(outside, 800.0f, _ => { ++tableReads; return 0.5f; });
        rig.CheckEqual(outside.Gravity, 731, "client 62 is outside the table: the gravity stays");
        rig.CheckEqual(tableReads, 0, "client 62 does not read the table");

        // ---- the breath-fire timer ----
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        uint sniper = 0;
        foreach (string name in new[] { "dsr50_mp", "ballista_mp", "svu_mp", "as50_mp" })
        {
            uint candidate = g.G_GetWeaponForFullName(name);
            if (candidate != 0 && g.WeaponDefs.Def(candidate).overlayReticle != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE &&
                g.WeaponDefs.Def(candidate).weapClass != T6WeapClass.WEAPCLASS_ITEM)
            {
                sniper = candidate;
                break;
            }
        }
        uint pistol = g.G_GetWeaponForFullName("fiveseven_mp");
        rig.Check(sniper != 0, "a weapon with an overlay reticle is registered");
        rig.Check(pistol != 0 && g.WeaponDefs.Def(pistol).overlayReticle == T6OverlayReticle.WEAPOVERLAYRETICLE_NONE,
            "fiveseven_mp has no overlay reticle");
        if (sniper == 0 || pistol == 0)
            return;
        T6WeaponDvars dvars = g.LiveWeaponDvars.Values;
        float savedHold = dvars.PlayerBreathHoldTime, savedDelay = dvars.PlayerBreathFireDelay;
        try
        {
            var pmoveHost = new T6PmoveHost(new ServerPmoveWorld(g), new T6MovementDvars());
            var machine = new T6PmWeapon(g.WeaponDefs, dvars, new T6PmWeaponHost(pmoveHost, g.WeaponDefs, dvars));
            float[] holds = [4.5f, 1.234f, 0.001f, 0.0f];
            float[] delays = [1.0f, 0.333f, 0.001f, 5.0f];
            int[] timers = [0, 1, 499, 1233, 4500, 5000];
            const uint flags = 0x00000007;
            foreach (float hold in holds)
                foreach (float delay in delays)
                    foreach (int timer in timers)
                        for (int gate = 0; gate < 3; ++gate)
                        {
                            dvars.PlayerBreathHoldTime = hold;
                            dvars.PlayerBreathFireDelay = delay;
                            var pm = new T6Pmove();
                            T6PlayerState ps = pm.Ps;
                            ps.WeaponData = gate == 2 ? pistol : sniper;
                            ps.FWeaponPosFrac = gate == 1 ? 0.5f : 1.0f;
                            ps.HoldBreathTimer = timer;
                            ps.WeapFlags = flags;
                            machine.HoldBreathFire(pm, ps);
                            int expected = timer;
                            uint expectedFlags = flags;
                            if (gate == 0)
                            {
                                int limit = (int)((double)hold * 1000.0), penalty = (int)((double)delay * 1000.0);
                                if (timer < limit)
                                {
                                    expected = timer + penalty;
                                    if (expected > limit)
                                        expected = limit;
                                }
                                expectedFlags &= ~4u;
                            }
                            string what = $"hold {hold} delay {delay} timer {timer} gate {gate}";
                            rig.CheckEqual(ps.HoldBreathTimer, expected, $"holdBreathTimer: {what}");
                            rig.CheckEqual(ps.WeapFlags, expectedFlags, $"weapFlags: {what}");
                        }
        }
        finally
        {
            dvars.PlayerBreathHoldTime = savedHold;
            dvars.PlayerBreathFireDelay = savedDelay;
        }
    }

    // ============================================================================
    // hud suite "pmove-batch2-semantics": the movement rows of the decomp's second audit
    // (docs/RECONSTRUCTION_BUG_RESEARCH_BATCH2_20261006.md, LP-01..LP-06) on the port's bodies, with that audit's fixtures.
    // The x87 rows (LP-04..06) are properties of the dedicated server image, so they run in the Server arithmetic form.
    // ============================================================================
    [HudSuite("pmove-batch2-semantics")]
    static void PmoveBatch2Semantics(T6HudRig rig)
    {
        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
        T6ArithmeticImage savedImage = T6Arithmetic.Image;
        try
        {
            foreach (T6ArithmeticImage image in new[] { T6ArithmeticImage.Server, T6ArithmeticImage.Client })
            {
                T6Arithmetic.Image = image;
                // LP-01 Jump_Start (server 00837dbb..00837dc6; t6mp 0093e840): the jump energy gravity * height * 2 is divided
                // by the landing slowdown factor (2.5 at pm_time 1700) while the jumped flag is set and pm_time <= 1800.
                var pm = new T6Pmove();
                pm.Dvars.JumpSlowdownEnable = true;
                pm.Ps.Gravity = 800;
                pm.Ps.PmFlags = 0x4000;
                pm.Ps.PmTime = 1700;
                T6Jump.Start(pm, new T6Pml(), 39.0f);
                rig.CheckEqual(Bits(pm.Ps.Velocity.Z), Bits(157.98733520507812f), $"LP-01 ({image}): the slowed jump launches at 157.987335");
                var fresh = new T6Pmove();
                fresh.Dvars.JumpSlowdownEnable = true;
                fresh.Ps.Gravity = 800;
                T6Jump.Start(fresh, new T6Pml(), 39.0f);
                rig.CheckEqual(Bits(fresh.Ps.Velocity.Z), Bits(MathF.Sqrt(62400.0f)), $"LP-01 ({image}): a jump without the slowdown launches at sqrt(62400)");
            }

            // LP-02 PM_SwimMove (server 008495ee..00849654): a PC frame shorter than 1 / 120 s scales the acceleration 2 by
            // 3 - frametime * 240 (the image's constant at 0x00aba2bc is 3.0, so 1 ms gives 5.52; the audit's 3.52 assumed 2).
            rig.CheckEqual(Bits(T6Water.SwimAccelerate(0.001f, false)), Bits((3.0f - 0.001f * 240.0f) * 2.0f), "LP-02: PC, 1 ms: 2 * 2.76");
            rig.CheckEqual(T6Water.SwimAccelerate(0.005f, false), (3.0f - 0.005f * 240.0f) * 2.0f, "LP-02: PC, 5 ms: 2 * 1.8");
            rig.CheckEqual(T6Water.SwimAccelerate(0.008f, false), 2.0f * (3.0f - 0.008f * 240.0f), "LP-02: PC, 8 ms: 2 * 1.08");
            rig.CheckEqual(T6Water.SwimAccelerate(0.0084f, false), 2.0f, "LP-02: PC, a frame of 1 / 120 s or longer: 2");
            rig.CheckEqual(T6Water.SwimAccelerate(0.05f, false), 2.0f, "LP-02: PC, 50 ms: 2");
            rig.CheckEqual(T6Water.SwimAccelerate(0.001f, true), 2.0f, "LP-02: a console platform bypasses the correction");
            var platform = new T6MovementDvars();
            rig.Check(!platform.IsConsolePlatform, "LP-02: platform 0 (PC) is not a console");
            foreach (int console in new[] { 1, 2, 3 })
            {
                platform.ClientPlatform = console;
                rig.Check(platform.IsConsolePlatform, $"LP-02: platform {console} is a console");
            }
            platform.ClientPlatform = 4;
            rig.Check(!platform.IsConsolePlatform, "LP-02: platform 4 is not a console (the range test is unsigned)");

            T6Arithmetic.Image = T6ArithmeticImage.Server;
            // LP-04 PM_UpdateViewAngles_LadderClamp (server 0084e509..0084e60c).
            var ladder = new T6PlayerState
            {
                VLadderVec = new(BitConverter.UInt32BitsToSingle(0xbf44aa27), BitConverter.UInt32BitsToSingle(0xbf23e320), 0.0f),
                ViewanglesYaw = -180.0f,
            };
            T6Ladder.UpdateViewAnglesLadderClamp(ladder, new T6MovementDvars { BgLadderYawcap = 60.0f });
            rig.CheckEqual(Bits(ladder.ViewanglesYaw), 0x42c79c77u, "LP-04: the clamped yaw is 99.8055954");
            rig.CheckEqual(Bits(ladder.DeltaAnglesYaw), 0xc2a0638cu, "LP-04: the delta yaw is -80.1944275 (not -80.1943817)");
            // The cap compare takes the UNROUNDED difference (0084e597 fcompi / ja): with a cap equal to the float the
            // difference rounds down to, retail still clamps (the adjustment is 0 and the yaw is rebuilt from the cap).
            int unroundedCases = 0;
            for (int step = 0; step < 4000 && unroundedCases < 8; ++step)
            {
                float viewYaw = -170.0f + step * 0.0371f;
                float ladderYaw = T6PmoveShared.VecToYaw(ladder.VLadderVec.Y, ladder.VLadderVec.X) + 180.0f;
                double exact = T6Angles.SignedWrapDegrees((ladderYaw - viewYaw) * T6PmoveShared.Inv360);
                float stored = (float)exact;
                if (!(exact > stored) || !(stored > 1.0f))
                    continue;
                ++unroundedCases;
                var edge = new T6PlayerState { VLadderVec = ladder.VLadderVec, ViewanglesYaw = viewYaw, DeltaAnglesYaw = 5.0f };
                T6Ladder.UpdateViewAnglesLadderClamp(edge, new T6MovementDvars { BgLadderYawcap = stored });
                float expected = T6Angles.WrapUnsignedTurns((ladderYaw + stored) * T6PmoveShared.Inv360);
                if (expected - 360.0f >= 0.0f)
                    expected -= 360.0f;
                rig.CheckEqual(Bits(edge.ViewanglesYaw), Bits(expected), $"LP-04: a difference just above the cap {stored:R} still clamps (view yaw {viewYaw:R})");
                rig.CheckEqual(edge.DeltaAnglesYaw, 5.0f, "LP-04: that clamp adds a zero adjustment");
            }
            rig.Check(unroundedCases > 0, "LP-04: the sweep found a difference that rounds down");
            // LP-05 PM_GetMeleeChargeYaw (server 008504ca..008504de): the yaw to a target at (-30, -29).
            rig.CheckEqual(Bits(T6PmoveShared.VecToYaw(-29.0f, -30.0f)), 0x4360076bu, "LP-05: the melee charge yaw is 224.028976 (not 224.028992)");
            // LP-06 PM_UpdateViewAngles_ProneYawClamp (server 0084e6fd..0084e70f).
            var prone = new T6PlayerState { ProneDirection = -180.0f };
            T6ViewAngles.ProneYawClamp(prone, -80.0f, false, 0.0f, 0.0f, new T6MovementDvars { BgProneYawcap = 60.0f });
            rig.CheckEqual(Bits(prone.ViewanglesYaw), 0x43700000u, "LP-06: the clamped prone yaw is 240 (not 239.999985)");
            rig.CheckEqual(prone.DeltaAnglesYaw, -20.0f, "LP-06: the delta yaw takes the excess");
        }
        finally
        {
            T6Arithmetic.Image = savedImage;
        }

        // LP-03 PM_UpdateAimDownSightFlag (server 00863604..00863648): on PC the offhand button (bit 0x1e) without bit 7
        // cancels ADS for a weapon without an overlay reticle; a console platform keeps it.
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        uint pistol = g.G_GetWeaponForFullName("fiveseven_mp");
        rig.Check(pistol != 0, "fiveseven_mp is registered");
        if (pistol == 0)
            return;
        T6WeaponDvars dvars = g.LiveWeaponDvars.Values;
        var pmoveHost = new T6PmoveHost(new ServerPmoveWorld(g), new T6MovementDvars());
        var host = new T6PmWeaponHost(pmoveHost, g.WeaponDefs, dvars);
        var machine = new T6PmWeapon(g.WeaponDefs, dvars, host);
        uint AdsFlag(uint buttons, bool console)
        {
            host.ClientIsConsole = console;
            var pm = new T6Pmove();
            pm.Ps.WeaponData = pistol;
            pm.Ps.OtherFlags = 4;                                                           // PM_IsAdsAllowed's gate
            pm.Cmd.ButtonBits0 = buttons;
            machine.UpdateAimDownSightFlag(pm, new T6Pml());
            return pm.Ps.PmFlags & 0x10;
        }
        const uint adsButton = 1u << 0x14, offhandButton = 1u << 0x1e;
        rig.CheckEqual(AdsFlag(adsButton, false), 0x10u, "LP-03: the ADS button alone aims");
        rig.CheckEqual(AdsFlag(adsButton | offhandButton, false), 0u, "LP-03: on PC the offhand button cancels ADS");
        rig.CheckEqual(AdsFlag(adsButton | offhandButton | 0x80, false), 0x10u, "LP-03: with bit 7 the cancellation does not apply");
        rig.CheckEqual(AdsFlag(adsButton | offhandButton, true), 0x10u, "LP-03: a console platform does not cancel");
        host.ClientIsConsole = false;
    }
}
