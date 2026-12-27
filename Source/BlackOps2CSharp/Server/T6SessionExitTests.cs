using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6SessionExitTests
{
    [HudSuite("session-exit")]
    static void Check(T6HudRig rig)
    {
        var g = rig.Game;
        bool previous = g.ShutdownRequested;
        string reason = g.ShutdownReason;
        var transport = g.Transport;
        try
        {
            int ends = 0;
            string? delivered = null;
            using var listen = new T6ListenServer(g,
                new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])), () => [],
                onSessionEnd: r => { ++ends; delivered = r; });
            ((ILuiCodClientCommands)listen.Client).MapRestart(true);
            int time = g.svs_time;
            g.ShutdownRequested = true;
            g.ShutdownReason = "EXE_MATCHENDED";
            rig.Check(listen.Step(0, default) is null && listen.SessionEnded,
                "SV_Frame kill gate precedes zero delta and pending map restart");
            rig.Check(ends == 1 && delivered == "EXE_MATCHENDED", "match end hands off once with source reason");
            listen.Step(1, default);
            listen.Client.SendCommand("mr", "0", "6", "custom1");
            rig.Check(listen.ServerFrames == 0 && g.svs_time == time && ends == 1,
                "ended session accepts neither owed ticks nor input/reliable command dispatch");
            rig.Check(g.ShutdownRequested, "killServer remains pending until actual shutdown returns");
            listen.Dispose();
            rig.Check(!g.ShutdownRequested && g.ShutdownReason == "", "completed shutdown clears source kill flag and reason");
            bool rejected = false;
            try { listen.Step(1, default); }
            catch (ObjectDisposedException) { rejected = true; }
            rig.Check(rejected, "disposed session cannot resume simulation");
            g.ShutdownRequested = true;
            g.ShutdownReason = "";
            using var emptyReason = new T6ListenServer(g,
                new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])), () => [],
                onSessionEnd: r => delivered = r);
            emptyReason.Step(double.NaN, default);
            rig.Check(delivered == "EXE_SERVERKILLED", "empty kill reason uses source fallback before invalid delta");
        }
        finally
        {
            g.ShutdownRequested = previous;
            g.ShutdownReason = reason;
            g.Transport = transport;
        }
    }
}
