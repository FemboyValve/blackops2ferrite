using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

// direct-animations <install> [map] [--name x] [--clips n]: the direct animation set writer
// (T6ContentPlugin.DirectAnimations) against the AJ01 document it replaces. For each sample model (or every model
// whose name contains --name), up to n animations of the zone that drive its skeleton are bound to it; the set is
// written as an AJ01 document and planned and written as a runtime image into in-memory destinations. The image must
// say exactly what the document says: every bone (name, parent, rest pose as the same float bits), every clip (name,
// rate, frame count, looping), every track (bone, and its samples byte for byte), every notify and every hit box. The
// engine builds one asset from either form with the same code (FerriteNeutralSkeletalConverterTests proves that half),
// so equal content here is an equal asset. Every byte must be marked written. Exits non-zero on any mismatch.
internal static class DirectAnimationCommand
{
    sealed class MemorySession(byte[][] regions) : IDirectAssetSession
    {
        public readonly long[] Written = new long[regions.Length];
        public int RegionCount => regions.Length;
        public Span<byte> Bytes(int region) => regions[region];
        public DirectRegionInfo Info(int region) =>
            new(DirectRegionPlacement.ResidentCpu, DirectRegionAccess.ReadWrite, 0, 0, 0, 1);
        public void MarkWritten(int region, long offset, long bytes)
        {
            if (offset != 0 || bytes != regions[region].Length || Written[region] != 0)
                throw new InvalidOperationException($"region {region}: expected one mark covering the region");
            Written[region] = bytes;
        }
        public bool IsCancelled => false;
    }

    static readonly string[] SampleModels =
    [
        "c_usa_mp_fbi_assault_fb", "c_usa_mp_fbi_longsleeve_viewhands", "t6_wpn_ar_an94_view", "t6_wpn_ar_an94_world",
        "t6_attach_optic_rangefinder_view",
    ];

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests direct-animations <install> [map] [--name <substring>] [--clips <n>]");
            return 2;
        }
        string install = args[0];
        string? map = null, filter = null;
        int clipLimit = 80;
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == "--name" && i + 1 < args.Length) filter = args[++i];
            else if (args[i] == "--clips" && i + 1 < args.Length) clipLimit = int.Parse(args[++i]);
            else map = args[i];
        }
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        if (map != null) database.LoadMpLevel(map);
        var zone = database.Zones.Last();
        var animations = database.AssetsOfType(XAssetType.XAnimParts).Where(a => !a.IsDefault)
            .OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        var failed = new List<string>();
        int sets = 0, clipCount = 0, trackless = 0;
        long sampleBytes = 0, documentBytes = 0;
        TimeSpan writeTime = TimeSpan.Zero, documentTime = TimeSpan.Zero;
        var watch = Stopwatch.StartNew();
        foreach (var entry in database.AssetsOfType(XAssetType.XModel).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            string name = entry.Name.TrimStart(',');
            if (filter != null ? !name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    : !SampleModels.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            if (database.IsDefault(XAssetType.XModel, name)) continue;
            T6SkeletalModel model;
            try { model = T6SkeletalExtractor.Extract(zone, entry.Header); }
            catch (Exception) { continue; }
            if (model.Bones.Count is < 1 or > AnimationSetBuilder.MaxBones) continue;
            // The animations of the zone that drive this skeleton, in name order. Each model is checked with no clip
            // (a rigid attachment's "reference" clip) and with those.
            var bound = new List<T6AnimClip>();
            foreach (var animation in animations)
            {
                if (bound.Count >= clipLimit) break;
                T6AnimClip clip;
                try { clip = T6AnimExtractor.Extract(zone, animation.Header, model); }
                catch (Exception) { continue; }
                if (clip.MappedBones != 0 && clip.Tracks.Count != 0) bound.Add(clip);
            }
            foreach (List<T6AnimClip> clips in new List<T6AnimClip>[] { [], bound })
            {
                byte[] document;
                var documentWatch = Stopwatch.StartNew();
                try { document = T6ContentPlugin.WriteAnimationSetDocument(model, clips, "models/direct_animation_check"); }
                catch (Exception error) { failed.Add($"{name}: document: {error.Message}"); continue; }
                documentTime += documentWatch.Elapsed;
                DirectAssetPlan? plan;
                try { plan = T6ContentPlugin.PlanAnimationSet(model, clips, default); }
                catch (Exception error) { failed.Add($"{name}: plan: {error.Message}"); continue; }
                if (plan is null) { failed.Add($"{name}: a set the document writer accepts was not planned"); continue; }
                var regions = new byte[plan.Regions.Length][];
                for (int index = 0; index < regions.Length; ++index) regions[index] = new byte[plan.Regions[index].Bytes];
                var session = new MemorySession(regions);
                var state = (T6ContentPlugin.DirectAnimationState)plan.State!;
                var writeWatch = Stopwatch.StartNew();
                try { T6ContentPlugin.WriteAnimationSetRegions(state.Clips, plan, new DirectAssetWriter(session, plan)); }
                catch (Exception error) { failed.Add($"{name}: write: {error.Message}"); continue; }
                writeTime += writeWatch.Elapsed;
                for (int index = 0; index < regions.Length; ++index)
                    if (session.Written[index] != regions[index].Length) failed.Add($"{name}: region {index} was not marked written");
                string? difference = Compare(document, plan, regions);
                if (difference != null) failed.Add($"{name} ({clips.Count} clips): {difference}");
                ++sets;
                clipCount += clips.Count;
                if (plan.AnimationSampleRegion < 0) ++trackless;
                else sampleBytes += regions[plan.AnimationSampleRegion].Length;
                documentBytes += document.Length;
            }
        }
        Console.WriteLine($"{sets} animation sets ({clipCount} clips, {trackless} without a track), {watch.Elapsed.TotalSeconds:0.0}s");
        Console.WriteLine($"  direct samples {sampleBytes / 1048576.0:0.0} MiB written in {writeTime.TotalMilliseconds:0} ms; " +
            $"AJ01 documents {documentBytes / 1048576.0:0.0} MiB written in {documentTime.TotalMilliseconds:0} ms");
        foreach (string failure in failed.Take(40)) Console.WriteLine($"FAILED: {failure}");
        bool pass = failed.Count == 0 && sets != 0 && clipCount != 0;
        Console.WriteLine(pass ? "direct-animations: PASS" : $"direct-animations: {failed.Count} FAILED ({sets} sets, {clipCount} clips)");
        return pass ? 0 : 1;
    }

    static string Text(ReadOnlySpan<byte> strings, uint offset)
    {
        if (offset >= (uint)strings.Length) throw new InvalidDataException("a name is outside the string table");
        ReadOnlySpan<byte> rest = strings[(int)offset..];
        int end = rest.IndexOf((byte)0);
        if (end < 0) throw new InvalidDataException("a name is not terminated");
        return new UTF8Encoding(false, true).GetString(rest[..end]);
    }

    static bool Same(ReadOnlySpan<byte> at, JsonElement value) =>
        BinaryPrimitives.ReadUInt32LittleEndian(at) == BitConverter.SingleToUInt32Bits(value.GetSingle()) ||
        (BinaryPrimitives.ReadSingleLittleEndian(at) == 0f && value.GetSingle() == 0f); // either zero is the same value

    static bool Same(ReadOnlySpan<byte> at, JsonElement array, int count)
    {
        for (int index = 0; index < count; ++index)
            if (!Same(at[(index * 4)..], array[index])) return false;
        return true;
    }

    // Null when the plan and the written regions say what the AJ01 document says.
    static string? Compare(byte[] documentBytes, DirectAssetPlan plan, byte[][] regions)
    {
        using JsonDocument document = JsonDocument.Parse(documentBytes);
        JsonElement root = document.RootElement;
        if (plan.Kind != RuntimeAssetKind.Animation || plan.LayoutVersion != 1 || plan.Descriptor.Length != 48 ||
            plan.References.Length != 0)
            return "not an animation set layout v1 plan";
        ReadOnlySpan<byte> header = plan.Descriptor;
        uint U(ReadOnlySpan<byte> at) => BinaryPrimitives.ReadUInt32LittleEndian(at);
        uint boneCount = U(header), clipCount = U(header[4..]), trackCount = U(header[8..]), notifyCount = U(header[12..]),
            hitboxCount = U(header[16..]), socketCount = U(header[20..]), stringBytes = U(header[24..]);
        ulong sampleBytes = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        if (U(header[28..]) != 0 || BinaryPrimitives.ReadUInt64LittleEndian(header[40..]) != 0) return "reserved header fields are not zero";
        ReadOnlySpan<byte> tables = regions[0];
        long expected = boneCount * 40L + clipCount * 32L + trackCount * 8L + notifyCount * 8L + hitboxCount * 40L +
            socketCount * 40L + stringBytes;
        if (tables.Length != expected) return "the Tables region is not the size the header implies";
        if ((sampleBytes != 0) != (plan.AnimationSampleRegion == 1) || regions.Length != (sampleBytes != 0 ? 2 : 1))
            return "the Samples region does not follow the header";
        ReadOnlySpan<byte> samples = sampleBytes != 0 ? regions[1] : default;
        if ((ulong)samples.Length != sampleBytes) return "the Samples region is not the size the header says";
        ReadOnlySpan<byte> bones = tables[..(int)(boneCount * 40)];
        ReadOnlySpan<byte> clips = tables.Slice(bones.Length, (int)(clipCount * 32));
        ReadOnlySpan<byte> tracks = tables.Slice(bones.Length + clips.Length, (int)(trackCount * 8));
        ReadOnlySpan<byte> notifies = tables.Slice(bones.Length + clips.Length + tracks.Length, (int)(notifyCount * 8));
        ReadOnlySpan<byte> hitboxes = tables.Slice(bones.Length + clips.Length + tracks.Length + notifies.Length, (int)(hitboxCount * 40));
        ReadOnlySpan<byte> strings = tables[^(int)stringBytes..];
        if (socketCount != 0) return "the document has no sockets; the plan declares some";

        JsonElement documentBones = root.GetProperty("bones");
        if (documentBones.GetArrayLength() != boneCount) return "bone count differs";
        for (int i = 0; i < boneCount; ++i)
        {
            JsonElement source = documentBones[i];
            ReadOnlySpan<byte> bone = bones.Slice(i * 40, 40);
            if (Text(strings, U(bone)) != source.GetProperty("name").GetString() ||
                BinaryPrimitives.ReadInt32LittleEndian(bone[4..]) != source.GetProperty("parent").GetInt32() ||
                !Same(bone[8..], source.GetProperty("translation"), 3) || !Same(bone[20..], source.GetProperty("rotation"), 4) ||
                U(bone[36..]) != 0)
                return $"bone {i} differs";
        }
        JsonElement documentClips = root.GetProperty("clips");
        if (documentClips.GetArrayLength() != clipCount) return "clip count differs";
        int trackCursor = 0, notifyCursor = 0, sampleCursor = 0;
        for (int i = 0; i < clipCount; ++i)
        {
            JsonElement source = documentClips[i];
            ReadOnlySpan<byte> clip = clips.Slice(i * 32, 32);
            uint frames = U(clip[8..]), flags = U(clip[12..]), clipTracks = U(clip[16..]), clipNotifies = U(clip[20..]);
            JsonElement sourceTracks = source.GetProperty("tracks");
            int sourceNotifies = source.TryGetProperty("notifies", out JsonElement notifyArray) ? notifyArray.GetArrayLength() : 0;
            if (Text(strings, U(clip)) != source.GetProperty("name").GetString() || !Same(clip[4..], source.GetProperty("framesPerSecond")) ||
                frames != source.GetProperty("frameCount").GetUInt32() || flags != (source.GetProperty("looping").GetBoolean() ? 1u : 0u) ||
                clipTracks != (uint)sourceTracks.GetArrayLength() || clipNotifies != (uint)sourceNotifies || U(clip[24..]) != 0 ||
                U(clip[28..]) != 0)
                return $"clip {i} differs";
            for (int t = 0; t < clipTracks; ++t)
            {
                JsonElement sourceTrack = sourceTracks[t];
                ReadOnlySpan<byte> track = tracks.Slice((trackCursor + t) * 8, 8);
                if (U(track) != sourceTrack.GetProperty("bone").GetUInt32() || U(track[4..]) != 0) return $"clip {i} track {t} differs";
                byte[] blob = sourceTrack.GetProperty("samples").GetBytesFromBase64();
                if (blob.Length != frames * 28 || sampleCursor + blob.Length > samples.Length ||
                    !samples.Slice(sampleCursor, blob.Length).SequenceEqual(blob))
                    return $"clip {i} track {t}: the samples differ from the document's";
                sampleCursor += blob.Length;
            }
            for (int n = 0; n < clipNotifies; ++n)
            {
                JsonElement sourceNotify = notifyArray[n];
                ReadOnlySpan<byte> notify = notifies.Slice((notifyCursor + n) * 8, 8);
                if (Text(strings, U(notify)) != sourceNotify.GetProperty("name").GetString() || !Same(notify[4..], sourceNotify.GetProperty("time")))
                    return $"clip {i} notify {n} differs";
            }
            trackCursor += (int)clipTracks;
            notifyCursor += (int)clipNotifies;
        }
        if (trackCursor != trackCount || notifyCursor != notifyCount || sampleCursor != samples.Length)
            return "the tables hold tracks, notifies or samples no clip owns";
        JsonElement documentHitboxes = root.GetProperty("hitboxes");
        if (documentHitboxes.GetArrayLength() != hitboxCount) return "hit box count differs";
        for (int i = 0; i < hitboxCount; ++i)
        {
            JsonElement source = documentHitboxes[i];
            ReadOnlySpan<byte> hitbox = hitboxes.Slice(i * 40, 40);
            if (Text(strings, U(hitbox)) != source.GetProperty("name").GetString() || U(hitbox[4..]) != source.GetProperty("bone").GetUInt32() ||
                BinaryPrimitives.ReadInt32LittleEndian(hitbox[8..]) != source.GetProperty("group").GetInt32() ||
                !Same(hitbox[12..], source.GetProperty("mins"), 3) || !Same(hitbox[24..], source.GetProperty("maxs"), 3) || U(hitbox[36..]) != 0)
                return $"hit box {i} differs";
        }
        return null;
    }
}
