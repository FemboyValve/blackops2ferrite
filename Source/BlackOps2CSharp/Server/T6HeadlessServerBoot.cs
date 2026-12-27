using System.Diagnostics;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

// ============================================================================
// The headless server boot as a reusable object (task A6's `net-remote` test and the `server --net-listen` host use it): the SAME sequence
// T6ServerHeadless.Run performs inline -- the retail client boot (LuiCodHost.ComInit, the front end), the `map <level>` command up to
// Com_LoadLevelFastFiles, the level's zones, the NOT RETAIL _globallogic stand-in, T6ServerGame, Scr_InitSystemBoot, SV_SpawnServer and the three
// snapshot extensions every run registers. T6ServerHeadless.Run keeps its own copy (its flags change the middle of the sequence); a change to
// one must be made to the other.
// ============================================================================

internal sealed class T6HeadlessServerBoot : IDisposable
{
    readonly T6ImageSource images;
    readonly XAssetDatabase database;
    readonly LuiCodHost host;
    int time = 1000;

    /// <summary>The booted server game (SV_SpawnServer done, snapshot extensions registered).</summary>
    public T6ServerGame Game { get; }
    /// <summary>The map the server runs.</summary>
    public string Map { get; }
    /// <summary>The environment's millisecond clock (Sys_Milliseconds of the game): the caller advances it with the frames it runs.</summary>
    public int RealTime;

    /// <summary>The thread scope the game and the cgame code run in (LuiCodEngine.Current): the whole session must run inside it.</summary>
    public IDisposable Enter() => host.Enter();

    sealed class RecordingLevelHost : ILuiCodLevelHost
    {
        public readonly List<string> Loaded = [];
        public void LoadLevel(string mapName) => Loaded.Add(mapName);
    }

    T6HeadlessServerBoot(string install, string map, Action<string> log, string? standin, string? gametype, bool stubPending)
    {
        Map = map;
        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        images = new T6ImageSource(install, language);
        database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        host = new LuiCodHost(ui, new LuiRenderRecordingSink());
        host.Print = text => log("client: " + text.TrimEnd('\n'));
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        var levelHost = new RecordingLevelHost();
        host.LevelHost = levelHost;
        host.LoadedFraction = () => 1.0f;
        host.Engine.ServerCommands = host;
        host.SetTime(time);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        log($"boot: {watch.ElapsedMilliseconds} ms");
        using (host.Enter())
        {
            if (gametype != null)
                T6.Content.LuiCod.Dvars.Current.Dvar_SetFromStringByNameFromSource("g_gametype"u8, System.Text.Encoding.Latin1.GetBytes(gametype), DvarSetSource.Internal);
            host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes($"map {map}\n"));
        }
        host.ComFrame(time += 16);
        if (levelHost.Loaded.Count != 1 || levelHost.Loaded[0] != map)
            throw new InvalidOperationException($"the `map` transition did not reach Com_LoadLevelFastFiles ({string.Join(",", levelHost.Loaded)})");
        watch.Restart();
        database.LoadLevelFastFiles(map);
        log($"level zones: {watch.ElapsedMilliseconds} ms");
        standin ??= T6ListenServerHost.StandinRoot();
        if (standin == null)
            log("WARNING: no NOT RETAIL _globallogic stand-in found (T6_STANDIN, main/standin): the script link will fail");
        var env = T6ServerBoot.CreateEnvironment(database, host, ui, standin, () => RealTime,
            text => log("server: " + text), line => log("log: " + line));
        Game = new T6ServerGame(env);
        using (host.Enter())
        {
            Game.Scr_InitSystemBoot();
            if (stubPending)
                T6ServerFlowRig.NoOpBuiltins(T6ServerFlowRig.PendingFunctions, log, T6ServerFlowRig.PendingMethods);   // as `server --listen-loop` stubs them
            Game.SV_SpawnServer(map, preloaded: false, migrate: 0);
            Game.RegisterSnapshotExtension(T6ServerGame.PlayerPresentationExtension, Game.BuildPlayerPresentation);
            Game.RegisterSnapshotExtension(T6ServerGame.MissileStateExtension, Game.BuildMissileStates);
            Game.RegisterSnapshotExtension(T6ServerGame.MovementEntityStateExtension, Game.BuildMovementEntityStates);
        }
        log($"G_InitGame done: level.time {Game.level_time}, {Game.level_num_entities} entities");
    }

    /// <summary>Boots the server on <paramref name="map"/> of the install at <paramref name="install"/>.</summary>
    /// <param name="stubPending">The listen loop's stubs for the builtins the port does not have yet (T6ServerFlowRig.PendingFunctions / PendingMethods).</param>
    public static T6HeadlessServerBoot Boot(string install, string map, Action<string> log, string? standin = null, string? gametype = null, bool stubPending = true) =>
        new(install, map, log, standin, gametype, stubPending);

    public void Dispose()
    {
        host.Dispose();
        database.Dispose();
        images.Dispose();
    }
}
