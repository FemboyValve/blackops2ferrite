using Ferrite.Editor;

namespace T6Editor;

/// <summary>Project-editable T6Editor settings, stored in the .femproj plugin settings.</summary>
public sealed class T6EditorSettings
{
    /// <summary>Open (creating it when missing) the front-end level when the editor starts, so Play is one click away.</summary>
    public bool OpenFrontEndLevelOnStartup { get; set; } = true;

    /// <summary>The default <see cref="ScriptImportRoot"/>.</summary>
    public const string DefaultScriptImportRoot = "/Game/T6/Scripts";

    /// <summary>Content folder the script import writes under (<c>&lt;root&gt;/MP/Server/...</c>).</summary>
    public string ScriptImportRoot { get; set; } = DefaultScriptImportRoot;

    /// <summary>Game mode of the script import: "mp" (Zombies arrives with its own task).</summary>
    public string ScriptImportMode { get; set; } = "mp";

    /// <summary>Which zones the script import reads: "resident", "map" (resident + <see cref="ScriptImportMap"/>) or "all".</summary>
    public string ScriptImportZones { get; set; } = "map";

    /// <summary>The map of the "map" zone selection.</summary>
    public string ScriptImportMap { get; set; } = "mp_raid";
}

/// <summary>
/// Keeps the level editor Play boots the retail front end from. Play requires a SAVED level under the primary
/// /Game content root (FerriteEditor/src/editor_ui.cpp EditorUI::PlayInEditor: an unsaved level opens the
/// Save dialog, a level outside the primary mount is refused); the BO2 project ships no level and its Content/ is
/// gitignored, so the level is created locally on demand. Level edits must not run inside an event handler or a
/// menu command's transaction, so every step runs from OnTick.
/// </summary>
public sealed class FrontEndLevel
{
    /// <summary>The level's long package name (Content/Maps/T6FrontEnd.fasset).</summary>
    public const string Package = "/Game/Maps/T6FrontEnd";

    enum Step { Idle, Locate, Populate }

    readonly Action<string, NotificationLevel> status;
    Step step;
    int delay;
    int registryWaits;

    /// <summary>Creates the helper.</summary>
    /// <param name="status">Receives status text for the panel.</param>
    public FrontEndLevel(Action<string, NotificationLevel> status) => this.status = status;

    /// <summary>True while a request is being carried out.</summary>
    public bool Busy => step != Step.Idle;

    /// <summary>Queues "ensure the level exists, then open it" for the next ticks.</summary>
    /// <param name="ticks">Frames to wait first (the editor may still be opening its own level right after startup).</param>
    public void Request(int ticks)
    {
        step = Step.Locate;
        delay = ticks;
        registryWaits = 0;
    }

    /// <summary>Editor tick.</summary>
    /// <param name="context">The editor context.</param>
    public void Tick(EditorContext context)
    {
        if (step == Step.Idle) return;
        if (delay > 0) { delay--; return; }
        var info = context.Level.Info();
        if (!info.IsOk || info.Value is null)
        {
            Stop($"The level state could not be read: {info}", NotificationLevel.Error);
            context.Log.Warning($"T6Editor: front-end level step skipped, level.info failed: {info}");
            return;
        }
        if (info.Value.TransactionOpen) { delay = 2; return; }
        switch (step)
        {
            case Step.Locate: Locate(context, info.Value); break;
            case Step.Populate: Populate(context, info.Value); break;
        }
    }

    void Locate(EditorContext context, LevelInfo level)
    {
        if (level.Open && string.Equals(level.PackageName, Package, StringComparison.OrdinalIgnoreCase))
        {
            Stop($"{Package} is open. Press Play.", NotificationLevel.Success);
            return;
        }
        var registry = context.Assets.Registry();
        if (registry.IsOk && registry.Value is { Ready: false })
        {
            // Discovery may still be running right after startup; the registry answers NotFound until it is done.
            if (++registryWaits > 60)
            {
                Stop("The asset registry did not finish discovery; use 'Open front-end level' again.", NotificationLevel.Warning);
                return;
            }
            delay = 10;
            return;
        }
        var asset = context.Assets.ByPackage(Package);
        if (asset.IsOk)
        {
            // Open(discardUnsavedChanges: false) is refused while the open level is dirty: the user's work is never discarded.
            var opened = context.Level.Open(Package, discardUnsavedChanges: false);
            if (opened.IsOk) Stop($"{Package} is open. Press Play.", NotificationLevel.Success);
            else
            {
                Stop($"Could not open {Package}: {opened}", NotificationLevel.Warning);
                context.Log.Warning($"T6Editor: {Package} exists but did not open ({opened}); save or discard the open level first.");
            }
            return;
        }
        if (asset.Status != EditorStatus.NotFound)
        {
            Stop($"Could not query {Package}: {asset}", NotificationLevel.Error);
            context.Log.Warning($"T6Editor: assets.by_package failed for {Package}: {asset}");
            return;
        }
        // Create it: only over no level, or a never-saved level without changes (never discard user work).
        if (level.Open && (level.Path.Length != 0 || level.Dirty))
        {
            Stop($"{Package} does not exist and the open level has unsaved work; save or close it, then use 'Open front-end level'.", NotificationLevel.Warning);
            context.Log.Warning($"T6Editor: not creating {Package} over the open level '{(level.Path.Length == 0 ? "(unsaved)" : level.Path)}' (dirty: {level.Dirty}).");
            return;
        }
        var made = context.Level.New(discardUnsavedChanges: false);
        if (!made.IsOk)
        {
            Stop($"Could not create a new level: {made}", NotificationLevel.Error);
            context.Log.Warning($"T6Editor: level.new failed: {made}");
            return;
        }
        step = Step.Populate;
        delay = 2; // the new document is reported through LevelOpened; populate it on a later tick
    }

    void Populate(EditorContext context, LevelInfo level)
    {
        if (!level.Open || level.Path.Length != 0)
        {
            Stop("The new level was replaced before it could be saved; use 'Open front-end level' again.", NotificationLevel.Warning);
            return;
        }
        var placed = context.Level.Transactions.Run("Add Player Start", () =>
        {
            var add = context.Level.AddFromClass("player_start", new EditorVector3(0, 0, 40), [new KeyValue("angles", "0 0 0")]);
            return add.IsOk ? EditorResult.Success() : add;
        });
        if (!placed.IsOk)
        {
            Stop($"Could not add the Player Start: {placed}", NotificationLevel.Error);
            context.Log.Warning($"T6Editor: player_start was not added: {placed}");
            return;
        }
        var saved = context.Level.SaveAs(Package, overwrite: false);
        if (!saved.IsOk)
        {
            Stop($"Could not save {Package}: {saved}", NotificationLevel.Error);
            context.Log.Warning($"T6Editor: level.save_as {Package} failed: {saved}");
            return;
        }
        context.Log.Info($"T6Editor: created {Package} (one player_start at (0,0,40)).");
        Stop($"{Package} created and open. Press Play.", NotificationLevel.Success);
    }

    void Stop(string text, NotificationLevel level)
    {
        step = Step.Idle;
        status(text, level);
    }
}
