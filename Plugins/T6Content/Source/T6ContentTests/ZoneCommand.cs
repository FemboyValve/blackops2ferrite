using T6.Content.Loader;

// Loads every fastfile in a directory (or one file) through the full retail asset walk and reports completion.
internal static class ZoneCommand
{
    public static int Run(string[] args)
    {
        string target = args[0];
        // --names[=TYPE]: also list every loaded asset (type and name), optionally of one XAssetType.
        string? names = args.Skip(1).FirstOrDefault(a => a.StartsWith("--names", StringComparison.Ordinal));
        XAssetType? namesType = names is { Length: > 8 } ? Enum.Parse<XAssetType>(names[8..]) : null;
        // --rawfile-strings=TEXT: the printable strings of every RawFile (the UI Lua chunks) whose bytes contain TEXT.
        string? rawStrings = args.Skip(1).FirstOrDefault(a => a.StartsWith("--rawfile-strings=", StringComparison.Ordinal))?["--rawfile-strings=".Length..];
        var paths = Directory.Exists(target) ? Directory.EnumerateFiles(target, "*.ff").Order().ToArray() : [target];
        int failures = 0;
        foreach (var path in paths)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var zone = DbLoad.Load(path);
                Console.WriteLine($"{(zone.Complete ? "OK  " : "FAIL")} {Path.GetFileName(path),-36} {zone.AssetsLoaded}/{zone.AssetsDeclared} {watch.ElapsedMilliseconds} ms {zone.StoppedReason}");
                if (names != null)
                    foreach (var asset in zone.Assets.Where(asset => namesType == null || asset.Type == namesType))
                        Console.WriteLine($"  {asset.Type} {asset.Name}");
                if (rawStrings != null)
                    foreach (var asset in zone.Assets.Where(asset => asset.Type == XAssetType.RawFile))
                    {
                        int length = (int)zone.U32(asset.Header + T6.Content.Loader.L.RawFile.len);
                        uint buffer = zone.U32(asset.Header + T6.Content.Loader.L.RawFile.buffer);
                        if (length <= 0 || buffer == 0) continue;
                        byte[] bytes = zone.Bytes(buffer, length).ToArray();
                        string text = System.Text.Encoding.Latin1.GetString(bytes);
                        if (!text.Contains(rawStrings, StringComparison.Ordinal)) continue;
                        Console.WriteLine($"  RawFile {asset.Name} ({length} bytes):");
                        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "[\x20-\x7e]{3,}"))
                            Console.WriteLine($"    {m.Index,6} {m.Value}");
                    }
                if (!zone.Complete)
                    ++failures;
            }
            catch (Exception e)
            {
                ++failures;
                Console.WriteLine($"FAIL {Path.GetFileName(path),-36} {e.GetType().Name}: {e.Message}");
            }
        }
        Console.WriteLine($"{paths.Length - failures}/{paths.Length} zones complete");
        return failures == 0 ? 0 : 1;
    }
}
