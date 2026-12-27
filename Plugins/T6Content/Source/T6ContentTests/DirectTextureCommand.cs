using System.Diagnostics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

// direct-textures <install> [map ...]: the direct texture writer (T6DirectTexture) against the authored storage it
// must reproduce. Each map loads as a level over the resident zones; every 2D and cube Image (each name once) is
// selected for a direct load, planned against a device that samples every v1 format, and written into in-memory
// destinations, half of them with a padded row pitch (the DX12 pitch policy without OPTIONS13). Every region must equal
// the corresponding T6AuthoredImage subresource byte for byte (fastfile pixels, IPAK parts through the scatter writer,
// loose IWIs), every byte must be marked written, and no BC decode may run. Exits non-zero on any mismatch.
internal static class DirectTextureCommand
{
    sealed class MemorySession(byte[][] regions, DirectRegionInfo[] infos, long[] tightBytes) : IDirectAssetSession
    {
        public readonly List<(long Offset, long Bytes)>[] Written =
            [.. Enumerable.Range(0, regions.Length).Select(_ => new List<(long, long)>())];
        public int RegionCount => regions.Length;
        public Span<byte> Bytes(int region) => regions[region];
        public DirectRegionInfo Info(int region) => infos[region];
        public void MarkWritten(int region, long offset, long bytes)
        {
            if (offset < 0 || bytes < 0 || offset + bytes > tightBytes[region])
                throw new InvalidOperationException($"region {region}: mark [{offset}, {offset + bytes}) is out of range");
            Written[region].Add((offset, bytes));
        }
        public bool IsCancelled => false;
        public bool Covered(int region)
        {
            long cursor = 0;
            foreach (var (offset, bytes) in Written[region].OrderBy(range => range.Offset))
            {
                if (offset > cursor) return false;
                cursor = Math.Max(cursor, offset + bytes);
            }
            return cursor >= tightBytes[region];
        }
    }

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests direct-textures <install> [map ...]");
            return 2;
        }
        string install = args[0];
        string[] maps = args.Length > 1 ? args[1..] : WorldCommand.Maps(install);
        string language = TestInstall.Language(install);
        var capabilities = new DirectLoadCapabilities(1, true, (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4) | (1u << 5) |
            (1u << 6) | (1u << 7), false, false, 1, 1UL << 31, 0);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bySource = new SortedDictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
        var failed = new List<string>();
        int refused = 0, missing = 0, padded = 0;
        var watch = Stopwatch.StartNew();
        foreach (string map in maps)
        {
            using var source = new T6ImageSource(install, language);
            using var database = new XAssetDatabase(install, language) { PackRegistry = source };
            database.LoadMpResidentZones();
            database.LoadMpLevel(map);
            foreach (var entry in database.AssetsOfType(XAssetType.Image))
            {
                string name = entry.Name.TrimStart(',');
                if (!seen.Add(name)) continue;
                var live = database.Find(XAssetType.Image, name)!;
                bool cube = database.Memory.U8(live.Header + L.GfxImage.mapType) == 5;
                T6DirectTexture.Selection? selection;
                try { selection = source.SelectDirect(database, name, cube); }
                catch (Exception error) { failed.Add($"{name} ({map}): select: {error.Message}"); continue; }
                if (selection is null) { ++missing; continue; }
                using (selection)
                {
                    if (T6DirectTexture.Describe(selection, capabilities) is not { } desc) { ++refused; continue; }
                    T6AuthoredImage? authored;
                    try { authored = source.LoadAuthored(database, name, cube); }
                    catch (Exception error) { failed.Add($"{name} ({map}): authored: {error.Message}"); continue; }
                    if (authored is null) { failed.Add($"{name} ({map}): selected but no authored image"); continue; }
                    var plan = DirectAssetPlan.Texture(desc, default, selection);
                    bool pad = (bySource.Values.Sum(value => value.Count) & 1) == 1;
                    int count = plan.Regions.Length;
                    var regions = new byte[count][];
                    var infos = new DirectRegionInfo[count];
                    var tight = new long[count];
                    for (int index = 0; index < count; ++index)
                    {
                        var subresource = RuntimeTextureLayout.Subresource(desc, index);
                        int pitch = pad ? (int)((subresource.TightRowBytes + 255) / 256 * 256) : (int)subresource.TightRowBytes;
                        regions[index] = new byte[pitch * (int)subresource.RowCount];
                        infos[index] = new DirectRegionInfo(DirectRegionPlacement.UploadStaging, DirectRegionAccess.WriteOnly,
                            pitch, (int)subresource.TightRowBytes, (int)subresource.RowCount, 1);
                        tight[index] = (long)subresource.Bytes;
                    }
                    if (pad) ++padded;
                    var session = new MemorySession(regions, infos, tight);
                    string origin = selection.Fastfile != null ? "fastfile" : selection.Pack != null ? "ipak" : "loose";
                    try
                    {
                        var writer = new DirectAssetWriter(session, plan);
                        if (selection.Fastfile is { } fastfile) T6DirectTexture.WriteFastfile(fastfile, desc, writer);
                        else if (selection.Pack != null) T6DirectTexture.WritePack(selection, desc, writer, CancellationToken.None);
                        else T6DirectTexture.WriteLoose(selection, desc, writer, CancellationToken.None);
                    }
                    catch (Exception error) { failed.Add($"{name} ({map}, {origin}): write: {error.Message}"); continue; }
                    long bytes = 0;
                    bool same = authored.Levels == desc.MipCount && authored.Faces == (cube ? 6 : 1);
                    for (int level = 0; same && level < authored.Levels; ++level)
                        for (int face = 0; same && face < authored.Faces; ++face)
                        {
                            int region = RuntimeTextureLayout.RegionIndex(desc, (uint)level, (uint)face);
                            ReadOnlySpan<byte> expected = authored.Subresource(level, face).Span;
                            var info = infos[region];
                            for (int row = 0; same && row < info.RowCount; ++row)
                                same = expected.Slice(row * info.TightRowBytes, info.TightRowBytes)
                                    .SequenceEqual(regions[region].AsSpan(row * info.RowPitch, info.TightRowBytes));
                            same = same && session.Covered(region);
                            bytes += expected.Length;
                        }
                    if (!same) failed.Add($"{name} ({map}, {origin}): direct regions differ from the authored subresources");
                    bySource.TryGetValue(origin, out var prior);
                    bySource[origin] = (prior.Count + 1, prior.Bytes + bytes);
                }
            }
            Console.WriteLine($"{map}: {seen.Count} images so far, {failed.Count} failures, {watch.Elapsed.TotalSeconds:0.0}s");
        }
        foreach (var (origin, value) in bySource)
            Console.WriteLine($"  {origin}: {value.Count} images, {value.Bytes / 1048576.0:0.0} MiB written directly");
        Console.WriteLine($"  refused (neutral path): {refused}; no pixels (default texture): {missing}; padded-pitch writes: {padded}");
        foreach (string failure in failed.Take(40)) Console.WriteLine($"FAILED: {failure}");
        Console.WriteLine(failed.Count == 0 ? "direct-textures: PASS" : $"direct-textures: {failed.Count} FAILED");
        return failed.Count == 0 ? 0 : 1;
    }
}
