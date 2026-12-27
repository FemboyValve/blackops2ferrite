using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ferrite.Managed;
using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.Gsc;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests gsc-asset: the T6Content.Script custom asset type's pure side (Ferrite/GscScriptAsset.cs).
///   gsc-asset &lt;install&gt; [map] [--zm &lt;map&gt; &lt;group&gt;] [--standin &lt;file&gt;]
///       Loads the MP resident zones and the map's level zones (default mp_raid; with --zm the Zombies profile, its
///       resident zones and LoadZombiesLevelFastFiles), builds GscScriptMetadata for every ScriptParseTree, and checks:
///       every compiled payload round-trips through GscScriptCodec (name, export / import / include counts equal
///       GscObj), every metadata document fits the 256 KiB CUS0 cap (and reports truncation), every PackagePath is
///       unique with segments in [A-Za-z0-9_-]+. With --standin the stand-in object builds with notRetail: true.
///       Engine-free (no editor). Prints the census.
/// </summary>
internal static class GscAssetCommand
{
    const int Cus0MetadataCap = 256 * 1024;

    static int failures_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"FAIL {what}");
        }
    }

    public static int Run(string[] args)
    {
        string? standin = null, zmMap = null, zmGroup = null;
        var positional = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--standin" && i + 1 < args.Length)
                standin = args[++i];
            else if (args[i] == "--zm" && i + 2 < args.Length)
            {
                zmMap = args[++i];
                zmGroup = args[++i];
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
                positional.Add(args[i]);
        }
        if (positional.Count < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests gsc-asset <install> [map] [--zm <map> <group>] [--standin <_globallogic.gsc>]");
            return 2;
        }
        string install = positional[0];
        bool zm = zmMap != null;
        string map = zm ? zmMap! : positional.Count > 1 ? positional[1] : "mp_raid";
        string mode = zm ? "zm" : "mp";
        failures_ = 0;

        var profile = zm ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english";
        using var images = new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
        var watch = Stopwatch.StartNew();
        database.LoadMpResidentZones();
        if (zm)
            database.LoadZombiesLevelFastFiles(map, zmGroup!);
        else
            database.LoadMpLevel(map);
        Console.WriteLine($"zones loaded in {watch.ElapsedMilliseconds} ms: {string.Join(", ", database.Zones.Select(z => z.Name))}");

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var perInstance = new SortedDictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
        int objects = 0, truncated = 0, largestMetadata = 0;
        string largestName = "";
        long totalBytes = 0;
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            int len = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || len <= 0)
            {
                Check(false, $"{entry.Name}: no buffer (len {len})");
                continue;
            }
            byte[] bytes = database.Memory.Span(buffer, len).ToArray();
            string? zone = entry.DefiningZone;
            Verify(entry.Name, bytes, zone ?? "", mode, null, false, seen, perInstance, ref objects, ref truncated,
                ref largestMetadata, ref largestName, ref totalBytes);
        }

        if (standin != null)
        {
            byte[] bytes = File.ReadAllBytes(standin);
            JsonObject doc = Verify(zm ? GscScriptMemory.ZombiesStandinAssetName : GscScriptMemory.StandinAssetName, bytes,
                "standin", mode, null, true, seen, perInstance, ref objects, ref truncated, ref largestMetadata,
                ref largestName, ref totalBytes);
            Check(doc["notRetail"]?.GetValue<bool>() == true, "stand-in metadata is flagged notRetail");
            Console.WriteLine($"stand-in: {doc["bytes"]} bytes, {doc["counts"]!["exports"]} exports, {doc["counts"]!["imports"]} imports, notRetail");
        }

        Console.WriteLine($"{objects} script objects, {totalBytes} bytes, {truncated} truncated metadata documents");
        foreach (var (instance, (count, bytesPerInstance)) in perInstance)
            Console.WriteLine($"  {instance}: {count} objects, {bytesPerInstance} bytes");
        Console.WriteLine($"largest metadata: {largestMetadata} bytes ({largestName})");
        Console.WriteLine(failures_ == 0 ? "gsc-asset checks passed" : $"{failures_} gsc-asset check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }

    static JsonObject Verify(string assetName, byte[] bytes, string zone, string mode, string? map, bool notRetail,
        Dictionary<string, string> seen, SortedDictionary<string, (int Count, long Bytes)> perInstance, ref int objects,
        ref int truncated, ref int largestMetadata, ref string largestName, ref long totalBytes)
    {
        JsonObject doc;
        try
        {
            doc = GscScriptMetadata.Build(assetName, bytes, zone, mode, map, notRetail);
        }
        catch (InvalidDataException e)
        {
            Check(false, $"{assetName}: {e.Message}");
            return new JsonObject();
        }
        ++objects;
        totalBytes += bytes.Length;
        string instance = GscScriptMetadata.Instance(assetName);
        perInstance.TryGetValue(instance, out var tally);
        perInstance[instance] = (tally.Count + 1, tally.Bytes + bytes.Length);

        int encoded = GscScriptMetadata.Encoded(doc);
        Check(encoded <= Cus0MetadataCap, $"{assetName}: metadata {encoded} bytes exceeds the CUS0 cap");
        if (doc["truncated"] != null)
        {
            ++truncated;
            Console.WriteLine($"  truncated metadata: {assetName} ({doc["truncated"]!.ToJsonString()})");
        }
        if (encoded > largestMetadata)
        {
            largestMetadata = encoded;
            largestName = assetName;
        }

        // Codec round trip against GscObj.Parse.
        GscObj obj = GscObj.Parse(bytes);
        using JsonDocument metadata = JsonDocument.Parse(doc.ToJsonString());
        var header = new CustomAssetHeader(GscScript.TypeId, 1, GscScript.PayloadFormatCompiled, bytes.Length,
            metadata.RootElement.Clone(), []);
        GscScript script = new GscScriptCodec().Decode(header, bytes);
        Check(script.Name == obj.Name, $"{assetName}: codec name '{script.Name}' vs '{obj.Name}'");
        Check(script.Exports.Count == obj.Exports.Count, $"{assetName}: codec exports {script.Exports.Count} vs {obj.Exports.Count}");
        Check(script.Imports.Count == obj.Imports.Count, $"{assetName}: codec imports {script.Imports.Count} vs {obj.Imports.Count}");
        Check(script.Includes.Count == obj.Includes.Count, $"{assetName}: codec includes {script.Includes.Count} vs {obj.Includes.Count}");
        Check(script.Object.AsSpan().SequenceEqual(bytes), $"{assetName}: codec payload differs");
        Check(script.CsegSize == obj.Header.CsegSize && script.SourceCrc == obj.Header.SourceCrc, $"{assetName}: codec header numbers");
        if (doc["counts"] is JsonObject counts)
            Check(counts["exports"]!.GetValue<int>() == obj.Exports.Count && counts["imports"]!.GetValue<int>() == obj.Imports.Count,
                $"{assetName}: metadata counts");

        // The source payload format decodes to text and refuses invalid UTF-8.
        const string source = "main()\n{\n}\n";
        var sourceHeader = new CustomAssetHeader(GscScript.TypeId, 1, GscScript.PayloadFormatSource, source.Length,
            default, []);
        if (assetName == GscScriptMemory.StandinAssetName)
        {
            Check(new GscScriptCodec().Decode(sourceHeader, Encoding.UTF8.GetBytes(source)).SourceText == source, "source payload decodes");
            bool refused = false;
            try { new GscScriptCodec().Decode(sourceHeader, [0xff, 0xfe]); }
            catch (Exception e) when (e is DecoderFallbackException or ArgumentException) { refused = true; }
            Check(refused, "invalid UTF-8 source is refused");
            refused = false;
            try { new GscScriptCodec().Decode(sourceHeader with { PayloadFormat = 3 }, []); }
            catch (InvalidDataException) { refused = true; }
            Check(refused, "unknown payload format is refused");
        }

        string path = GscScriptMetadata.PackagePath("/Game/T6/Scripts", mode, assetName);
        foreach (string segment in path["/Game/T6/Scripts/".Length..].Split('/'))
            Check(Regex.IsMatch(segment, "^[A-Za-z0-9_-]+$"), $"{assetName}: path segment '{segment}'");
        // Case-insensitive: package paths are compared that way by the content registry.
        if (!seen.TryAdd(path.ToLowerInvariant(), assetName))
            Check(false, $"{assetName}: package path {path} also used by {seen[path.ToLowerInvariant()]}");
        return doc;
    }
}
