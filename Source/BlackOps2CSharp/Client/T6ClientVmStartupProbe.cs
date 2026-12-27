using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

// Diagnostic of the production instance1 path, not a substitute for a rendered
// game. No native registrations, script overrides or forced spawn live here.
public static class T6ClientVmStartupProbe
{
    public static int Run(string[] args)
    {
        // --match=<friends>,<enemies>: a bot match seen through the client script VM. The local client answers the team
        // and class menus and plays scripted input, so the client scripts of players, corpses, missiles and equipment
        // run headless. DIAGNOSTIC, not a presentation: no DObj scene exists here, so every entity is reported to hold
        // a DObj, tag queries find no tag and bolted effects capture no bolt.
        (int Friends, int Enemies)? match = null;
        if (args.FirstOrDefault(a => a.StartsWith("--match=", StringComparison.Ordinal)) is { } matchArgument)
        {
            string[] parts = matchArgument["--match=".Length..].Split(',');
            match = (int.Parse(parts[0]), int.Parse(parts[1]));
            args = [.. args.Where(a => a != matchArgument)];
        }
        // --gametype=<name>: g_gametype before the map command (tdm when absent), so each mode's client scripts run.
        string? gametype = null;
        if (args.FirstOrDefault(a => a.StartsWith("--gametype=", StringComparison.Ordinal)) is { } gametypeArgument)
        {
            gametype = gametypeArgument["--gametype=".Length..];
            args = [.. args.Where(a => a != gametypeArgument)];
        }
        if (args.Length is < 1 or > 3)
        {
            Console.Error.WriteLine("usage: client-vm-startup <install> [map] [ticks>=100] [--match=<friends>,<enemies>] [--gametype=<name>]");
            return 2;
        }
        string install = args[0], map = args.Length > 1 ? args[1] : "mp_raid";
        int budget = args.Length > 2 ? int.Parse(args[2]) : 100;
        if (budget < 100) throw new ArgumentOutOfRangeException(nameof(args), "At least 100 actual client frames are required.");
        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        // Same source sound-session ownership as the live process. The actual
        // uninitialized SD_Init flag remains false; it is never promoted here.
        using var sound = new T6SndClientLifetime(database, 0, false);
        var assets = new T6UiAssets(database, images);
        database.LoadMpStartupZones();
        assets.InitFontIconHandles();
        using var host = new LuiCodHost(assets, new LuiRenderRecordingSink());
        host.Print = text => Console.WriteLine("client: " + text.TrimEnd('\n'));
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        var level = new LevelTransition();
        host.LevelHost = level;
        bool levelAssetsAdmitted = false;
        host.LoadedFraction = () => levelAssetsAdmitted ? 1 : 0;
        host.Engine.ServerCommands = host;
        host.SetTime(1000);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        if (match is { } bots)
            using (host.Enter()) host.Engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes(
                $"set bot_friends {bots.Friends}\nset bot_enemies {bots.Enemies}\n"));
        // g_gametype is latched (a console set waits for the next registration): the probe writes it as code does.
        if (gametype != null)
            using (host.Enter()) T6.Content.LuiCod.Dvars.Current.Dvar_SetFromStringByNameFromSource("g_gametype"u8, Encoding.Latin1.GetBytes(gametype), DvarSetSource.Internal);
        using (host.Enter()) host.Engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes($"map {map}\n"));
        host.ComFrame(1016);
        if (level.Maps.Count != 1 || level.Maps[0] != map)
            throw new InvalidOperationException("Actual map command did not reach the level handover.");
        database.LoadLevelFastFiles(map);
        levelAssetsAdmitted = database.LevelZone != null;
        if (!levelAssetsAdmitted) throw new InvalidDataException("Synchronous level asset admission completed without a source zone.");
        int milliseconds = 0, completed = 0;
        using var scope = host.Enter();
        string? standin = T6ListenServerHost.StandinRoot(Console.WriteLine);
        Console.WriteLine($"client-vm-startup: server script standin={(standin ?? "absent")} (NOT RETAIL when present)");
        var env = T6ServerBoot.CreateEnvironment(database, host, assets, standin, () => milliseconds,
            text => Console.WriteLine("server: " + text), Console.WriteLine);
        var game = new T6ServerGame(env);
        T6ListenServer? server = null;
        T6ClientConnection? listen = null;
        T6ClientScriptFx? scriptFx = null;
        T6FxRuntime? fx = null;
        bool booted = false;
        try
        {
            game.Scr_InitSystemBoot();
            game.SV_SpawnServer(map, preloaded: false, migrate: 0);
            booted = true;
            game.RegisterSnapshotExtension(T6ServerGame.PlayerPresentationExtension, game.BuildPlayerPresentation);
            game.RegisterSnapshotExtension(T6ServerGame.MissileStateExtension, game.BuildMissileStates);
            game.RegisterSnapshotExtension(T6ServerGame.MovementEntityStateExtension, game.BuildMovementEntityStates);
            game.RegisterSnapshotExtension(T6ServerGame.ActorStateExtension, game.BuildActorStates);
            game.SessionServices = new LuiCodServerSessionServices(host.Engine);
            var cg = new T6CgViewDriver(Console.WriteLine);
            host.Engine.hudDraw.Gates = new T6HudWeaponGates(game.WeaponDefs, () => cg.Cg, host.Engine);
            host.Engine.HudWeaponQueries = new T6HudWeaponQueries(game.WeaponDefs, game.LiveWeaponDvars.Values);
            var hud = new LuiCodCgameHudState(host.Engine);
            host.CgameSource = hud;
            server = new T6ListenServer(game, new ServerPmoveWorld(game), () => game.LevelCollision.ClipMapBlob, hud);
            listen = server.Client;
            listen.ClientView = cg;
            hud.ViewProvider = target => CgameSnapshotFeed.PublishPredicted(listen.Prediction, target);
            host.Engine.ClientCommands = listen;
            listen.BindClientScripts(env);
            T6AnimScriptFactory.Attach(listen.Prediction.Host, database, game.WeaponRegistry, game.WeaponDefs);
            // This admission loads actual CSC callback handles, structs, map main,
            // autoexec and the clientfield protocol before the first script frame.
            listen.ConnectLocalClient(@"\name\ClientVmProbe\cg_predictItems\1", host.Engine.GamerProfile.exeSettings);
            var world = listen.ClientScriptWorld ?? throw new InvalidOperationException("Received gamestate did not create the CSC owner.");
            if (game.clientInst.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT ||
                game.clientInst.host is not T6ClientScriptHost || ReferenceEquals(game.clientInst.host, game.inst.host))
                throw new InvalidOperationException("Probe did not bind the real separate client script host.");
            var graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
            using var collision = CaptureCollision(game);
            var motion = new T6FxMotion(graph) { TraceSource = collision.Trace };
            fx = new T6FxRuntime(graph, HksCrt.rand, motion.Position) { ResetMotionForRewind = motion.ResetEffects };
            scriptFx = world.ScriptFx;
            int refusedEffects = 0;
            scriptFx.Blocked = error => { ++refusedEffects; Console.WriteLine("client-vm-startup: FX not played: " + error.Message); };
            scriptFx.Bind(fx, header =>
            {
                // Admission checks only immutable simulation dependencies. No
                // renderer capability is fabricated for this diagnostic.
                if (!graph.Effects.ContainsKey(header)) throw new InvalidDataException("CSC requested an uncaptured FX definition.");
                // The live scene's refusal of a definition it has no owner for (an equipment explosion's collision
                // element): the script FX owner must turn it into "not played", never into a failed tick.
                T6ClientFxScene.PreflightImmutable(graph, header);
            }, (entity, tag) => match is null
                ? throw new NotSupportedException("Client VM probe has no evaluated DObj/tag scene; bolted FX requires live admission.")
                : new T6FxBoltLifecycle.Binding(new(entity, 0, 0x3ff), default, 0, DiagnosticBoltOwner));
            if (match is not null) fx.ResolveBolt = (_, _) => default;
            if (match is not null)
            {
                world.DObjs.Bind(_ => default);
                // CG_General / CG_ScriptMover give a DObj to an entity that has a model; every other type is reported
                // to hold one.
                world.DObjs.BindExistence(owner =>
                {
                    if (owner.Predicted || world.FindPacketEntity(owner.Entity) is not { } packet) return true;
                    int packetType = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.eType));
                    // An item holds a DObj when the server gave it a model the client has.
                    if (packetType == 3)
                        return System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.index)) is var index and not 0 &&
                            (database.Find(XAssetType.XModel, Encoding.Latin1.GetString(host.Engine.gameState.Get(0x436 + index)))?.Header ?? 0) != 0;
                    if (packetType is not (0 or 6)) return true;
                    bool modelled = false;
                    world.CaptureOwnedReceivedModels(description =>
                    { if (description.Entity == owner.Entity && description.Models.Length != 0) modelled = true; }, _ => default);
                    return modelled;
                });
                // A client script mover's DObj is the world's own (setmodel), a general entity's or script mover's the
                // composition the world describes to the received model scene. A missile's is its weapon's projectile
                // model (CG_Missile; the retrieval hint model, worldModel[2], is the missile presentation's state, which
                // the probe does not run). The probe has no scene for the others.
                world.DObjs.BindModels(owner =>
                {
                    if (world.FakeEntities.FindEntity(owner.Entity) != null) return world.ClientScriptEntityModels(owner.Entity);
                    uint[]? models = null;
                    if (world.FindPacketEntity(owner.Entity) is { } missile &&
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(missile.Image.AsSpan(GL.entityState_s.eType)) == 4)
                    {
                        uint weapon = T6MissilePresentation.ResolveWeapon(new(owner.Entity, missile.Generation, missile.Image, false, 0, null), game.WeaponDefs);
                        uint projectile = game.WeaponDefs.Def(weapon).projectileModel;
                        if (projectile != 0) return [projectile];
                    }
                    // An item (CG_Item) draws the model the server set on it: s.index names it in the model configstrings.
                    if (world.FindPacketEntity(owner.Entity) is { } item &&
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(item.Image.AsSpan(GL.entityState_s.eType)) == 3 &&
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(item.Image.AsSpan(GL.entityState_s.index)) is var itemModel and not 0 &&
                        database.Find(XAssetType.XModel, Encoding.Latin1.GetString(host.Engine.gameState.Get(0x436 + itemModel)))?.Header is { } itemHeader and not 0)
                        return [itemHeader];
                    world.CaptureOwnedReceivedModels(description =>
                    {
                        if (description.Entity == owner.Entity && description.Generation == owner.Generation && description.Models.Length != 0)
                            models = description.Models.Select(model => model.Header).ToArray();
                    }, _ => default);
                    return models ?? throw new GscTrapException(0x005d2590,
                        $"Client VM probe has no model scene for the DObj of packet entity {owner.Entity} (type {(world.FindPacketEntity(owner.Entity) is { } packet ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.eType)) : -1)}).");
                });
                // Entity sounds read the cgame pose resolver (T6ClientScriptWorld.CentPose), which has no presentation
                // owner here: CG_InterpolateEntityPosition's pose.
                // The killcam boundary resets presentation owners (smoke, destructibles, marks, entity lerp) this
                // probe does not have: nothing to reset.
                listen.KillcamResetOwners = new((_, _) => { }, (_, _) => { }, () => { }, _ => { });
                // The legacy MenuDef HUD (fullscreen_dirt, ...) has no display context in production either: animateui
                // on one of its items is a trap there. Here a recording context stands in so the scripts run on.
                host.Engine.BindLegacyUiAnimationContexts(new DiagnosticUiContext(() => milliseconds), new DiagnosticUiContext(() => milliseconds));
                Console.WriteLine("client-vm-startup: --match DIAGNOSTIC DObj owner (every entity has a DObj, no tag resolves, no bolt is captured)");
            }
            int play = 0;
            uint initialClientTime = game.clientInst.gScrVarPub.time;
            bool firstSnapshot = false;
            // Permit the normal first-snapshot handover, but require the full
            // budget of real Scr_IncTime steps after it. No-snapshot scheduling
            // alone cannot satisfy the probe.
            for (int tick = 0; tick < checked(budget + 100) &&
                game.clientInst.gScrVarPub.time - initialClientTime < (uint)budget; ++tick)
            {
                milliseconds += T6ListenServer.ServerFrameMs;
                // Ordinary received protocol and actual VM scheduler, including
                // localclientconnect and packet clientfield callback execution.
                T6InputSample input = default;
                if (match is not null)
                {
                    if (tick == 20) game.SendMenuResponse(listen.LocalClient, "team_marinesopfor", "autoassign");
                    if (tick == 40) game.SendMenuResponse(listen.LocalClient, "changeclass", "class_smg");
                    if (game.Facts(listen.LocalClient).SessionState == 0)
                    {
                        ++play;
                        input = new(MoveForward: 1f, MoveRight: 0f, LookPitchDown: 0f, LookYawLeft: play % 200 < 40 ? 0.5f : 0f,
                            Sprint: false, JumpPressed: play % 300 == 60, JumpHeld: play % 300 is >= 60 and < 64,
                            StanceHeld: false, StancePressed: false, StanceReleased: false, TogglePronePressed: false);
                    }
                }
                server.Step(T6ListenServer.ServerFrameMs / 1000.0, input);
                listen.RunClientRandomSounds();
                // CL_FirstSnapshot/LUI requests admission; the subsequent
                // listen gameplay phase actually admits the retained packet.
                if (!firstSnapshot && hud.HasSnapshot)
                {
                    host.FirstSnapshot();
                    firstSnapshot = true;
                }
                host.ComFrame(1016 + milliseconds);
                scriptFx.Frame(world.ClientTime);
                var publication = fx.Update(world.ClientTime);
                motion.Retain(publication);
                sound.Pump(milliseconds);
                ++completed;
                if (completed == 1 || completed % 25 == 0)
                    Console.WriteLine($"client-vm-startup: frames={completed} instance1-time={game.clientInst.gScrVarPub.time} snapshot={world.HasSnapshot} effects={fx.ActiveEffects} gametype={Encoding.Latin1.GetString(T6.Content.LuiCod.Dvars.Dvar_GetString(game.Dvars.Dvar_FindVar("g_gametype")))}");
            }
            if (!world.HasSnapshot || listen.LastSnapshot == null ||
                (world.PredictedEntityFlags & 2) == 0 || world.PredictedEntityImage == null ||
                game.clientInst.gScrVarPub.time - initialClientTime < (uint)budget || server.ServerFrames == 0)
                throw new InvalidOperationException("No actual received snapshot/client VM time advancement was demonstrated.");
            // An effect the live FX scene refuses (the equipment explosion that failed a live tick): through the same
            // admission as playfx and EV_PLAY_FX it is not played, handle 0, reported once.
            if (database.Find(XAssetType.Fx, "explosions/fx_exp_equipment_lg")?.Header is { } refusedFx && refusedFx != 0)
            {
                int reportsBefore = refusedEffects, activeBefore = fx.ActiveEffects;
                int first = scriptFx.Play(refusedFx, T6FxScheduling.Frame.Identity, world.ClientTime);
                int again = scriptFx.Play(refusedFx, T6FxScheduling.Frame.Identity, world.ClientTime);
                if (first != 0 || again != 0 || fx.ActiveEffects != activeBefore || refusedEffects > reportsBefore + 1)
                    throw new InvalidOperationException("A refused FX definition was played or reported more than once.");
                Console.WriteLine($"client-vm-startup: refused FX explosions/fx_exp_equipment_lg: handle 0, {refusedEffects} definition(s) reported in this run");
            }
            if (match is not null)
                Console.WriteLine("client-vm-startup: client script models: " + string.Join("; ", world.ClientScriptModelSummary()));
                Console.WriteLine("client-vm-startup: client triggers: " + world.ClientTriggerSummary());
            Console.WriteLine($"PASS client-vm-startup: {completed} scheduler frames, {game.clientInst.gScrVarPub.time - initialClientTime} actual instance1 time increments; render publication DISABLED; menus/spawn/HUD/weapon rendering remain live acceptance gates.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAIL client-vm-startup after {completed} frames: {error}");
            return 1;
        }
        finally
        {
            // Dispose under the still-entered real host. The listen owner enters
            // its gameplay shutdown phase and releases CSC before server strings.
            try { server?.Dispose(); }
            finally
            {
                scriptFx?.Unbind(); fx?.Clear();
                host.Engine.ClientCommands = null;
                host.CgameSource = null;
                try { if (booted) game.G_ShutdownGame(complete: true); }
                finally { game.mem.Dispose(); }
            }
        }
    }

    static readonly object DiagnosticBoltOwner = new();

    // DIAGNOSTIC (--match): not a display context, nothing is drawn.
    sealed class DiagnosticUiContext(Func<int> time) : ILegacyUiAnimationContext
    {
        public int RealTime => time();
        public int SystemTime => time();
        public float SpeedScale => 1;
        public void RequireItemOwner(uint item, uint targetState) { }
        public float EvaluateExpression(uint item, uint expression) => 0;
        public void RunEventScript(uint item, uint script) { }
    }

    static T6FxCollisionWorld CaptureCollision(T6ServerGame game)
    {
        var zone = game.Database.LevelZone ?? throw new InvalidDataException("No authored level collision zone.");
        var entry = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).FirstOrDefault()
            ?? throw new InvalidDataException("No authored source clipmap.");
        int triangles = zone.I32(entry.Header + L.clipMap_t.triCount);
        uint edgeTable = zone.U32(entry.Header + L.clipMap_t.triEdgeIsWalkable);
        if (triangles < 0 || (triangles != 0 && edgeTable == 0)) throw new InvalidDataException("Invalid source CM edge table.");
        var collision = new T6FxCollisionWorld(game.LevelCollision.ClipMapBlob,
            triangles == 0 ? [] : zone.Bytes(edgeTable, checked((triangles * 3 + 7) / 8)));
        if (collision.TriangleCount == triangles) return collision;
        collision.Dispose();
        throw new InvalidDataException("Captured source CM differs from the prediction collision hierarchy.");
    }

    sealed class LevelTransition : ILuiCodLevelHost
    {
        internal readonly List<string> Maps = [];
        public void LoadLevel(string mapName) => Maps.Add(mapName);
    }
}
