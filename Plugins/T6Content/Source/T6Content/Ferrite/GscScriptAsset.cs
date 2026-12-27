using System.Text;
using System.Text.Json.Nodes;
using Ferrite.Managed;
using T6.Content.Gsc;

namespace T6.Content.FerriteUi;

// ============================================================================
// The T6Content.Script custom asset type (T6Content.femplugin AssetTypes[]): one asset per ScriptParseTree object.
//   payload format 1: the exact GSC_OBJ bytes (ScriptParseTree.buffer[len]), as the install carries them;
//   payload format 2: UTF-8 .gsc/.csc source text (display only; there is no compiler).
// GscScriptMetadata builds the CUS0 metadata document (every field read from the GSC_OBJ tables as GscObj.Parse decodes
// them) and the package path; GscScriptCodec is the World.CustomAssets runtime reader. This file is the Ferrite-facing
// side; Gsc/ itself stays Ferrite-free (T6GscVmContract.md).
// ============================================================================

/// <summary>One function a script defines (GSC_EXPORT_ITEM).</summary>
public sealed record GscScriptExport(string Name, uint Checksum, uint Address, byte ParamCount, byte Flags);

/// <summary>One call-site group the linker resolves (GSC_IMPORT_ITEM); <see cref="Kind"/> is flags &amp; 0xf.</summary>
public sealed record GscScriptImport(string Name, string Namespace, byte ParamCount, byte Flags, int Kind, bool IsDevCall, int Sites);

/// <summary>The decoded <c>T6Content.Script</c>: a compiled GSC_OBJ with its tables, or script source text.</summary>
public sealed record GscScript
{
    /// <summary>The custom asset type id declared in <c>T6Content.femplugin</c>.</summary>
    public const string TypeId = "T6Content.Script";

    /// <summary>Payload format 1: the GSC_OBJ bytes.</summary>
    public const uint PayloadFormatCompiled = 1;

    /// <summary>Payload format 2: UTF-8 source text.</summary>
    public const uint PayloadFormatSource = 2;

    /// <summary>The payload format this value was decoded from.</summary>
    public uint PayloadFormat { get; init; }

    /// <summary>Compiled: the GSC_OBJ bytes, unmodified. Empty for source.</summary>
    public byte[] Object { get; init; } = [];

    /// <summary>Compiled: the script's own name (GSC_OBJ.name), e.g. <c>maps/mp/gametypes/_globallogic</c>.</summary>
    public string Name { get; init; } = "";

    public IReadOnlyList<string> Includes { get; init; } = [];
    public IReadOnlyList<GscScriptExport> Exports { get; init; } = [];
    public IReadOnlyList<GscScriptImport> Imports { get; init; } = [];

    // GSC_OBJ header numbers.
    public uint SourceCrc { get; init; }
    public uint CsegOffset { get; init; }
    public uint CsegSize { get; init; }
    public byte Flags { get; init; }
    public int StringTableFixupCount { get; init; }
    public int FixupCount { get; init; }
    public int AnimtreeCount { get; init; }
    public int ProfileCount { get; init; }

    /// <summary>Source: the script text. Null for compiled.</summary>
    public string? SourceText { get; init; }

    public bool IsCompiled => PayloadFormat == PayloadFormatCompiled;
}

/// <summary>Pure helpers shared by the importers and the census test: the CUS0 metadata document and the package path.</summary>
public static class GscScriptMetadata
{
    /// <summary>CUS0 metadata is capped at 256 KiB by the container; leave headroom.</summary>
    public const int MaxEncodedBytes = 200 * 1024;

    public const int Schema = 1;

    /// <summary>"server" (.gsc), "client" (.csc) or "other" (zones also carry objects under other names).</summary>
    public static string Instance(string assetName) =>
        assetName.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase) ? "server" :
        assetName.EndsWith(".csc", StringComparison.OrdinalIgnoreCase) ? "client" : "other";

    /// <summary>Replaces anything outside <c>[A-Za-z0-9_-]</c> with <c>_</c> (asset names allow only those).</summary>
    public static string Sanitize(string segment)
    {
        if (segment.Length == 0)
            return "_";
        var sb = new StringBuilder(segment.Length);
        foreach (char c in segment)
            sb.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' ? c : '_');
        return sb.ToString();
    }

    /// <summary><c>&lt;root&gt;/&lt;MP|ZM&gt;/&lt;Server|Client|Other&gt;/&lt;script path without .gsc/.csc&gt;</c>, every segment sanitized.</summary>
    public static string PackagePath(string root, string mode, string assetName)
    {
        string instance = Instance(assetName);
        string stem = instance == "other" ? assetName : assetName[..^4];
        var sb = new StringBuilder(root.TrimEnd('/'));
        sb.Append('/').Append(string.Equals(mode, "zm", StringComparison.OrdinalIgnoreCase) ? "ZM" : "MP");
        sb.Append('/').Append(instance switch { "server" => "Server", "client" => "Client", _ => "Other" });
        foreach (string segment in stem.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            sb.Append('/').Append(Sanitize(segment));
        return sb.ToString();
    }

    /// <summary>Builds the metadata document of a compiled object (truncation drops imports, then exports).
    /// Throws <see cref="InvalidDataException"/> when <paramref name="bytes"/> is not a GSC_OBJ.</summary>
    public static JsonObject Build(string assetName, ReadOnlySpan<byte> bytes, string zone, string mode, string? map, bool notRetail)
    {
        byte[] buffer = bytes.ToArray();
        GscObj obj = GscObj.Parse(buffer);
        GscObjHeader h = obj.Header;
        var exports = new JsonArray();
        foreach (GscExport e in obj.Exports)
            exports.Add(new JsonObject
            {
                ["name"] = e.Name, ["params"] = e.ParamCount, ["flags"] = e.Flags, ["address"] = e.Address,
                ["checksum"] = Hex(e.Checksum),
            });
        var imports = new JsonArray();
        foreach (GscImport i in obj.Imports)
            imports.Add(new JsonObject
            {
                ["name"] = i.Name, ["namespace"] = i.Namespace, ["params"] = i.ParamCount, ["kind"] = i.Kind.ToString(),
                ["dev"] = i.IsDevCall, ["sites"] = i.Addresses.Length,
            });
        var includes = new JsonArray();
        foreach (string inc in obj.Includes)
            includes.Add(inc);

        var doc = new JsonObject
        {
            ["schema"] = Schema,
            ["assetName"] = assetName,
            ["instance"] = Instance(assetName),
            ["mode"] = string.Equals(mode, "zm", StringComparison.OrdinalIgnoreCase) ? "zm" : "mp",
            ["zone"] = zone,
            ["map"] = map,
            ["notRetail"] = notRetail,
            ["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer)).ToLowerInvariant(),
            ["bytes"] = buffer.Length,
            ["sourceCrc"] = Hex(h.SourceCrc),
            ["flags"] = h.Flags,
            ["csegOffset"] = h.CsegOffset,
            ["csegSize"] = h.CsegSize,
            ["includes"] = includes,
            ["exports"] = exports,
            ["imports"] = imports,
            ["counts"] = new JsonObject
            {
                ["exports"] = obj.Exports.Count, ["imports"] = obj.Imports.Count, ["includes"] = obj.Includes.Count,
                ["stringTableFixups"] = h.StringTableFixupCount, ["fixups"] = h.FixupCount, ["animtrees"] = h.AnimtreeCount,
                ["profile"] = h.ProfileCount,
            },
        };
        var truncated = new JsonArray();
        if (Encoded(doc) > MaxEncodedBytes)
        {
            doc.Remove("imports");
            truncated.Add("imports");
        }
        if (Encoded(doc) > MaxEncodedBytes)
        {
            doc.Remove("exports");
            truncated.Add("exports");
        }
        if (truncated.Count > 0)
            doc["truncated"] = truncated;
        return doc;
    }

    /// <summary>The UTF-8 size of the document as the importer will encode it.</summary>
    public static int Encoded(JsonObject doc) => Encoding.UTF8.GetByteCount(doc.ToJsonString());

    static string Hex(uint v) => $"0x{v:x8}";
}

/// <summary>Decodes a <c>T6Content.Script</c> payload for <c>World.CustomAssets.Load&lt;GscScript&gt;</c>.</summary>
[CustomAssetCodec(GscScript.TypeId)]
public sealed class GscScriptCodec : ICustomAssetCodec<GscScript>
{
    /// <inheritdoc />
    public GscScript Decode(in CustomAssetHeader header, ReadOnlySpan<byte> payload)
    {
        switch (header.PayloadFormat)
        {
            case GscScript.PayloadFormatCompiled:
            {
                GscObj obj = GscObj.Parse(payload.ToArray());
                GscObjHeader h = obj.Header;
                return new GscScript
                {
                    PayloadFormat = GscScript.PayloadFormatCompiled,
                    Object = obj.Buffer,
                    Name = obj.Name,
                    Includes = obj.Includes,
                    Exports = [.. obj.Exports.Select(e => new GscScriptExport(e.Name, e.Checksum, e.Address, e.ParamCount, e.Flags))],
                    Imports = [.. obj.Imports.Select(i => new GscScriptImport(i.Name, i.Namespace, i.ParamCount, i.Flags,
                        (int)i.Kind, i.IsDevCall, i.Addresses.Length))],
                    SourceCrc = h.SourceCrc, CsegOffset = h.CsegOffset, CsegSize = h.CsegSize, Flags = h.Flags,
                    StringTableFixupCount = h.StringTableFixupCount, FixupCount = h.FixupCount,
                    AnimtreeCount = h.AnimtreeCount, ProfileCount = h.ProfileCount,
                };
            }
            case GscScript.PayloadFormatSource:
                return new GscScript
                {
                    PayloadFormat = GscScript.PayloadFormatSource,
                    SourceText = new UTF8Encoding(false, true).GetString(payload),
                };
            default:
                throw new InvalidDataException($"T6Content.Script payload format {header.PayloadFormat} is not known");
        }
    }
}
