using System.Security.Cryptography;
using System.Text;
using Ferrite.Editor;
using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.Loader;

namespace T6Editor;

/// <summary>
/// Plugins &gt; Import Black Ops II Scripts: imports every ScriptParseTree object of the located install's multiplayer
/// zones as a <c>T6Content.Script</c> custom asset (payload = the exact GSC_OBJ bytes, metadata from
/// <see cref="GscScriptMetadata.Build"/>, provenance = the fast-file member). The zone database opens and the objects are
/// read on the job's worker thread; the writes go to the editor thread in batches (<c>Import.CustomAsset</c> is editor-thread
/// only). A rerun skips every package whose payload hash already matches.
/// </summary>
public sealed partial class T6EditorPlugin
{
    /// <summary>The single-flight key of the install route (its assets are rebuilt by <see cref="ImportScriptFiles"/>).</summary>
    const string ScriptJobKey = "T6Editor.import_scripts";
    const int ScriptBatchSize = 32;
    const string ScriptModeMultiplayer = "mp";

    static readonly string[] ScriptZoneChoices = ["Resident zones only", "Resident + selected map", "Resident + all maps"];
    static readonly string[] ScriptZoneKeys = ["resident", "map", "all"];

    UiCombo? scriptZonesCombo, scriptMapCombo;
    UiTextField? scriptRootField;
    UiButton? scriptImportButton;
    UiLabel? scriptHelp, scriptSummary;
    UiJobBar? scriptBar;
    UiLog? scriptLog;
    IReadOnlyList<string> scriptMaps = [];

    /// <summary>The "Scripts" section of the Black Ops II panel.</summary>
    UiElement BuildScriptsSection()
    {
        scriptHelp = new UiLabel { Id = "scripts_help", Wrap = true };
        scriptSummary = new UiLabel { Id = "scripts_summary", Wrap = true };
        scriptZonesCombo = new UiCombo
        {
            Id = "scripts_zones", Label = "Zones", Items = ScriptZoneChoices,
            Selected = Math.Max(0, Array.IndexOf(ScriptZoneKeys, settings.ScriptImportZones)),
            OnChanged = (context, index) =>
            {
                settings.ScriptImportZones = ScriptZoneKeys[Math.Clamp(index, 0, ScriptZoneKeys.Length - 1)];
                SaveSettings(context);
                RefreshScripts();
            },
        };
        scriptMapCombo = new UiCombo
        {
            Id = "scripts_map", Label = "Map",
            OnChanged = (context, index) =>
            {
                if (index < 0 || index >= scriptMaps.Count) return;
                settings.ScriptImportMap = scriptMaps[index];
                SaveSettings(context);
            },
        };
        scriptRootField = new UiTextField
        {
            Id = "scripts_root", Label = "Target root", Text = settings.ScriptImportRoot,
            Placeholder = T6EditorSettings.DefaultScriptImportRoot,
            OnCommit = (context, text) =>
            {
                settings.ScriptImportRoot = NormalizeScriptRoot(text);
                if (scriptRootField is not null) scriptRootField.Text = settings.ScriptImportRoot;
                SaveSettings(context);
            },
        };
        scriptImportButton = new UiButton
        {
            Id = "scripts_import", Label = "Import scripts", Primary = true,
            Tooltip = "Imports the install's multiplayer script objects as T6Content.Script assets.",
            OnClick = StartScriptImport,
        };
        scriptBar = new UiJobBar { Id = "scripts_bar" };
        scriptLog = new UiLog { Id = "scripts_log", ShowFilter = true };
        RefreshScripts();
        return new UiColumn
        {
            Id = "scripts",
            Children =
            {
                new UiSeparator { Id = "sep_scripts", Text = "Scripts" },
                scriptHelp,
                scriptZonesCombo,
                scriptMapCombo,
                scriptRootField,
                scriptImportButton,
                scriptBar,
                scriptSummary,
                scriptLog,
            },
        };
    }

    /// <summary>Plugins &gt; Import Black Ops II Scripts.</summary>
    /// <param name="context">The editor context.</param>
    [EditorCommand("T6Editor.import_scripts", Menu = EditorMenu.Plugins, Label = "Import Black Ops II Scripts",
        Tooltip = "Imports the located install's multiplayer script objects as T6Content.Script assets (see the Scripts section of the Black Ops II panel).")]
    public void ImportScripts(EditorContext context)
    {
        context.Panels.Find(PanelId)?.Open();
        StartScriptImport(context);
    }

    // The map list follows the probe (Refresh calls this), the enabled state follows the probe and the running job.
    void RefreshScripts()
    {
        if (scriptHelp is null || scriptZonesCombo is null || scriptMapCombo is null || scriptImportButton is null) return;
        scriptMaps = [.. probe.Maps.Keys.OrderBy(name => name, StringComparer.Ordinal)];
        scriptMapCombo.Items = scriptMaps;
        int mapIndex = Math.Max(0, scriptMaps.ToList().IndexOf(settings.ScriptImportMap));
        scriptMapCombo.Selected = mapIndex;
        scriptMapCombo.Visible = settings.ScriptImportZones == "map";
        scriptImportButton.Enabled = probe.IsValid && scriptBar?.Job is not { State: JobState.Queued or JobState.Running };
        scriptHelp.Text = probe.IsValid
            ? $"Multiplayer script objects of {probe.Path} become {settings.ScriptImportRoot}/MP/{{Server,Client,Other}}/... assets."
            : "Select a valid Black Ops II install above before importing scripts.";
        scriptHelp.Level = probe.IsValid ? NotificationLevel.Info : NotificationLevel.Warning;
        panelRef?.Invalidate();
    }

    void SaveSettings(EditorContext context)
    {
        var saved = context.Project.SetSettings(settings);
        if (!saved.IsOk) context.Log.Warning($"T6Editor: could not save the settings: {saved}");
    }

    static string NormalizeScriptRoot(string text)
    {
        string root = text.Trim().Replace('\\', '/').TrimEnd('/');
        return root.StartsWith('/') && root.Length > 1 ? root : T6EditorSettings.DefaultScriptImportRoot;
    }

    sealed class ScriptImportCounts
    {
        public int Imported, Replaced, Unchanged, Failed, Total;
    }

    sealed record ScriptWrite(CustomAssetImportSpec Spec, string Package, string Sha256);

    void StartScriptImport(EditorContext context)
    {
        if (!probe.IsValid)
        {
            context.Log.Warning("T6Editor: select a valid Black Ops II install before importing scripts.");
            RefreshScripts();
            return;
        }
        string install = probe.Path;
        string language = probe.Language;
        string root = NormalizeScriptRoot(settings.ScriptImportRoot);
        string zones = settings.ScriptImportZones;
        var maps = zones switch
        {
            "all" => scriptMaps,
            "map" when probe.Maps.ContainsKey(settings.ScriptImportMap) => [settings.ScriptImportMap],
            "map" => [],
            _ => (IReadOnlyList<string>)[],
        };
        if (zones == "map" && maps.Count == 0)
        {
            context.Log.Warning($"T6Editor: map '{settings.ScriptImportMap}' is not in this install.");
            return;
        }
        var counts = new ScriptImportCounts();
        var log = scriptLog;
        var started = context.Jobs.Start("Import Black Ops II scripts",
            job => RunScriptImport(job, install, language, root, maps, counts, log),
            new JobOptions(SingleFlightKey: ScriptJobKey));
        if (!started.IsOk || started.Value is null)
        {
            context.Log.Warning($"T6Editor: the script import did not start: {started}");
            return;
        }
        var running = started.Value;
        scriptBar?.Bind(running);
        if (scriptSummary is not null)
        {
            scriptSummary.Text = "";
            scriptSummary.Level = NotificationLevel.Info;
        }
        scriptLog?.Clear();
        running.Completed += finished =>
        {
            if (scriptSummary is not null)
            {
                string summary = $"{counts.Imported} imported, {counts.Replaced} replaced, {counts.Unchanged} unchanged, {counts.Failed} failed ({counts.Total} objects).";
                scriptSummary.Text = finished.State switch
                {
                    JobState.Succeeded => summary,
                    JobState.Cancelled => "Cancelled. " + summary,
                    _ => $"Failed: {finished.Error}. {summary}",
                };
                scriptSummary.Level = finished.State == JobState.Succeeded && counts.Failed == 0 ? NotificationLevel.Success : NotificationLevel.Warning;
            }
            RefreshScripts();
        };
        RefreshScripts();
    }

    // The job body (thread pool): open the database, read each stage's objects, hand batches to the editor thread.
    static async Task RunScriptImport(JobContext job, string install, string language, string root,
        IReadOnlyList<string> maps, ScriptImportCounts counts, UiLog? panelLog)
    {
        void Say(string line, NotificationLevel level = NotificationLevel.Info)
        {
            job.Log(line, level);
            panelLog?.Append(line, level);
        }

        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        string?[] stages = [null, .. maps];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int stage = 0; stage < stages.Length; ++stage)
        {
            job.Token.ThrowIfCancellationRequested();
            string? map = stages[stage];
            string label = map ?? "resident zones";
            job.Report((float)stage / stages.Length, $"zone {stage + 1}/{stages.Length}: loading {label}");
            if (map is null) database.LoadMpResidentZones();
            else database.LoadMpLevel(map);
            var scripts = GscInstallScripts.Read(database).Where(s => seen.Add(s.AssetName)).ToList();
            Say($"{label}: {scripts.Count} new script objects");
            var batch = new List<ScriptWrite>(ScriptBatchSize);
            int done = 0;
            foreach (GscInstallScript script in scripts)
            {
                job.Token.ThrowIfCancellationRequested();
                ++counts.Total;
                try
                {
                    var write = BuildScriptWrite(script, map, root);
                    if (packages.TryGetValue(write.Package, out string? other))
                        throw new InvalidDataException($"package {write.Package} is also produced by '{other}'");
                    packages[write.Package] = script.AssetName;
                    batch.Add(write);
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException)
                {
                    ++counts.Failed;
                    Say($"{script.AssetName}: {error.Message}", NotificationLevel.Warning);
                }
                if (batch.Count >= ScriptBatchSize || (batch.Count > 0 && ReferenceEquals(script, scripts[^1])))
                {
                    var toWrite = batch.ToArray();
                    batch.Clear();
                    await job.OnEditor(editor => WriteScriptBatch(editor, toWrite, counts, Say)).ConfigureAwait(false);
                    done += toWrite.Length;
                    job.Report((stage + (float)done / Math.Max(1, scripts.Count)) / stages.Length,
                        $"zone {stage + 1}/{stages.Length} {label}: objects {counts.Total}");
                }
            }
        }
        Say($"done: {counts.Imported} imported, {counts.Replaced} replaced, {counts.Unchanged} unchanged, {counts.Failed} failed of {counts.Total}.");
    }

    // Reimport of an install-imported package (ArchiveMember provenance): reopen the located install off-thread, find the member
    // again and rewrite the package in place when its payload hash differs.
    EditorResult ReimportInstallScript(EditorContext context, string package, string member)
    {
        if (!probe.IsValid)
            return EditorResult.Failure(EditorStatus.Failed, "select a valid Black Ops II install before reimporting a script.");
        int split = member.IndexOf(".ff:", StringComparison.Ordinal);
        if (split < 0)
            return EditorResult.Failure(EditorStatus.Failed, $"'{member}' is not a fast-file member name.");
        string assetName = member[(split + ".ff:".Length)..];
        var info = context.Import.CustomAssetInfo(package);
        if (!info.IsOk || info.Value is null)
            return EditorResult.Failure(EditorStatus.Failed, $"{package}: {info}");
        string? map = info.Value.Metadata.TryGetProperty("map", out var mapValue) && mapValue.ValueKind == System.Text.Json.JsonValueKind.String
            ? mapValue.GetString() : null;
        string install = probe.Path, language = probe.Language, root = NormalizeScriptRoot(settings.ScriptImportRoot);
        var counts = new ScriptImportCounts();
        var started = context.Jobs.Start($"Reimport {assetName}",
            job => RunScriptReimport(job, install, language, root, package, assetName, map, counts),
            new JobOptions(SingleFlightKey: ScriptJobKey));
        return started.IsOk ? EditorResult.Success($"Reimport of {package} started.")
            : EditorResult.Failure(EditorStatus.Failed, $"the reimport did not start: {started}");
    }

    static async Task RunScriptReimport(JobContext job, string install, string language, string root, string package,
        string assetName, string? map, ScriptImportCounts counts)
    {
        job.Report(0.1f, "loading zones");
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        if (map is not null) database.LoadMpLevel(map);
        var script = GscInstallScripts.Read(database).FirstOrDefault(s => string.Equals(s.AssetName, assetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"'{assetName}' is not in the install's loaded zones.");
        counts.Total = 1;
        var write = BuildScriptWrite(script, map, root, package);
        await job.OnEditor(editor => WriteScriptBatch(editor, [write], counts, (line, level) => job.Log(line, level))).ConfigureAwait(false);
        if (counts.Failed > 0) throw new InvalidDataException($"{package} could not be rewritten.");
        job.Log(counts.Unchanged > 0 ? $"{package}: unchanged" : $"{package}: replaced", NotificationLevel.Info);
    }

    // Pure: the spec of one install object (section 2 of the plan).
    static ScriptWrite BuildScriptWrite(GscInstallScript script, string? map, string root, string? existingPackage = null)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(script.Bytes));
        var metadata = GscScriptMetadata.Build(script.AssetName, script.Bytes, script.DefiningZone, ScriptModeMultiplayer, map, notRetail: GscStandinScripts.IsStandin(sha));
        string full = existingPackage is { } existing && existing.LastIndexOf('/') > 0
            ? existing
            : GscScriptMetadata.PackagePath(root, ScriptModeMultiplayer, script.AssetName);
        int slash = full.LastIndexOf('/');
        var spec = new CustomAssetImportSpec(GscScript.TypeId, full[..slash], full[(slash + 1)..],
            Payload: script.Bytes, PayloadFormat: GscScript.PayloadFormatCompiled, Metadata: metadata,
            Provenance: new ImportProvenanceSpec(ScriptFileImporterId, ScriptFileImporterVersion, Fnv1a64($"{ScriptModeMultiplayer}|{map}"),
                Sources: [new ImportSourceSpec(ImportSourcePathKind.ArchiveMember, $"zone/all/{script.DefiningZone}.ff:{script.AssetName}", sha, script.Bytes.Length)]));
        return new ScriptWrite(spec, full, sha);
    }

    // Editor thread: skip a package whose payload hash already matches, replace one that differs, create the rest.
    static void WriteScriptBatch(EditorContext editor, IReadOnlyList<ScriptWrite> batch, ScriptImportCounts counts,
        Action<string, NotificationLevel> say)
    {
        foreach (ScriptWrite write in batch)
        {
            var existing = editor.Import.CustomAssetInfo(write.Package);
            bool exists = existing.IsOk && existing.Value is not null;
            if (exists && string.Equals(existing.Value!.Sha256, write.Sha256, StringComparison.OrdinalIgnoreCase) &&
                existing.Value.TypeId == GscScript.TypeId)
            {
                ++counts.Unchanged;
                continue;
            }
            var written = editor.Import.CustomAsset(write.Spec with { Replace = exists });
            if (!written.IsOk)
            {
                ++counts.Failed;
                say($"{write.Package}: {written}", NotificationLevel.Warning);
            }
            else if (exists) ++counts.Replaced;
            else ++counts.Imported;
        }
    }

    static ulong Fnv1a64(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
