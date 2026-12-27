using System.Text.Json;
using Ferrite.Editor;
using T6.Content.FerriteUi;

namespace T6Editor;

/// <summary>
/// The "GSC Script" panel: opens a <see cref="GscScript.TypeId"/> custom asset (Content Browser double-click or Open) and shows
/// the header, exports, imports, includes and provenance that <see cref="GscScriptMetadata.Build"/> recorded in the asset's
/// metadata. The SDK returns no payload to the editor, so everything shown comes from <c>Import.CustomAssetInfo</c>.
/// </summary>
public sealed partial class T6EditorPlugin
{
    const string ScriptPanelId = "script";
    const int ScriptJsonLimit = 60 * 1024; // UiTextBox text is capped at 64 KiB

    EditorPanel? scriptPanel;
    UiLabel? scriptTitle, scriptNotRetail, scriptProvenance, scriptNote, scriptStatus;
    UiTable? scriptHeader;
    UiListView? scriptExports, scriptImports, scriptIncludes;
    UiTextBox? scriptJson;
    UiButton? scriptReimport;
    string scriptPackage = "";

    void StartScriptPanel(EditorContext context) =>
        context.Events.Subscribe(EditorEventKind.AssetOpenRequested, OnScriptAssetOpen);

    /// <summary>Builds the GSC Script panel.</summary>
    /// <param name="panel">The panel to fill.</param>
    [EditorPanel(ScriptPanelId, Title = "GSC Script", DefaultDock = PanelDock.Center, OpensAssetTypes = [GscScript.TypeId])]
    public void BuildScriptPanel(EditorPanel panel)
    {
        scriptPanel = panel;
        scriptTitle = new UiLabel { Id = "script_title", Text = "Open a GSC Script asset from the Content Browser.", Wrap = true };
        scriptNotRetail = new UiLabel
        {
            Id = "script_not_retail", Level = NotificationLevel.Warning, Wrap = true, Visible = false,
            Text = "NOT RETAIL: reconstructed stand-in object, not an object shipped in the install.",
        };
        scriptStatus = new UiLabel { Id = "script_status", Wrap = true, Visible = false };
        scriptNote = new UiLabel { Id = "script_note", Wrap = true, Visible = false };
        scriptProvenance = new UiLabel { Id = "script_provenance", Wrap = true };
        scriptHeader = new UiTable
        {
            Id = "script_header",
            Columns = [new UiTableColumn("Field", 1f), new UiTableColumn("Value", 3f)],
        };
        scriptExports = NewScriptList("script_exports", "Name", "Params", "Flags", "Address", "Checksum");
        scriptImports = NewScriptList("script_imports", "Name", "Namespace", "Params", "Kind", "Dev", "Sites");
        scriptIncludes = NewScriptList("script_includes", "Include");
        scriptJson = new UiTextBox { Id = "script_json", Lines = 10 };
        scriptReimport = new UiButton
        {
            Id = "script_reimport", Label = "Reimport", Enabled = false,
            Tooltip = "Asks the importer recorded in the asset's provenance to rebuild it.",
            OnClick = context =>
            {
                if (scriptPackage.Length == 0) return;
                var result = context.Import.Reimport(scriptPackage);
                SetScriptStatus(result.IsOk
                    ? $"Reimport requested ({result.Value!.Importer})."
                    : $"Reimport failed: {result}", result.IsOk ? NotificationLevel.Info : NotificationLevel.Error);
            },
        };
        var tabs = new UiTabs { Id = "script_tabs" };
        tabs.Tabs.Add(new UiTab { Id = "tab_exports", Title = "Exports", Children = { scriptExports } });
        tabs.Tabs.Add(new UiTab { Id = "tab_imports", Title = "Imports", Children = { scriptImports } });
        tabs.Tabs.Add(new UiTab { Id = "tab_includes", Title = "Includes", Children = { scriptIncludes } });
        tabs.Tabs.Add(new UiTab
        {
            Id = "tab_json", Title = "Metadata JSON",
            Children =
            {
                new UiLabel { Id = "json_help", Text = "The asset's metadata document (Copy copies it; very large documents are cut at 60 KiB here).", Wrap = true },
                scriptJson,
            },
        });
        panel.Content = new UiColumn
        {
            Id = "script_root",
            Children =
            {
                scriptTitle,
                scriptNotRetail,
                scriptNote,
                scriptHeader,
                new UiSeparator { Id = "script_sep_prov", Text = "Provenance" },
                scriptProvenance,
                new UiRow { Id = "script_actions", Children = { scriptReimport } },
                scriptStatus,
                tabs,
            },
        };
    }

    static UiListView NewScriptList(string id, params string[] columns) => new()
    {
        Id = id,
        MultiSelect = false,
        Columns = columns.Select((name, index) => new UiTableColumn(name, index == 0 ? 3f : 1f)).ToArray(),
    };

    void OnScriptAssetOpen(EditorEvent e)
    {
        if (e.Detail != GscScript.TypeId || editor is null) return;
        ShowScript(editor, e.Path);
    }

    void ShowScript(EditorContext context, string package)
    {
        scriptPackage = package;
        if (scriptPanel is null || scriptTitle is null) return;
        var infoResult = context.Import.CustomAssetInfo(package);
        if (!infoResult.IsOk)
        {
            scriptTitle.Text = package;
            SetScriptStatus($"The asset could not be read: {infoResult}", NotificationLevel.Error);
            scriptPanel.Invalidate();
            return;
        }
        var info = infoResult.Value!;
        var meta = info.Metadata;
        string assetName = Str(meta, "assetName");
        scriptTitle.Text = assetName.Length != 0 ? $"{assetName}  ({package})" : package;
        scriptStatus!.Visible = false;
        scriptNotRetail!.Visible = Flag(meta, "notRetail");
        bool compiled = info.PayloadFormat == GscScript.PayloadFormatCompiled;
        scriptNote!.Visible = !compiled;
        scriptNote.Text = compiled ? "" :
            "Source-text asset: only the metadata is shown. The payload is not readable in the editor (the SDK has no payload read).";

        var header = scriptHeader!;
        header.Rows.Clear();
        int row = 0;
        void Add(string key, string value)
        {
            var r = new UiTableRow { Id = "h" + row++ };
            r.Cells.Add(new UiLabel { Text = key });
            r.Cells.Add(new UiLabel { Text = value, Wrap = true });
            header.Rows.Add(r);
        }
        Add("Asset name", assetName);
        Add("Instance", Str(meta, "instance"));
        Add("Mode", Str(meta, "mode"));
        Add("Zone", Str(meta, "zone"));
        Add("Map", Str(meta, "map"));
        Add("Payload bytes", info.Bytes.ToString());
        Add("SHA-256", info.Sha256);
        Add("Source CRC", Str(meta, "sourceCrc"));
        Add("Code segment", $"offset {Num(meta, "csegOffset")}, size {Num(meta, "csegSize")}");
        Add("Flags", Num(meta, "flags"));
        Add("Type / format", $"{info.TypeId} v{info.TypeVersion}, payload format {info.PayloadFormat}");
        if (meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("truncated", out var cut))
            Add("Truncated", cut.GetRawText());

        FillList(scriptExports!, meta, "exports", "e", o => [Str(o, "name"), Num(o, "params"), Num(o, "flags"), Num(o, "address"), Str(o, "checksum")]);
        FillList(scriptImports!, meta, "imports", "i", o => [Str(o, "name"), Str(o, "namespace"), Num(o, "params"), Str(o, "kind"), Flag(o, "dev") ? "dev" : "", Num(o, "sites")]);
        scriptIncludes!.Rows.Clear();
        if (meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("includes", out var includes) && includes.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            scriptIncludes.Rows.AddRange(includes.EnumerateArray().Select(v => new UiListRow("n" + i++, [v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText()])));
        }

        var provenance = info.Provenance;
        scriptReimport!.Enabled = provenance is not null;
        if (provenance is null)
            scriptProvenance!.Text = "No provenance recorded; the asset cannot be reimported.";
        else
        {
            string source = provenance.Sources.Count == 0 ? "no sources"
                : string.Join("; ", provenance.Sources.Select(s => $"{s.PathKind}: {s.Path}{(s.State is null ? "" : " [" + s.State + "]")}"));
            scriptProvenance!.Text = $"{provenance.ImporterId} v{provenance.ImporterVersion}; {source}";
        }

        string json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true });
        scriptJson!.Text = json.Length > ScriptJsonLimit ? json[..ScriptJsonLimit] + "\n... (cut)" : json;
        scriptPanel.Invalidate();
    }

    static void FillList(UiListView view, JsonElement meta, string name, string prefix, Func<JsonElement, string[]> cells)
    {
        view.Rows.Clear();
        if (meta.ValueKind != JsonValueKind.Object || !meta.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            return;
        int i = 0;
        view.Rows.AddRange(array.EnumerateArray().Select(o => new UiListRow(prefix + i++, cells(o))));
    }

    void SetScriptStatus(string text, NotificationLevel level)
    {
        if (scriptStatus is null) return;
        scriptStatus.Text = text;
        scriptStatus.Level = level;
        scriptStatus.Visible = true;
        scriptPanel?.Invalidate();
    }

    static string Str(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Null => "", _ => v.GetRawText() }
            : "";

    static string Num(JsonElement o, string key) => Str(o, key);

    static bool Flag(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
}
