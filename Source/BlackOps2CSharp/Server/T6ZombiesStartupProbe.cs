using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>Real source/VM diagnostic. Optional server execution uses the normal
/// bootstrap and frame owners; this never admits a frontend match or rendered world.</summary>
public static class T6ZombiesStartupProbe
{
    public static int Run(string[] args)
    {
        string? install = null, reportDirectory = null;
        string group = "zsurvival", gametype = "zstandard", location = "town";
        bool allAreas = false, spawnersOnly = false, preparedScriptRequested = false;
        bool executeServer = false;
        bool localMapSetup = false;
        object? localMapSetupReceipt = null;
        bool connectLocalClient = false, localClientConnected = false, localClientEnteredWorld = false;
        object? localClientAtRetirement = null;
        int frameBudget = 20, framesCompleted = 0, activeActorsPeak = 0;
        long opcodeBudget = 0, opcodesObserved = 0;
        var actorsObserved = new HashSet<(int Entity, int UseCount, uint GameObject)>();
        bool serverInitialized = false;
        int realTime = 0;
        var runner = new ObservedVmRunner();
        var opcodeTail = new Queue<object>();
        var runtimeErrors = new Dictionary<(uint Position, int Index, string? Message), long>();
        var runtimeErrorOrigins = new Dictionary<uint, object>();
        object? vmAtRetirement = null;
        object[] levelScriptStateAtRetirement = [];
        string? levelScriptStateFailure = null;
        object? installedTuple = null;
        var capacityReceipts = new List<MemoryCapacityReceipt>();
        foreach (string argument in args)
        {
            if (argument.StartsWith("--group=", StringComparison.Ordinal)) group = argument[8..];
            else if (argument.StartsWith("--gametype=", StringComparison.Ordinal)) gametype = argument[11..];
            else if (argument.StartsWith("--location=", StringComparison.Ordinal)) location = argument[11..];
            else if (argument.StartsWith("--report-dir=", StringComparison.Ordinal)) reportDirectory = argument[13..];
            else if (argument == "--all-areas") allAreas = true;
            else if (argument == "--spawners-only") spawnersOnly = true;
            else if (argument == "--prepared-zm-script") preparedScriptRequested = true;
            else if (argument == "--execute-server") executeServer = true;
            else if (argument == "--connect-local-client") connectLocalClient = true;
            else if (argument == "--local-map-setup") localMapSetup = true;
            else if (argument.StartsWith("--frames=", StringComparison.Ordinal))
                frameBudget = int.Parse(argument[9..], System.Globalization.CultureInfo.InvariantCulture);
            else if (argument.StartsWith("--opcode-budget=", StringComparison.Ordinal))
                opcodeBudget = long.Parse(argument[16..], System.Globalization.CultureInfo.InvariantCulture);
            else if (argument.StartsWith("--", StringComparison.Ordinal) || install != null)
                throw new ArgumentException($"Unknown Zombies startup argument '{argument}'.");
            else install = argument;
        }
        // patch_zm's mounted zm/gametypesTable.csv: row type 0 maps gametype
        // to group; row type 6 admits zm_transit/transit/zclassic. Classic
        // requires the full source closure here, not Survival's one-area arm.
        bool classic = group == "zclassic" && gametype == "zclassic" && location == "transit";
        bool survival = group == "zsurvival" && gametype == "zstandard" && location is "transit" or "town" or "farm";
        if (install == null || !(survival || (classic && allAreas)) || frameBudget is < 0 or > 10000 || opcodeBudget < 0 ||
            (executeServer && spawnersOnly) || (connectLocalClient && !executeServer) ||
            (localMapSetup && (!executeServer || !connectLocalClient)))
        {
            Console.Error.WriteLine("usage: zombies-startup <install> (--group=zsurvival --gametype=zstandard --location=transit|town|farm [--all-areas] | --group=zclassic --gametype=zclassic --location=transit --all-areas) [--spawners-only | --execute-server --frames=0..10000 [--connect-local-client [--local-map-setup]]] [--opcode-budget=0..N] [--prepared-zm-script] [--report-dir=<directory>]");
            return 2;
        }

        var logs = new List<string>();
        var missingLabels = new List<string>();
        var scripts = new List<object>();
        var classnames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string stage = "resident-source";
        string? failure = null;
        bool loaderCompleted = false, resourcesReleased = false;
        bool spawnerLifecycleCompleted = false;
        T6ServerGame.SourceSpawnerEvidence[] spawners = [];
        object? clientPreflight = null;
        IReadOnlyList<object> barrierPreloads = [];
        object? collisionInventory = null;
        string? collisionInventoryFailure = null;
        T6ServerGame.ZombieAnimationTreeReceipt[] animationTrees = [];
        object[] animationStateDefs = [];
        string[] scriptModelAnimationTrees = [];
        int spawnedBarriers = 0;
        int liveBarriers = 0;
        string[] zones = [];
        long mappedBytes = 0;
        T6ServerGame? game = null;
        var previousMiss = GscObjCompiler.FunctionHandleMiss;
        void Log(string text) { logs.Add(text); Console.WriteLine(text); }
        try
        {
            if (allAreas) RequireExpandedCapacity("before resident source");
            string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
            using var images = T6ImageSource.ForStaticInspection(install, language, T6ModeProfile.Zombies);
            using var database = new XAssetDatabase(install, language, T6ModeProfile.Zombies) { PackRegistry = images };
            database.ConfigureClientSoundAssetRegistration(false);
            database.LoadMpResidentZones();
            stage = "installed-tuple-authentication";
            var catalogAssets = new T6UiAssets(database, images);
            // Asset names use the database's retail case-insensitive lookup.
            var catalogAsset = database.Find(XAssetType.StringTable, "zm/gametypesTable.csv");
            if (catalogAsset == null || catalogAsset.IsDefault)
                throw new InvalidDataException("Mounted non-default zm/gametypesTable.csv is required to authenticate the diagnostic tuple.");
            var table = catalogAssets.GetStringTable("zm/gametypesTable.csv");
            int modeRow = -1, locationRow = -1;
            for (int row = 0; row < table.RowCount; ++row)
            {
                string kind = table.GetColumnValueForRowText(row, 0);
                if (kind == "0" && table.GetColumnValueForRowText(row, 1) == gametype &&
                    table.GetColumnValueForRowText(row, 9) == group) modeRow = row;
                if (kind == "6" && table.GetColumnValueForRowText(row, 2) == "zm_transit" &&
                    table.GetColumnValueForRowText(row, 3) == location &&
                    table.GetColumnValueForRowText(row, 4) == gametype) locationRow = row;
            }
            if (modeRow < 0 || locationRow < 0)
                throw new InvalidDataException($"Mounted Zombies catalog does not authenticate zm_transit/{group}/{gametype}/{location}.");
            installedTuple = new { catalogAsset.Name, catalogAsset.DefiningZone, catalogAsset.IsDefault, modeRow, locationRow };
            if (allAreas) RequireExpandedCapacity("before all-area source closure");
            stage = "level-source";
            database.LoadZombiesInspectionLevel("zm_transit", group,
                allAreas ? null : location, allAreas ? null : gametype, allAreas);
            zones = database.Zones.Select(zone => zone.Name).ToArray();
            mappedBytes = database.MappedBytes;
            foreach (var asset in database.AssetsOfType(XAssetType.ScriptParseTree))
                scripts.Add(new { asset.Name, asset.DefiningZone, asset.IsDefault });

            stage = "host-boot";
            var assets = new T6UiAssets(database, images);
            assets.InitFontIconHandles();
            using var host = new LuiCodHost(assets, new LuiRenderRecordingSink(), profile: T6ModeProfile.Zombies);
            host.Print = text => Log("client: " + text.TrimEnd('\n'));
            host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, false);
            host.SetTime(1000);
            host.ComInit();
            using var scope = host.Enter();
            host.Dvars.Dvar_SetFromStringByNameFromSource("g_gametype"u8, Encoding.Latin1.GetBytes(gametype), DvarSetSource.Internal);
            host.Dvars.Dvar_SetFromStringByNameFromSource("mapname"u8, "zm_transit"u8, DvarSetSource.Internal);
            host.Dvars.Dvar_SetFromStringByNameFromSource("ui_zm_mapstartlocation"u8, Encoding.Latin1.GetBytes(location), DvarSetSource.Internal);
            host.Dvars.Dvar_SetFromStringByNameFromSource("ui_zm_gamemodegroup"u8, Encoding.Latin1.GetBytes(group), DvarSetSource.Internal);
            string? preparedRoot = preparedScriptRequested ? T6ListenServerHost.StandinRoot(Log) : null;
            if (preparedScriptRequested && preparedRoot == null)
                throw new FileNotFoundException("Requested NOT RETAIL Zombies prepared script root is absent; run PrepareScriptContent.ps1 -Mode zombies.");
            var environment = T6ServerBoot.CreateEnvironment(database, host, assets, preparedRoot, () => realTime, Log, Log);
            game = new T6ServerGame(environment);
            try
            {
                stage = "entity-census";
                foreach (var entry in game.DiagnosticSourceEntityCensus())
                    classnames[entry.Key] = entry.Value;
                clientPreflight = T6ZombiesClientScriptPreflight.Inspect(database,
                    classnames.Keys.Where(name => name.StartsWith("actor_", StringComparison.Ordinal)).Select(name => name[6..]), gametype);
                stage = "source-spawner-lifecycle";
                game.Scr_InitSystemBoot();
                spawners = game.DiagnosticSourceSpawnerLifecycle().ToArray();
                spawnerLifecycleCompleted = true;
                game.ReleaseHostResources();
                game = new T6ServerGame(environment);
                game.SessionServices = new LuiCodServerSessionServices(host.Engine);
                if (!spawnersOnly)
                {
                    stage = "script-system";
                    game.Scr_InitSystemBoot();
                    game.inst.RuntimeErrorObserver = (instance, position, index, message, dialog) =>
                    {
                        var key = (position, index, message);
                        if (runtimeErrors.TryGetValue(key, out long count)) runtimeErrors[key] = count + 1;
                        else if (runtimeErrors.Count < 64)
                        {
                            runtimeErrors.Add(key, 1);
                            if (!runtimeErrorOrigins.ContainsKey(position))
                            {
                                string? filename = null;
                                int offset = -1;
                                uint crc = 0, version = 0;
                                GscObjCompiler.Scr_GetFileAndOffset(instance, position - 1, ref filename, ref offset, ref crc, ref version);
                                runtimeErrorOrigins.Add(position, new { filename, offset, crc, version,
                                    receiver = ReadErrorReceiver(game, instance) });
                            }
                        }
                    };
                    game.inst.OpcodeObserver = (instance, position, opcode, top) =>
                    {
                        if (opcodeTail.Count == 24) opcodeTail.Dequeue();
                        opcodeTail.Enqueue(new { position, opcode, top,
                            instance.gScrVmPub.inparamcount, instance.gScrVmPub.outparamcount });
                        ++opcodesObserved;
                        if (opcodeBudget != 0 && opcodesObserved >= opcodeBudget)
                            throw new InvalidOperationException($"Diagnostic opcode budget {opcodeBudget} reached after {framesCompleted} completed frames at {position:x8}; authored execution was interrupted, not accepted.");
                    };
                    GscObjCompiler.FunctionHandleMiss = (instance, file, label) =>
                    {
                        string missing = $"{instance.inst}:{file}::{label}";
                        missingLabels.Add(missing);
                        Log("missing-label: " + missing);
                    };
                    if (executeServer)
                    {
                        // Use retail bootstrap and VM directly. Missing exports retain
                        // the native loader's semantics and remain visible in the report.
                        game.Scripts = runner;
                        if (localMapSetup)
                        {
                            stage = "local-map-loading-setup";
                            var before = ReadLocalMapAdmission(host);
                            int start = ((ILuiEngine)host).Sys_Milliseconds();
                            bool? statsWaitResult = null;
                            bool setupCompleted = false;
                            try
                            {
                                statsWaitResult = host.SetupLocalMapLoading("zm_transit"u8.ToArray());
                                setupCompleted = true;
                            }
                            finally
                            {
                                localMapSetupReceipt = new
                                {
                                    map = "zm_transit", route = "LuiCodHost.SetupLocalMapLoading -> CL_MapLoading_SetupDevmap",
                                    setupCompleted, before, after = ReadLocalMapAdmission(host),
                                    statsWaitCompleted = setupCompleted && statsWaitResult.HasValue,
                                    statsWaitResult,
                                    elapsedHostMilliseconds = ((ILuiEngine)host).Sys_Milliseconds() - start,
                                    clockStrategy = host.Clock == null ? "headless Sys_Sleep advances host frame clock" : "external host clock",
                                    meaning = "Normal no-lobby local admission; offline stats timeout does not block system-link session policy. No sign-in or stats buffer is fabricated.",
                                };
                            }
                        }
                        stage = "server-initialization";
                        game.SV_SpawnServer("zm_transit", true, 0);
                        serverInitialized = loaderCompleted = true;
                        ObserveActors(game);
                        if (connectLocalClient)
                        {
                            // Follow the actual loopback connection path. Authored callbacks
                            // decide player spawn and rounds; no menu response or actor is forced.
                            stage = "local-client-connect";
                            string? refused = game.SV_DirectConnect(0, "\\name\\Zombies startup probe\\cg_predictItems\\1", localAddress: true, testClient: false);
                            if (refused != null) throw new InvalidOperationException($"Local diagnostic client refused: {refused}");
                            localClientConnected = true;
                            game.SV_SendClientGameState(0);
                            stage = "local-client-enter-world";
                            game.SV_ClientEnterWorld(0, new T6UserCmd { ServerTime = game.svs_time });
                            localClientEnteredWorld = true;
                        }
                        stage = "server-frames";
                        for (int frame = 0; frame < frameBudget && !game.ShutdownRequested; ++frame)
                        {
                            realTime = checked((frame + 1) * 50);
                            game.SV_RunFrame();
                            ++framesCompleted;
                            ObserveActors(game);
                            if (framesCompleted % 100 == 0)
                                Log($"zombies-startup progress: {framesCompleted}/{frameBudget} completed server frames, {activeActorsPeak} peak active actors.");
                        }
                    }
                    else
                    {
                        stage = "server-script-loader";
                        game.DiagnosticPreloadServerScripts();
                        loaderCompleted = true;
                        if (game.DiagnosticMissingRequiredLabels.Count != 0)
                            throw new InvalidDataException("The real loader resolved required exports to native missing-function stubs; see missingRequiredLabels.");
                    }
                }
            }
            finally
            {
                try
                {
                    barrierPreloads = game.DiagnosticZBarrierPreloads;
                    try { collisionInventory = game.DiagnosticZBarrierCollisionInventory(); }
                    catch (Exception error)
                    {
                        collisionInventoryFailure = error.ToString();
                        Log("Failed read-only collision inventory capture: " + collisionInventoryFailure);
                    }
                    animationTrees = game.ZombieAnimationTrees;
                    animationStateDefs = game.DiagnosticZombieAnimStateDefs;
                    scriptModelAnimationTrees = game.DiagnosticZombieScriptModelAnimTrees;
                    spawnedBarriers = game.DiagnosticSpawnedZBarrierCount;
                    liveBarriers = game.DiagnosticLiveZBarrierCount;
                    if (connectLocalClient)
                    {
                        uint entity = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
                        localClientAtRetirement = new
                        {
                            serverState = game.svs_clients[0].state,
                            entityInUse = game.mem.U8(entity + GE.r_inuse) != 0,
                            sessionConnected = game.mem.I32(client + GC.sess_connected),
                            sessionState = game.mem.I32(client + GC.sess),
                            health = game.mem.I32(entity + GE.health),
                        };
                    }
                    if (game.inst != null)
                    {
                        try { levelScriptStateAtRetirement = ReadLevelScriptState(game.inst); }
                        catch (Exception error)
                        {
                            levelScriptStateFailure = error.ToString();
                            Log("Failed read-only level-state capture: " + levelScriptStateFailure);
                        }
                        vmAtRetirement = new { game.inst.gScrVmPub.top, game.inst.gScrVmPub.maxstack,
                            game.inst.gScrVmPub.inparamcount, game.inst.gScrVmPub.outparamcount,
                            game.inst.gScrVmPub.function_count, game.inst.gScrVarPub.error_message };
                    }
                }
                finally
                {
                    game.ReleaseHostResources();
                    resourcesReleased = true;
                }
            }
        }
        catch (Exception error)
        {
            failure = error.ToString();
            Log($"BLOCKED zombies-startup at {stage}: {failure}");
        }
        finally { GscObjCompiler.FunctionHandleMiss = previousMiss; }

        if (reportDirectory != null)
        {
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllText(Path.Combine(reportDirectory, "startup.json"), JsonSerializer.Serialize(new
            {
                map = "zm_transit", group, gametype, location, allAreas, spawnersOnly, stage, loaderCompleted, resourcesReleased,
                installedTuple, capacityReceipts,
                sourceClosureMeaning = allAreas
                    ? "Requests all eleven source areas together; no runtime GUMP slot reuse, CSC streaming or bus-route gameplay is accepted."
                    : "Requests one installed Survival initial source area; no runtime gameplay is accepted.",
                spawnerLifecycleCompleted, spawners, clientPreflight, barrierPreloads, animationTrees,
                animationStateDefs, spawnedBarriers,
                liveBarriers,
                collisionInventory, collisionInventoryFailure,
                barrierCountMeaning = "Successful SP_ZBarrier calls over this server game object's lifetime; liveBarriers is the current retained entity count before host retirement.",
                scriptModelAnimationTrees,
                failure, missingLabels, zones, mappedBytes, classnames, scripts,
                missingRequiredLabels = game?.DiagnosticMissingRequiredLabels.ToArray() ?? [],
                omissions = game?.Omissions.ToArray() ?? [],
                executeServer, serverInitialized, frameBudget, framesCompleted,
                opcodeBudget, opcodesObserved,
                opcodeBudgetMeaning = "Optional diagnostic execution bound; zero is unlimited. Reaching it interrupts execution and is a failure, not runtime acceptance.",
                connectLocalClient, localClientConnected, localClientEnteredWorld,
                localMapSetup, localMapSetupReceipt,
                localMapSetupMeaning = "Opt-in normal local map-loading setup requires connected server execution. Default omits setup to retain the raw-bootstrap diagnostic and no-player baseline.",
                localClientAtRetirement,
                localClientMeaning = "Normal local server connection and authored player callbacks only; no client VM, snapshot consumer or rendered gameplay.",
                scriptsExecutionAttempted = runner.ThreadCalls != 0,
                scriptsExecuted = runner.CompletedCalls != 0, scriptThreadCalls = runner.ThreadCalls,
                completedScriptThreadCalls = runner.CompletedCalls,
                activeActorsPeak, actorsSpawned = actorsObserved.Count,
                actorCountMeaning = "Distinct observed entity use-count and actor owners at completed bootstrap/frame boundaries; not all transient spawns.",
                gameplayAdmitted = false, rendered = false,
                preparedScriptRequested,
                preparedScriptSha256 = game?.inst?.scriptMemory?.ZombiesStandinServedSha256,
                standinUsed = game?.inst?.scriptMemory?.ZombiesStandinServedSha256 != null,
                builtinStubsInstalled = false,
                opcodeTail = opcodeTail.ToArray(), vmAtRetirement,
                runtimeErrors = runtimeErrors.Select(pair => new { position = pair.Key.Position, index = pair.Key.Index,
                    message = pair.Key.Message, count = pair.Value, origin = runtimeErrorOrigins[pair.Key.Position] }).ToArray(),
                runtimeErrorsMeaning = "First 64 distinct observed RuntimeError tuples before retail reporting policy; repetition counted, recovery unchanged.",
                levelScriptStateAtRetirement,
                levelScriptStateFailure,
                levelScriptStateMeaning = "Read-only authored level fields before host retirement; flags are observed, never set to advance rounds.",
            }, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllLines(Path.Combine(reportDirectory, "startup.log"), logs);
        }
        if (failure != null || levelScriptStateFailure != null) return 1;
        Log(spawnersOnly
            ? $"PASS {spawners.Length} authored dormant spawners allocated and retired; no active zombies or gameplay."
            : executeServer
                ? $"PASS server bootstrap diagnostic: {framesCompleted} frames, {runner.ThreadCalls} VM thread calls, peak {activeActorsPeak} active actors; frontend/client/rendered gameplay is not accepted."
                : $"PASS Zombies source/VM loader diagnostic ({missingLabels.Count} native missing-export resolutions recorded); scripts were not executed and gameplay is not accepted.");
        return 0;

        void RequireExpandedCapacity(string boundary)
        {
            stage = "expanded-source-capacity-admission";
            var receipt = ReadExpandedCapacity(boundary);
            capacityReceipts.Add(receipt);
            if (!receipt.Admitted)
                throw new InvalidOperationException($"Expanded TranZit source capacity admission failed at {boundary}: " +
                    $"physical {receipt.AvailablePhysicalBytes}, commit {receipt.AvailableCommitBytes}, " +
                    $"unchanged required headroom {receipt.RequiredFreeBytes} bytes for each (6 GB allowance plus 1 GiB reserve).");
        }

        void ObserveActors(T6ServerGame server)
        {
            int count = 0;
            for (int index = 0; index < server.level_num_entities; ++index)
            {
                uint entity = T6GameMemory.Ent(index);
                if (server.mem.U8(entity + GE.r_inuse) != 0 && server.mem.U16(entity + GE.s_eType) == 16 &&
                    server.mem.U32(entity + GL.gentity_t.actor) != 0 && server.mem.U32(entity + GL.gentity_t.sentient) != 0)
                {
                    ++count;
                    actorsObserved.Add((index, server.mem.I32(entity + GE.useCount), server.mem.U32(entity + GL.gentity_t.actor)));
                }
            }
            activeActorsPeak = Math.Max(activeActorsPeak, count);
        }
    }

    // Read existing receiver records only; observing an error must not repair its script state.
    static object ReadErrorReceiver(T6ServerGame game, GscInstance instance)
    {
        uint local = instance.gFs.localId;
        uint self = local == 0 ? 0u : (uint)instance.gScrVarGlob.objectVariableValue[local].u_f_next;
        return ReadObject(self, 0);

        object ReadObject(uint id, int depth)
        {
            if (id == 0) return new { id };
            var record = instance.gScrVarGlob.objectVariableValue[id];
            int type = (int)(record.w & VarType.VAR_MASK);
            int? entity = type == VarType.VAR_ENTITY ? record.u_f_next & 0x3fff : null;
            string? noteworthy = null, targetname = null;
            if (entity is int number && record.w >> 8 == 0 && number < game.level_num_entities)
            {
                uint address = T6GameMemory.Ent(number);
                noteworthy = Text(game.mem.U16(address + GE.script_noteworthy));
                targetname = Text(game.mem.U16(address + GE.targetname));
            }
            var fields = new List<object>();
            uint child = instance.gScrVarGlob.objectVariableChildren[id].firstChild;
            for (int count = 0; child != 0 && count < 64; ++count)
            {
                var value = instance.gScrVarGlob.childVariableValue[child];
                var names = instance.canonicalStrings;
                string? name = names != null && value.name < names.gCanonicalStringTableCount
                    ? names.gCanonicalStringTable[value.name] : null;
                int valueType = value.type & (int)VarType.VAR_MASK;
                fields.Add(new { name, type = valueType, rawValue = value.u,
                    text = valueType == VarType.VAR_STRING ? Text(value.u) : null,
                    target = depth == 0 && name == "target" && valueType == VarType.VAR_POINTER
                        ? ReadObject(value.u, 1) : null });
                child = value.nextSibling;
            }
            return new { id, type, entity, noteworthy, targetname, fields };
        }

        string Text(uint handle)
        {
            if (handle == 0) return "";
            var text = instance.sl.SL_ConvertToString(handle);
            return Encoding.UTF8.GetString(text[..GscStringList.CLen(text)]);
        }
    }

    sealed record MemoryCapacityReceipt(string Boundary, ulong AvailablePhysicalBytes,
        ulong AvailableCommitBytes, ulong RequiredFreeBytes, bool Admitted);

    static MemoryCapacityReceipt ReadExpandedCapacity(string boundary)
    {
        const ulong minimumReserve = 7_073_741_824;
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Expanded TranZit source admission requires measured Windows physical and commit headroom.");
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new InvalidOperationException("Unable to measure physical and commit headroom for expanded TranZit source admission.");
        return new(boundary, status.AvailablePhysical, status.AvailablePageFile, minimumReserve,
            status.AvailablePhysical >= minimumReserve && status.AvailablePageFile >= minimumReserve);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    static object ReadLocalMapAdmission(LuiCodHost host) => new
    {
        host.Engine.sessionModeState, host.Engine.gameModeState,
        localClientBeingUsed = (host.Engine.clientGameStates[0].flags & 1) != 0,
        localClientActive = (host.Engine.clientUIActiveFlags & 1) != 0,
        controllerIndex = host.Engine.clientGameStates[0].controllerIndex,
        host.Engine.liveSignInState, host.Engine.liveConnectionState, host.Engine.demonwareLobbyConnected,
    };

    // Inspect the existing variable records directly: no getters, VM stack
    // changes, new strings or reference-count changes enter the startup path.
    static object[] ReadLevelScriptState(GscInstance instance)
    {
        uint level = instance.gScrVarPub.levelId;
        if (level == 0) return [];
        return ReadFields(level, includeFlags: true);

        object[] ReadFields(uint parent, bool includeFlags)
        {
            var fields = new List<object>();
            var names = instance.canonicalStrings;
            bool array = (instance.gScrVarGlob.objectVariableValue[parent].w & VarType.VAR_MASK) == VarType.VAR_ARRAY;
            var visited = new HashSet<uint>();
            uint child = instance.gScrVarGlob.objectVariableChildren[parent].firstChild;
            while (child != 0)
            {
                if (!visited.Add(child)) throw new InvalidDataException("Cycle in authored level-state child records.");
                var record = instance.gScrVarGlob.childVariableValue[child];
                string? name = !array && names != null && record.name < names.gCanonicalStringTableCount
                    ? names.gCanonicalStringTable[record.name] : null;
                if (array && record.name < 0x10000)
                {
                    var text = instance.sl.SL_ConvertToString(record.name);
                    name = Encoding.UTF8.GetString(text[..GscStringList.CLen(text)]);
                }
                int type = record.type & (int)VarType.VAR_MASK;
                // Preserve exact float bits even for nonfinite script values.
                string? scalar = type switch
                {
                    VarType.VAR_INTEGER => unchecked((int)record.u).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    VarType.VAR_FLOAT => BitConverter.UInt32BitsToSingle(record.u).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                    _ => null,
                };
                object[] flags = includeFlags && (name is "flag" or "flags") && type == VarType.VAR_POINTER
                    ? ReadFields(record.u, includeFlags: false) : [];
                int? objectType = type == VarType.VAR_POINTER
                    ? (int)(instance.gScrVarGlob.objectVariableValue[record.u].w & VarType.VAR_MASK) : null;
                int? arraySize = objectType == VarType.VAR_ARRAY
                    ? instance.gScrVarGlob.objectVariableValue[record.u].u_f_next : null;
                fields.Add(new { name, key = record.name, type, rawValue = record.u, scalar,
                    objectType, arraySize, flags });
                child = record.nextSibling;
            }
            return fields.ToArray();
        }
    }

    sealed class ObservedVmRunner : IServerScriptRunner
    {
        public int ThreadCalls { get; private set; }
        public int CompletedCalls { get; private set; }
        public void ExecThreadAndFree(T6ServerGame game, uint handle)
        {
            ++ThreadCalls;
            VmServerScriptRunner.Instance.ExecThreadAndFree(game, handle);
            ++CompletedCalls;
        }
        public void ExecThreadAndFree(T6ServerGame game, uint handle, uint paramcount)
        {
            ++ThreadCalls;
            VmServerScriptRunner.Instance.ExecThreadAndFree(game, handle, paramcount);
            ++CompletedCalls;
        }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle)
        {
            ++ThreadCalls;
            VmServerScriptRunner.Instance.ExecEntThreadAndFree(game, entnum, handle);
            ++CompletedCalls;
        }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
        {
            ++ThreadCalls;
            VmServerScriptRunner.Instance.ExecEntThreadAndFree(game, entnum, handle, paramcount);
            ++CompletedCalls;
        }
    }
}
