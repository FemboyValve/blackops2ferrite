using System.Diagnostics;

namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail): the headless receiver of the game tick's named scopes (T6Profile.Sink). Per scope name it
/// accumulates the calls, the inclusive time and the inclusive managed allocation of the calling thread
/// (GC.GetAllocatedBytesForCurrentThread), which the engine's tick profile does not break down. `server ... --scope-profile`
/// installs it and prints the table at the end of the run.
/// </summary>
internal sealed class T6ProfileAllocSink : T6Profile.ISink
{
    sealed class Row
    {
        public long Calls, Ticks, Bytes, MaxTicks, MaxBytes;
    }

    readonly Dictionary<string, Row> rows = [];
    readonly Stack<(long Time, long Bytes)> open = new();

    readonly List<string> names = [];
    /// <summary>The enclosing scopes, outermost first, joined by '/': what the work being done now is attributed to.</summary>
    public string Phase => string.Join('/', names);

    public long Begin(string name)
    {
        names.Add(name);
        return Begin();
    }

    public long Begin()
    {
        open.Push((Stopwatch.GetTimestamp(), System.GC.GetAllocatedBytesForCurrentThread()));
        return open.Count;
    }

    public void End(string name, long token)
    {
        if (token != open.Count)
            throw new InvalidOperationException($"T6Profile scope '{name}' closed out of order");
        if (names.Count != 0) names.RemoveAt(names.Count - 1);
        var (time, bytes) = open.Pop();
        long ticks = Stopwatch.GetTimestamp() - time, allocated = System.GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (!rows.TryGetValue(name, out Row? row))
            rows[name] = row = new Row();
        ++row.Calls;
        row.Ticks += ticks;
        row.Bytes += allocated;
        row.MaxTicks = Math.Max(row.MaxTicks, ticks);
        row.MaxBytes = Math.Max(row.MaxBytes, allocated);
    }

    /// <summary>One line per scope, by allocated bytes: calls, total / average / longest time, total / average / largest allocation.</summary>
    public IEnumerable<string> Report()
    {
        double ms = 1000.0 / Stopwatch.Frequency;
        yield return "scope profile (inclusive): scope, calls, total ms, avg us, max ms, total MiB, avg KiB, max KiB";
        foreach (var (name, row) in rows.OrderByDescending(pair => pair.Value.Bytes))
            yield return FormattableString.Invariant(
                $"scope profile: {name,-28} {row.Calls,8} {row.Ticks * ms,10:F1} {row.Ticks * ms * 1000.0 / row.Calls,9:F1} {row.MaxTicks * ms,8:F1} {row.Bytes / 1048576.0,9:F1} {row.Bytes / 1024.0 / row.Calls,9:F1} {row.MaxBytes / 1024.0,9:F1}");
    }
}
