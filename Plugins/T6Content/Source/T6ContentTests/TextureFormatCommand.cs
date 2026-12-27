using System.Diagnostics;
using T6.Content;
using T6.Content.Loader;

// texture-formats <install> [map ...]: the authored storage of every image the multiplayer levels register -- the
// evidence behind TJ01's format coverage (T6TextureContainer). Each map loads as a level over the resident zones; every
// Image asset of the database (each name once, across all maps) is read as T6AuthoredImage (no decoding) and counted
// by source, DXGI format and dimension, with the refused representations (volume images, sRGB formats, IWI half-float)
// and the non-power-of-two chains whose descriptor walk is longer than the texture D3D creates. Exits non-zero when an
// image fails for any reason other than an explicitly refused representation.
internal static class TextureFormatCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests texture-formats <install> [map ...]");
            return 2;
        }
        string install = args[0];
        string[] maps = args.Length > 1 ? args[1..] : WorldCommand.Maps(install);
        string language = TestInstall.Language(install);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var formats = new SortedDictionary<string, (int Count, long Bytes, long Rgba)>(StringComparer.Ordinal);
        var refused = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var failed = new List<string>();
        int npot = 0, overlong = 0, missing = 0, total = 0, fewerLevels = 0, equivalent = 0;
        var overlongExamples = new List<string>();
        var watch = Stopwatch.StartNew();
        foreach (string map in maps)
        {
            // One database per map: each level sees exactly the resident zones plus its own batch.
            using var source = new T6ImageSource(install, language);
            using var database = new XAssetDatabase(install, language) { PackRegistry = source };
            database.LoadMpResidentZones();
            database.LoadMpLevel(map);
            foreach (var entry in database.AssetsOfType(XAssetType.Image))
            {
                string name = entry.Name.TrimStart(',');
                if (!seen.Add(name))
                    continue;
                ++total;
                var live = database.Find(XAssetType.Image, name)!;
                byte mapType = database.Memory.U8(live.Header + L.GfxImage.mapType);
                var load = database.TextureLoad(live.Header);
                string origin = load is { Data.Length: > 0 } ? "fastfile" : "iwi";
                try
                {
                    var image = source.LoadAuthored(database, name, mapType == 5);
                    if (image is null)
                    {
                        ++missing;
                        continue;
                    }
                    string key = $"{origin} {T6ImagePixels.Name(image.Dxgi)} {(image.Cube ? "cube" : "2d")}";
                    formats.TryGetValue(key, out var prior);
                    // What the provider published before: level 0 of every face expanded to RGBA8.
                    long rgba = (long)image.Width * image.Height * 4 * image.Faces;
                    formats[key] = (prior.Count + 1, prior.Bytes + image.SourceBytes, prior.Rgba + rgba);
                    // The authored level 0 is the bytes the established decode path reads: the first images of each
                    // kind decode to exactly its RGBA8.
                    if (prior.Count < 3)
                    {
                        byte[] authored = T6ImagePixels.ToRgba8(image.Dxgi, image.Subresource(0, 0).Span, image.Width, image.Height);
                        byte[]? established = image.Cube ? source.DecodeCube(database, name)?.Faces[0] : source.Decode(database, name)?.Rgba;
                        if (established is null || !authored.AsSpan().SequenceEqual(established))
                            failed.Add($"{name} ({map}): authored level 0 differs from the established decode");
                        else
                            ++equivalent;
                    }
                    if ((image.Width & (image.Width - 1)) != 0 || (image.Height & (image.Height - 1)) != 0)
                        ++npot;
                    int chain = T6AuthoredImage.FullChain(image.Width, image.Height);
                    if (image.Levels > chain)
                        failed.Add($"{name} ({map}): {image.Levels} levels exceed the full chain of {image.Width}x{image.Height}");
                    // A mipped chain whose ceil-rounded descriptor walk is one level longer (a second 1x1 level).
                    if (image.Levels == chain && T6AuthoredImage.DescriptorLevels(0, image.Width, image.Height) > chain)
                    {
                        ++overlong;
                        if (overlongExamples.Count < 8)
                            overlongExamples.Add($"{name} {image.Width}x{image.Height}: {chain} of {chain + 1} descriptor levels ({origin})");
                    }
                    if (image.Levels > 1 && image.Levels < chain)
                        ++fewerLevels;
                }
                catch (NotSupportedException error)
                {
                    string reason = error.Message.Replace($"'{name}'", "'*'");
                    if (!refused.TryGetValue(reason, out var names))
                        refused[reason] = names = [];
                    names.Add($"{name} ({map})");
                }
                catch (Exception error)
                {
                    failed.Add($"{name} ({map}): {error.GetType().Name}: {error.Message}");
                }
            }
        }
        Console.WriteLine($"texture-formats: {total} images over {maps.Length} maps in {watch.ElapsedMilliseconds} ms; " +
            $"{missing} without pixels (default texture)");
        foreach (var (key, value) in formats)
            Console.WriteLine($"  {key,-34} {value.Count,6} images {value.Bytes / 1048576.0,9:F1} MiB authored (all levels), " +
                $"{value.Rgba / 1048576.0,9:F1} MiB as RGBA8 level 0");
        Console.WriteLine($"  total {formats.Values.Sum(v => v.Bytes) / 1048576.0:F1} MiB authored, " +
            $"{formats.Values.Sum(v => v.Rgba) / 1048576.0:F1} MiB as RGBA8 level 0");
        Console.WriteLine($"  non-power-of-two: {npot}; descriptor walks one level longer than the created chain: {overlong}; " +
            $"partial chains: {fewerLevels}; level 0 equal to the established RGBA8 decode: {equivalent} sampled images");
        foreach (string example in overlongExamples)
            Console.WriteLine($"    {example}");
        foreach (var (reason, names) in refused)
            Console.WriteLine($"  refused ({names.Count}): {reason}: {string.Join(", ", names.Take(6))}");
        foreach (string failure in failed.Take(40))
            Console.WriteLine($"  FAIL {failure}");
        return failed.Count == 0 ? 0 : 1;
    }
}
