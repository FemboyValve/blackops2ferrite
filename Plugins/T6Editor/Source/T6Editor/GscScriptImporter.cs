using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ferrite.Editor;
using Ferrite.Managed;
using T6.Content.FerriteUi;

namespace T6Editor;

/// <summary>
/// File importer for <c>.gsc</c>/<c>.csc</c> files (dropped, Import..., API, reimport). The host discovers importers on the
/// started plugin's own type, so this lives in a partial of <see cref="T6EditorPlugin"/>.
/// </summary>
public sealed partial class T6EditorPlugin
{
    /// <summary>The importer id recorded in the provenance; it must match the <see cref="AssetImporterAttribute"/> id.</summary>
    public const string ScriptFileImporterId = "T6Editor.Script.import";
    /// <summary>The importer recipe version; bump it when the output for the same source changes.</summary>
    public const int ScriptFileImporterVersion = 1;
    /// <summary>Imports compiled GSC_OBJ files (PayloadFormat 1) and plain source text (PayloadFormat 2) as T6Content.Script assets; also the reimport route of install-imported assets.</summary>
    [AssetImporter(ScriptFileImporterId, ".gsc", ".csc", Version = ScriptFileImporterVersion, ProducesTypes = [GscScript.TypeId],
        DisplayName = "Black Ops II script objects",
        Description = "Imports a compiled GSC_OBJ (or GSC/CSC source text) file as a T6Content.Script asset.")]
    public EditorResult ImportScriptFiles(ImportRequest request)
    {
        var context = Context ?? throw new InvalidOperationException("The plugin is not started.");
        // An install-imported asset records an ArchiveMember source ("zone/all/<zone>.ff:<asset name>") under this same importer id;
        // the host hands that member name back as the request source, so rebuild it from the located install instead of a file.
        if (request.IsReimport && request.ExistingPackage is { } existingPackage &&
            request.Provenance is { Sources: [{ PathKind: "ArchiveMember" } member] })
            return ReimportInstallScript(context, existingPackage, member.Path);
        int imported = 0;
        foreach (string source in request.Sources)
        {
            CustomAssetImportSpec spec;
            try { spec = BuildScriptSpec(source, request, request.TargetPackagePath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException)
            {
                return EditorResult.Failure(EditorStatus.Failed, $"{source}: {error.Message}");
            }
            var result = context.Import.CustomAsset(spec);
            if (!result.IsOk) return EditorResult.Failure(EditorStatus.Failed, $"{source}: {result.Message}");
            ++imported;
        }
        return EditorResult.Success($"Imported {imported} script object(s) into {request.TargetPackagePath}.");
    }

    /// <summary>
    /// Builds the custom asset for one file (no editor call). A GSC_OBJ (magic present) is stored byte-for-byte; anything else must be
    /// strict UTF-8 text and is stored as source. A reimport rewrites <see cref="ImportRequest.ExistingPackage"/> in place.
    /// </summary>
    public static CustomAssetImportSpec BuildScriptSpec(string source, ImportRequest request, string root)
    {
        byte[] bytes = File.ReadAllBytes(source);
        string folder, name;
        uint format;
        JsonObject metadata;
        if (HasGscMagic(bytes))
        {
            string normalized = source.Replace((char)92, '/');
            bool zm = normalized.Contains("gametypes_zm", StringComparison.OrdinalIgnoreCase) ||
                      normalized.Contains("_zm", StringComparison.OrdinalIgnoreCase);
            string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            bool notRetail = normalized.Contains("standin", StringComparison.OrdinalIgnoreCase) ||
                             GscStandinScripts.IsStandin(hash);
            string mode = zm ? "zm" : "mp";
            var header = new CustomAssetHeader(GscScript.TypeId, 1, GscScript.PayloadFormatCompiled, bytes.Length,
                default, [], hash);
            string assetName = new GscScriptCodec().Decode(header, bytes).Name;
            metadata = GscScriptMetadata.Build(assetName, bytes, "file", mode, null, notRetail);
            string path = GscScriptMetadata.PackagePath(root, mode, assetName);
            (folder, name) = Split(path);
            format = GscScript.PayloadFormatCompiled;
        }
        else
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            int lines = text.Length == 0 ? 0 : text.Split('\n').Length - (text.EndsWith('\n') ? 1 : 0);
            metadata = new JsonObject
            {
                ["schema"] = GscScriptMetadata.Schema, ["kind"] = "source",
                ["assetName"] = Path.GetFileName(source), ["lines"] = lines,
            };
            folder = root.TrimEnd('/');
            name = GscScriptMetadata.Sanitize(Path.GetFileNameWithoutExtension(source));
            format = GscScript.PayloadFormatSource;
        }
        if (request.ExistingPackage is { } existing && existing.LastIndexOf('/') > 0)
            (folder, name) = Split(existing);
        return new CustomAssetImportSpec(GscScript.TypeId, folder, name,
            Payload: bytes, PayloadFormat: format, Metadata: metadata,
            Provenance: new ImportProvenanceSpec(ScriptFileImporterId, ScriptFileImporterVersion,
                Sources: [new ImportSourceSpec(ImportSourcePathKind.Absolute, source)]),
            Replace: request.IsReimport);
    }

    static (string Folder, string Name) Split(string package)
    {
        int slash = package.LastIndexOf('/');
        return (package[..slash], package[(slash + 1)..]);
    }

    static bool HasGscMagic(byte[] bytes) =>
        bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 0x80, 0x47, 0x53, 0x43, 0x0D, 0x0A, 0x00, 0x06 });
}
