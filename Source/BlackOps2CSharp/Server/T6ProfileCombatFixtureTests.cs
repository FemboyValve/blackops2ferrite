using System.Numerics;
using T6.Content;

namespace T6.Game;

internal static class T6ProfileCombatFixtureTests
{
    [HudSuite("profile-combat-fixture")]
    static void ScenarioRules(T6HudRig rig)
    {
        var on = new Dictionary<string, string> { ["T6_PROFILE_COMBAT"] = "1", ["T6_PROFILE_AUTOJOIN"] = "1" };
        string? Read(string name) => on.GetValueOrDefault(name);
        rig.Check(!T6ProfileCombatFixture.Read(_ => null), "the combat fixture is off by default");
        rig.Check(T6ProfileCombatFixture.Read(Read), "the combat fixture is on with the profile fixture");
        on.Remove("T6_PROFILE_AUTOJOIN");
        bool rejected = false;
        try { T6ProfileCombatFixture.Read(Read); }
        catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "the combat fixture without the profile fixture fails closed");

        T6ProfileCombatFixture.Bot B(int client, int team, bool inPlay = true) => new(client, team, inPlay, Vector3.Zero);
        T6ProfileCombatFixture.Bot[] bots = [B(7, 1), B(3, 2), B(5, 1), B(9, 1, false), B(2, 1, false)];
        rig.Check(T6ProfileCombatFixture.ChooseTarget(bots) == 5, "the lowest live bot of the followed team is chosen");
        rig.Check(T6ProfileCombatFixture.ChooseTarget(Enumerable.Reverse(bots).ToArray()) == 5, "bot order does not matter");
        rig.Check(T6ProfileCombatFixture.ChooseTarget([B(4, 2), B(6, 1, false)]) == -1, "no live bot of the team: no target");
        rig.Check(T6ProfileCombatFixture.ChooseTarget([]) == -1, "no bots: no target");

        var pick = T6ProfileCombatFixture.NextFollow(-1, bots);
        rig.Check(pick == new T6ProfileCombatFixture.FollowStep(5, false), "nothing forced: the lowest live bot is forced");
        rig.Check(T6ProfileCombatFixture.NextFollow(5, bots) == new T6ProfileCombatFixture.FollowStep(5, false),
            "a live followed bot stays the target even when a lower one joins");
        T6ProfileCombatFixture.Bot[] afterDeath = [B(7, 1), B(3, 2), B(5, 1, false)];
        var lost = T6ProfileCombatFixture.NextFollow(5, afterDeath);
        rig.Check(lost == new T6ProfileCombatFixture.FollowStep(-1, true), "a dead followed bot is cleared for one frame");
        rig.Check(T6ProfileCombatFixture.NextFollow(lost.Forced, afterDeath) == new T6ProfileCombatFixture.FollowStep(7, false),
            "the next frame picks the next lowest live bot");
        rig.Check(T6ProfileCombatFixture.NextFollow(5, [B(7, 1)]) == new T6ProfileCombatFixture.FollowStep(-1, true),
            "a bot that left is lost");
        rig.Check(T6ProfileCombatFixture.NextFollow(5, [B(5, 2)]).Lost, "a bot that changed team is lost");
        rig.Check(T6ProfileCombatFixture.NextFollow(-1, [B(4, 2)]) == new T6ProfileCombatFixture.FollowStep(-1, false),
            "no candidate keeps waiting");

        rig.Check(T6ProfileCombatFixture.BalancedSides(6, 6, 12) && T6ProfileCombatFixture.BalancedSides(3, 4, 7) &&
            T6ProfileCombatFixture.BalancedSides(4, 3, 7) && !T6ProfileCombatFixture.BalancedSides(5, 7, 12), "balanced sides");

        var motion = new T6ProfileFollowMotion();
        for (int i = 0; i < 41; ++i) motion.Observe(3, new(i * 5f, 0, 0));          // 5 units per 50 ms = 100 units/s
        rig.Check(Math.Abs(motion.Distance - 200) < 1e-3 && Math.Abs(motion.Speed - 100) < 1e-3,
            "a walking bot: path length and speed over the last second");
        motion.Observe(8, new(1000, 0, 0));
        rig.Check(Math.Abs(motion.Distance - 200) < 1e-3, "a re-target adds no jump to the path");
        motion.Observe(8, new(1000, 30, 0));
        rig.Check(Math.Abs(motion.Distance - 230) < 1e-3, "the new bot's steps are counted");
        var standing = new T6ProfileFollowMotion();
        for (int i = 0; i < 60; ++i) standing.Observe(3, new(10, 10, 10));
        rig.Check(standing.Distance == 0 && standing.Speed == 0, "a standing bot has no path");

        var clock = T6ProfileFrameClock.FromEnvironment(name => name is "T6_PROFILE_AUTOJOIN" or "T6_PROFILE_FIXED_CLOCK" ? "1" : null)!;
        int start = clock.Read();
        for (int i = 0; i < 60; ++i) clock.AdvanceFrame();
        rig.Check(clock.Read() - start == 1000, "sixty paints are one second");
        clock.Slept(7);
        rig.Check(clock.Read() - start == 1007, "a wait's slept time advances the clock");
        rig.Check(T6ProfileFrameClock.FromEnvironment(_ => null) is null, "the fixed clock is off by default");

        // 60 Hz: the sequence is the former floor(n * 1000 / 60) one, whether the host reports the step or not.
        var sixty = NewClock(); var sixtyReported = NewClock(); sixtyReported.NoteFrameSeconds(1.0 / 60.0);
        var sixtyFloat = NewClock(); sixtyFloat.NoteFrameSeconds((double)(1f / 60f));
        bool identical = true;
        for (int n = 1; n <= 7200; ++n)
        {
            sixty.AdvanceFrame(); sixtyReported.AdvanceFrame(); sixtyFloat.AdvanceFrame();
            int expected = T6ProfileFrameClock.BaseMilliseconds + (int)((long)n * 1000 / 60);
            identical &= sixty.Read() == expected && sixtyReported.Read() == expected && sixtyFloat.Read() == expected;
        }
        rig.Check(identical, "the 60 Hz clock reads floor(n * 1000 / 60) ms, as the frame-count clock did");
        // 200 Hz: 5 ms per paint, exactly 1000 ms per 200 paints.
        var twoHundred = NewClock(); twoHundred.NoteFrameSeconds(1.0 / 200.0);
        int begin = twoHundred.Read(); bool perSecond = true;
        for (int second = 1; second <= 30; ++second)
        {
            for (int i = 0; i < 200; ++i) twoHundred.AdvanceFrame();
            perSecond &= twoHundred.Read() - begin == second * 1000;
        }
        rig.Check(perSecond, "the 200 Hz clock reads 1000 ms per 200 paints");
        // 144 Hz: 1000 / 144 is not whole; no drift over an hour of paints.
        var hundredFortyFour = NewClock(); hundredFortyFour.NoteFrameSeconds(1.0 / 144.0);
        int start144 = hundredFortyFour.Read(); bool noDrift = true;
        for (int n = 1; n <= 144 * 3600; ++n)
        {
            hundredFortyFour.AdvanceFrame();
            noDrift &= hundredFortyFour.Read() - start144 == (int)((long)n * 1000 / 144);
        }
        rig.Check(noDrift && hundredFortyFour.Read() - start144 == 3600 * 1000, "the 144 Hz clock is drift-free (3600 s after 144 * 3600 paints)");
        // A step that is no whole hertz carries its fractional millisecond.
        var odd = NewClock(); odd.NoteFrameSeconds(0.0123);
        int startOdd = odd.Read();
        for (int i = 0; i < 10000; ++i) odd.AdvanceFrame();
        rig.Check(Math.Abs(odd.Read() - startOdd - 123000) <= 1, "a 12.3 ms step advances 123000 ms (+-1) in 10000 paints");
        // A step change keeps the clock monotonic; a paused (zero) delta keeps the step.
        var change = NewClock(); change.NoteFrameSeconds(1.0 / 144.0);
        for (int i = 0; i < 100; ++i) change.AdvanceFrame();
        int before = change.Read();
        change.NoteFrameSeconds(0); change.NoteFrameSeconds(double.NaN);
        change.NoteFrameSeconds(5e-5);
        rig.Check(Math.Abs(change.StepSeconds - 1.0 / 144.0) < 1e-12, "a zero, invalid or under-0.1-ms delta keeps the step");
        // The clock is fed the engine's frame delta once per engine frame (WalkingCharacter.OnFrameUpdate): the same value every
        // frame under --deterministic, so the sequence equals a clock that was told the rate once, the learned flag is set, and
        // a wall-time tick delta (varying, never fed) cannot move it.
        var fed = NewClock(); var told = NewClock(); told.NoteFrameSeconds(1.0 / 200.0);
        rig.Check(!fed.StepLearned && Math.Abs(fed.StepSeconds - 1.0 / 60.0) < 1e-12, "before any delta the step is 1/60 and not learned");
        var wall = new Random(7); bool deterministic = true;
        for (int n = 0; n < 4000; ++n)
        {
            double wallDelta = 0.003 + wall.NextDouble() * 0.02;   // what a steady_clock tick delta looks like: never fed
            _ = wallDelta;
            fed.NoteFrameSeconds((double)(1f / 200f));
            fed.AdvanceFrame(); told.AdvanceFrame();
            deterministic &= fed.Read() == told.Read();
        }
        rig.Check(deterministic && fed.StepLearned, "a clock fed the engine's fixed frame delta each frame is deterministic (200 Hz)");
        rig.Check(Math.Abs(change.StepSeconds - 1.0 / 144.0) < 1e-12, "a zero or invalid delta keeps the step");
        change.NoteFrameSeconds(1.0 / 200.0); change.AdvanceFrame();
        rig.Check(change.Read() - before is 5 or 6 or 4 && Math.Abs(change.StepSeconds - 0.005) < 1e-12, "a step change advances by the new step");

        static T6ProfileFrameClock NewClock() =>
            T6ProfileFrameClock.FromEnvironment(name => name is "T6_PROFILE_AUTOJOIN" or "T6_PROFILE_FIXED_CLOCK" ? "1" : null)!;

        var probe = new T6MoveProbeLoopCheck(["hold 1 0 0", "hold 1 0 0 attack", "hold 1 0 0", "loop 1"]);
        rig.Check(!probe.AttackAt(0.1) && probe.AttackAt(1.1) && !probe.AttackAt(1.1) && probe.AttackAt(1.1), "loop repeats the fire pattern");
    }

    // Drives the environment-configured probe with a script, restoring the process environment.
    sealed class T6MoveProbeLoopCheck
    {
        readonly T6MoveProbe probe;
        public T6MoveProbeLoopCheck(string[] script)
        {
            string? move = Environment.GetEnvironmentVariable("T6_MOVE_PROBE"),
                text = Environment.GetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT");
            try
            {
                Environment.SetEnvironmentVariable("T6_MOVE_PROBE", "1");
                Environment.SetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT", string.Join(';', script));
                probe = T6MoveProbe.FromEnvironment()!;
            }
            finally
            {
                Environment.SetEnvironmentVariable("T6_MOVE_PROBE", move);
                Environment.SetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT", text);
            }
        }
        public bool AttackAt(double advance) => (probe.Next(advance).Input.ClientButtonBits0 & 0x80000000u) != 0;
    }
}
