using System.Buffers;
using System.Security.Cryptography;
using Ferrite.Managed;
using T6.Content;

// determinism <install> [map] [--keep <dir>]: identical retail source must produce byte-identical records. Two fresh
// provider instances capture the same closure -- the map's world, every static mesh, material and texture (2D and
// cube) it publishes, and the first-person weapon parts of both factions with their animation banks -- in opposite
// orders, so a record that depends on capture history, container iteration order, time, threads or uninitialised
// memory differs between them. The second instance also produces every texture through the retained source operation
// (the map-closure path) and must match the synchronous capture byte for byte. Every record's product digest
// (Resolve) must agree between the instances too, and must name exactly one payload.
internal static class DeterminismCommand
{
    const uint MDL0 = 0x304C444D, ANM0 = 0x304D4E41, MAT0 = 0x3054414D, TEX0 = 0x30584554;

    // The TAR-21 viewmodel of the W0 benchmark plus the other faction's hands: viewhands, gun, magazine.
    static readonly (string Model, string? Set)[] SkeletalParts =
    [
        ("c_usa_mp_fbi_longsleeve_viewhands", "w~tar21_mp|a~viewmodel_tavor_idle"),
        ("c_usa_mp_pmc_viewhands", "w~tar21_mp|a~viewmodel_tavor_idle"),
        ("t6_wpn_ar_x95l_view", "w~tar21_mp|a~viewmodel_tavor_idle"),
        ("t6_attach_mag_x95l_view", "w~tar21_mp|a~viewmodel_tavor_idle"),
        ("c_usa_mp_fbi_longsleeve_viewhands", "w~an94_mp"),
        ("c_usa_mp_fbi_assault_fb", "p~pb_ar_stand_"),
        ("c_usa_mp_fbi_longsleeve_viewhands", null),
    ];

    sealed record Key(string Identity, uint FourCC, uint Subtype)
    {
        public override string ToString() => $"{Identity} [{FourCCText(FourCC)}/{Subtype}]";
    }

    sealed record Produced(byte[] Sha256, int Bytes, ExternalContentDigest? Digest);

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests determinism <install> [map] [--keep <dir>]");
            return 2;
        }
        string install = Path.GetFullPath(args[0]);
        string map = args.Length >= 2 && !args[1].StartsWith("--") ? args[1].ToLowerInvariant() : "mp_raid";
        int keepAt = Array.IndexOf(args, "--keep");
        string? keep = keepAt >= 0 && keepAt + 1 < args.Length ? Path.GetFullPath(args[keepAt + 1]) : null;
        string? saved = Environment.GetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, null);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var first = CaptureClosure(install, map, reverse: false, retained: false, keep is null ? null : Path.Combine(keep, "a"));
            Console.WriteLine($"determinism: instance A produced {first.Count} records in {watch.ElapsedMilliseconds} ms");
            watch.Restart();
            var second = CaptureClosure(install, map, reverse: true, retained: true, keep is null ? null : Path.Combine(keep, "b"));
            Console.WriteLine($"determinism: instance B produced {second.Count} records in {watch.ElapsedMilliseconds} ms (reverse order, retained textures)");
            int failures = 0;
            foreach (var (key, a) in first.OrderBy(p => p.Key.ToString(), StringComparer.Ordinal))
            {
                if (!second.TryGetValue(key, out var b))
                {
                    Console.WriteLine($"  FAIL  {key}: produced by A only");
                    ++failures;
                    continue;
                }
                if (!a.Sha256.AsSpan().SequenceEqual(b.Sha256))
                {
                    Console.WriteLine($"  FAIL  {key}: payload differs ({a.Bytes} vs {b.Bytes} bytes)");
                    ++failures;
                }
                if (a.Digest != b.Digest)
                {
                    Console.WriteLine($"  FAIL  {key}: product digest differs between instances");
                    ++failures;
                }
            }
            foreach (var key in second.Keys.Where(k => !first.ContainsKey(k)))
            {
                Console.WriteLine($"  FAIL  {key}: produced by B only");
                ++failures;
            }
            // One digest names one product: equal digests promise byte-identical payloads.
            foreach (var group in first.Concat(second).Where(p => p.Value.Digest is { IsZero: false })
                         .GroupBy(p => (p.Value.Digest, p.Key.FourCC, p.Key.Subtype)))
            {
                if (group.Select(p => Convert.ToHexString(p.Value.Sha256)).Distinct().Count() > 1)
                {
                    Console.WriteLine($"  FAIL  digest {group.Key.Digest} names different payloads: " +
                        string.Join(", ", group.Select(p => p.Key.Identity).Distinct().Take(4)));
                    ++failures;
                }
            }
            // The engine's warm flow: a product the content product cache holds is resolved but never captured. A
            // fresh instance that captures only the world must still resolve every other product Present, with the
            // digest the producing instance named (a cached model's or material's references must stay servable).
            watch.Restart();
            failures += ResolveOnly(install, map, first);
            Console.WriteLine($"determinism: instance C resolved {first.Count - 1} products without capturing them in {watch.ElapsedMilliseconds} ms");
            int digested = first.Count(p => p.Value.Digest is { IsZero: false });
            Console.WriteLine($"determinism: {first.Count} records compared, {digested} carry a product digest, {failures} failures");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, saved);
        }
    }

    static Dictionary<Key, Produced> CaptureClosure(string install, string map, bool reverse, bool retained, string? keep)
    {
        var plugin = new T6ContentPlugin();
        var produced = new Dictionary<Key, Produced>();
        var resource = new Resource();
        var limits = new ExternalContentLimits(512UL << 20, 512UL << 20, 512UL << 20, 512UL << 20, 512UL << 20, 1, 16384);
        if (keep is not null)
            Directory.CreateDirectory(keep);
        try
        {
            plugin.Start(new GamePluginContext([new(install, "GAME", "", 1, 0)], 1, 0));
            var world = Request(map, T6ContentPlugin.FourCC.WNP1, 0, T6ContentPlugin.DomainWorldCandidate);
            Record(plugin, produced, world, ExternalContentCaptureKind.World, limits, keep);

            // Skeletal parts first: their materials and images become servable identities.
            var parts = SkeletalParts.Select(p => T6ContentPlugin.SkeletalIdentity(p.Model, p.Set)).ToList();
            if (reverse) parts.Reverse();
            foreach (string identity in parts)
            {
                Record(plugin, produced, Request(identity, MDL0, T6ContentPlugin.SubtypeModel), ExternalContentCaptureKind.Content, limits, keep);
                Record(plugin, produced, Request(identity, ANM0, T6ContentPlugin.SubtypeAnimation), ExternalContentCaptureKind.Content, limits, keep);
            }
            var content = new List<ExternalContentRequest>();
            foreach (var candidate in plugin.Enumerate(Request("", MDL0, T6ContentPlugin.SubtypeModel)))
                content.Add(Request(candidate.Identity, MDL0, T6ContentPlugin.SubtypeModel));
            foreach (var candidate in plugin.Enumerate(Request("", MAT0, T6ContentPlugin.SubtypeMaterial)))
                content.Add(Request(candidate.Identity, MAT0, T6ContentPlugin.SubtypeMaterial));
            foreach (var request in reverse ? Enumerable.Reverse(content) : content)
                Record(plugin, produced, request, ExternalContentCaptureKind.Content, limits, keep);
            // Textures last: every material capture has indexed its images by now.
            var textures = plugin.Enumerate(Request("", TEX0, T6ContentPlugin.SubtypeTexture2D))
                .Select(c => Request(c.Identity, TEX0, T6ContentPlugin.SubtypeTexture2D))
                .Concat(plugin.Enumerate(Request("", TEX0, T6ContentPlugin.SubtypeTextureCube))
                    .Select(c => Request(c.Identity, TEX0, T6ContentPlugin.SubtypeTextureCube))).ToList();
            if (reverse) textures.Reverse();
            foreach (var request in textures)
            {
                if (retained)
                    RecordRetained(plugin, produced, request, limits, resource, keep);
                else
                    Record(plugin, produced, request, ExternalContentCaptureKind.Content, limits, keep);
            }
            if (resource.LiveBytes != 0)
                throw new InvalidDataException($"retained source operations leaked {resource.LiveBytes} bytes");
            return produced;
        }
        finally
        {
            plugin.Stop();
        }
    }

    static int ResolveOnly(string install, string map, Dictionary<Key, Produced> produced)
    {
        var plugin = new T6ContentPlugin();
        var limits = new ExternalContentLimits(512UL << 20, 512UL << 20, 512UL << 20, 512UL << 20, 512UL << 20, 1, 16384);
        int failures = 0;
        try
        {
            plugin.Start(new GamePluginContext([new(install, "GAME", "", 1, 0)], 1, 0));
            var world = plugin.Capture(Request(map, T6ContentPlugin.FourCC.WNP1, 0, T6ContentPlugin.DomainWorldCandidate),
                ExternalContentCaptureKind.World, limits);
            if (world.Result.Status != T6ContentPlugin.StatusProduced)
                throw new InvalidDataException($"world capture status {world.Result.Status}");
            // Production order: skeletal models, then their (and the world's) materials, then textures.
            static int Order(Key key) => key.FourCC switch { MDL0 or ANM0 => key.Identity.Contains("/skeletal/") ? 0 : 1,
                MAT0 => 2, _ => 3 };
            foreach (var (key, product) in produced.Where(p => p.Key.FourCC != T6ContentPlugin.FourCC.WNP1)
                         .OrderBy(p => Order(p.Key)).ThenBy(p => p.Key.Identity, StringComparer.Ordinal))
            {
                var resolution = plugin.Resolve(Request(key.Identity, key.FourCC, key.Subtype));
                if (resolution.Status != T6ContentPlugin.StatusPresent || resolution.ProductDigest != product.Digest)
                {
                    Console.WriteLine($"  FAIL  {key}: resolve-only status {resolution.Status}, digest " +
                        $"{(resolution.ProductDigest == product.Digest ? "equal" : "differs")}");
                    ++failures;
                }
            }
        }
        finally
        {
            plugin.Stop();
        }
        return failures;
    }

    static ExternalContentRequest Request(string identity, uint fourCC, uint subtype, uint domain = T6ContentPlugin.DomainContent) =>
        new(identity, FourCCText(fourCC), "GAME", domain, 0, 0, AssetIdentity(identity), fourCC, subtype);

    static void Record(T6ContentPlugin plugin, Dictionary<Key, Produced> produced, ExternalContentRequest request,
        ExternalContentCaptureKind kind, ExternalContentLimits limits, string? keep)
    {
        var resolution = plugin.Resolve(request);
        if (resolution.Status != T6ContentPlugin.StatusPresent)
            return;
        var capture = plugin.Capture(request, kind, limits);
        if (capture.Result.Status == T6ContentPlugin.StatusNotFound)
            return;
        if (capture.Result.Status != T6ContentPlugin.StatusProduced || capture.Records.Count != 1)
            throw new InvalidDataException($"'{request.Identity}' ({request.Representation}) captured status " +
                $"{capture.Result.Status}: {plugin.LastFailure}");
        Add(produced, request, capture.Records[0].Payload, resolution.ProductDigest, keep);
    }

    static void RecordRetained(T6ContentPlugin plugin, Dictionary<Key, Produced> produced, ExternalContentRequest request,
        ExternalContentLimits limits, Resource resource, string? keep)
    {
        var resolution = plugin.Resolve(request);
        if (resolution.Status != T6ContentPlugin.StatusPresent)
            return;
        using var operation = plugin.PrepareSource(request, ExternalContentCaptureKind.Content, limits, new(resource, default, 2))
            ?? throw new InvalidDataException($"texture '{request.Identity}' exposes no retained source operation");
        using var result = Execute(operation);
        if (result.Result.Status == T6ContentPlugin.StatusNotFound)
            return;
        if (result.Result.Status != T6ContentPlugin.StatusProduced || result.Records.Count != 1)
            throw new InvalidDataException($"retained '{request.Identity}' produced status {result.Result.Status}");
        Add(produced, request, result.Records[0].Payload.Span, resolution.ProductDigest, keep);
    }

    static ExternalContentSourceResult Execute(ExternalContentSourceOperation operation)
    {
        while (true)
        {
            var result = operation.Execute(default);
            if (result.Result.Status != T6ContentPlugin.StatusDeferred) return result;
            ulong observed = result.ReadinessRevision;
            result.Dispose();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = operation.Subscribe(observed, _ => completion.TrySetResult(), out _);
            if (subscription != null) completion.Task.Wait(TimeSpan.FromSeconds(30));
        }
    }

    static void Add(Dictionary<Key, Produced> produced, ExternalContentRequest request, ReadOnlySpan<byte> payload,
        ExternalContentDigest? digest, string? keep)
    {
        var key = new Key(request.Identity, request.RepresentationFourCC, request.RepresentationSubtype);
        produced[key] = new Produced(SHA256.HashData(payload), payload.Length, digest);
        if (keep is not null)
        {
            string name = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.ToString())))[..16];
            File.WriteAllBytes(Path.Combine(keep, $"{name}.{FourCCText(request.RepresentationFourCC)}.bin"), payload.ToArray());
            File.AppendAllText(Path.Combine(keep, "index.txt"), $"{name}\t{key}\n");
        }
    }

    static string FourCCText(uint value) => value == 0 ? "" :
        new string([(char)(value & 0xFF), (char)((value >> 8) & 0xFF), (char)((value >> 16) & 0xFF), (char)(value >> 24)]);

    static ulong AssetIdentity(string identity) => T6ContentPlugin.AssetIdentity(identity);

    sealed class Resource : IExternalContentSourceResource
    {
        readonly object gate = new();
        internal long LiveBytes;
        public IMemoryOwner<byte> Allocate(int count, ExternalContentSourceAllocationClass allocationClass)
        {
            lock (gate)
            {
                LiveBytes += count;
                return new Buffer(this, count);
            }
        }
        sealed class Buffer(Resource owner, int count) : MemoryManager<byte>
        {
            // Native capture memory is not zeroed: garbage exposes output that depends on uninitialised bytes.
            byte[]? bytes = Garbage(count);
            static byte[] Garbage(int count) { var value = new byte[count]; Random.Shared.NextBytes(value); return value; }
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
