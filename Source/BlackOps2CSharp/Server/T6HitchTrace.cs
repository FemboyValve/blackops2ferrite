using System.Diagnostics;
using System.Runtime;

namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail): with <c>T6_HITCH_TRACE=1</c>, a wrapped scope that runs longer than <c>T6_HITCH_TRACE_MS</c> (default 20)
/// logs what the runtime did meanwhile on this thread: JIT time and methods compiled, GC pause time and collections per generation,
/// bytes allocated. It answers "was that spike a first-call compile, a GC pause or real work" without a debugger. Off, a scope is one
/// static bool read.
/// </summary>
internal static class T6HitchTrace
{
    // T6_ALLOC_SCOPES=1 (with T6_ALLOC_RECORD): sums the bytes each wrapped scope allocated on its thread (inclusive, exact) into the allocation table.
    internal static readonly bool AllocScopes = Environment.GetEnvironmentVariable("T6_ALLOC_SCOPES") == "1";
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Bytes, long Calls)> ScopeBytes = new(StringComparer.Ordinal);
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> CurrentByThread = new();
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> ExclusiveBytes = new(StringComparer.Ordinal);
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern uint GetCurrentThreadId();
    internal static string CurrentScopeOf(uint osThreadId) => CurrentByThread.TryGetValue(osThreadId, out var s) && s is not null ? s : "(none)";
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("T6_HITCH_TRACE") == "1" || AllocScopes;
    static readonly bool HitchLog = Environment.GetEnvironmentVariable("T6_HITCH_TRACE") == "1";
    static readonly double thresholdMs = double.TryParse(Environment.GetEnvironmentVariable("T6_HITCH_TRACE_MS"), out double ms) ? ms : 20.0;

    internal readonly struct Scope : IDisposable
    {
        readonly string? name;
        readonly string? previousScope;
        readonly int index;
        readonly long startTicks;
        readonly TimeSpan jit;
        readonly long jitMethods, allocated;
        readonly TimeSpan gcPause;
        readonly int gc0, gc1, gc2;

        internal Scope(string name, int index)
        {
            this.name = name; this.index = index;
            if (AllocScopes) { uint tid = GetCurrentThreadId(); CurrentByThread.TryGetValue(tid, out previousScope); CurrentByThread[tid] = name; }
            startTicks = Stopwatch.GetTimestamp();
            jit = JitInfo.GetCompilationTime(currentThread: true);
            jitMethods = JitInfo.GetCompiledMethodCount(currentThread: true);
            gcPause = System.GC.GetTotalPauseDuration();
            gc0 = System.GC.CollectionCount(0); gc1 = System.GC.CollectionCount(1); gc2 = System.GC.CollectionCount(2);
            allocated = System.GC.GetAllocatedBytesForCurrentThread();
        }

        public void Dispose()
        {
            if (name is null) return;
            if (AllocScopes) CurrentByThread[GetCurrentThreadId()] = previousScope!;
            if (AllocScopes) { long delta = System.GC.GetAllocatedBytesForCurrentThread() - allocated; ScopeBytes.AddOrUpdate(name, (delta, 1), (_, old) => (old.Bytes + delta, old.Calls + 1)); }
            if (!HitchLog) return;
            double elapsed = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            if (elapsed < thresholdMs) return;
            Console.Error.WriteLine($"[hitch] {name}{(index >= 0 ? "#" + index : "")}: {elapsed:F1} ms; jit {(JitInfo.GetCompilationTime(currentThread: true) - jit).TotalMilliseconds:F1} ms in " +
                $"{JitInfo.GetCompiledMethodCount(currentThread: true) - jitMethods} method(s); gc pause {(System.GC.GetTotalPauseDuration() - gcPause).TotalMilliseconds:F1} ms " +
                $"(gen0 +{System.GC.CollectionCount(0) - gc0}, gen1 +{System.GC.CollectionCount(1) - gc1}, gen2 +{System.GC.CollectionCount(2) - gc2}); " +
                $"allocated {(System.GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024} KiB");
        }
    }

    internal static Scope Begin(string name, int index = -1) => Enabled ? new Scope(name, index) : default;

    /// <summary>With <c>T6_ALLOC_SCOPES=1</c> every <see cref="T6Profile"/> scope also feeds the allocation table (replaces the engine tick profile for that run).</summary>
    internal sealed class AllocSink : T6Profile.ISink
    {
        [ThreadStatic] static Stack<(string? Previous, long Bytes, long Children)>? stack;
        public long Begin() => Begin("(unnamed)");
        public long Begin(string name)
        {
            uint tid = GetCurrentThreadId();
            CurrentByThread.TryGetValue(tid, out var previous);
            (stack ??= new()).Push((previous, System.GC.GetAllocatedBytesForCurrentThread(), 0));
            CurrentByThread[tid] = name;
            return 0;
        }
        public void End(string name, long token)
        {
            if (stack is not { Count: > 0 }) return;
            var (previous, start, children) = stack.Pop();
            CurrentByThread[GetCurrentThreadId()] = previous!;
            long delta = System.GC.GetAllocatedBytesForCurrentThread() - start;
            ScopeBytes.AddOrUpdate(name, (delta, 1), (_, old) => (old.Bytes + delta, old.Calls + 1));
            ExclusiveBytes.AddOrUpdate(name, delta - children, (_, old) => old + delta - children);
            if (stack.Count > 0) { var parent = stack.Pop(); stack.Push((parent.Previous, parent.Bytes, parent.Children + delta)); }
        }
    }
}
