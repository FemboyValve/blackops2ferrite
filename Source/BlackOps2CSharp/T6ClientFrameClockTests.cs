namespace T6.Game;

internal static class T6ClientFrameClockTests
{
    [HudSuite("client-frame-clock")]
    static void FrameContracts(T6HudRig rig)
    {
        var clock = new T6ClientFrameClock();
        rig.Check(clock.TryBegin(1.0 / 60, out double step) && step == 1.0 / 60, "a 60 Hz frame is one client frame of its own time");
        rig.Check(!clock.TryBegin(0.0004, out _) && !clock.TryBegin(0.0004, out _), "frames shorter than a millisecond are carried");
        rig.Check(clock.TryBegin(0.0004, out step) && Math.Abs(step - 0.0012) < 1e-12, "the carried time joins the frame that reaches a millisecond");
        rig.Check(!clock.TryBegin(0.0004, out _) && clock.TryBegin(0.0006, out step) && Math.Abs(step - 0.001) < 1e-12,
            "the carry restarts after a client frame");
        rig.Check(!clock.TryBegin(double.NaN, out _) && !clock.TryBegin(-1, out _) && !clock.TryBegin(0, out _) &&
            !clock.TryBegin(double.PositiveInfinity, out _), "a frame time that is not finite and positive never steps");
        rig.Check(clock.TryBegin(58.0, out step) && step == T6ClientFrameClock.MaximumFrameSeconds,
            "a frame that carried a map load or a stall is bounded (the excess is dropped)");
        clock.TryBegin(0.0005, out _);
        clock.Reset();
        rig.Check(!clock.TryBegin(0.0005, out _), "Reset drops the carried time");
        // Each client frame advances the integer-ms command clock by at least one millisecond.
        double ms = 0.7;
        int last = (int)ms;
        var frames = new T6ClientFrameClock();
        bool advanced = true;
        for (int i = 0; i < 5000; ++i)
        {
            if (!frames.TryBegin(0.0003 + (i % 7) * 0.0002, out double dt)) continue;
            ms += dt * 1000.0;
            advanced &= (int)ms > last;
            last = (int)ms;
        }
        rig.Check(advanced, "every client frame advances the usercmd time");
    }
}
