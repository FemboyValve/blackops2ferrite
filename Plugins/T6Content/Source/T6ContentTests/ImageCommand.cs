using System.Diagnostics;
using T6.Content;
using T6.Content.Loader;

// images <install> [map ...] [--all] [--no-world] [--dump <dir>] [--dump-count <n>] [--verbose]
// Loads the retail multiplayer resident zones into one XAssetDatabase (their IPAK packs registered as they load),
// then each map as a level on top of them. Per map: the materials the map zone lists (definitions and ','
// references, resolved) plus the materials its extracted world draws with (unless --no-world), and every colour
// image they name (every Image asset the map zone lists with --all), decoded from the database's live GfxImage.
// Prints per-source / per-format counts, which zone defines the images, the images and materials served by a
// default stub, and failures; exits non-zero on any failure. Without maps: every zone/all/mp_*.ff map. --dump writes
// a few decoded images per map as 32-bit TGA files.
internal static class ImageCommand
{
    static int DumpPerZone = 6;

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        bool all = false, withWorld = true;
        bool zombies = false, inspection = false;
        string? group = null;
        string? dumpDir = null;
        for (int i = 0; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--mode=zombies": zombies = true; break;
                case "--inspection": inspection = true; break;
                case "--all":
                    all = true;
                    break;
                case "--no-world":
                    withWorld = false;
                    break;
                case "--dump":
                    dumpDir = args[++i];
                    break;
                case "--verbose":
                    Stats.Verbose = true;
                    break;
                case "--dump-count":
                    DumpPerZone = int.Parse(args[++i]);
                    break;
                default:
                    if (args[i].StartsWith("--group=", StringComparison.Ordinal))
                    { group = args[i][8..]; break; }
                    positional.Add(args[i]);
                    break;
            }
        }
        if (positional.Count < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests images <install> [map ...] [--all] [--no-world] [--dump <dir>] [--verbose]");
            return 2;
        }
        string install = positional[0];
        string[] maps = positional.Count > 1 ? [.. positional.Skip(1)] : zombies ? [] : WorldCommand.Maps(install);
        if ((zombies && (!inspection || maps.Length == 0)) || (!zombies && group is not null) ||
            maps.Any(m => m.StartsWith("--") || m.StartsWith("zm_", StringComparison.Ordinal) != zombies))
        {
            Console.Error.WriteLine("Zombies images require explicit maps and --mode=zombies --inspection [--group=<group>]");
            return 2;
        }
        if (dumpDir != null)
            Directory.CreateDirectory(dumpDir);

        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english";
        using var source = inspection ? T6ImageSource.ForStaticInspection(install, language, profile) : new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = source };
        if (inspection) database.ConfigureClientSoundAssetRegistration(false);
        var watch = Stopwatch.StartNew();
        database.LoadMpResidentZones();
        Console.WriteLine($"resident zones loaded in {watch.ElapsedMilliseconds} ms; packs [{Packs(install, source)}]");

        int failedZones = 0;
        var totals = new Stats();
        foreach (string map in maps)
        {
            var stats = new Stats();
            try
            {
                RunZone(database, source, install, map, all, withWorld, dumpDir, stats, inspection, group);
            }
            catch (Exception e)
            {
                stats.Failures.Add($"zone: {e.GetType().Name}: {e.Message}");
            }
            stats.Print(map);
            totals.Add(stats);
            if (stats.Failures.Count > 0)
                ++failedZones;
        }
        if (maps.Length > 1)
            totals.Print($"TOTAL ({maps.Length} maps, {failedZones} with failures)");
        return failedZones == 0 ? 0 : 1;
    }

    static string Packs(string install, T6ImageSource source) =>
        string.Join(", ", source.Slots().Select(s =>
            $"{s.Slot}:{Path.GetRelativePath(install, s.Pack.Path)}(p{s.Pack.Priority},r{s.RefCount},{s.Pack.IndexCount})"));

    static void RunZone(XAssetDatabase database, T6ImageSource source, string install, string map, bool all,
        bool withWorld, string? dumpDir, Stats stats, bool inspection = false, string? group = null)
    {
        var watch = Stopwatch.StartNew();
        var zone = database.ModeProfile.IsZombies ? database.LoadZombiesInspectionLevel(map, group) : database.LoadMpLevel(map);
        stats.LoadMilliseconds = watch.ElapsedMilliseconds;

        // Materials: the zone's list, plus what the world draws.
        var analyses = T6MaterialExtractor.Analyze(zone);
        if (withWorld)
        {
            var world = inspection ? T6WorldExtractor.ExtractInspection(zone, map, source, out _) : T6WorldExtractor.Extract(zone, map);
            var listed = analyses.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var drawn = world.DrawnMaterials.Where(m => !listed.Contains(m)).ToArray();
            stats.WorldOnlyMaterials = drawn.Length;
            analyses.AddRange(T6MaterialExtractor.Analyze(database, drawn));
        }
        stats.Materials = analyses.Count(a => a.Technique >= 0);
        foreach (var a in analyses)
        {
            stats.Count(stats.Techniques, a.Technique < 0 ? "none" : a.Technique.ToString());
            stats.Count(stats.Policy, a.Translucent ? "translucent" : "opaque");
            stats.Count(stats.Policy, $"atest {a.AlphaTest:x}{(a.Translucent ? " (translucent)" : "")}");
            stats.Count(stats.Policy, $"cull {a.Cull}");
            if (database.IsDefault(XAssetType.Material, a.Name))
                stats.DefaultMaterials.Add(a.Name);
            if (a.Technique < 0)
                stats.Notes.Add($"material without lit/emissive technique: {a.Name}");
            if (a.Cull == T6MaterialExtractor.CullMode.Front)
                stats.Notes.Add($"front-culled material: {a.Name}");
            if (a.ColorImage == null)
                stats.Count(stats.Policy, "no colour map");
            int colorMaps = a.Textures.Count(t => t.Semantic == T6MaterialExtractor.SemanticColorMap);
            if (colorMaps > 1)
            {
                stats.Count(stats.Policy, $"{colorMaps} COLOR_MAP textures");
                stats.Notes.Add($"multi COLOR_MAP {a.Name} (tech {a.Technique}): " + string.Join(" ", a.Textures.Select(t => $"{t.NameHash:x8}/s{t.Semantic}/{t.Image}")));
            }
            if (colorMaps == 0)
                stats.Notes.Add($"no COLOR_MAP {a.Name} (tech {a.Technique}): " + string.Join(" ", a.Textures.Select(t => $"{t.NameHash:x8}/s{t.Semantic}/{t.Image}")));
        }

        stats.IpakRead = string.Join(",", database.IpakReadValues(zone.Name));
        stats.Packs = Packs(install, source);

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in analyses)
        {
            if (a.Technique >= 0 && a.ColorImage != null)
                names.Add(a.ColorImage);
        }
        if (all)
        {
            foreach (var image in zone.OfType(XAssetType.Image))
                names.Add(image.IsReference ? image.Name[1..] : image.Name);
        }

        int dumped = 0;
        foreach (string name in names)
        {
            try
            {
                var asset = database.Find(XAssetType.Image, name);
                if (asset is { IsDefault: true })
                    stats.DefaultImages.Add(name);
                else if (asset != null)
                    stats.Count(stats.Defining, asset.DefiningZone == map ? "(map)" : asset.DefiningZone ?? "?");
                var loaded = source.Load(database, name);
                if (loaded.Image == null)
                {
                    stats.Count(stats.Sources, loaded.Origin.ToString());
                    if (loaded.Origin == T6ImageSource.Origin.Missing)
                        stats.Missing.Add(name);
                    continue;
                }
                stats.Count(stats.Sources, loaded.Origin.ToString());
                stats.Count(stats.Formats, $"{loaded.Origin} {T6ImagePixelsName(loaded.Dxgi)}");
                stats.Decoded++;
                if (dumpDir != null && dumped < DumpPerZone && loaded.Image.Width >= 64 && name.Length > 0 && !name.StartsWith('$'))
                {
                    string file = Path.Combine(dumpDir, $"{map}__{Sanitize(name)}.tga");
                    WriteTga(file, loaded.Image);
                    ++dumped;
                }
            }
            catch (Exception e)
            {
                stats.Failures.Add($"{name}: {e.GetType().Name}: {e.Message}");
            }
        }
        stats.Images = names.Count;
        stats.Milliseconds = watch.ElapsedMilliseconds;
    }

    static string T6ImagePixelsName(int dxgi) => T6ImagePixels.Name(dxgi);

    static string Sanitize(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_'));

    // Uncompressed 32-bit true-colour TGA, top-left origin (image descriptor 0x28: 8 alpha bits, top-to-bottom).
    static void WriteTga(string path, T6DecodedImage image)
    {
        var header = new byte[18];
        header[2] = 2;
        header[12] = (byte)image.Width;
        header[13] = (byte)(image.Width >> 8);
        header[14] = (byte)image.Height;
        header[15] = (byte)(image.Height >> 8);
        header[16] = 32;
        header[17] = 0x28;
        var bgra = new byte[image.Rgba.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = image.Rgba[i + 2];
            bgra[i + 1] = image.Rgba[i + 1];
            bgra[i + 2] = image.Rgba[i];
            bgra[i + 3] = image.Rgba[i + 3];
        }
        using var file = File.Create(path);
        file.Write(header);
        file.Write(bgra);
    }

    sealed class Stats
    {
        public static bool Verbose;
        public int Materials;
        public int WorldOnlyMaterials;
        public int Images;
        public int Decoded;
        public long Milliseconds;
        public long LoadMilliseconds;
        public string IpakRead = "";
        public string Packs = "";
        public readonly SortedDictionary<string, int> Techniques = new();
        public readonly SortedDictionary<string, int> Policy = new();
        public readonly SortedDictionary<string, int> Sources = new();
        public readonly SortedDictionary<string, int> Formats = new();
        public readonly SortedDictionary<string, int> Defining = new();
        public readonly SortedSet<string> DefaultImages = new(StringComparer.OrdinalIgnoreCase);
        public readonly SortedSet<string> DefaultMaterials = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Missing = [];
        public readonly List<string> Notes = [];
        public readonly List<string> Failures = [];

        public void Count(SortedDictionary<string, int> d, string key) => d[key] = d.GetValueOrDefault(key) + 1;

        public void Add(Stats o)
        {
            Materials += o.Materials;
            WorldOnlyMaterials += o.WorldOnlyMaterials;
            Images += o.Images;
            Decoded += o.Decoded;
            Milliseconds += o.Milliseconds;
            LoadMilliseconds += o.LoadMilliseconds;
            DefaultImages.UnionWith(o.DefaultImages);
            DefaultMaterials.UnionWith(o.DefaultMaterials);
            foreach (var (d, s) in new[] { (Techniques, o.Techniques), (Policy, o.Policy), (Sources, o.Sources), (Formats, o.Formats), (Defining, o.Defining) })
            {
                foreach (var (k, v) in s)
                    d[k] = d.GetValueOrDefault(k) + v;
            }
            Missing.AddRange(o.Missing);
            Failures.AddRange(o.Failures);
        }

        public void Print(string title)
        {
            Console.WriteLine($"{(Failures.Count == 0 ? "OK  " : "FAIL")} {title}: {Materials} materials ({WorldOnlyMaterials} only drawn by the world), " +
                $"{Decoded}/{Images} images decoded, {Missing.Count} without pixels, {DefaultImages.Count} default-stub images, " +
                $"{DefaultMaterials.Count} default-stub materials, level load {LoadMilliseconds} ms, {Milliseconds} ms");
            if (IpakRead.Length > 0 || Packs.Length > 0)
                Console.WriteLine($"     ipak_read [{IpakRead}] packs [{Packs}]");
            Console.WriteLine($"     techniques {Join(Techniques)}");
            Console.WriteLine($"     policy     {Join(Policy)}");
            Console.WriteLine($"     sources    {Join(Sources)}");
            Console.WriteLine($"     formats    {Join(Formats)}");
            Console.WriteLine($"     defined by {Join(Defining)}");
            foreach (string d in DefaultImages)
                Console.WriteLine($"     default-stub image    {d}");
            foreach (string d in DefaultMaterials)
                Console.WriteLine($"     default-stub material {d}");
            foreach (string m in Missing.Take(Verbose ? int.MaxValue : 10))
                Console.WriteLine($"     missing    {m}");
            if (!Verbose && Missing.Count > 10)
                Console.WriteLine($"     missing    ... {Missing.Count - 10} more");
            foreach (string n in Notes.Take(Verbose ? int.MaxValue : 10))
                Console.WriteLine($"     note       {n}");
            if (!Verbose && Notes.Count > 10)
                Console.WriteLine($"     note       ... {Notes.Count - 10} more");
            foreach (string f in Failures.Take(Verbose ? int.MaxValue : 20))
                Console.WriteLine($"     FAILURE    {f}");
            if (!Verbose && Failures.Count > 20)
                Console.WriteLine($"     FAILURE    ... {Failures.Count - 20} more");
        }

        static string Join(SortedDictionary<string, int> d) => string.Join(", ", d.Select(kv => $"{kv.Key}={kv.Value}"));
    }
}
