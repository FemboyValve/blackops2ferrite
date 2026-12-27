using T6.Game;

// The live weapon context seams (docs: Docs/T6WeaponPort.md "live context"): the process-global bg_weaponVariantDefs the view reads
// (T6ViewWeaponDef.Source) is bound and released by its session's owner, the view driver owns that binding, and the local
// simulation takes its weapon state machine, definitions and live dvars as one unit. No game, UI or server is started: these
// are the ownership and lifetime rules, over the in-memory definitions of WeaponInputTests.
// Needs the whole game source (T6PmoveHostWeapons, T6WeaponPmoveWorld), so it runs in the full validation project next to
// WeaponInputPmTests, not in the explicit-subset MovementMathTests.
static class WeaponLiveContextTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception("WeaponLiveContext: " + label);
        }
        bool Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return true; }
            return false;
        }

        // ---- T6ViewWeaponDef.Bind: scoped, ownership-checked ----
        Check("nothing is bound at the start (a prior test leaked its binding)", T6ViewWeaponDef.Source is null);
        Check("unbound: a held weapon beyond defaultweapon_mp is a loud trap",
            Throws<NotSupportedException>(() => T6ViewWeaponDef.For(1)));
        Check("unbound: weapon 0 is the known default", T6ViewWeaponDef.For(0) == T6ViewWeaponDef.DefaultWeaponMp);

        var defsA = new WeaponInputTests.StubDefs();
        var defsB = new WeaponInputTests.StubDefs();
        IDisposable bindA = T6ViewWeaponDef.Bind(defsA);
        Check("bound: the source is the session's definitions", ReferenceEquals(T6ViewWeaponDef.Source, defsA));
        Check("bound: the view fields come from the real definitions",
            T6ViewWeaponDef.For(1).AimDownSight && T6ViewWeaponDef.For(5).InventoryType == T6InventoryType.WEAPINVENTORY_OFFHAND);
        Check("a second session's definitions cannot replace a live binding",
            Throws<InvalidOperationException>(() => T6ViewWeaponDef.Bind(defsB)) && ReferenceEquals(T6ViewWeaponDef.Source, defsA));
        IDisposable bindA2 = T6ViewWeaponDef.Bind(defsA);
        bindA.Dispose();
        Check("the same definitions bound twice stay bound until the last scope is released",
            ReferenceEquals(T6ViewWeaponDef.Source, defsA));
        bindA.Dispose();
        Check("disposing a scope twice releases it once", ReferenceEquals(T6ViewWeaponDef.Source, defsA));
        bindA2.Dispose();
        Check("the last release unbinds", T6ViewWeaponDef.Source is null);
        IDisposable bindB = T6ViewWeaponDef.Bind(defsB);
        bindA.Dispose();
        Check("a stale scope cannot unbind its successor", ReferenceEquals(T6ViewWeaponDef.Source, defsB));
        bindB.Dispose();
        Check("released", T6ViewWeaponDef.Source is null);

        // ---- the view driver owns the session binding ----
        using (var view = new T6CgViewDriver(_ => { }))
        {
            Check("a fresh view has no weapon definitions", !view.HasWeaponDefs && T6ViewWeaponDef.Source is null);
            view.BindWeaponDefs(defsA);
            Check("bound through the view", view.HasWeaponDefs && ReferenceEquals(T6ViewWeaponDef.Source, defsA));
            Check("the view binds once", Throws<InvalidOperationException>(() => view.BindWeaponDefs(defsA)));
            Check("a second view of another session is refused while this one lives", Throws<InvalidOperationException>(() =>
            {
                using var other = new T6CgViewDriver(_ => { });
                other.BindWeaponDefs(defsB);
            }));
            Check("the refused view did not disturb the live binding", ReferenceEquals(T6ViewWeaponDef.Source, defsA));
        }
        Check("disposing the view (OnStop) releases the registry", T6ViewWeaponDef.Source is null);
        var twice = new T6CgViewDriver(_ => { });
        twice.BindWeaponDefs(defsA);
        twice.Dispose();
        twice.Dispose();
        Check("a disposed view's second Dispose is harmless", !twice.HasWeaponDefs && T6ViewWeaponDef.Source is null);

        // ---- the local simulation: movement-only until its weapons are attached as one unit ----
        var sim = new T6LocalPlayerSim(new T6WeaponPmoveWorld(new T6StaticPmoveWorld(null!), defsA));
        Check("a fresh simulation is movement-only",
            !sim.HasWeapons && sim.WeaponDefs is null && sim.WeaponDvars is null && sim.Host.Weapons is null);
        var live = new T6LiveWeaponDvars((_, _) => null);
        sim.AttachWeapons(defsA, live);
        Check("attached: the state machine, definitions and live dvars are one unit",
            sim.HasWeapons && sim.Host.Weapons is not null && ReferenceEquals(sim.WeaponDefs, defsA) &&
            ReferenceEquals(sim.WeaponDvars, live));
        Check("attaching twice is an error", Throws<InvalidOperationException>(() => sim.AttachWeapons(defsA, live)));
        Check("null definitions are refused", Throws<ArgumentNullException>(() =>
            new T6LocalPlayerSim(new T6WeaponPmoveWorld(new T6StaticPmoveWorld(null!), defsA)).AttachWeapons(null!, live)));

        Console.WriteLine($"WeaponLiveContext: {checks} checks passed");
    }
}
