using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suites of GTurretTargeting.cs (BlackOps2CSharpTests hud <install> <map> turret-target-math turret-targeting
// turret-aim turret-scan turret-killstreak-target turret-target-methods). The expected values are worked out from the t6mp
// bodies (the addresses are in GTurretTargeting.cs): the fixtures stand in the sky above mp_raid, where nothing blocks a
// sight line, with the sentry gun model (tag_flash, tag_aim, tag_aim_pitch, tag_butt).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const string TurretTargetTestModel = "t6_wpn_turret_sentry_gun";

    /// <summary>The notifies a turret fixture sent, by name.</summary>
    sealed class TurretNotifyLog
    {
        readonly T6ServerGame g_;
        public readonly List<(int Ent, string Name)> Entries = [];

        public TurretNotifyLog(T6ServerGame g)
        {
            g_ = g;
            g.TurretNotifyHook = (ent, name) => Entries.Add((ent, S(g_.sl.SL_ConvertToString(name))));
        }

        public string Take()
        {
            string text = string.Join(",", Entries.Select(e => e.Name));
            Entries.Clear();
            return text;
        }
    }

    /// <summary>A turret of the sentry model at the origin, angles 0, with its think time one frame ahead.</summary>
    static uint TurretFixture(T6HudRig rig, float x, float y, float z, int flagsOr, int team, int ownerEntNum)
    {
        T6ServerGame g = rig.Game;
        uint ent = T6GameMemory.Ent(GTurretTests.SpawnTurret(rig, x, y, z));
        g.G_SetModel(ent, TurretTargetTestModel);
        g.G_DObjUpdate(ent);
        uint info = g.TurretInfoOf(ent);
        g.mem.I32(info + TI.flags) |= flagsOr;
        g.mem.I32(info + TI.eTeam) = team;
        g.mem.I16(ent + GL.gentity_t.s + GL.entityState_s.otherEntityNum) = (short)ownerEntNum;
        g.mem.I32(ent + GE.nextthink) = g.level_time + 50;
        return ent;
    }

    /// <summary>A connected rig player with a sentient of its team, standing (view height 60) at the origin.</summary>
    static uint TurretTargetPlayer(T6HudRig rig, int n, int team, Vector3 origin)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(n, team);
        uint ent = T6GameMemory.Ent(n), client = T6GameMemory.Client(n);
        g.mem.U32(ent + GE.client) = client;
        TurretMovePlayer(g, n, origin);
        g.mem.I32(client + GL.playerState_s.viewHeightTarget) = 60;
        g.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 60.0f;
        g.mem.U32(client + GL.playerState_s.weapon) = g.G_GetWeaponForFullName("fiveseven_mp");
        uint sentient = g.TestSentientAllocate(ent);
        g.mem.I32(sentient + 4) = team;
        return sentient;
    }

    static void TurretMovePlayer(T6ServerGame g, int n, Vector3 origin)
    {
        uint ent = T6GameMemory.Ent(n), client = T6GameMemory.Client(n);
        for (uint i = 0; i < 3; ++i)
        {
            g.mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[(int)i];
            g.mem.F32(client + GL.playerState_s.origin + i * 4) = origin[(int)i];
        }
    }

    static bool Near(float a, float b, float epsilon = 0.001f) => MathF.Abs(a - b) <= epsilon;

    [HudSuite("turret-target-math")]
    static void TurretTargetMath(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        // AngleNormalize180 / 360 as the bodies inline them.
        rig.CheckEqual(TurretNormalize180(190.0f), -170.0f, "normalize180(190)");
        rig.CheckEqual(TurretNormalize180(-190.0f), 170.0f, "normalize180(-190)");
        rig.CheckEqual(TurretNormalize180(180.0f), -180.0f, "normalize180(180) is -180 (floor(t + 0.5))");
        rig.CheckEqual(TurretNormalize180(45.0f), 45.0f, "normalize180(45)");
        rig.CheckEqual(TurretNormalize360(-90.0f), 270.0f, "normalize360(-90)");
        rig.CheckEqual(TurretNormalize360(360.0f), 0.0f, "normalize360(360)");
        rig.CheckEqual(TurretNormalize360(90.0f), 90.0f, "normalize360(90)");
        rig.Check(Math.Abs(TurretAngleDeltaX87(350.0f, 10.0f) - -20.0) < 1e-4, "AngleDelta(350, 10) = -20");

        // LinearTrackAngle (005a6ed0): a step of rate * dt toward the target; the target when the step would pass it.
        // The step 60 * 0.05f is 3.0f; the x87 tail wraps it: the float of 3 * (1 / 360), less floor(.. + 0.5) = 0, times 360,
        // stored as a float, which is one ulp above 3.
        float three = (float)((double)(float)(3.0 * (double)TurretInv360) * 360.0);
        rig.CheckEqual(three, BitConverter.Int32BitsToSingle(0x40400001), "the x87 wrap of 3 is one ulp above 3");
        rig.CheckEqual(LinearTrackAngle(10.0f, 0.0f, 60.0f, 0.05f), three, "a 3 degree step up");
        rig.CheckEqual(LinearTrackAngle(-10.0f, 0.0f, 60.0f, 0.05f), -three, "a 3 degree step down");
        rig.CheckEqual(LinearTrackAngle(2.0f, 0.0f, 60.0f, 0.05f), 2.0f, "the target when it is nearer than the step");
        rig.CheckEqual(LinearTrackAngle(350.0f, 0.0f, 60.0f, 0.05f), -three, "the short way round (350 is -10)");
        rig.CheckEqual(LinearTrackAngle(0.0005f, 0.0f, 0.001f, 0.05f), 0.0005f, "within 0.001: the target");
        rig.CheckEqual(LinearTrackAngle(170.0f, 175.0f, 200.0f, 0.05f), 170.0f, "a step as large as the difference is not taken: the target");

        // vectosignedangles (006c32d0).
        Span<float> angles = stackalloc float[3];
        VecToSignedAngles([0.0f, 0.0f, 1.0f], angles);
        rig.Check(angles[0] == -90.0f && angles[1] == 0.0f, "straight up is pitch -90");
        VecToSignedAngles([0.0f, 0.0f, -1.0f], angles);
        rig.Check(angles[0] == 90.0f && angles[1] == 0.0f, "straight down is pitch 90");
        VecToSignedAngles([0.0f, 0.0f, 0.0f], angles);
        rig.Check(angles[0] == 90.0f, "a zero vector is pitch 90 (-0 >= 0)");
        VecToSignedAngles([1.0f, 1.0f, 0.0f], angles);
        rig.Check(Near(angles[1], 45.0f) && Near(angles[0], 0.0f), $"(1, 1, 0) is yaw 45: {angles[1]}");
        VecToSignedAngles([-1.0f, -1.0f, 0.0f], angles);
        rig.Check(Near(angles[1], -135.0f), $"(-1, -1, 0) is yaw -135 (signed): {angles[1]}");
        VecToSignedAngles([1.0f, 0.0f, 1.0f], angles);
        rig.Check(Near(angles[0], -45.0f), $"(1, 0, 1) is pitch -45: {angles[0]}");

        // Sentient_FirstSentient / Sentient_NextSentient: in use, and the team in the mask or team 0.
        g.TestInitializeSentientPool();
        uint a = g.TestSentientAllocate(T6GameMemory.Ent(40)), b = g.TestSentientAllocate(T6GameMemory.Ent(41)), c = g.TestSentientAllocate(T6GameMemory.Ent(42));
        g.mem.I32(a + 4) = 1;
        g.mem.I32(b + 4) = 2;
        g.mem.I32(c + 4) = 0;
        rig.CheckEqual(g.Sentient_FirstSentient(1 << 2), b, "the first sentient of team 2");
        rig.CheckEqual(g.Sentient_NextSentient(b, 1 << 2), c, "a sentient of team 0 passes every mask");
        rig.CheckEqual(g.Sentient_NextSentient(c, 1 << 2), 0u, "none after the last");
        rig.CheckEqual(g.Sentient_FirstSentient(1 << 1), a, "the first sentient of team 1");
        g.mem.U8(b + 0x80) = 0;
        rig.CheckEqual(g.Sentient_FirstSentient(1 << 2), c, "a free slot is skipped");
    }

    [HudSuite("turret-targeting")]
    static void TurretTargeting(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.RegisterServerDvars();
        g.TestInitializeSentientPool();
        var log = new TurretNotifyLog(g);
        Func<uint, float[]>? savedHook = g.PlayerBodyViewOriginHook;
        // The body view origin of a rig player: its origin + 60.
        g.PlayerBodyViewOriginHook = ps => [g.mem.F32(ps + GL.playerState_s.origin), g.mem.F32(ps + GL.playerState_s.origin + 4), g.mem.F32(ps + GL.playerState_s.origin + 8) + 60.0f];
        try
        {
            var origin = new Vector3(-200, 3000, 5000);
            uint owner = TurretTargetPlayer(rig, 0, 1, origin + new Vector3(-100, 0, 0));
            uint far = TurretTargetPlayer(rig, 1, 2, origin + new Vector3(900, 0, 0));
            uint near = TurretTargetPlayer(rig, 2, 2, origin + new Vector3(500, 0, 0));
            uint sentients = g.LevelU32(GL.level_locals_t.sentients);
            int farIndex = (int)((far - sentients) / 0x8c), nearIndex = (int)((near - sentients) / 0x8c);
            uint turret = TurretFixture(rig, origin.X, origin.Y, origin.Z, TURRET_FLAG_SENTRY, 1, 0);
            uint info = g.TurretInfoOf(turret);
            int turretNum = g.mem.I32(turret + GE.s_number);
            rig.CheckEqual(g.DvarInt("turret_SentryTargetTime"), 1000, "turret_SentryTargetTime is 1000");

            // The line of sight (00516530): clear in the sky, blocked through the ground.
            rig.Check(!g.turret_SightTrace([-200, 3000, 5050], [300, 3000, 5050], turretNum, 1, turret), "nothing blocks a line in the sky");
            rig.Check(g.turret_SightTrace([-200, 3000, 5050], [-200, 3000, -3000], turretNum, 0x3ff, turret), "the ground blocks a line through it");

            // turret_isTargetVisible: the range (maxRangeSquared), the arcs, the squared distance.
            rig.Check(g.turret_isTargetVisible(turret, T6GameMemory.Ent(2), out float d2) && d2 == 500.0f * 500.0f, $"the near enemy is visible, 500 away: {d2}");
            float range = g.mem.F32(info + TI.maxRangeSquared);
            g.mem.F32(info + TI.maxRangeSquared) = 500.0f * 500.0f;
            rig.Check(!g.turret_isTargetVisible(turret, T6GameMemory.Ent(2), out _), "a target at the range is out of it (jae)");
            g.mem.I32(info + TI.flags) |= TURRET_FLAG_TOW;
            rig.Check(g.turret_isTargetVisible(turret, T6GameMemory.Ent(2), out _), "a tow turret has no range");
            g.mem.I32(info + TI.flags) &= ~TURRET_FLAG_TOW;
            g.mem.F32(info + TI.maxRangeSquared) = range;
            TurretMovePlayer(g, 2, origin + new Vector3(0, 500, 0));
            rig.Check(!g.turret_isTargetVisible(turret, T6GameMemory.Ent(2), out _), "a target at yaw 90 is outside the 65 degree yaw arc");
            TurretMovePlayer(g, 2, origin + new Vector3(500, 0, 0));

            // turret_CanTargetSentient: a standing player is aimed at 10 below its body view origin; yaw 0 straight ahead.
            Span<float> targetPos = stackalloc float[3];
            Span<float> source = stackalloc float[3];
            Span<float> angles = stackalloc float[2];
            rig.Check(g.turret_CanTargetSentient(turret, near, targetPos, source, angles), "the near enemy can be targeted");
            rig.Check(targetPos[0] == origin.X + 500 && targetPos[1] == origin.Y && targetPos[2] == origin.Z + 50, $"the target position is the body view origin - 10: {targetPos[2]}");
            rig.Check(g.G_DObjGetWorldTagPos(turret, g.scr_const["tag_aim_pitch"], out Vector3 pivot) && source[0] == pivot.X && source[2] == pivot.Z, "the source is tag_aim_pitch");
            rig.Check(Near(angles[1], 0.0f) && Near(angles[0], MathF.Atan2(pivot.Z - (origin.Z + 50), 500.0f) * 180.0f / MathF.PI, 0.01f), $"yaw 0 and the pitch down to it: {angles[0]}, {angles[1]}");
            g.mem.I32(T6GameMemory.Client(2) + GL.playerState_s.viewHeightTarget) = 40;
            g.turret_CanTargetSentient(turret, near, targetPos, source, angles);
            rig.CheckEqual(targetPos[2], origin.Z + 55, "a crouched player is aimed at 5 below");
            g.mem.I32(T6GameMemory.Client(2) + GL.playerState_s.viewHeightTarget) = 60;
            // Turret_PredictPosition: turret_TargetLeadBias (1) frames of the velocity.
            g.mem.F32(T6GameMemory.Client(2) + GL.playerState_s.velocity + 4) = 200.0f;
            g.turret_CanTargetSentient(turret, near, targetPos, source, angles);
            rig.Check(Near(targetPos[1], origin.Y + 200.0f * 0.05f, 0.0001f), $"the target is led by one frame of its velocity: {targetPos[1] - origin.Y}");
            g.mem.F32(T6GameMemory.Client(2) + GL.playerState_s.velocity + 4) = 0.0f;

            // --- the cursor: one sentient per think ---
            // The first enemy sentient (the far one) is ignored (bIgnoreMe): no target, the sentry scans.
            g.mem.U8(far + 0x14) = 1;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), farIndex, "think 1 examined the first enemy sentient");
            rig.CheckEqual((int)g.mem.U16(info + TI.target), 0, "an ignored sentient is no target");
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_SCANNING) != 0, "without a target the sentry scans");
            rig.CheckEqual(log.Take(), "turret_scan_start", "the scan start is notified");
            // The second think examines the next one (the near enemy) and takes it.
            g.level_time += 50;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), nearIndex, "think 2 examined the next enemy sentient");
            rig.CheckEqual((int)g.mem.U16(info + TI.target), 3, "the near enemy (entity 2) is the target");
            rig.CheckEqual(g.mem.I32(info + TI.targetTime), g.level_time, "targetTime is level.time");
            rig.Check((g.mem.I32(info + TI.flags) & (TURRET_FLAG_HAS_TARGET | TURRET_FLAG_MISS_OFFSET)) == (TURRET_FLAG_HAS_TARGET | TURRET_FLAG_MISS_OFFSET), "has-target and miss-offset flags");
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_SCANNING) == 0, "the scan ended");
            rig.CheckEqual(log.Take(), "turret_target_aquired,turret_scan_stop,turret_not_on_target", "acquired, scan stop, not on target");
            // During the yaw convergence time (1 s) the turret aims 63 units beside the target, at its origin height: the
            // side the gun's forward axis leans to (dot >= 0: target + (0, -63)), i.e. right and down. The convergence speed
            // (the angle spread over the remaining convergence time) is below the WeaponDef's minimum turn speed (100
            // degrees per second): 5 degrees per frame on both axes.
            // The scan of think 1 left the gun at yaw 40 * 0.05 * 0.05 = 0.1: the gun's forward axis (tag_aim follows the gun
            // through turret_controller) leans left of the target, the dot is negative and the miss point is target - side =
            // (0, +63): left.
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), 40.0f * 0.05f * 0.05f + 5.0f, "the yaw moved 5 degrees from the scan's 0.1 toward the miss point (left)");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles), 5.0f, "the pitch moved 5 degrees down toward the target's origin height");
            float inverse = 1.0f / MathF.Sqrt(63.0f * 63.0f + 50.0f * 50.0f);
            rig.Check(Near(g.mem.F32(info + TI.missOffsetNormalized), 0.0f) && Near(g.mem.F32(info + TI.missOffsetNormalized + 4), 63.0f * inverse)
                && Near(g.mem.F32(info + TI.missOffsetNormalized + 8), -50.0f * inverse), "the miss offset is the normalised (0, 63, -50)");
            rig.CheckEqual(g.mem.I32(info + TI.state), 0, "idle: the miss point is more than 5 degrees off the gun");
            rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), TURRET_ROTATE_MOVING, "the turret is rotating");
            rig.Check((g.mem.I32(turret + TurretLerpFlags) & TURRET_LERP_ROTATING) != 0, "the rotating bit is set");

            // --- stickiness ---
            // Within turret_SentryTargetTime the target is returned outright: the cursor does not move.
            g.mem.U8(far + 0x14) = 0;
            g.level_time += 50;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            rig.CheckEqual(g.turret_findBestTarget(turret), near, "the target is kept while the sentry target time runs");
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), nearIndex, "and no other sentient is examined");
            // A kept target of the turret's own team (not team 0) is dropped at once.
            g.mem.I32(near + 4) = 1;
            g.mem.U8(far + 0x14) = 1;
            rig.CheckEqual(g.turret_findBestTarget(turret), 0u, "a target that joined the turret's team is dropped (the ignored far enemy is no replacement)");
            g.mem.I32(near + 4) = 2;
            g.mem.U8(far + 0x14) = 0;
            // After the time: the kept target is the candidate while visible; the next sentient (wrapping to none first)
            // replaces it only when nearer.
            g.level_time = g.mem.I32(info + TI.targetTime) + 1001;
            g.mem.I32(info + TI.prevSentTarget) = -1;
            rig.CheckEqual(g.turret_findBestTarget(turret), near, "the far enemy does not replace the nearer kept target");
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), farIndex, "it was the one examined");
            TurretMovePlayer(g, 1, origin + new Vector3(300, 0, 0));
            g.mem.I32(info + TI.prevSentTarget) = -1;
            rig.CheckEqual(g.turret_findBestTarget(turret), far, "an enemy that is nearer replaces the kept target");
            TurretMovePlayer(g, 1, origin + new Vector3(900, 0, 0));
            rig.CheckEqual(g.turret_findBestTarget(turret), near, "the kept target itself is examined next and stays");
            rig.CheckEqual(g.turret_findBestTarget(turret), near, "past the last sentient the cursor resets");
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), -1, "prevSentTarget is -1 again");

            // --- who is never a target ---
            g.turret_ClearTargetEnt(turret);
            rig.CheckEqual(log.Take(), "turret_target_lost", "clearing a target notifies turret_target_lost (the turret was idle)");
            uint Examine(int cursorBefore)
            {
                g.mem.I32(info + TI.prevSentTarget) = cursorBefore;
                return g.turret_findBestTarget(turret);
            }
            rig.CheckEqual(Examine(farIndex), near, "the near enemy is found");
            g.mem.I16(turret + GL.gentity_t.s + GL.entityState_s.otherEntityNum) = 2;
            rig.CheckEqual(Examine(farIndex), 0u, "the turret's owner entity is skipped");
            g.mem.I16(turret + GL.gentity_t.s + GL.entityState_s.otherEntityNum) = 0;
            g.mem.U16(near + 8) = 1;
            rig.CheckEqual(Examine(farIndex), 0u, "a sentient whose script owner is the turret's owner is skipped");
            g.mem.U16(near + 8) = 0;
            uint nearClient = T6GameMemory.Client(2);
            g.mem.I32(nearClient + GL.playerState_s.pm_type) = 5;
            rig.CheckEqual(Examine(farIndex), 0u, "pm_type 5 is skipped");
            g.mem.I32(nearClient + GL.playerState_s.pm_type) = 10;
            rig.CheckEqual(Examine(farIndex), 0u, "pm_type 10 is skipped");
            g.mem.I32(nearClient + GL.playerState_s.pm_type) = 0;
            g.mem.I32(nearClient + (uint)GC.sess_sessionState) = 2;
            rig.CheckEqual(Examine(farIndex), 0u, "a spectator is skipped");
            g.mem.I32(nearClient + (uint)GC.sess_sessionState) = 0;
            g.mem.U32(nearClient + GL.playerState_s.eFlags2) |= 0x200;
            rig.CheckEqual(Examine(farIndex), 0u, "eFlags2 0x200 is skipped");
            g.mem.U32(nearClient + GL.playerState_s.eFlags2) &= ~0x200u;
            g.mem.U32(nearClient + GL.playerState_s.perks + 4) |= 1u << (0x2d - 32);
            rig.CheckEqual(Examine(farIndex), 0u, "perk 0x2d is skipped");
            g.mem.U32(nearClient + GL.playerState_s.perks + 4) &= ~(1u << (0x2d - 32));
            rig.CheckEqual(Examine(farIndex), near, "and found again without them");
            // The allied owner is never enumerated: the team mask of team 1 has no bit 1.
            rig.CheckEqual(g.Sentient_FirstSentient(s_turretEnemyTeamMasks[1]), far, "the mask of team 1 skips the allied sentient");
            rig.Check(owner != 0, "the owner has a sentient");

            // --- out of reach while kept: the target is lost ---
            log.Take();
            g.level_time += 50;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            g.mem.I32(info + TI.prevSentTarget) = farIndex;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual((int)g.mem.U16(info + TI.target), 3, "the near enemy is the target again");
            log.Take();
            TurretMovePlayer(g, 2, origin + new Vector3(0, 500, 0));
            g.mem.U8(far + 0x14) = 1;
            g.level_time += 50;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual((int)g.mem.U16(info + TI.target), 0, "a kept target outside the arc is cleared");
            rig.Check(log.Take().StartsWith("turret_target_lost", StringComparison.Ordinal), "turret_target_lost is notified");

            // s.lerp.u.turret.flags 0x80: no targeting, back to the default position (pitch 0 for a manned turret).
            g.mem.I32(turret + TurretLerpFlags) |= 0x80;
            g.mem.I32(info + TI.prevSentTarget) = -1;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), -1, "with lerp flag 0x80 no sentient is examined");
        }
        finally
        {
            g.PlayerBodyViewOriginHook = savedHook;
            g.TurretNotifyHook = null;
        }
    }

    [HudSuite("turret-aim")]
    static void TurretAim(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.RegisterServerDvars();
        var log = new TurretNotifyLog(g);
        try
        {
            uint turret = TurretFixture(rig, -200, 3000, 5000, 0, 1, 0);
            uint info = g.TurretInfoOf(turret);
            rig.Check(g.G_DObjGetWorldTagPos(turret, g.scr_const["tag_flash"], out Vector3 flash), "the model has tag_flash");
            // A plain entity 400 units from the muzzle, 10 degrees to the left, level with it.
            uint target = g.G_Spawn();
            float radians = 10.0f * MathF.PI / 180.0f;
            var at = flash + new Vector3(MathF.Cos(radians) * 400.0f, MathF.Sin(radians) * 400.0f, 0.0f);
            for (uint i = 0; i < 3; ++i)
                g.mem.F32(target + GE.r_currentOrigin + i * 4) = at[(int)i];
            g.mem.F32(info + TI.onTargetAngle) = 2.0f;

            // turret_CanTargetPoint: the angles from tag_flash in the turret's frame.
            Span<float> source = stackalloc float[3];
            Span<float> angles = stackalloc float[2];
            rig.Check(g.turret_CanTargetPoint(turret, [at.X, at.Y, at.Z], source, angles), "the point is inside the arcs");
            rig.Check(Near(angles[1], 10.0f) && Near(angles[0], 0.0f) && source[0] == flash.X && source[1] == flash.Y && source[2] == flash.Z,
                $"yaw 10, pitch 0 from the muzzle: {angles[0]}, {angles[1]}");
            rig.Check(!g.turret_CanTargetPoint(turret, [flash.X, flash.Y + 400.0f, flash.Z], source, angles), "yaw 90 is outside the yaw arc");
            rig.Check(!g.turret_CanTargetPoint(turret, [flash.X + 100.0f, flash.Y, flash.Z + 400.0f], source, angles), "pitch -76 is above the top arc (45)");
            // A turret that is yawed: the angles are relative to it.
            g.mem.F32(turret + GE.r_currentAngles + 4) = 30.0f;
            g.G_DObjGetWorldTagPos(turret, g.scr_const["tag_flash"], out Vector3 flash30);
            float r40 = 40.0f * MathF.PI / 180.0f;
            rig.Check(g.turret_CanTargetPoint(turret, [flash30.X + MathF.Cos(r40) * 400.0f, flash30.Y + MathF.Sin(r40) * 400.0f, flash30.Z], source, angles)
                && Near(angles[1], 10.0f), $"a point at world yaw 40 is yaw 10 for a turret at yaw 30: {angles[1]}");
            g.mem.F32(turret + GE.r_currentAngles + 4) = 0.0f;

            // Frame 1: the target is acquired; the yaw to go is 10 degrees over a 1 s convergence: 10 degrees per second,
            // raised to the WeaponDef's minimum 100: 5 degrees this frame. Idle: the gun is 10 degrees off (>= 5).
            rig.Check(g.turret_aimat_Ent(turret, target, 1), "turret_aimat_Ent reaches the target");
            rig.CheckEqual((int)g.mem.U16(info + TI.target), g.mem.I32(target + GE.s_number) + 1, "the entity is the target");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), 5.0f, "frame 1: yaw 5");
            rig.CheckEqual(g.mem.I32(info + TI.state), 0, "frame 1: idle");
            rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), TURRET_ROTATE_MOVING, "frame 1: rotating");
            rig.CheckEqual(log.Take(), "turret_target_aquired,turret_not_on_target", "frame 1 notifies");
            rig.Check(Near(g.mem.F32(info + TI.targetPos), at.X) && Near(g.mem.F32(info + TI.targetPos + 4), at.Y), "targetPos is the aim point");
            int acquired = g.level_time;
            // Frame 2: the remaining 5 degrees fit in the frame; the angle before the move is still 5 off: rotating, not on target.
            void Frame()
            {
                g.level_time += 50;
                g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
                g.turret_aimat_Ent(turret, target, 1);
            }
            // The muzzle turns with the gun (turret_controller), so the yaw from it to the target changes as the gun turns:
            // the desired yaw of a frame is worked out here from the muzzle's position before that frame.
            float DesiredYaw()
            {
                g.G_DObjGetWorldTagPos(turret, g.scr_const["tag_flash"], out Vector3 muzzle);
                return MathF.Atan2(at.Y - muzzle.Y, at.X - muzzle.X) * 180.0f / MathF.PI;
            }
            float desired2 = DesiredYaw();
            rig.Check(desired2 - 5.0f < 5.0f && desired2 - 5.0f > 2.0f, $"frame 2: between 2 and 5 degrees to go: {desired2 - 5.0f}");
            Frame();
            rig.Check(Near(g.mem.F32(turret + TurretGunAngles + 4), desired2, 0.01f), $"frame 2: the yaw arrives: {g.mem.F32(turret + TurretGunAngles + 4)} / {desired2}");
            rig.CheckEqual(g.mem.I32(info + TI.state), 2, "frame 2: acquiring (the gun was within 5 degrees before the move)");
            rig.CheckEqual(log.Take(), "turretstatechange,turret_not_on_target", "frame 2: state change; not on target (the angle before the move is more than 2 off)");
            // Frame 3: the gun is on the angles: settling, on target (within onTargetAngle 2).
            rig.Check(MathF.Abs(DesiredYaw() - g.mem.F32(turret + TurretGunAngles + 4)) < 0.5f, "frame 3: less than 0.5 degrees to go");
            Frame();
            rig.CheckEqual(g.mem.I32(info + TI.state), 2, "frame 3: acquiring");
            rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), TURRET_ROTATE_STOPPING, "frame 3: stopping");
            rig.Check((g.mem.I32(turret + TurretLerpFlags) & (TURRET_LERP_ROTATING | 4)) == (TURRET_LERP_ROTATING | 4), "frame 3: the rotating bit stays one frame, the busy bit is set");
            rig.CheckEqual(log.Take(), "turret_on_target", "frame 3: on target");
            // Frame 4: stopped.
            Frame();
            rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), TURRET_ROTATE_STOPPED, "frame 4: stopped");
            rig.Check((g.mem.I32(turret + TurretLerpFlags) & TURRET_LERP_ROTATING) == 0, "frame 4: the rotating bit is cleared");
            rig.CheckEqual(log.Take(), "turret_on_target", "frame 4: on target");
            // Locked once the yaw convergence time (1000 ms) has passed since the target was acquired.
            g.level_time = acquired + 1000;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            g.turret_aimat_Ent(turret, target, 1);
            rig.CheckEqual(g.mem.I32(info + TI.state), 2, "at exactly the convergence time: still acquiring (the remainder is not negative)");
            g.level_time += 50;
            g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
            g.turret_aimat_Ent(turret, target, 1);
            rig.CheckEqual(g.mem.I32(info + TI.state), 1, "after it: locked");
            rig.CheckResult(rig.CallMethod(0x0084f290, new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number))), "int:1", "isturretlockedon");
            log.Take();
            // engage 0: idle, the target stays.
            g.turret_aimat_Ent(turret, target, 0);
            rig.CheckEqual(g.mem.I32(info + TI.state), 0, "engage 0 drops to idle");
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_HAS_TARGET) != 0, "and keeps the target");
            rig.CheckEqual(log.Take(), "turretstatechange,turret_on_target", "engage 0 notifies the state change");
            // An origin error (a carried turret) is never on target.
            g.mem.F32(info + TI.originError) = 1.0f;
            g.turret_aimat_Ent(turret, target, 0);
            rig.CheckEqual(log.Take(), "turret_not_on_target", "with an origin error: not on target");
            g.mem.F32(info + TI.originError) = 0.0f;

            // An unmanned move (turret_UpdateTargetAngles with manned false) turns at 200 degrees per second: 10 a frame.
            g.mem.F32(turret + TurretGunAngles) = 0.0f;
            g.mem.F32(turret + TurretGunAngles + 4) = 0.0f;
            rig.Check(!g.turret_UpdateTargetAngles(turret, [-40.0f, 25.0f], false), "a limited move is not there yet");
            rig.Check(g.mem.F32(turret + TurretGunAngles) == -10.0f && g.mem.F32(turret + TurretGunAngles + 4) == 10.0f, "10 degrees on each axis");
            rig.Check(g.turret_UpdateTargetAngles(turret, [-12.0f, 14.0f], false), "a move inside the limit arrives");
            rig.Check(Near(g.mem.F32(turret + TurretGunAngles), -12.0f) && Near(g.mem.F32(turret + TurretGunAngles + 4), 14.0f), "at the desired angles");
            // A manned move is clamped to the WeaponDef's maximum turn speed (720: 36 a frame).
            g.mem.I32(info + TI.targetTime) = g.level_time - 5000;
            g.mem.F32(turret + TurretGunAngles) = 0.0f;
            g.mem.F32(turret + TurretGunAngles + 4) = -60.0f;
            g.turret_UpdateTargetAngles(turret, [0.0f, 60.0f], true);
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), -24.0f, "120 degrees to go: 36 this frame");
            // The pitch cap (flags 0x200 | 0x100): the pitch turns at 360; beyond the cap the excess goes to gunAngles[2].
            g.mem.F32(turret + TurretGunAngles) = 0.0f;
            g.mem.F32(turret + TurretGunAngles + 4) = 0.0f;
            g.mem.I32(info + TI.flags) |= TURRET_FLAG_PITCH_CAP | TURRET_FLAG_PITCH_CAP_ACTIVE;
            g.mem.F32(info + TI.pitchCap) = 5.0f;
            g.turret_UpdateTargetAngles(turret, [12.0f, 0.0f], true);
            rig.Check(Near(g.mem.F32(turret + TurretGunAngles), 12.0f) && g.mem.F32(turret + TurretGunAngles + 8) == g.mem.F32(turret + TurretGunAngles) - 5.0f
                && Near(g.mem.F32(turret + TurretGunAngles + 8), 7.0f), "the pitch beyond the cap is gunAngles[2]");
            g.turret_UpdateTargetAngles(turret, [3.0f, 0.0f], true);
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_PITCH_CAP_ACTIVE) == 0, "back inside the cap the active flag is cleared");
            g.mem.I32(info + TI.flags) &= ~TURRET_FLAG_PITCH_CAP;
            log.Take();

            // turret_SetTargetEnt on the same target refreshes targetTime only after turret_KillstreakTargetTime (4000).
            g.turret_SetTargetEnt(turret, target);
            int time = g.mem.I32(info + TI.targetTime);
            g.level_time = time + 4000;
            g.turret_SetTargetEnt(turret, target);
            rig.CheckEqual(g.mem.I32(info + TI.targetTime), time, "not at 4000 ms");
            g.level_time = time + 4001;
            g.turret_SetTargetEnt(turret, target);
            rig.CheckEqual(g.mem.I32(info + TI.targetTime), time + 4001, "after 4000 ms");
            rig.CheckEqual(log.Take(), "", "the same target is not acquired again");

            // The drop pitch: in the sky the butt meets nothing and the pitch stays.
            g.mem.F32(info + TI.dropPitch) = -90.0f;
            g.turret_RestoreDefaultDropPitch(turret);
            rig.CheckEqual(g.mem.F32(info + TI.dropPitch), -90.0f, "nothing under the butt: the drop pitch stays");
            // Sunk into the ground the butt swings into it: the first 3 degree step whose line from the aim tag to the butt
            // hits (worked out here from the two tags and the same trace).
            T6Trace down = g.G_LocationalTrace(new Vector3(-150, 3050, 2000), new Vector3(-150, 3050, -2000), 0x3ff, 0x800811);
            rig.Check(down.Fraction < 1.0f, "there is ground under the fixture");
            float ground = 2000.0f - 4000.0f * down.Fraction;
            uint sunk = TurretFixture(rig, -150, 3050, ground - 31.0f, 0, 1, 0);
            int aimBone = g.SV_DObjGetBoneIndex(sunk, g.scr_const["tag_aim_pitch"]), buttBone = g.SV_DObjGetBoneIndex(sunk, g.scr_const["tag_butt"]);
            Vector3 aim = g.ServerDObjBoneSample(sunk, aimBone).Translation, butt = g.ServerDObjBoneSample(sunk, buttBone).Translation;
            var basePos = new Vector3(-150, 3050, ground - 31.0f);
            int expected = -1;
            for (int i = 0; i <= 30 && expected < 0; ++i)
            {
                float p = -3.0f * i * MathF.PI / 180.0f;
                Vector3 d = butt - aim;
                // AnglesToAxis(pitch p): forward (cos p, 0, -sin p), up (sin p, 0, cos p); the butt offset in that frame.
                var swung = new Vector3(d.X * MathF.Cos(p) + d.Z * MathF.Sin(p), d.Y, -d.X * MathF.Sin(p) + d.Z * MathF.Cos(p));
                if (g.G_LocationalTrace(basePos + aim, basePos + aim + swung, g.mem.I32(sunk + GE.s_number), 0x800811, priorityMap: true).Fraction < 1.0f)
                    expected = i;
            }
            rig.Check(expected > 0, $"the butt reaches the ground at a step after the first: {expected}");
            g.turret_RestoreDefaultDropPitch(sunk);
            rig.CheckEqual(g.mem.F32(g.TurretInfoOf(sunk) + TI.dropPitch), -3.0f * expected, "the drop pitch is that step");
        }
        finally
        {
            g.TurretNotifyHook = null;
        }
    }

    [HudSuite("turret-scan")]
    static void TurretScan(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.RegisterServerDvars();
        g.TestInitializeSentientPool();
        var log = new TurretNotifyLog(g);
        try
        {
            uint turret = TurretFixture(rig, -200, 3000, 5000, TURRET_FLAG_SENTRY, 1, 0);
            uint info = g.TurretInfoOf(turret);
            T6WeaponDef def = g.WeaponDefs.Def(g.mem.U32(turret + GL.gentity_t.s + GL.entityState_s.weapon));
            rig.Check(def.scanSpeed == 60.0f && def.scanAccel == 40.0f && def.scanPauseTime == 0, "the sentry's scan speed 60, acceleration 40, no pause");
            rig.Check(g.mem.F32(info + TI.arcmin + 4) == -65.0f && g.mem.F32(info + TI.arcmax + 4) == 65.0f, "the yaw arc is 65 either way");

            // No sentient at all: the sentry scans. The sweep goes to the arc's end less 4 degrees (61): 61 to go; the
            // deceleration distance is speed^2 / (2 * accel) = 45, at most half the sweep (30.5).
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(log.Take(), "turret_scan_start", "the scan starts");
            rig.Check((g.mem.I32(info + TI.flags) & (TURRET_FLAG_SCANNING | TURRET_FLAG_SCAN_REVERSE)) == TURRET_FLAG_SCANNING, "scanning, forward");
            rig.CheckEqual(g.mem.F32(info + TI.scanDecelYaw), 30.5f, "the deceleration distance is half the sweep");
            rig.CheckEqual(g.mem.I32(info + TI.scanPauseTime), g.level_time, "the pause ends at once");
            // Frame 1: speed 40 * 0.05 = 2, yaw 2 * 0.05 = 0.1.
            rig.CheckEqual(g.mem.F32(info + TI.scanSpeed), 40.0f * 0.05f, "frame 1 speed");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), 40.0f * 0.05f * 0.05f, "frame 1 yaw");
            rig.CheckEqual(g.mem.I32(info + TI.turretRotateState), TURRET_ROTATE_MOVING, "an unowned turret that moved 0.1 degrees is rotating");
            // Frame 2: speed 4, yaw 0.1 + 0.2.
            g.level_time += 50;
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(g.mem.F32(info + TI.scanSpeed), 40.0f * 0.05f + 40.0f * 0.05f, "frame 2 speed");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), (40.0f * 0.05f + 40.0f * 0.05f) * 0.05f + 40.0f * 0.05f * 0.05f, "frame 2 yaw");
            rig.CheckEqual(log.Take(), "", "no notify while scanning");
            // The speed is capped at the WeaponDef's scan speed.
            g.mem.F32(info + TI.scanSpeed) = 59.0f;
            g.mem.F32(turret + TurretGunAngles + 4) = 10.0f;
            g.turret_think_auto_nonai(turret);
            rig.Check(g.mem.F32(info + TI.scanSpeed) == 60.0f && g.mem.F32(turret + TurretGunAngles + 4) == 60.0f * 0.05f + 10.0f, "capped at 60: 3 degrees a frame");
            // Inside the deceleration distance the speed falls; at 0 the scan stops and the direction flips.
            g.mem.F32(turret + TurretGunAngles + 4) = 60.0f;
            g.mem.F32(info + TI.scanSpeed) = 3.0f;
            g.turret_think_auto_nonai(turret);
            rig.Check(g.mem.F32(info + TI.scanSpeed) == 1.0f && g.mem.F32(turret + TurretGunAngles + 4) == 1.0f * 0.05f + 60.0f, "decelerating: speed 1, yaw + 0.05");
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(log.Take(), "turret_scan_stop", "at speed 0 (1 - 2 <= 0) the scan stops");
            rig.Check((g.mem.I32(info + TI.flags) & (TURRET_FLAG_SCANNING | TURRET_FLAG_SCAN_REVERSE)) == TURRET_FLAG_SCAN_REVERSE, "not scanning, reversed");
            rig.Check(g.mem.F32(info + TI.scanSpeed) == 0.0f && g.mem.F32(info + TI.scanDecelYaw) == 0.0f, "the scan state is cleared");
            // The next think sweeps back: toward -61, 121.05 to go from 60.05.
            float yaw = g.mem.F32(turret + TurretGunAngles + 4);
            g.turret_think_auto_nonai(turret);
            rig.CheckEqual(log.Take(), "turret_scan_start", "the reverse sweep starts");
            rig.CheckEqual(g.mem.F32(info + TI.scanDecelYaw), 45.0f, "the deceleration distance of a long sweep is 45");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 4), 40.0f * 0.05f * 0.05f * -1.0f + yaw, "moving the other way");
            // The pitch first tracks the scanning pitch at the scan speed (3 degrees a frame); the yaw waits.
            g.mem.F32(info + TI.scanningPitch) = 10.0f;
            yaw = g.mem.F32(turret + TurretGunAngles + 4);
            g.turret_think_auto_nonai(turret);
            rig.Check(g.mem.F32(turret + TurretGunAngles) == LinearTrackAngle(10.0f, 0.0f, 60.0f, 0.05f) && Near(g.mem.F32(turret + TurretGunAngles), 3.0f)
                && g.mem.F32(turret + TurretGunAngles + 4) == yaw, "the pitch moves 3 degrees, the yaw waits");
            // A turret that may not scan (flag 0x200000) returns to the default position instead: the scan ends.
            g.mem.I32(info + TI.flags) |= TURRET_FLAG_NO_SCAN;
            g.turret_think_auto_nonai(turret);
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_SCANNING) == 0, "no scanning with flag 0x200000");
            rig.Check(log.Take().StartsWith("turret_scan_stop", StringComparison.Ordinal), "the running scan is stopped");
            // Turret_ScanStop without a scan: no notify, the direction still flips.
            int flags = g.mem.I32(info + TI.flags);
            g.Turret_ScanStop(turret);
            rig.Check(log.Take() == "" && (g.mem.I32(info + TI.flags) ^ flags) == TURRET_FLAG_SCAN_REVERSE, "ScanStop of an idle turret flips the direction silently");
        }
        finally
        {
            g.TurretNotifyHook = null;
        }
    }

    [HudSuite("turret-killstreak-target")]
    static void TurretKillstreakTarget(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.RegisterServerDvars();
        g.TestInitializeSentientPool();
        g.ResetTargetRegistry();
        var log = new TurretNotifyLog(g);
        try
        {
            var origin = new Vector3(-200, 3000, 5000);
            uint turret = TurretFixture(rig, origin.X, origin.Y, origin.Z, TURRET_FLAG_TOW, 1, 0);
            uint info = g.TurretInfoOf(turret);
            g.mem.I32(info + TI.flags) |= TURRET_FLAG_NO_SCAN;
            uint Target(Vector3 at, int ownerIndex, int team)
            {
                uint ent = g.G_Spawn();
                for (uint i = 0; i < 3; ++i)
                    g.mem.F32(ent + GE.r_currentOrigin + i * 4) = at[(int)i];
                g.mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)((ownerIndex << 4) | team);
                rig.CheckResult(rig.CallFn(0x006097b0, new T6HudRig.EntityArg(g.mem.I32(ent + GE.s_number)), new T6HudRig.VectorArg(0, 0, 0)), "none", "target_set");
                return ent;
            }
            void Think()
            {
                g.level_time += 50;
                g.mem.I32(turret + GE.nextthink) = g.level_time + 50;
                g.turret_think_auto_nonai(turret);
            }
            uint friendly = Target(origin + new Vector3(400, 0, 60), 5, 1);
            uint owned = Target(origin + new Vector3(400, 50, 60), 0, 2);
            uint refused = Target(origin + new Vector3(400, -50, 60), 5, 2);
            uint enemy = Target(origin + new Vector3(600, 100, 60), 5, 2);
            rig.CheckResult(rig.CallFn(0x00597e90, new T6HudRig.EntityArg(g.mem.I32(refused + GE.s_number)), 0), "none", "target_setturretaquire(refused, 0)");

            // The first target-table entity that is an enemy, not the owner's, acquirable and visible.
            rig.Check(!g.TurretIsEnemyFaction(turret, info, friendly), "an entity of the turret's team is no enemy");
            rig.Check(!g.TurretIsEnemyFaction(turret, info, owned), "an entity of the turret's owner is no enemy");
            rig.Check(g.TurretIsEnemyFaction(turret, info, refused) && g.TurretIsEnemyFaction(turret, info, enemy), "the others are");
            Think();
            rig.CheckEqual((int)g.mem.U16(info + TI.target), g.mem.I32(enemy + GE.s_number) + 1, "the tow turret takes the acquirable enemy target");
            rig.CheckEqual(log.Take(), "turret_target_aquired,turret_not_on_target", "acquired");
            // Within turret_KillstreakTargetTime the target is kept without a look at the table.
            rig.CheckEqual(g.turret_findBestKillstreakTarget(turret), enemy, "kept while the killstreak target time runs");
            // Removed from the target table it is dropped; with no other target: cleared, default position, state change.
            g.TargetRemove(enemy);
            Think();
            rig.CheckEqual((int)g.mem.U16(info + TI.target), 0, "a target that left the table is dropped");
            string notifies = log.Take();
            rig.Check(notifies.StartsWith("turret_target_lost", StringComparison.Ordinal) && notifies.EndsWith("turretstatechange", StringComparison.Ordinal),
                $"lost, and turretstatechange is always notified at the end: {notifies}");
            // The script's manual target overrides the table.
            rig.CheckResult(rig.CallMethod(0x0084b0e0, new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number)), new T6HudRig.EntityArg(g.mem.I32(friendly + GE.s_number))), "none", "settargetentity");
            rig.CheckEqual((int)g.mem.U16(info + TI.manualTarget), g.mem.I32(friendly + GE.s_number) + 1, "the manual target handle");
            Think();
            rig.CheckEqual((int)g.mem.U16(info + TI.target), g.mem.I32(friendly + GE.s_number) + 1, "the manual target is aimed at whatever its team");
            rig.CheckResult(rig.CallMethod(0x0084b490, new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number))), "none", "cleartargetentity");
            rig.CheckEqual((int)g.mem.U16(info + TI.manualTarget), 0, "the manual target is cleared");
            log.Take();

            // A sentry (no sentient in sight) falls back to the ground killstreak targets: a table entity, a turret (aimed 50
            // above its origin).
            g.ResetTargetRegistry();
            g.turret_ClearTargetEnt(turret);
            g.mem.I32(info + TI.flags) = (g.mem.I32(info + TI.flags) & ~TURRET_FLAG_TOW) | TURRET_FLAG_SENTRY;
            uint enemyTurret = TurretFixture(rig, origin.X + 500, origin.Y, origin.Z + 10, 0, 2, 5);
            g.mem.U16(enemyTurret + GE.s_lerp + GL.LerpEntityState.faction) = (5 << 4) | 2;
            rig.CheckResult(rig.CallFn(0x006097b0, new T6HudRig.EntityArg(g.mem.I32(enemyTurret + GE.s_number)), new T6HudRig.VectorArg(0, 0, 0)), "none", "target_set(turret)");
            Think();
            rig.CheckEqual((int)g.mem.U16(info + TI.target), g.mem.I32(enemyTurret + GE.s_number) + 1, "the sentry takes the enemy turret");
            rig.Check((g.mem.I32(info + TI.flags) & TURRET_FLAG_TARGET_IS_TURRET) != 0 && g.mem.F32(info + TI.targetOffset + 8) == 50.0f, "flag 0x10000 and the target offset (0, 0, 50)");
            rig.CheckEqual(g.mem.F32(info + TI.targetPos + 8), origin.Z + 10 + 50, "it aims 50 above the turret's origin");
            // The ground vehicles pass reads the static vehicle entities' vehicle pointer: none exists here.
            rig.CheckEqual(g.turret_findBestGroundKillstreakTarget(turret), enemyTurret, "the kept ground target");
            // getturrettarget: the target entity while the turret has one.
            var got = rig.CallMethod(0x0084b620, new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number)));
            rig.Check(got.Error == null && got.Pushed == 1 && got.Value.StartsWith("object", StringComparison.Ordinal), $"getturrettarget pushes the target: {got}");
            g.turret_ClearTargetEnt(turret);
            rig.CheckResult(rig.CallMethod(0x0084b620, new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number))), "none", "getturrettarget without a target pushes nothing");
        }
        finally
        {
            g.TurretNotifyHook = null;
            g.ResetTargetRegistry();
        }
    }

    [HudSuite("turret-target-methods")]
    static void TurretTargetMethods(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.RegisterServerDvars();
        uint turret = TurretFixture(rig, -200, 3000, 5000, 0, 1, 0);
        uint info = g.TurretInfoOf(turret);
        var self = new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number));
        uint plain = g.G_Spawn();
        var other = new T6HudRig.EntityArg(g.mem.I32(plain + GE.s_number));

        rig.CheckResult(rig.CallMethod(0x0084ddb0, self, -25.5f), "none", "setdefaultdroppitch");
        rig.CheckEqual(g.mem.F32(info + TI.dropPitch), -25.5f, "dropPitch (+0x50)");
        rig.CheckResult(rig.CallMethod(0x0084de10, self, 12.0f), "none", "setscanningpitch");
        rig.CheckEqual(g.mem.F32(info + TI.scanningPitch), 12.0f, "scanningPitch (+0x54)");
        rig.CheckResult(rig.CallMethod(0x0084f1f0, self), "none", "restoredefaultdroppitch");
        rig.CheckEqual(g.mem.F32(info + TI.dropPitch), -25.5f, "in the sky restoredefaultdroppitch finds nothing and keeps the pitch");
        rig.CheckResult(rig.CallMethod(0x0084f290, self), "int:0", "isturretlockedon of an idle turret");
        g.mem.I32(info + TI.state) = 2;
        rig.CheckResult(rig.CallMethod(0x0084f290, self), "int:0", "isturretlockedon while acquiring");
        g.mem.I32(info + TI.state) = 1;
        rig.CheckResult(rig.CallMethod(0x0084f290, self), "int:1", "isturretlockedon when locked");
        g.mem.I32(info + TI.state) = 0;
        rig.CheckResult(rig.CallMethod(0x0084b620, self), "none", "getturrettarget without a target");
        // A target handle without the has-target flag is not reported.
        g.EntHandle_SetEnt(info + TI.target, plain);
        rig.CheckResult(rig.CallMethod(0x0084b620, self), "none", "getturrettarget needs flag 0x40");
        g.EntHandle_SetEnt(info + TI.target, 0);
        rig.CheckResult(rig.CallMethod(0x0084b0e0, self, other), "none", "settargetentity");
        rig.CheckEqual((int)g.mem.U16(info + TI.manualTarget), other.Entnum + 1, "manualTarget (+0x10)");
        // Freeing the manual target clears the handle (the entity's handle list).
        g.G_FreeEntity(plain);
        rig.CheckEqual((int)g.mem.U16(info + TI.manualTarget), 0, "a freed manual target leaves the handle empty");

        // A non-turret entity: the long error names the classname, the short one does not.
        uint notTurret = g.G_Spawn();
        var bad = new T6HudRig.EntityArg(g.mem.I32(notTurret + GE.s_number));
        foreach (uint address in new uint[] { 0x0084b0e0, 0x0084b490, 0x0084b620, 0x0084f290 })
        {
            string? error;
            try
            {
                error = (address == 0x0084b0e0 ? rig.CallMethod(address, bad, self) : rig.CallMethod(address, bad)).Error;
            }
            catch (Exception e)
            {
                error = "threw " + e.GetType().Name;
            }
            rig.CheckEqual(error, "entity type 'noclass' is not a turret", $"{address:x8} on a non-turret");
        }
        rig.CheckResult(rig.CallMethod(0x0084ddb0, bad, 1.0f), "error:entity is not a turret", "setdefaultdroppitch on a non-turret");
        rig.CheckResult(rig.CallMethod(0x0084de10, bad, 1.0f), "error:entity is not a turret", "setscanningpitch on a non-turret");
        rig.CheckResult(rig.CallMethod(0x0084f1f0, bad), "error:entity is not a turret", "restoredefaultdroppitch on a non-turret");
    }
}
