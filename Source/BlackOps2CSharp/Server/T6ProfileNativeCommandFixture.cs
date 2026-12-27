using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ferrite.Managed;

namespace T6.Game;

// NOT RETAIL: opt-in rendered benchmark control. Queues normal native console
// commands from the owning callback. The native owner validates enrollment
// and queues value identity; managed queued logs are not application receipts.
internal static class T6ProfileNativeCommandFixture
{
    internal readonly record struct Step(double Seconds, string Command, bool Travel);
    internal readonly record struct Sample(double Now, ulong Generation, bool Ready, int SnapshotTime);
    const int MaximumBytes = 65536, MaximumSteps = 256;
    static Coordinator? process;
    static readonly string? requestedScript = Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1"
        ? Environment.GetEnvironmentVariable("T6_PROFILE_NATIVE_COMMAND_SCRIPT") : null;
    static readonly Stopwatch clock = Stopwatch.StartNew();

    internal static Step[] Parse(string text)
    {
        if (text.Length > MaximumBytes || text.Contains('\0')) throw new InvalidOperationException("Native command script is oversized or contains NUL.");
        var steps = new List<Step>();
        using var reader = new StringReader(text);
        string? line;
        double previous = -1;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length > 4096 || line.Any(c => char.IsControl(c) && c != '\t') || line.Contains(';'))
                throw new InvalidOperationException("Native command script requires a bounded single console command per line.");
            int split = line.IndexOfAny([' ', '\t']);
            if (split <= 0 || !double.TryParse(line.AsSpan(0, split), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ||
                !double.IsFinite(seconds) || seconds < 0 || seconds <= previous)
                throw new InvalidOperationException("Native command times must be finite, nonnegative and strictly increasing.");
            string command = line[(split + 1)..].Trim();
            if (command.Length == 0) throw new InvalidOperationException("Native command script contains an empty command.");
            string verb = command.Split([' ', '\t'], 2)[0];
            bool travel = verb.Equals("map", StringComparison.OrdinalIgnoreCase) || verb.Equals("changelevel", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("openlevel", StringComparison.OrdinalIgnoreCase);
            steps.Add(new(seconds, command, travel));
            if (steps.Count > MaximumSteps) throw new InvalidOperationException("Native command script has too many steps.");
            previous = seconds;
        }
        if (steps.Count == 0) throw new InvalidOperationException("Native command script is empty.");
        return steps.ToArray();
    }

    const string ProfileEnvelopeMarker = "__ferrite_profile_command_v1";
    const int MaximumEnvelopeBytes = 4096; // Existing managed/native console ingress bound.

    internal static string ProfileEnvelope(string scriptSha256, int ordinal, ulong generation, string command)
    {
        if (scriptSha256.Length != 64 || scriptSha256.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')) ||
            ordinal < 0 || ordinal >= MaximumSteps || generation == 0)
            throw new InvalidOperationException("Native command profile identity is invalid.");
        if (string.IsNullOrWhiteSpace(command) || command.Any(c => char.IsControl(c) && c != '\t') || command.Contains(';'))
            throw new InvalidOperationException("Native command profile requires one bounded command.");
        // All wire fields are ASCII and positional. Hex prevents command text from
        // introducing separators, quotes or nested annotation syntax in this line.
        string encoded = Convert.ToHexString(new UTF8Encoding(false, true).GetBytes(command)).ToLowerInvariant();
        string envelope = string.Create(CultureInfo.InvariantCulture,
            $"{ProfileEnvelopeMarker} {scriptSha256} {ordinal} {generation} {encoded}");
        if (envelope.Length > MaximumEnvelopeBytes)
            throw new InvalidOperationException("Native command profile envelope exceeds the existing ingress bound.");
        return envelope;
    }

    static byte[] ReadScriptBytes(string fullPath)
    {
        // Bound the actual read, including a file that grows after opening. Hash
        // and parse the same immutable bytes; do not reopen by path for hashing.
        using var file = File.OpenRead(fullPath);
        byte[] bytes = new byte[MaximumBytes + 1];
        int count = 0;
        while (count < bytes.Length)
        {
            int read = file.Read(bytes, count, bytes.Length - count);
            if (read == 0) break;
            count += read;
        }
        if (count > MaximumBytes) throw new InvalidOperationException("Native command script exceeds 64 KiB.");
        Array.Resize(ref bytes, count);
        return bytes;
    }

    internal sealed class Coordinator(Step[] steps, string? scriptSha256 = null)
    {
        int next, dispatchDepth, stableSamples;
        double? began, stableSince, travelSince;
        ulong travelGeneration, stableGeneration;
        int lastSnapshot;
        bool failed;
        double lastNow = -1;
        internal int Consumed => next;
        bool Stable(Sample sample)
        {
            if (!sample.Ready || stableSince is null || stableGeneration != sample.Generation)
            {
                stableSince = sample.Ready ? sample.Now : null;
                stableGeneration = sample.Generation;
                stableSamples = sample.Ready ? 1 : 0;
                lastSnapshot = sample.SnapshotTime;
                return false;
            }
            if (sample.SnapshotTime != lastSnapshot) { ++stableSamples; lastSnapshot = sample.SnapshotTime; }
            return stableSamples >= 2 && sample.Now - stableSince.Value >= 0.25;
        }
        internal void Update(Sample sample, Action<string> queue, Action<string> log)
        {
            if (failed) throw new InvalidOperationException("Native command fixture previously failed; start a new process to retry.");
            if (dispatchDepth != 0) return;
            ++dispatchDepth;
            try
            {
                if (!double.IsFinite(sample.Now) || sample.Now < 0 || sample.Now < lastNow) throw new InvalidOperationException("Native command fixture requires monotonic finite time.");
                lastNow = sample.Now;
                if (travelSince is { } waiting)
                {
                    if (sample.Now - waiting >= 60) throw new TimeoutException("Native command travel did not reach a new generation with stable normal gameplay within 60 seconds.");
                    if (sample.Generation == travelGeneration) { stableSince = null; return; }
                    if (!Stable(sample)) return;
                    log($"profile native command fixture: travelReady generation={sample.Generation} elapsed={sample.Now - waiting:F3}");
                    // Preserve the scripted gaps after travel instead of flushing overdue
                    // quality toggles into one frame after a slow map load.
                    began += sample.Now - waiting;
                    travelSince = null;
                }
                if (began is null)
                {
                    if (!Stable(sample)) return;
                    began = sample.Now;
                    log($"profile native command fixture: begin generation={sample.Generation} snapshotTime={sample.SnapshotTime} realtime={sample.Now:F3}");
                }
                if (!sample.Ready) return;
                while (next < steps.Length && sample.Now - began.Value >= steps[next].Seconds)
                {
                    int ordinal = next++;
                    Step step = steps[ordinal];
                    log($"profile native command fixture: requested index={ordinal} elapsed={sample.Now - began.Value:F3} realtime={sample.Now:F3} generation={sample.Generation} command={step.Command}");
                    // Consume before queueing: rejection or nested callback cannot replay a command.
                    queue(scriptSha256 is null ? step.Command : ProfileEnvelope(scriptSha256, ordinal, sample.Generation, step.Command));
                    log($"profile native command fixture: queued index={ordinal} command={step.Command}");
                    if (step.Travel)
                    {
                        travelGeneration = sample.Generation; travelSince = sample.Now; stableSince = null;
                        return;
                    }
                }
            }
            catch (Exception error)
            {
                failed = true;
                log($"profile native command fixture: FAILED consumed={next} {error.GetType().Name}: {error.Message}");
                throw;
            }
            finally { --dispatchDepth; }
        }
    }

    internal static void Update(T6ClientConnection? listen, Action<string> log)
    {
        // Configuration is captured once; changing a script requires a new process.
        if (string.IsNullOrEmpty(requestedScript)) return;
        if (process is null)
        {
            string fullPath = Path.GetFullPath(requestedScript);
            byte[] bytes = ReadScriptBytes(fullPath);
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            int bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            Step[] steps = Parse(new UTF8Encoding(false, true).GetString(bytes, bom, bytes.Length - bom));
            // Reject an oversized envelope before any schedule dispatch. Native
            // enrollment independently reads and verifies its own script bytes.
            for (int ordinal = 0; ordinal < steps.Length; ++ordinal)
                _ = ProfileEnvelope(sha256, ordinal, ulong.MaxValue, steps[ordinal].Command);
            process = new Coordinator(steps, sha256);
            log($"profile native command fixture: loaded process={Environment.ProcessId} script={fullPath} scriptSha256={sha256} steps={steps.Length}; queued commands require independent application proof");
        }
        bool ready = false;
        int snapshot = 0;
        if (listen is not null && !listen.SessionEnded && listen.Prediction.ServerState is { ClientNum: 0, PmType: 0, WeaponData: not 0 } &&
            !T6.Content.T6ContentPlugin.GameplayInputBlocked && listen.Game.svs_clients[0] is { isLocalAddress: true, bIsTestClient: false, state: 5 })
        {
            var facts = listen.Game.Facts(0);
            uint client = T6GameMemory.Client(0);
            int team = listen.Game.mem.I32(client + (uint)GCH.ClientStateTeam);
            ready = facts.Connected == 2 && facts.SessionState == 0 && facts.Inuse && facts.SpawnCount > 0 && team is 1 or 2;
            snapshot = listen.Prediction.SnapshotServerTime;
        }
        process.Update(
            new(clock.Elapsed.TotalSeconds, Engine.WorldGeneration, ready, snapshot),
            static command =>
            {
                if (!Engine.ExecuteCommand(command))
                    throw new InvalidOperationException($"Native command was refused by Engine.ExecuteCommand: {command}");
            },
            log);
    }
}
