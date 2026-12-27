namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail), headless: the pass count of the received cgame model scene. The headless flow harness has no
/// <see cref="T6ReceivedCgameModelScene"/> (it needs the engine World), so this probe applies the scene's own validity ask
/// (the scalar key and the entity revision, T6ClientScriptWorld.CGameModelValidity.cs) at the places the live scene is asked
/// (DObj existence / models of an owned entity, an owned entity's cgame pose, the host's CalcCamera) and runs the pass the
/// same way (CaptureOwnedReceivedModels, publishing the completed poses). It counts asks and passes per call site, names the
/// inputs that forced each pass, and flags a pass that invalidated itself (an input moved while it ran).
/// `T6_FLOW_ASKS=1` with the flow harness; the table is printed at the end of the run. `T6_FLOW_ASKS=2` also does what
/// T6_RECEIVEDSCENE_VERIFY=1 does in the live scene: every ask the validity answers "current" re-runs the capture and fails
/// ("validity key missed a mutation: entity N") when it describes anything differently from the cached pass.
/// </summary>
internal sealed class T6ReceivedSceneAskProbe
{
    internal static T6ReceivedSceneAskProbe? Current;
    internal static bool Enabled => Environment.GetEnvironmentVariable("T6_FLOW_ASKS") is "1" or "2";
    static bool Verify => Environment.GetEnvironmentVariable("T6_FLOW_ASKS") == "2";

    readonly T6ClientScriptWorld world;
    T6ClientScriptWorld.CGameModelKey passKey;
    ulong passRevision;
    bool valid, running;
    int framePasses;
    readonly Dictionary<string, (int Asks, int Passes)> sites = [];
    readonly Dictionary<string, int> reasons = [];
    readonly Dictionary<string, int> selfInvalidated = [];
    readonly SortedDictionary<int, int> passesPerFrame = [];
    int frames;

    Dictionary<int, T6ClientModelScene.Description> lastPass = [], thisPass = [];
    readonly Dictionary<string, int> writers = [];

    // The live verify re-runs the pass on every ask; a stride keeps a flow's run time bounded (T6_FLOW_ASKS_STRIDE, default 17).
    static readonly int VerifyStride = int.TryParse(Environment.GetEnvironmentVariable("T6_FLOW_ASKS_STRIDE"), out int stride) && stride > 0 ? stride : 17;
    int verifyAsks;

    void VerifyCurrent()
    {
        running = true;
        try
        {
            thisPass.Clear();
            world.CaptureOwnedReceivedModels(description => thisPass[description.Entity] = T6ReceivedCgameModelScene.CopyOf(description), _ => default);
        }
        finally { running = false; }
        foreach (var (entity, description) in thisPass)
            if (!lastPass.TryGetValue(entity, out var cached) || !T6ReceivedCgameModelScene.SameDescription(cached, description))
                throw new InvalidOperationException($"received scene validity key missed a mutation: entity {entity}");
        foreach (int entity in lastPass.Keys)
            if (!thisPass.ContainsKey(entity))
                throw new InvalidOperationException($"received scene validity key missed a mutation: entity {entity}");
    }
    internal T6ReceivedSceneAskProbe(T6ClientScriptWorld world)
    {
        this.world = world; Current = this;
        world.MutationObserver = () =>
        {
            if (!valid || running) return;
            var trace = new System.Diagnostics.StackTrace(2, false);
            var names = new List<string>();
            for (int i = 0; i < trace.FrameCount && names.Count < 3; ++i)
                if (trace.GetFrame(i)?.GetMethod() is { } method) names.Add($"{method.DeclaringType?.Name}.{method.Name}");
            string label = $"{string.Join(" < ", names)} in {Phase}";
            writers[label] = writers.GetValueOrDefault(label) + 1;
        };
    }

    static string Phase => T6Profile.Sink is T6ProfileAllocSink sink ? sink.Phase : "?";

    internal void Ask(string site)
    {
        if (running) return;
        var key = world.CGameModelKeyNow();
        ulong revision = world.CGameEntityRevisionNow;
        string label = $"{site} in {Phase}";
        sites.TryGetValue(label, out var row);
        row.Asks++;
        if (valid && key.Equals(passKey) && revision == passRevision)
        {
            sites[label] = row;
            if (Verify && ++verifyAsks % VerifyStride == 0) VerifyCurrent();
            return;
        }
        row.Passes++;
        ++framePasses;
        sites[label] = row;
        string why = !valid ? "first" : key.Equals(passKey) ? "entityRevision" : passKey.Diff(key);
        string reason = $"{why} @ {label}";
        reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
        valid = false;
        running = true;
        try
        {
            thisPass.Clear();
            world.CaptureOwnedReceivedModels(description =>
            {
                if (world.EvaluateUnlinkedReceivedPose(description.Entity, description.Generation) is { } direct &&
                    !(T6Bits.Equal(direct.Origin, description.Origin) && T6Bits.Equal(direct.Angles, description.Angles)))
                    throw new InvalidOperationException($"unlinked pose shortcut differs from the pass: entity {description.Entity}");
                if (Verify) thisPass[description.Entity] = T6ReceivedCgameModelScene.CopyOf(description);
                world.CompletedEntityPoses.Publish(description.Entity, description.Generation, description.Type,
                    description.Origin, description.Angles, world.ClientTime);
            }, _ => default);
        }
        finally { running = false; }
        if (Verify) (lastPass, thisPass) = (thisPass, lastPass);
        var after = world.CGameModelKeyNow();
        if (!after.Equals(key) || world.CGameEntityRevisionNow != revision)
        {
            string self = (after.Equals(key) ? "entityRevision" : key.Diff(after)) + " @ " + label;
            selfInvalidated[self] = selfInvalidated.GetValueOrDefault(self) + 1;
        }
        passKey = key; passRevision = revision; valid = true;
    }

    /// <summary>One rendered frame (the host's CalcCamera ask has been made).</summary>
    internal void EndFrame()
    {
        ++frames;
        if (frames == 700) askCost = AskCost();
        passesPerFrame[framePasses] = passesPerFrame.GetValueOrDefault(framePasses) + 1;
        framePasses = 0;
    }

    /// <summary>The cost of a current ask (the scalar key and the entity revision compare), in nanoseconds.</summary>
    string? askCost;
    string AskCost()
    {
        const int Iterations = 400000;
        int hits = 0;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < Iterations; ++i)
        {
            var key = world.CGameModelKeyNow();
            if (key.Equals(passKey) && world.CGameEntityRevisionNow == passRevision) ++hits;
        }
        double ns = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1e9 / System.Diagnostics.Stopwatch.Frequency / Iterations;
        return $"ask probe: a current ask (key + revision compare) costs {ns:F0} ns ({hits} hits of {Iterations})";
    }

    internal IEnumerable<string> Report()
    {
        if (askCost is not null) yield return askCost;
        int asks = sites.Values.Sum(row => row.Asks), passes = sites.Values.Sum(row => row.Passes);
        yield return $"ask probe: {frames} frames, {asks} asks, {passes} passes ({(frames == 0 ? 0 : (double)passes / frames):F2} per frame)";
        yield return "ask probe: passes per frame histogram: " + string.Join(", ", passesPerFrame.Select(pair => $"{pair.Key}:{pair.Value}"));
        foreach (var (label, row) in sites.OrderByDescending(pair => pair.Value.Passes).ThenByDescending(pair => pair.Value.Asks))
            yield return $"ask probe: site {label}: asks {row.Asks}, passes {row.Passes}";
        foreach (var (why, count) in reasons.OrderByDescending(pair => pair.Value))
            yield return $"ask probe: pass reason {why}: {count}";
        foreach (var (writer, count) in writers.OrderByDescending(pair => pair.Value).Take(40))
            yield return $"ask probe: write after a pass {writer}: {count}";
        foreach (var (why, count) in selfInvalidated.OrderByDescending(pair => pair.Value))
            yield return $"ask probe: SELF-INVALIDATED pass (an input moved while it ran) {why}: {count}";
    }
}
