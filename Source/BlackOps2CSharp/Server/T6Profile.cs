namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail): named scopes of the game tick. Under the engine they are Ferrite.Managed.Profiler scopes
/// (`--tick-profile-path`, docs/csharp_scripting.md "Profiling a tick"), inert unless the engine records the tick. A
/// headless host (the test programs run no engine) may install <see cref="Sink"/> to receive the same scopes.
/// Usage: <c>using (T6Profile.Scope(T6ProfileScopes.SvUpdateBots)) SV_UpdateBots();</c> (a literal name still works on cold paths)
/// </summary>
internal static class T6Profile
{
    /// <summary>The receiver of scopes and counters outside the engine: Begin returns a token End gets back. Scopes close in LIFO order.</summary>
    internal interface ISink
    {
        long Begin();
        /// <summary>Begin with the scope's name (a sink that attributes work to the enclosing scope overrides it).</summary>
        long Begin(string name) => Begin();
        void End(string name, long token);
        /// <summary>Records a counter increment (optional; default ignores it).</summary>
        void Counter(string name, long value) { }
    }

    internal static ISink? Sink;

    /// <summary>By interned id (<see cref="T6ProfileScopes"/>): the form for per-frame call sites. A flag check outside the engine's profile.</summary>
    internal static ScopeHandle Scope(Ferrite.Managed.ProfilerScopeId id) =>
        Sink is { } sink ? new(default, sink, Ferrite.Managed.Profiler.NameOf(id), sink.Begin(Ferrite.Managed.Profiler.NameOf(id))) : new(Ferrite.Managed.Profiler.Scope(id), null, null, 0);

    /// <summary>By name: interns on first use through the engine's identity cache. Fine for cold paths and new scopes under development.</summary>
    internal static ScopeHandle Scope(string name) =>
        Sink is { } sink ? new(default, sink, name, sink.Begin(name)) : new(Ferrite.Managed.Profiler.Scope(name), null, null, 0);

    /// <summary>Registers a counter name once for <see cref="Counter(Ferrite.Managed.ProfilerScopeId, long)"/>.</summary>
    internal static Ferrite.Managed.ProfilerScopeId InternCounter(string name) =>
        Ferrite.Managed.Profiler.InternCounter(name);

    /// <summary>By interned id (<see cref="InternCounter"/>): records a counter increment. Inert outside a profiled callback when no sink is installed.</summary>
    internal static void Counter(Ferrite.Managed.ProfilerScopeId id, long value)
    {
        if (value <= 0) return;
        if (Sink is { } sink)
        {
            string name = Ferrite.Managed.Profiler.NameOf(id);
            if (name.StartsWith("counter:", StringComparison.Ordinal)) name = name["counter:".Length..];
            sink.Counter(name, value);
        }
        else Ferrite.Managed.Profiler.Counter(id, value);
    }

    /// <summary>By name: records a counter increment. Prefer the id overload on per-frame paths.</summary>
    internal static void Counter(string name, long value)
    {
        if (value <= 0) return;
        if (Sink is { } sink) sink.Counter(name, value);
        else Ferrite.Managed.Profiler.Counter(name, value);
    }

    internal readonly struct ScopeHandle(Ferrite.Managed.ProfilerScope engine, ISink? sink, string? name, long token) : IDisposable
    {
        public void Dispose()
        {
            if (sink is not null) sink.End(name!, token);
            else engine.Dispose();
        }
    }
}
