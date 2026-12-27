using System.Text.Json;
using Ferrite.Managed;
using T6.Content;

internal static partial class ProviderCommand
{
    // This calls the real CaptureWorld entry point through the production JSON transport, rather than
    // testing an extractor-only fixture. It proves bootstrap bytes; no visible/GPU/gameplay acceptance.
    static void DeferredWorldChecks(Report report, string install, string temp, string map,
        T6ContentPlugin plugin, string output)
    {
        var host = new Host(plugin);
        host.Start(MakeGameRoot(temp, "deferred", install, null));
        var request = Request.World(map, WNP1);
        var capture = host.Capture(request, ExternalContentCaptureKind.World, Limits.World, 2, report);
        if (!report.ExpectProduced(capture, plugin, "deferred base world")) return;
        if (!report.Expect(capture.Records is [{ Role: 2, Storage: 4 }], "one authoritative base world record")) return;
        byte[] bytes = capture.Records[0].Payload;
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        // Version 11 when the map has primary lights (T6WorldLights), 22 when it publishes the retail sun
        // (directionalLight, G-B14e): the catalogue contract is unchanged.
        report.Expect(root.GetProperty("version").GetInt32() is var deferredVersion &&
            (deferredVersion == 9 || (deferredVersion == 11 && root.TryGetProperty("lights", out _)) ||
             (deferredVersion == 22 && root.TryGetProperty("directionalLight", out _))),
            "WJ01 v9 deferred contract (v11 with lights, v22 with the sun)");
        var catalog = root.GetProperty("staticPlacementCatalog");
        report.Expect(catalog.GetProperty("sourceGeneration").GetUInt64() != 0, "nonzero source generation");
        var placements = catalog.GetProperty("placements");
        report.Expect(placements.EnumerateArray().Select((p, i) => p.GetProperty("sourceIndex").GetInt32() == i).All(p => p),
            "all source indices remain contiguous");
        int defaults = placements.EnumerateArray().Count(p => p.GetProperty("sourceDefault").GetBoolean());
        object? selectedPublication = DeferredSelectedPublicationChecks(report, host, plugin, placements, output);
        var unresolved = placements.EnumerateArray().FirstOrDefault(p => p.GetProperty("sourceDefault").GetBoolean());
        if (defaults != 0)
        {
            var selected = Request.Content(unresolved.GetProperty("model").GetString()!, MDL0, 5);
            var rejected = host.Capture(selected, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            report.Expect(rejected.Result.Status == T6ContentPlugin.StatusFailed && rejected.Records.Count == 0,
                "unresolved selected model rejected before default decoder/publication");
        }
        var repeat = host.Capture(request, ExternalContentCaptureKind.World, Limits.World, 2, report);
        report.Expect(repeat.Records.Count == 1 && repeat.Records[0].Payload.AsSpan().SequenceEqual(bytes),
            "same retained world generation repeats immutable bootstrap bytes");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, map + "-provider-deferred.wj01"), bytes);
        File.WriteAllText(Path.Combine(output, "provider-deferred.json"), JsonSerializer.Serialize(new
        {
            purpose = "real-provider-deferred-bootstrap", map, sourceGeneration = catalog.GetProperty("sourceGeneration").GetUInt64(),
            placements = placements.GetArrayLength(), unresolvedPlacements = defaults,
            surfaces = catalog.GetProperty("surfaceIndices").GetArrayLength(),
            cells = catalog.GetProperty("cells").GetArrayLength(), bytes = bytes.Length,
            selectedPublication,
            visibleAccepted = false, sourceClosureAccepted = false, gpuRetirementAccepted = false, gameplayAccepted = false
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    static object? DeferredSelectedPublicationChecks(Report report, Host host, T6ContentPlugin plugin,
        JsonElement placements, string output)
    {
        var available = placements.EnumerateArray().FirstOrDefault(p => !p.GetProperty("sourceDefault").GetBoolean());
        if (!report.Expect(available.ValueKind == JsonValueKind.Object, "real catalogue contains an available selected model"))
            return null;
        string identity = available.GetProperty("model").GetString()!;
        var request = Request.Content(identity, MDL0, 5);
        // Preserve the full actual reply, including fields the older shape-only Host reader omits.
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ExternalContentRequest transported = JsonSerializer.Deserialize<ExternalContentRequest>(request.Json().ToJsonString(), web)!;
        var resolved = plugin.Resolve(transported);
        report.Expect(resolved.Status == T6ContentPlugin.StatusPresent && resolved.ProductDigest is null &&
            resolved.SourcePublicationGeneration == 0, "selected deferred model has no resolve cache/publication promise");
        var captured = plugin.Capture(transported, ExternalContentCaptureKind.Content, Limits.Asset);
        if (!report.Expect(captured.Result.Status == T6ContentPlugin.StatusProduced && captured.Records.Count == 1,
            "real current-winner selected model capture produces one root record")) return null;
        var record = captured.Records[0];
        var exactDigest = new ExternalContentDigestBuilder().Append(record.Payload).Finish();
        report.Expect(record.SourcePublicationGeneration != 0 && record.SourcePublicationDigest == exactDigest && !exactDigest.IsZero,
            "selected root publication names exact immutable SJ01 bytes and actual nonzero provider owner");
        report.Expect(record.Identity == request.Identity && record.PathId == request.PathId && record.AssetId == request.AssetId &&
            record.RepresentationFourCC == SJ01 && record.RepresentationSubtype == request.RepresentationSubtype,
            "selected generated publication echoes canonical root identity and representation request");
        using (var reply = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(captured, web)))
        {
            var transportedRecord = reply.RootElement.GetProperty("records")[0];
            byte[] transportedPayload = Convert.FromBase64String(transportedRecord.GetProperty("payload").GetString()!);
            var digest = transportedRecord.GetProperty("sourcePublicationDigest");
            report.Expect(transportedRecord.GetProperty("sourcePublicationGeneration").GetUInt64() == record.SourcePublicationGeneration &&
                digest.GetProperty("low").GetUInt64() == exactDigest.Low && digest.GetProperty("high").GetUInt64() == exactDigest.High &&
                transportedPayload.AsSpan().SequenceEqual(record.Payload), "JSON bridge preserves selected publication annotation and exact bytes");
        }
        var repeat = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
        report.Expect(repeat.Records.Count == 1 && repeat.Records[0].Payload.AsSpan().SequenceEqual(record.Payload),
            "real selected immutable generated input repeats through production JSON capture");
        var mesh = report.Try(() => Neutral.StaticMesh(record.Payload), "selected SJ01 passes real neutral document shape rules");
        string[] materials = mesh?.MaterialSlots.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        report.Expect(mesh?.Path == identity && materials.Length != 0 && materials.All(m =>
            host.Resolve(Request.Content(m, MAT0, 1), report).Status == T6ContentPlugin.StatusPresent),
            "selected model retains its genuine material dependency identities and provider ownership");
        var images = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string material in materials)
        {
            var dependency = host.Capture(Request.Content(material, MAT0, 1), ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.Expect(dependency.Records is [{ FourCC: MJ01 }], "selected material dependency publishes its actual MJ01"))
                continue;
            report.Try(() => Neutral.Material(dependency.Records[0].Payload), "selected material dependency passes neutral shape rules");
            using var materialDocument = JsonDocument.Parse(dependency.Records[0].Payload);
            var materialRoot = materialDocument.RootElement;
            if (materialRoot.TryGetProperty("texture", out var texture) && texture.ValueKind == JsonValueKind.String)
                images.Add(texture.GetString()!);
            if (materialRoot.TryGetProperty("shader", out var shader) && shader.ValueKind == JsonValueKind.Object)
            {
                foreach (var parameter in shader.GetProperty("parameters").EnumerateArray())
                    if (parameter.GetProperty("type").GetString() is "texture2d" or "textureCube")
                    {
                        string image = parameter.GetProperty("texture").GetString()!;
                        uint subtype = parameter.GetProperty("type").GetString() == "textureCube" ? 3u : 2u;
                        report.Expect(host.Resolve(Request.Content(image, TEX0, subtype), report).Status == T6ContentPlugin.StatusPresent,
                            "selected shader image dependency retains its actual representation identity");
                        images.Add(image);
                    }
            }
            else if (texture.ValueKind == JsonValueKind.String)
                report.Expect(host.Resolve(Request.Content(texture.GetString()!, TEX0, 2), report).Status == T6ContentPlugin.StatusPresent,
                    "selected base image dependency retains its actual representation identity");
        }
        report.Expect(plugin.Resolve(transported).ProductDigest is null,
            "capture publication does not turn deferred resolve into a name-only cache hit");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "selected-static-input.sj01"), record.Payload);
        return new { identity, sourceIndex = available.GetProperty("sourceIndex").GetUInt32(),
            publicationGeneration = record.SourcePublicationGeneration, publicationDigest = exactDigest,
            bytes = record.Payload.Length, materials, images, resolveCacheDigestAvailable = false,
            nativeSelectedClosureAccepted = false, installedAccepted = false };
    }
}
