using System.Text.Json;
using Ferrite.Editor;
using T6.Content;

namespace T6Editor;

/// <summary>
/// Black Ops II editor panel: locates the retail install behind the project's GAME root (<c>main/</c>) through
/// <see cref="T6InstallLocator"/> (the same code path T6Content mounts with at runtime), persists the choice as
/// <c>main/GameDirectory.txt</c>, and keeps the front-end level (<see cref="FrontEndLevel.Package"/>) that editor
/// Play boots the retail main menu from.
/// </summary>
public sealed partial class T6EditorPlugin : EditorPlugin
{
    const string PrefKey = "gameDirectory";
    const string PanelId = "install";
    // The femproj declares ExternalContentRoots [{Path: "main", PathId: "GAME"}]; this is the fallback when the
    // descriptor cannot be read through the SDK.
    const string DefaultGameRootRelative = "main";
    const string GamePathId = "GAME";

    EditorContext? editor;
    string gameRoot = "";
    T6InstallRedirect redirect = new(null, "", T6InstallRedirectKind.GameRoot);
    T6InstallProbe probe = T6InstallLocator.Probe(null, T6ModeProfile.Multiplayer);
    T6InstallProbe? attempt; // the last Browse choice that was refused
    T6EditorSettings settings = new();
    FrontEndLevel? frontEnd;
    EditorPanel? panelRef;
    UiLabel? currentLabel, sourceLabel, statusLabel, detailsLabel, playStatus;

    /// <inheritdoc />
    public override void OnStartup(EditorContext context)
    {
        editor = context;
        gameRoot = GameRootPath(context);
        Resolve();
        if (redirect.Kind == T6InstallRedirectKind.GameRoot && !probe.IsValid)
        {
            // No redirect anywhere: the per-user preference (what Browse last chose on this machine) restores it.
            string? remembered = context.Preferences.GetString(PrefKey);
            var rememberedProbe = T6InstallLocator.Probe(remembered, T6ModeProfile.Multiplayer);
            if (rememberedProbe.IsValid)
            {
                if (TryWriteRedirect(context, rememberedProbe.Path, out string file))
                {
                    context.Log.Info($"T6Editor: {file} restored from preference ({rememberedProbe.Path}).");
                    Resolve();
                }
            }
        }
        context.Log.Info($"T6Editor: GAME root '{gameRoot}'; install {Describe()}");
        LoadSettings(context);
        StartScriptPanel(context);
        frontEnd = new FrontEndLevel(SetPlayStatus);
        if (settings.OpenFrontEndLevelOnStartup)
            frontEnd.Request(ticks: 30); // the editor may still be opening its own level; FrontEndLevel checks Level.Info first
    }

    /// <inheritdoc />
    public override void OnTick(float deltaSeconds)
    {
        if (editor is not null) frontEnd?.Tick(editor);
    }

    /// <summary>Builds the Black Ops II panel.</summary>
    /// <param name="panel">The panel to fill.</param>
    [EditorPanel(PanelId, Title = "Black Ops II", DefaultDock = PanelDock.Right)]
    public void BuildPanel(EditorPanel panel)
    {
        panelRef = panel;
        currentLabel = new UiLabel { Id = "current", Wrap = true };
        sourceLabel = new UiLabel { Id = "source", Wrap = true };
        statusLabel = new UiLabel { Id = "status", Wrap = true };
        detailsLabel = new UiLabel { Id = "details", Wrap = true };
        playStatus = new UiLabel { Id = "play_status", Text = "Idle.", Wrap = true };
        panel.Content = new UiColumn
        {
            Id = "root",
            Children =
            {
                new UiSeparator { Id = "sep_dir", Text = "Game directory" },
                currentLabel,
                sourceLabel,
                new UiButton
                {
                    Id = "browse", Label = "Browse...", Primary = true,
                    Tooltip = "Pick the Call of Duty Black Ops II install (the folder that holds zone/all).",
                    OnClick = context =>
                    {
                        string? start = probe.IsValid ? probe.Path : redirect.Install;
                        var dialog = context.Dialogs.OpenFolderAsync("Select Black Ops II directory", string.IsNullOrEmpty(start) ? null : start);
                        // The continuation runs off the editor thread: hand the choice back through Post.
                        _ = dialog.ContinueWith(task =>
                        {
                            if (task.IsCompletedSuccessfully && task.Result.Accepted && task.Result.Value.Length > 0)
                                context.Post(c => ApplyChoice(c, task.Result.Value));
                        }, TaskScheduler.Default);
                    },
                },
                new UiSeparator { Id = "sep_validation", Text = "Validation" },
                statusLabel,
                detailsLabel,
                new UiSeparator { Id = "sep_play", Text = "Play" },
                new UiLabel
                {
                    Id = "play_help", Wrap = true,
                    Text = $"Play boots the retail front end (main menu). It needs the open level {FrontEndLevel.Package}.",
                },
                new UiButton
                {
                    Id = "open_front_end", Label = "Open front-end level",
                    Tooltip = $"Creates {FrontEndLevel.Package} when it does not exist, then opens it.",
                    OnClick = context =>
                    {
                        if (frontEnd is null) return;
                        frontEnd.Request(ticks: 0);
                        SetPlayStatus("Queued...", NotificationLevel.Info);
                    },
                },
                new UiCheckbox
                {
                    Id = "open_on_startup", Label = "Open the front-end level at startup",
                    Checked = settings.OpenFrontEndLevelOnStartup,
                    OnChanged = (context, value) =>
                    {
                        settings.OpenFrontEndLevelOnStartup = value;
                        var saved = context.Project.SetSettings(settings);
                        if (!saved.IsOk) context.Log.Warning($"T6Editor: could not save the settings: {saved}");
                    },
                },
                playStatus,
                BuildScriptsSection(),
            },
        };
        Refresh();
    }

    /// <summary>Plugins &gt; Open Black Ops II Panel.</summary>
    /// <param name="context">The editor context.</param>
    [EditorCommand("T6Editor.open_install_panel", Menu = EditorMenu.Plugins, Label = "Open Black Ops II Panel",
        Tooltip = "Opens the Black Ops II install panel.")]
    public void OpenPanel(EditorContext context)
    {
        var opened = context.Panels.Find(PanelId)?.Open();
        if (opened is null || !opened.IsOk)
            context.Log.Warning($"The panel did not open: {opened?.ToString() ?? "panel not found"}");
    }

    // ---- Install resolution ----

    void Resolve()
    {
        redirect = T6InstallLocator.Resolve(gameRoot);
        probe = T6InstallLocator.Probe(redirect.Install, T6ModeProfile.Multiplayer);
    }

    bool EnvironmentOverrides => redirect.Kind == T6InstallRedirectKind.EnvironmentVariable;

    void ApplyChoice(EditorContext context, string directory)
    {
        var chosen = T6InstallLocator.Probe(directory, T6ModeProfile.Multiplayer);
        if (!chosen.IsValid)
        {
            attempt = chosen;
            context.Log.Warning($"T6Editor: '{chosen.Path}' was not accepted: {chosen.Message}");
            Refresh();
            return;
        }
        attempt = null;
        if (TryWriteRedirect(context, chosen.Path, out string file))
        {
            var remembered = context.Preferences.SetString(PrefKey, chosen.Path);
            if (!remembered.IsOk) context.Log.Warning($"T6Editor: the preference was not saved: {remembered}");
            context.Log.Info($"T6Editor: wrote {file} -> {chosen.Path} ({chosen.Message})");
        }
        Resolve();
        if (EnvironmentOverrides)
            context.Log.Warning($"T6Editor: {T6InstallLocator.GameDirectoryVariable} is set and overrides {file}; the runtime uses '{redirect.Install}'.");
        Refresh();
    }

    bool TryWriteRedirect(EditorContext context, string install, out string file)
    {
        file = Path.Combine(gameRoot, T6InstallLocator.GameDirectoryFile);
        try
        {
            file = T6InstallLocator.WriteRedirect(gameRoot, install);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            context.Log.Warning($"T6Editor: could not write {file}: {error.Message}");
            return false;
        }
    }

    // The GAME root as the femproj declares it (ExternalContentRoots, PathId "GAME"); "main" when the descriptor
    // cannot be read.
    static string GameRootPath(EditorContext context)
    {
        string projectDir = context.Plugin.ProjectDirectory;
        string relative = DefaultGameRootRelative;
        try
        {
            var roots = context.Project.Read("/ExternalContentRoots");
            if (roots.IsOk && roots.Value.ValueKind == JsonValueKind.Array)
                foreach (var root in roots.Value.EnumerateArray())
                    if (root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("PathId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == GamePathId &&
                        root.TryGetProperty("Path", out var path) && path.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(path.GetString()))
                    {
                        relative = path.GetString()!;
                        break;
                    }
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException)
        {
            context.Log.Warning($"T6Editor: the project's ExternalContentRoots could not be read, assuming '{relative}': {error.Message}");
        }
        return Path.GetFullPath(projectDir.Length == 0 ? relative : Path.Combine(projectDir, relative));
    }

    void LoadSettings(EditorContext context)
    {
        try
        {
            var loaded = context.Project.GetSettings<T6EditorSettings>();
            if (loaded.IsOk && loaded.Value is not null) settings = loaded.Value;
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException)
        {
            context.Log.Warning("T6Editor settings unreadable, using defaults: " + error.Message);
        }
    }

    // ---- Panel text ----

    string Describe() => redirect.Install is null
        ? $"(none): {redirect.Source}{(redirect.Error.Length == 0 ? " names no directory" : " unreadable: " + redirect.Error)}"
        : $"'{redirect.Install}' via {SourceText()}: {probe.Message}";

    string SourceText() => redirect.Kind switch
    {
        T6InstallRedirectKind.EnvironmentVariable => $"{T6InstallLocator.GameDirectoryVariable} (environment variable)",
        T6InstallRedirectKind.GameRootFile => $"main/{T6InstallLocator.GameDirectoryFile}",
        T6InstallRedirectKind.ParentFile => $"{T6InstallLocator.GameDirectoryFile} beside main/",
        T6InstallRedirectKind.UserConfigFile => $"user config ({T6InstallLocator.GameDirectoryFile})",
        T6InstallRedirectKind.SteamAutoDetected => "Steam library (auto-detected)",
        _ => "GAME root (main/ itself; no redirect)",
    };

    bool NothingSelected => redirect.Kind is T6InstallRedirectKind.GameRoot or T6InstallRedirectKind.SteamAutoDetected && !probe.HasZoneAll;

    void Refresh()
    {
        if (currentLabel is null || sourceLabel is null || statusLabel is null || detailsLabel is null) return;
        currentLabel.Text = redirect.Install is null ? "Current: (none)" : "Current: " + redirect.Install;
        sourceLabel.Text = redirect.Error.Length != 0 ? $"Source: {redirect.Source} is unreadable ({redirect.Error})" : "Source: " + SourceText();
        if (attempt is not null)
        {
            statusLabel.Text = $"'{attempt.Path}' was not accepted: {attempt.Message} Nothing was changed.";
            statusLabel.Level = NotificationLevel.Warning;
        }
        else if (probe.IsValid)
        {
            statusLabel.Text = EnvironmentOverrides
                ? $"Valid install. {T6InstallLocator.GameDirectoryVariable} is set and overrides main/{T6InstallLocator.GameDirectoryFile}."
                : "Valid Black Ops II install.";
            statusLabel.Level = EnvironmentOverrides ? NotificationLevel.Warning : NotificationLevel.Success;
        }
        else if (NothingSelected && redirect.Error.Length == 0)
        {
            statusLabel.Text = "No Black Ops II directory selected. Use Browse... to pick the install.";
            statusLabel.Level = NotificationLevel.Info;
        }
        else
        {
            statusLabel.Text = redirect.Install is null
                ? (redirect.Error.Length == 0 ? $"{redirect.Source} names no directory." : $"{redirect.Source} could not be read: {redirect.Error}")
                : probe.Message;
            statusLabel.Level = NotificationLevel.Warning;
        }
        detailsLabel.Text = probe.IsValid ? probe.Message : "";
        detailsLabel.Visible = probe.IsValid;
        RefreshScripts();
        panelRef?.Invalidate();
    }

    void SetPlayStatus(string text, NotificationLevel level)
    {
        if (playStatus is null) return;
        playStatus.Text = text;
        playStatus.Level = level;
        panelRef?.Invalidate();
    }
}
