using System.Numerics;
using Ferrite.Managed;
using T6.Content.Ui;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// P7b/P7c: the FX runtime's per-frame work was made memoised/counted instead of rescanned. These suites pin that the fast paths
// are observationally identical to the scans they replaced.
internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-owned-references")]
    static void CheckAuthoredFxOwnedReferences(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mp7_mp", "mk48_mp", "hamr_mp" })
        {
            var def = game.WeaponDefs.Def(game.G_GetWeaponForFullName(name));
            roots.Add(def.viewFlashEffect); roots.Add(def.worldFlashEffect); roots.Add(def.projTrailEffect);
        }
        roots.RemoveAll(header => header == 0);
        var graph = T6FxGraph.Capture(game.Database.Memory, roots.ToArray());
        uint frag = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;

        // AffectsGameplay memo == the unmemoised reachability of an FX_ELEM_BLOCK_SIGHT element.
        bool Reaches(uint header, HashSet<uint> path)
        {
            if (!path.Add(header)) return false;
            foreach (var element in graph[header].Elements)
            {
                if ((element.Flags & 0x2000) != 0) return true;
                foreach (uint child in new[] { element.OnDeath, element.OnImpact, element.Emitted })
                    if (child != 0 && Reaches(child, path)) return true;
                if (element.Type == 12)
                    foreach (uint child in element.AssetVisuals)
                        if (child != 0 && Reaches(child, path)) return true;
            }
            return false;
        }
        bool memoMatches = true;
        foreach (uint header in graph.Effects.Keys)
            memoMatches &= graph.AffectsGameplay(header) == Reaches(header, []) && graph.AffectsGameplay(header) == Reaches(header, []);
        rig.Check(memoMatches, "memoised AffectsGameplay equals the recursive scan for every captured definition");

        // Owned-reference counters == the live-effect/pending scan, through play, release, update, kill, rewind.
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        int root = runtime.Play(frag, 0, Frame.Identity);
        int child = runtime.Play(frag, 0, Frame.Identity, owner: root);
        int grandchild = runtime.Play(frag, 0, Frame.Identity, owner: root);
        rig.Check(runtime.OwnedReferencesMatchScan(), "owned references after owned plays match the scan");
        runtime.ReleaseCallerReference(root); runtime.Stop(root);
        runtime.ReleaseCallerReference(child); runtime.ReleaseCallerReference(grandchild); runtime.Stop(child); runtime.Stop(grandchild);
        runtime.Update(10);
        rig.Check(runtime.OwnedReferencesMatchScan(), "owned references after update match the scan");
        runtime.Update(20_000);
        rig.Check(runtime.OwnedReferencesMatchScan() && !runtime.HasActiveEffects && !runtime.Contains(root) &&
            runtime.OwnerOf(root) is null, "stopped released owner tree retires with its last child and leaves no counter behind");

        int again = runtime.Play(frag, 20_000, Frame.Identity);
        int kept = runtime.Play(frag, 20_000, Frame.Identity, owner: again);
        runtime.ReleaseCallerReference(again); runtime.ReleaseCallerReference(kept); runtime.Stop(again);
        runtime.Update(20_010);
        rig.Check(runtime.Contains(again) && runtime.OwnerOf(kept) == again && runtime.OwnedReferencesMatchScan(),
            "an owner with a live child keeps its reference");
        runtime.Kill(again);
        rig.Check(!runtime.Contains(again) && !runtime.Contains(kept) && runtime.OwnedReferencesMatchScan(),
            "Kill retires the owner and its children and clears their counters");
        int rewound = runtime.Play(frag, 20_010, Frame.Identity);
        int rewoundChild = runtime.Play(frag, 20_010, Frame.Identity, owner: rewound);
        runtime.Update(20_100);
        runtime.RewindTo(20_050);
        rig.Check(runtime.OwnedReferencesMatchScan(), "owned references after rewind match the scan");
        runtime.Clear();
        rig.Check(runtime.OwnedReferencesMatchScan() && !runtime.HasActiveEffects, "Clear resets the counters");
        _ = rewoundChild;
    }

    [HudSuite("authored-fx-constants-memo")]
    static void CheckAuthoredFxConstantsMemo(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp" })
        {
            var def = game.WeaponDefs.Def(game.G_GetWeaponForFullName(name));
            roots.Add(def.viewFlashEffect); roots.Add(def.worldFlashEffect); roots.Add(def.projTrailEffect);
        }
        var assets = new T6UiAssets(game.Database);
        var materials = T6FxMaterials.Capture(assets, T6FxGraph.Capture(game.Database.Memory, roots.ToArray()));
        var globals = new Dictionary<int, Vector4>();
        foreach (int code in new[] { 123, 49, 47, 48, 51, 52, 50, 40 }) globals.Add(code, new(code, code + 1, code + 2, code + 3));
        var matrix = Matrix4x4.CreateTranslation(11, 22, 33);
        var frame = new T6FxViewConstants(matrix, globals);
        int passes = 0;
        foreach (var material in materials.Captured.Values)
        foreach (var pass in material.Passes)
        {
            ++passes;
            var first = frame.Capture(pass); var second = frame.Capture(pass);
            var fresh = new T6FxViewConstants(matrix, globals).Capture(pass);
            rig.Check(ReferenceEquals(first.Layout, second.Layout) && ReferenceEquals(first.Data, second.Data),
                "a pass's constants are captured once per frame and shared by its draws");
            rig.Check(first.Layout.SequenceEqual(fresh.Layout) && first.Data.Length == fresh.Data.Length &&
                first.Data.Zip(fresh.Data).All(p => p.First.Bytes.Span.SequenceEqual(p.Second.Bytes.Span) &&
                    p.First.ViewProjectionOffset == p.Second.ViewProjectionOffset &&
                    p.First.RenderTargetSizeOffset == p.Second.RenderTargetSizeOffset),
                "memoised and freshly built FX constants are byte-identical");
            var cached = T6FxViewConstants.Reflect(pass.Vertex);
            var raw = T6FxViewConstants.Reflect(pass.Vertex.Bytecode);
            rig.Check(ReferenceEquals(cached, T6FxViewConstants.Reflect(pass.Vertex)) && cached.Count == raw.Count &&
                cached.Zip(raw).All(p => p.First.Register == p.Second.Register && p.First.Used.SequenceEqual(p.Second.Used)),
                "per-program DXBC reflection is computed once and equals the uncached reflection");
        }
        rig.Check(passes > 0, "FX constants memo exercised real captured passes");
        // A second frame instance never sees the first frame's constants.
        var other = new Dictionary<int, Vector4>(globals) { [123] = new(5, 6, 7, 8) };
        var next = new T6FxViewConstants(matrix, other);
        var anyPass = materials.Captured.Values.First(m => m.Passes.Count != 0).Passes[0];
        var before = frame.Capture(anyPass); var after = next.Capture(anyPass);
        rig.Check(!ReferenceEquals(before.Data, after.Data), "constants memo is per frame instance");
    }

    // DIAGNOSTIC micro-benchmark (not a parity check): steady-state cost of T6FxRuntime.Update + T6FxMotion.Retain under a
    // continuous load of weapon FX, the shape of the Town survival fight. Prints microseconds and managed bytes per frame.
    [HudSuite("authored-fx-update-bench")]
    static void BenchAuthoredFxUpdate(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp", "an94_mp", "fiveseven_mp", "saiga12_mp", "dsr50_mp" })
        {
            uint weapon;
            try { weapon = game.G_GetWeaponForFullName(name); } catch { continue; }
            var def = game.WeaponDefs.Def(weapon);
            foreach (uint fx in new[] { def.viewFlashEffect, def.worldFlashEffect, def.projTrailEffect, def.projExplosionEffect,
                def.viewShellEjectEffect, def.worldShellEjectEffect, def.projIgnitionEffect, def.projDudEffect })
                if (fx != 0) roots.Add(fx);
        }
        var graph = T6FxGraph.Capture(game.Database.Memory, roots.ToArray());
        // The simulation is deterministic, so frame k does the same work in every pass; the per-frame minimum over the passes removes
        // scheduler/frequency noise of a shared machine (and the JIT warm-up of the first pass) from the reported figure.
        const int Passes = 7, Frames = 1500, Warm = 500;
        var best = new double[Frames]; Array.Fill(best, double.MaxValue);
        long bytes = 0; int measured = 0, elements = 0, effects = 0, plays = 0;
        for (int pass = 0; pass < Passes; ++pass)
        {
            var motion = new T6FxMotion(graph) { TraceSource = query => query.End.Z >= 0 || query.Start.Z < 0 ? new(1f, Vector3.UnitZ, false, false) : new(query.Start.Z / (query.Start.Z - query.End.Z), Vector3.UnitZ, false, false) };
            int seed = 1;
            var runtime = new T6FxRuntime(graph, () => (seed = unchecked(seed * 1103515245 + 12345)) >>> 16 & 0x7fff, motion.Position);
            int now = 0; plays = 0;
            if (pass == Passes - 1) { bytes = 0; measured = 0; elements = 0; effects = 0; }
            for (int frame = 0; frame < Frames; ++frame)
            {
                now += 16;
                for (int burst = 0; burst < 6; ++burst)
                {
                    var origin = new Vector3(frame % 97, burst * 13, (frame >> 3) % 31);
                    int id = runtime.Play(roots[(frame * 7 + burst * 3) % roots.Count], now, new Frame(origin, Quaternion.Identity));
                    runtime.ReleaseCallerReference(id); runtime.Stop(id); ++plays;
                }
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                long start = T6ThreadCycles.Now();
                var publication = runtime.Update(now); motion.Retain(publication);
                long end = T6ThreadCycles.Now();
                long after = System.GC.GetAllocatedBytesForCurrentThread();
                best[frame] = Math.Min(best[frame], (end - start) / 1000.0);
                if (frame >= Warm && pass == Passes - 1)
                { bytes += after - before; ++measured; elements += publication.Elements.Count; effects += runtime.ActiveEffects; }
            }
        }
        double total = 0; for (int frame = Warm; frame < Frames; ++frame) total += best[frame];
        Console.WriteLine($"FXBENCH roots={roots.Count} plays={plays} frames={measured} update+retain(min over {Passes} passes)={total / measured:F1} kcycles/frame " +
            $"alloc={bytes / (double)measured:F0} B/frame elements={elements / (double)measured:F1} effects={effects / (double)measured:F1}");
        rig.Check(measured > 0, "FX update benchmark ran");
    }
}

/// <summary>DIAGNOSTIC: CPU cycles consumed by the calling thread (QueryThreadCycleTime). Unlike wall time it does not include the time
/// the thread was descheduled, so a micro-benchmark on a shared machine is repeatable.</summary>
internal static class T6ThreadCycles
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    internal static long Now() { QueryThreadCycleTime(GetCurrentThread(), out ulong cycles); return (long)cycles; }
}
