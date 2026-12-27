using System.Diagnostics;
using T6.Content;
using T6.Content.Loader;

// database <install> [map ...|all] [--verbose] [--teams <n>] [--find <type>:<name>]...: loads the retail multiplayer
// resident zones into one XAssetDatabase and then each map as a level on top of them (the map, its faction zones for
// a gametype of <n> teams, default 2, and their en_ companions), reporting per step the zones (slot, flags, priority,
// assets, references, depends, memory), the registered IPAK packs, how the level's ',' references resolved (defining
// zone, or a default stub, by name), the level definitions left inactive by another zone (by name when a level zone
// overrides another level zone), load time and memory. Checks that every level load releases the previous level
// (zone set, zone memory back to the end of the resident zones, packs), that the level is exactly the map and the
// Com_FactionLookup zones present on disk, and that every ',' reference resolved. Without maps: mp_raid, mp_dig,
// mp_downhill.
internal static class DatabaseCommand
{
    public static int Run(string[] args)
    {
        bool verbose = args.Contains("--verbose");
        int teamCount = XAssetDatabase.DefaultMpTeamCount;
        var finds = new List<(XAssetType Type, string Name)>();
        var positional = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--verbose")
                continue;
            if (args[i] == "--teams" && i + 1 < args.Length)
            {
                teamCount = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                continue;
            }
            if (args[i] == "--find" && i + 1 < args.Length)
            {
                string spec = args[++i];
                int colon = spec.IndexOf(':');
                finds.Add((Enum.Parse<XAssetType>(spec[..colon], ignoreCase: true), spec[(colon + 1)..]));
                continue;
            }
            positional.Add(args[i]);
        }
        if (positional.Count < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests database <install> [map ...|all] [--verbose] [--teams <n>] [--find <type>:<name>]...");
            return 2;
        }
        string install = positional[0];
        string[] maps = positional.Count > 1 ? [.. positional.Skip(1)] : ["mp_raid", "mp_dig", "mp_downhill"];
        if (maps is ["all"])
            maps = WorldCommand.Maps(install);
        string language = TestInstall.Language(install);
        int failures = 0;

        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        long before = Managed();
        var watch = Stopwatch.StartNew();
        database.LoadMpResidentZones();
        long residentMs = watch.ElapsedMilliseconds;
        var residents = database.Zones.Select(z => z.Name).ToArray();
        int residentEntries = database.AssetEntryCount;
        Console.WriteLine($"resident zones loaded in {residentMs} ms: {database.Zones.Count} zones, {database.AssetEntryCount} entries, " +
            $"{database.DefaultAssetCount} default stubs, {Mib(database.MappedBytes)} mapped (zone memory end 0x{database.ZoneMemoryEnd:X8}), " +
            $"managed heap +{Mib(Managed() - before)}, working set {Mib(Environment.WorkingSet)}");
        foreach (var zone in database.Zones)
            PrintZone(zone);
        Console.WriteLine($"  packs: {Packs(install, images)}");
        var residentPacks = PackNames(images);
        failures += CheckReferences(database, database.Zones, verbose);

        var levelDependencies = database.Find(XAssetType.RawFile, "level_dependencies.csv");
        Console.WriteLine(levelDependencies == null
            ? "  level_dependencies.csv: not registered by the resident zones"
            : $"  level_dependencies.csv (zone {levelDependencies.DefiningZone}): {RawFileText(database, levelDependencies.Header).ReplaceLineEndings(" | ")}");

        foreach (string map in maps)
        {
            Console.WriteLine();
            uint cursorBefore = database.ZoneMemoryEnd;
            int defaultsBefore = database.DefaultAssetCount;
            long heapBefore = Managed();
            watch.Restart();
            LoadedZone level;
            IReadOnlyList<string> factions;
            try
            {
                // Com_LoadLevelFastFiles resolves the faction zones before the batch loads.
                factions = database.MpFactionZones(map, teamCount);
                level = database.LoadMpLevel(map, teamCount);
            }
            catch (Exception e)
            {
                Console.WriteLine($"FAIL {map}: {e.GetType().Name}: {e.Message}");
                ++failures;
                continue;
            }
            long ms = watch.ElapsedMilliseconds;
            var zones = database.Zones.Select(z => z.Name).ToArray();
            var levelZones = zones.Except(residents).ToArray();
            string abbr = T6Languages.Abbr(language);
            var expected = new[] { map }.Concat(factions).SelectMany(z => new[] { z, abbr + z })
                .Where(z => z == map || File.Exists(Path.Combine(install, "zone", z.StartsWith(abbr, StringComparison.Ordinal) ? language : "all", z + ".ff")))
                .ToArray();
            bool released = zones.Take(residents.Length).SequenceEqual(residents) &&
                levelZones.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)) &&
                database.LevelZone?.Name == map;
            var levelStart = database.Zones.Where(z => !residents.Contains(z.Name)).ToArray();
            Console.WriteLine($"{(released ? "OK  " : "FAIL")} {map}: factions ({teamCount} teams) [{string.Join(", ", factions)}], " +
                $"level [{string.Join(", ", levelZones)}] loaded in {ms} ms; " +
                $"{database.AssetEntryCount} entries ({database.AssetEntryCount - residentEntries} above the resident set), " +
                $"{database.DefaultAssetCount} default stubs (+{database.DefaultAssetCount - defaultsBefore}), " +
                $"{Mib(database.MappedBytes)} mapped, level memory {Mib(database.ZoneMemoryEnd - database.ResidentZoneMemoryEnd)}, " +
                $"managed heap {Mib(Managed())} ({(Managed() - heapBefore >= 0 ? "+" : "")}{Mib(Managed() - heapBefore)}), working set {Mib(Environment.WorkingSet)}");
            if (!released)
            {
                Console.WriteLine($"  FAIL zone set after the level load: {string.Join(", ", zones)} (level expected: {string.Join(", ", expected)})");
                ++failures;
            }
            // The previous level is released before the new one is placed: it starts where the resident zones end.
            uint levelBase = levelStart.Length == 0 ? 0 : levelStart.Min(z => z.MemoryStart);
            if (levelStart.Length > 0 && levelBase < database.ResidentZoneMemoryEnd)
            {
                Console.WriteLine($"  FAIL level memory starts at 0x{levelBase:X8}, below the resident end 0x{database.ResidentZoneMemoryEnd:X8}");
                ++failures;
            }
            Console.WriteLine($"  level memory 0x{levelBase:X8}..0x{database.ZoneMemoryEnd:X8} (previous zone memory end 0x{cursorBefore:X8})");
            foreach (var zone in levelStart)
                PrintZone(zone);
            string packs = Packs(install, images);
            Console.WriteLine($"  packs: {packs}");
            failures += CheckReferences(database, levelStart, verbose);
            PrintInactive(database, levelStart);
            PrintShared(database, levelStart);
            foreach (var (type, name) in finds)
            {
                var entry = database.Find(type, name);
                Console.WriteLine($"  find {type} '{name}': " + (entry == null ? "not registered"
                    : entry.IsDefault ? "default stub" : $"zone {entry.DefiningZone}, header 0x{entry.Header:X8}") +
                    (levelStart.Any(z => z.Find(type, "," + name) != null) ? " (the level references it with ',')" : ""));
            }
        }

        // Releasing the last level returns the database to the resident set (a level load with no level zone:
        // the batch DB_LoadXAssets gets from Com_LoadLevelFastFiles frees the 0x8000/0x10000 zones first).
        database.ReleaseXAssets();
        database.LoadXAssets([new XZoneInfo(null, 0, 0x80018000)]);
        bool back = database.Zones.Select(z => z.Name).SequenceEqual(residents) &&
            database.ZoneMemoryEnd == database.ResidentZoneMemoryEnd && PackNames(images) == residentPacks;
        Console.WriteLine();
        Console.WriteLine($"{(back ? "OK  " : "FAIL")} after freeing the level: {database.Zones.Count} zones, zone memory end 0x{database.ZoneMemoryEnd:X8} " +
            $"(resident end 0x{database.ResidentZoneMemoryEnd:X8}), {database.AssetEntryCount} entries, {database.DefaultAssetCount} default stubs, " +
            $"packs [{Packs(install, images)}] (IPak_RemovePackfilesForZone does not release the mp/so/<lang>base packs a 'base' value added)");
        if (!back)
            ++failures;
        Console.WriteLine(failures == 0 ? "database checks passed" : $"{failures} database check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    static void PrintZone(LoadedZone zone)
    {
        int references = zone.Assets.Count(a => a.IsReference);
        Console.WriteLine($"  zone {zone.Index,2} {zone.Name,-24} flags 0x{zone.Flags:X7} priority {XAssetDatabase.GetZonePriority(zone.Flags & 0x3fffffff),2} " +
            $"assets {zone.AssetsLoaded,5} ({references} ',' references)" +
            (zone.Depends.Count > 0 ? $" depends [{string.Join(", ", zone.Depends)}]" : ""));
    }

    // Every ',' reference of the zones: the live entry of that name, its defining zone, or a default stub.
    static int CheckReferences(XAssetDatabase database, IEnumerable<LoadedZone> zones, bool verbose)
    {
        int failures = 0;
        foreach (var zone in zones)
        {
            var byZone = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var defaults = new List<string>();
            foreach (var asset in zone.Assets.Where(a => a.IsReference))
            {
                string bare = asset.Name[1..];
                var live = database.Find(asset.Type, bare);
                if (live == null)
                {
                    Console.WriteLine($"    FAIL {zone.Name}: reference {asset.Type} '{bare}' is not registered");
                    ++failures;
                    continue;
                }
                if (live.Header != asset.Header)
                {
                    Console.WriteLine($"    FAIL {zone.Name}: reference {asset.Type} '{bare}' points at 0x{asset.Header:X8}, the entry is 0x{live.Header:X8}");
                    ++failures;
                }
                if (live.IsDefault)
                    defaults.Add($"{XAssetDatabase.AssetTypeName(asset.Type)} '{bare}'");
                else
                    byZone[live.DefiningZone ?? "?"] = byZone.GetValueOrDefault(live.DefiningZone ?? "?") + 1;
            }
            if (byZone.Count == 0 && defaults.Count == 0)
                continue;
            Console.WriteLine($"    {zone.Name} references resolved: {string.Join(", ", byZone.Select(kv => $"{kv.Key}={kv.Value}"))}" +
                $"; default stubs {defaults.Count}");
            var byType = defaults.GroupBy(d => d[..d.IndexOf(' ')]).Select(g => $"{g.Key}={g.Count()}");
            if (defaults.Count > 0)
                Console.WriteLine($"      default stubs by type: {string.Join(", ", byType)}");
            foreach (string d in defaults.Take(verbose ? int.MaxValue : 25))
                Console.WriteLine($"      default stub {d}");
            if (!verbose && defaults.Count > 25)
                Console.WriteLine($"      ... {defaults.Count - 25} more default stubs (--verbose lists them)");
        }
        return failures;
    }

    // Definitions of the zones that are not the live entry (a zone of higher priority defines the same name).
    static void PrintInactive(XAssetDatabase database, IEnumerable<LoadedZone> zones)
    {
        foreach (var zone in zones)
        {
            var inactive = zone.Assets.Where(a => !a.IsReference)
                .Select(a => (Asset: a, Live: database.Find(a.Type, a.Name)))
                .Where(x => x.Live != null && x.Live.DefiningZone != zone.Name)
                .ToArray();
            if (inactive.Length == 0)
                continue;
            Console.WriteLine($"    {zone.Name}: {inactive.Length} definitions not live: " +
                string.Join(", ", inactive.GroupBy(x => x.Live!.DefiningZone).Select(g => $"{g.Key}={g.Count()}")));
            // A definition another zone of the same level overrides (the faction zones load after the map at its
            // priority): which definition is live.
            var levelNames = zones.Select(z => z.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var (asset, live) in inactive.Where(x => levelNames.Contains(x.Live!.DefiningZone!)).OrderBy(x => x.Asset.Type).ThenBy(x => x.Asset.Name, StringComparer.Ordinal))
                Console.WriteLine($"      {XAssetDatabase.AssetTypeName(asset.Type)} '{asset.Name}': live definition from {live!.DefiningZone}");
        }
    }

    // Definitions the level's zones share (the map and its faction zones): every zone that defines the name, and the
    // zone whose definition is live.
    static void PrintShared(XAssetDatabase database, IReadOnlyList<LoadedZone> zones)
    {
        var definers = new Dictionary<(XAssetType Type, string Name), List<string>>();
        foreach (var zone in zones)
        {
            foreach (var asset in zone.Assets.Where(a => !a.IsReference))
            {
                var key = (asset.Type, asset.Name.ToLowerInvariant());
                if (!definers.TryGetValue(key, out var list))
                    definers.Add(key, list = []);
                list.Add(zone.Name);
            }
        }
        var shared = definers.Where(kv => kv.Value.Count > 1).OrderBy(kv => kv.Key.Type).ThenBy(kv => kv.Key.Item2, StringComparer.Ordinal).ToArray();
        Console.WriteLine($"    definitions shared by level zones: {shared.Length}");
        foreach (var ((type, name), list) in shared)
        {
            var live = database.Find(type, name);
            Console.WriteLine($"      {XAssetDatabase.AssetTypeName(type)} '{name}' [{string.Join(", ", list)}]: live from {live?.DefiningZone ?? "?"}");
        }
    }

    static string RawFileText(XAssetDatabase database, uint header)
    {
        var memory = database.Memory;
        int length = memory.I32(header + L.RawFile.len);
        uint buffer = memory.U32(header + L.RawFile.buffer);
        if (buffer == 0 || length <= 0)
            return "";
        return System.Text.Encoding.Latin1.GetString(memory.Span(buffer, Math.Min(length, 600)));
    }

    static string Packs(string install, T6ImageSource source) =>
        string.Join(", ", source.Slots().Select(s => $"{s.Slot}:{Path.GetFileName(s.Pack.Path)}(p{s.Pack.Priority},r{s.RefCount})"));

    static string PackNames(T6ImageSource source) =>
        string.Join(", ", source.Slots().Select(s => $"{s.Slot}:{Path.GetFileName(s.Pack.Path)}"));

    static long Managed() => GC.GetTotalMemory(true);

    static string Mib(long bytes) => $"{bytes / 1048576.0:F1} MiB";
}
