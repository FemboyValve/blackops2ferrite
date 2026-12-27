using Ferrite.Managed;

namespace T6.Game;

internal static class T6ProfileScopeTests
{
    // The per-frame call sites open scopes by interned id. Outside the engine's profile (and with a sink installed) the
    // id form must allocate nothing and must report the registered name.
    [HudSuite("profile-scope-ids")]
    static void ScopeIds(T6HudRig rig)
    {
        var id = T6ProfileScopes.CameraView;
        rig.CheckEqual(Profiler.NameOf(id), "camera.view", "the id registers the literal name it replaced");
        rig.Check(id == Profiler.Intern("camera.view"), "interning the same name again yields the same id");
        rig.Check(id != T6ProfileScopes.CameraFx, "distinct scope names have distinct ids");
        rig.Check(!Profiler.Enabled, "the headless rig runs outside an engine profile");
        for (int i = 0; i < 16; ++i) using (T6Profile.Scope(id)) { }
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; ++i) using (T6Profile.Scope(id)) { }
        rig.CheckEqual(System.GC.GetAllocatedBytesForCurrentThread() - before, 0L, "a profiling-off scope by id allocates nothing");
        var prior = T6Profile.Sink;
        var sink = new T6ProfileAllocSink();
        T6Profile.Sink = sink;
        try
        {
            for (int i = 0; i < 16; ++i) using (T6Profile.Scope(id)) { }
            before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i) using (T6Profile.Scope(id)) { }
            rig.CheckEqual(System.GC.GetAllocatedBytesForCurrentThread() - before, 0L, "a warmed sink scope by id allocates nothing");
            rig.Check(sink.Report().Any(line => line.Contains("camera.view")), "the sink receives the id's registered name");
        }
        finally { T6Profile.Sink = prior; }
    }
}
