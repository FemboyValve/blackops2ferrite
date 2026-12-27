using System.Buffers;
using Ferrite.Managed;
using T6.Content;

// Direct provider/source acceptance. Native module/CLR transport and process
// scheduler acceptance remain the engine's separate production fixture gates.
internal static class RetainedSourceCommand
{
    public static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2)
        { Console.Error.WriteLine("usage: T6ContentTests retained-source <install> [map]"); return 2; }
        var provider = new T6ContentPlugin();
        var resource = new FixtureResource();
        var operations = new List<ExternalContentSourceOperation>();
        int checks = 0;
        void Check(bool value, string name) { if (!value) throw new Exception(name); ++checks; }
        var limits = new ExternalContentLimits(512UL << 20, 512UL << 20, 512UL << 20,
            512UL << 20, 512UL << 20, 1, 16384);
        string? saved = Environment.GetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, null);
            provider.Start(new GamePluginContext([new(Path.GetFullPath(args[0]), "GAME", "", 1, 0)], 1, 0));
            string map = args.Length == 2 ? args[1] : "mp_raid";
            var worldRequest = new ExternalContentRequest(map, "WNP1", "GAME", 1, 1, 0,
                AssetIdentity(map), T6ContentPlugin.FourCC.WNP1, 0);
            var world = provider.Capture(worldRequest, ExternalContentCaptureKind.World, limits);
            Check(world.Result.Status == 9, "retail world capture establishes real texture source/index owners");
            // Enumeration candidates retain the requested representation. Ask
            // for each dimension explicitly so every selected identity carries
            // the production texture request that established its eligibility.
            var images2D = provider.Enumerate(new("", "TEX0", "GAME", T6ContentPlugin.DomainContent, 0, 0, 0,
                T6ContentPlugin.FourCC.TEX0, T6ContentPlugin.SubtypeTexture2D));
            var cubes = provider.Enumerate(new("", "TEX0", "GAME", T6ContentPlugin.DomainContent, 0, 0, 0,
                T6ContentPlugin.FourCC.TEX0, T6ContentPlugin.SubtypeTextureCube));
            var selected = images2D.Take(12).Concat(cubes.Take(2)).ToArray();
            Check(selected.Length >= 8, "retail fixture discovers enough independent image sources");
            var expected = new List<byte[]>();
            foreach (var candidate in selected)
            {
                var request = new ExternalContentRequest(candidate.Identity, candidate.Representation,
                    candidate.PathId, T6ContentPlugin.DomainContent, 0, 0, candidate.AssetId,
                    candidate.RepresentationFourCC, candidate.RepresentationSubtype);
                var legacy = provider.Capture(request, ExternalContentCaptureKind.Content, limits);
                if (legacy.Result.Status != 9 || legacy.Records.Count != 1) continue;
                var operation = provider.PrepareSource(request, ExternalContentCaptureKind.Content, limits,
                    new(resource, default, 2)) ?? throw new Exception("retail texture did not expose retained operation");
                operations.Add(operation); expected.Add(legacy.Records[0].Payload);
            }
            Check(operations.Count >= 8, "real retained operations are prepared for eight or more retail images");
            var jobs = operations.Select((operation, index) => Task.Run(async () =>
            {
                using var result = await ExecuteReady(operation);
                if (result.Result.Status != 9 || result.Records.Count != 1 ||
                    !result.Records[0].Payload.Span.SequenceEqual(expected[index]))
                    throw new Exception("Concurrent retained retail output differs from established capture");
            })).ToArray();
            Task.WhenAll(jobs).GetAwaiter().GetResult();
            Check(true, "concurrent retail source execution preserves exact 2D/cube document bytes");
            // Inspect the actual opaque implementation's lock only in this
            // acceptance fixture. A completed prerequisite must never invoke a
            // native readiness consumer inline under that source-owner lock.
            var operationType = operations[0].GetType();
            var binding = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            object notificationGate = operationType.GetField("pressureGate", binding)!.GetValue(operations[0])!;
            var alreadyReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var notification = operations[0].Subscribe(operations[0].ReadinessRevision,
                _ => alreadyReady.TrySetResult(!Monitor.IsEntered(notificationGate)), out _))
            {
                operationType.GetMethod("ArmPressure", binding)!.Invoke(operations[0], [Task.CompletedTask]);
                Check(alreadyReady.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult(),
                    "already-completed readiness invokes consumer outside the actual source notification lock");
            }
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                using var rejected = operations[0].Execute(cancelled.Token);
                Check(rejected.Result.Status == 12 && rejected.Records.Count == 0,
                    "attempt cancellation refuses output without poisoning retained owner");
            }
            using (var retry = ExecuteReady(operations[0]).GetAwaiter().GetResult())
                Check(retry.Result.Status == 9 && retry.Records[0].Payload.Span.SequenceEqual(expected[0]),
                    "retry uses exact retained selected source after cancellation");
            resource.Refuse = true;
            using (var rejected = operations[0].Execute(default))
                Check(rejected.Result.Status == 7 && rejected.Records.Count == 0,
                    "actual source allocation refusal rolls back attempt without partial publication");
            resource.Refuse = false;
            foreach (var operation in operations) operation.Dispose();
            operations.Clear();
            Check(resource.LiveBytes == 0, "retained source release retires all actual fixture payload owners");
            Console.WriteLine($"retained-source: {checks} checks passed; direct source cohort only, native bridge acceptance separate");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            foreach (var operation in operations) operation.Dispose();
            provider.Stop();
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, saved);
        }
    }

    static async Task<ExternalContentSourceResult> ExecuteReady(ExternalContentSourceOperation operation)
    {
        while (true)
        {
            var result = operation.Execute(default);
            if (result.Result.Status != 11) return result;
            ulong observed = result.ReadinessRevision;
            result.Dispose();
            if (observed == 0) throw new Exception("Pending source omitted observed readiness revision");
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = operation.Subscribe(observed, _ => completion.TrySetResult(), out _);
            if (subscription != null) await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    static ulong AssetIdentity(string identity)
    {
        ulong value = 14695981039346656037UL;
        foreach (byte element in System.Text.Encoding.UTF8.GetBytes(identity)) value = unchecked((value ^ element) * 1099511628211UL);
        return value == 0 ? 1UL : value;
    }

    sealed class FixtureResource : IExternalContentSourceResource
    {
        readonly object gate = new();
        internal long LiveBytes;
        internal bool Refuse;
        public IMemoryOwner<byte> Allocate(int count, ExternalContentSourceAllocationClass allocationClass)
        {
            lock (gate)
            {
                if (Refuse || count <= 0 || LiveBytes > (512L << 20) - count)
                    throw new ExternalContentSourceCapacityException();
                var buffer = new Buffer(this, count);
                LiveBytes += count;
                return buffer;
            }
        }
        sealed class Buffer(FixtureResource owner, int count) : MemoryManager<byte>
        {
            byte[]? bytes = new byte[count];
            public override Span<byte> GetSpan() => bytes ?? throw new ObjectDisposedException(nameof(Buffer));
            public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
            public override void Unpin() => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref bytes, null) == null) return;
                lock (owner.gate) owner.LiveBytes -= count;
            }
        }
    }
}
