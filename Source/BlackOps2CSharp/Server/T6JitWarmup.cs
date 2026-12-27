using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace T6.Game;

/// <summary>
/// Compiles the methods the first seconds of a match run before the match starts. A method is JIT-compiled the first time it is
/// called, on the thread that calls it: the first server frame with bots compiled ~500 methods inside one game tick (a 300 .. 740 ms
/// frame, <c>jit</c> in the <c>T6_HITCH_TRACE</c> log was 97 % of it), the first bot think ~100 ms, the first client script
/// pass a similar amount. The port has no ReadyToRun image (it needs the crossgen pack, which a build here does not carry), so the
/// compile moves to a background thread that starts with the game instance: the list <see cref="T6JitWarmList"/> names the methods
/// (recorded from real matches with <c>T6_JIT_RECORD</c>) and <see cref="RuntimeHelpers.PrepareMethod(RuntimeMethodHandle)"/> compiles
/// each one. A name that no longer exists is skipped, so a stale list is harmless; a method missing from the list only costs its
/// own first-call compile. <c>T6_JIT_WARMUP=0</c> turns the warm-up off (for before/after captures).
/// </summary>
internal static class T6JitWarmup
{
    static int started;
    internal static volatile int Prepared, Skipped;
    internal static volatile bool Done;
    static double elapsedMs;

    internal static void Start()
    {
        // Packaged games are NativeAOT: nothing to compile, and a reflection walk over the list would only touch trimmed members.
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled) return;
        if (Environment.GetEnvironmentVariable("T6_JIT_WARMUP") == "0") return;
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        new Thread(Run) { IsBackground = true, Name = "T6JitWarmup", Priority = ThreadPriority.BelowNormal }.Start();
    }

    static void Run()
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            Assembly[] assemblies = [typeof(T6JitWarmup).Assembly, typeof(T6.Content.Loader.XAssetDatabase).Assembly];
            Type? type = null;
            string? typeName = null;
            MethodBase[] members = [];
            foreach (ReadOnlySpan<char> line in T6JitWarmList.Text.AsSpan().EnumerateLines())
            {
                int split = line.LastIndexOf("::");
                if (split <= 0) continue;
                string owner = line[..split].ToString().Replace('/', '+');
                string name = line[(split + 2)..].ToString();
                if (!string.Equals(owner, typeName, StringComparison.Ordinal))
                {
                    typeName = owner;
                    type = null;
                    foreach (Assembly assembly in assemblies)
                        if ((type = assembly.GetType(owner, throwOnError: false)) != null) break;
                    members = type is null || type.IsGenericTypeDefinition ? [] : [.. type.GetConstructors(All), .. type.GetMethods(All)];
                }
                bool any = false;
                foreach (MethodBase member in members)
                {
                    if (member.Name != name || member.IsAbstract || member.ContainsGenericParameters) continue;
                    try { RuntimeHelpers.PrepareMethod(member.MethodHandle); ++Prepared; any = true; }
                    catch (Exception) { ++Skipped; }
                }
                if (!any) ++Skipped;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[jit-warmup] stopped: {error.GetType().Name}: {error.Message}");
        }
        elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Done = true;
        Console.Error.WriteLine($"[jit-warmup] compiled {Prepared} method(s) in {elapsedMs:F0} ms on a background thread ({Skipped} list entries without a method)");
    }

    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
}

/// <summary>
/// DIAGNOSTIC (not retail): <c>T6_ALLOC_RECORD=&lt;file&gt;</c> sums the runtime's allocation-tick samples by type (one sample per ~100 KB) and
/// rewrites the table, largest first, every few seconds: which types the process allocates, and how many MB of each.
/// </summary>
internal sealed class T6AllocRecorder : EventListener
{
    readonly string path;
    readonly ConcurrentDictionary<string, long> bytes = new(StringComparer.Ordinal);
    readonly Timer flush;
    static T6AllocRecorder? instance;
    readonly DateTime started = DateTime.UtcNow;
    readonly ConcurrentDictionary<string, long> byScope = new(StringComparer.Ordinal);

    internal static void StartIfRequested()
    {
        string? file = Environment.GetEnvironmentVariable("T6_ALLOC_RECORD");
        if (!string.IsNullOrEmpty(file) && instance is null) instance = new T6AllocRecorder(file);
        if (T6HitchTrace.AllocScopes && T6Profile.Sink is null) T6Profile.Sink = new T6HitchTrace.AllocSink();
    }

    T6AllocRecorder(string path)
    {
        this.path = path;
        flush = new Timer(_ => Write(), null, 3000, 3000);
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);         // GCKeyword: GCAllocationTick
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.Payload is null || e.PayloadNames is null) return;
        string? type = null;
        long amount = 0;
        for (int i = 0; i < e.PayloadNames.Count; ++i)
        {
            if (e.PayloadNames[i] == "TypeName") type = e.Payload[i] as string;
            else if (e.PayloadNames[i] is "AllocationAmount64" && e.Payload[i] is long big) amount = big;
            else if (e.PayloadNames[i] is "AllocationAmount" && amount == 0 && e.Payload[i] is uint small) amount = small;
        }
        if (type is not null) bytes.AddOrUpdate(type, amount, (_, old) => old + amount);
        if (type is not null && T6HitchTrace.AllocScopes) byScope.AddOrUpdate((T6HitchTrace.ScopeBytes.ContainsKey("camera.fx") ? "play " : "load ") + "t=" + e.OSThreadId + " " + T6HitchTrace.CurrentScopeOf((uint)e.OSThreadId) + " | " + type, amount, (_, old) => old + amount);
    }

    void Write()
    {
        try
        {
            double seconds = (DateTime.UtcNow - started).TotalSeconds;
            var scopes = T6HitchTrace.ScopeBytes.ToArray().OrderByDescending(pair => pair.Value.Bytes).Select(pair => $"scope {pair.Value.Bytes / 1048576.0,10:F1} MB  {pair.Value.Calls} calls  {pair.Value.Bytes / Math.Max(1, pair.Value.Calls)} B/call  {pair.Key}");
            var exclusive = T6HitchTrace.ExclusiveBytes.ToArray().OrderByDescending(pair => pair.Value).Take(40).Select(pair => $"exclusive {pair.Value / 1048576.0,10:F1} MB  {pair.Key}");
            var lines = new[] { $"# {seconds:F0} s: gc gen0 {System.GC.CollectionCount(0)} gen1 {System.GC.CollectionCount(1)} gen2 {System.GC.CollectionCount(2)}; pause {System.GC.GetTotalPauseDuration().TotalMilliseconds:F0} ms; allocated {System.GC.GetTotalAllocatedBytes(false) / 1048576.0:F0} MB all threads" }
                .Concat(exclusive).Concat(scopes).Concat(byScope.ToArray().OrderByDescending(pair => pair.Value).Take(50).Select(pair => $"by-scope {pair.Value / 1048576.0,10:F1} MB  {pair.Key}")).Concat(bytes.ToArray().OrderByDescending(pair => pair.Value).Take(60).Select(pair => $"{pair.Value / 1048576.0,10:F1} MB  {pair.Key}"));
            File.WriteAllLines(path + ".tmp", lines, new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or ArgumentException) { }
    }
}

/// <summary>
/// DIAGNOSTIC (not retail): <c>T6_JIT_RECORD=&lt;file&gt;</c> writes every T6 method the runtime starts to compile, first-seen order, one
/// <c>Namespace.Type::Method</c> per line (rewritten every few seconds, so a killed run still leaves a file). Merge the output of
/// several matches into <c>T6JitWarmList.g.cs</c> (<c>Tools/jit_warm_list.py</c>).
/// </summary>
internal sealed class T6JitRecorder : EventListener
{
    readonly string path;
    readonly ConcurrentDictionary<string, int> seen = new(StringComparer.Ordinal);
    readonly Timer flush;
    int next;
    static T6JitRecorder? instance;

    internal static void StartIfRequested()
    {
        string? file = Environment.GetEnvironmentVariable("T6_JIT_RECORD");
        if (!string.IsNullOrEmpty(file) && instance is null) instance = new T6JitRecorder(file);
    }

    T6JitRecorder(string path)
    {
        this.path = path;
        flush = new Timer(_ => Write(), null, 3000, 3000);
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x10);        // JitKeyword
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is not ("MethodJittingStarted_V1" or "MethodJittingStarted") || e.Payload is null || e.PayloadNames is null) return;
        string? ns = null, name = null;
        for (int i = 0; i < e.PayloadNames.Count; ++i)
        {
            if (e.PayloadNames[i] == "MethodNamespace") ns = e.Payload[i] as string;
            else if (e.PayloadNames[i] == "MethodName") name = e.Payload[i] as string;
        }
        if (ns is null || name is null || !ns.StartsWith("T6.", StringComparison.Ordinal) || ns.Contains('[')) return;
        seen.TryAdd(ns + "::" + name, Interlocked.Increment(ref next));
    }

    void Write()
    {
        try
        {
            var lines = seen.OrderBy(pair => pair.Value).Select(pair => pair.Key);
            File.WriteAllLines(path + ".tmp", lines, new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (IOException) { }
    }
}
