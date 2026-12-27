using System.Diagnostics;
using System.Globalization;

namespace T6.Content;

// Source-owned measurements; no payload retention, background pool or publication side effects.
internal sealed class T6ContentLoadingProfile
{
    [ThreadStatic] static T6ContentLoadingProfile? current;
    internal static T6ContentLoadingProfile? Current => current;
    long retainedBytes, peakRetainedBytes;
    readonly Dictionary<string, (long Ticks, long Count, long Bytes)> phases = new(StringComparer.Ordinal);
    public IDisposable Bind() { var previous = current; current = this; return new Binding(previous); }
    sealed class Binding(T6ContentLoadingProfile? previous) : IDisposable
    { public void Dispose() => current = previous; }
    public static Measurement Measure(string phase, long bytes = 0) => new(current, phase, bytes);
    public static IDisposable Retain(long bytes) => new Retention(current, bytes);
    sealed class Retention : IDisposable
    {
        T6ContentLoadingProfile? owner;
        readonly long bytes;
        public Retention(T6ContentLoadingProfile? owner, long bytes)
        {
            this.owner = owner; this.bytes = bytes;
            if (owner is null) return;
            lock (owner.phases)
            { owner.retainedBytes += bytes; owner.peakRetainedBytes = Math.Max(owner.peakRetainedBytes, owner.retainedBytes); }
        }
        public void Dispose()
        {
            var released = Interlocked.Exchange(ref owner, null);
            if (released is not null) lock (released.phases) released.retainedBytes -= bytes;
        }
    }
    internal readonly struct Measurement : IDisposable
    {
        readonly T6ContentLoadingProfile? owner;
        readonly string phase;
        readonly long bytes, started;
        internal Measurement(T6ContentLoadingProfile? owner, string phase, long bytes)
        { this.owner = owner; this.phase = phase; this.bytes = bytes; started = owner is null ? 0 : Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            if (owner is null) return;
            lock (owner.phases)
            {
                owner.phases.TryGetValue(phase, out var prior);
                owner.phases[phase] = (prior.Ticks + Stopwatch.GetTimestamp() - started, prior.Count + 1, prior.Bytes + bytes);
            }
        }
    }
    public string Report()
    {
        lock (phases) return $"source_buffers={{retained:{retainedBytes},peak:{peakRetainedBytes}}} " + string.Join(" ", phases.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
            $"{p.Key}={{ms:{(p.Value.Ticks * 1000.0 / Stopwatch.Frequency).ToString("F2", CultureInfo.InvariantCulture)},calls:{p.Value.Count},bytes:{p.Value.Bytes}}}"));
    }
    public void Clear() { lock (phases) { phases.Clear(); peakRetainedBytes = retainedBytes; } }
}
