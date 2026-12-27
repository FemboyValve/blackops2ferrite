using System.Diagnostics;
using System.Globalization;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Hks;

namespace T6.Game;

// ============================================================================
// `flow <install> <script> --connect=<host:port>` (task G2 C1): the headless player as a CLIENT-ONLY process. The front end boots, the script
// runs the console command `connect {connect}` ({connect} is replaced with the endpoint), the client handshakes with the server of another
// process (`server <install> <map> --net-listen=<port> ...`), reads the gamestate, loads the level the serverinfo names (the same hand-over
// the `map` command takes) and joins as a remote cgame: no T6ServerGame is spawned. The match loop is T6ListenServerFlowHarness.Session.Match's
// with the server frames removed and real time driving the client clock; the script plays (menus, move, look, probes) and `cmd disconnect`
// / the server's disconnect / a timeout ends the session back on the front end. Exit 0: the script ran to its end.
// Probes of the remote session (until probe <KEY> <VALUE>): remote.spawned, remote.moved (own origin moved >= 10 units since the spawn),
// remote.origin, remote.others (player entities other than ourselves in the snapshot), remote.otherplayers (yes at >= 1), remote.snapshots,
// remote.state, remote.weapons, remote.map, remote.endreason.
// ============================================================================

public static partial class T6ListenServerFlowHarness
{
    sealed partial class Session
    {
        /// <summary>The endpoint of `--connect=`: the front end's `connect` command is answered by a remote session instead of a listen server.</summary>
        internal string? ConnectTarget { get; set; }

        // The remote session's own observations (the remote.* probes).
        System.Numerics.Vector3 remoteFirstOrigin;
        bool remoteHaveFirstOrigin;
        float remoteMoved;
        T6RemoteClientSession? remoteSession;
        string? remoteEndReason;
        // D1 / C3: the connection a level change (the server's gamestate for another map) handed back, resumed by Play after the front end is back.
        T6RemoteClientDriver.Handover? remoteResume;
        int remoteLevelChanges;
        int remoteOwnClient = -1;
        int remoteFirstServerId = -1;

        /// <summary>The level of the connection's gamestate is loaded (the host's hand-over ran): the session can join.</summary>
        bool RemoteReady()
        {
            var driver = T6RemoteClientDriver.ForHost(host);
            return driver.Current == T6RemoteClientDriver.Stage.Loading && levelLoaded && level.Requested is { } map &&
                string.Equals(map, driver.LevelMap, StringComparison.OrdinalIgnoreCase);
        }

        string? ProbeRemote(string key)
        {
            var inv = CultureInfo.InvariantCulture;
            if (!key.StartsWith("remote.", StringComparison.Ordinal))
                return null;
            var s = remoteSession;
            switch (key)
            {
                case "remote.endreason":
                    return remoteEndReason ?? s?.EndReason ?? "none";
                case "remote.snapshots":
                    return (s?.Link.SnapshotsReceived ?? 0).ToString(inv);
                case "remote.state":
                    return s?.Link.State.ToString() ?? "none";
                case "remote.weapons":
                    return (s?.Content.WeaponRegistry.bg_numWeapons ?? 0).ToString(inv);
                case "remote.map":
                    return s?.Client.ClientGame.MapName ?? "none";
                // D1 lifecycle probes (the connection outlives the sessions of a level change, so these read the link; "none" between two sessions)
                case "remote.gamestates":
                    return (s?.Link.GamestatesReceived ?? 0).ToString(inv);
                case "remote.restarts":
                    return (s?.Link.MapRestartCommands ?? 0).ToString(inv);
                case "remote.serverid":
                    return s is null ? "none" : s.Link.ServerId.ToString(inv);
                // sv_serverId: a fast_restart advances the low nibble (SV_MapRestart), a full restart / map change the high one (SV_SpawnServer); relative to the first snapshot of this session
                case "remote.serverid.low":
                    return s is null || remoteFirstServerId < 0 ? "none" : ((s.Link.ServerId ^ remoteFirstServerId) & 0x0f) != 0 ? "yes" : "no";
                case "remote.serverid.high":
                    return s is null || remoteFirstServerId < 0 ? "none" : ((s.Link.ServerId ^ remoteFirstServerId) & 0xf0) != 0 ? "yes" : "no";
                case "remote.levelchanges":
                    return remoteLevelChanges.ToString(inv);
                case "remote.sessions":
                    return Matches.ToString(inv);
                case "remote.level":
                    return T6RemoteClientDriver.ForHost(host).LevelMap is { Length: > 0 } lvl ? lvl : "none";
            }
            if (s is null)
                return null;
            var authority = s.Client.Prediction.ServerState;
            switch (key)
            {
                case "remote.pmtype":
                    return authority is null ? "none" : authority.PmType.ToString(inv);
                case "remote.intermission":
                    return authority is { PmType: 6 } ? "yes" : "no";                  // PM_INTERMISSION (GCmds.PlayerPmTypeIntermission)
                case "remote.pscient":
                    return PsClientNum(s)?.ToString(inv);
                case "remote.following":
                    // otherFlags bit 2 (OtherFlagFollowing, GSpectator.SpectatorClientEndFrame): the snapshot carries the followed client's state. NOT ps.clientNum: a connecting spectator's own clientNum may be unset (0 = the host's slot), which made the clientNum comparison unreliable
                    return s.Link.LastSnapshot is { } followSnap && (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(followSnap.PlayerState.AsSpan(GL.playerState_s.otherFlags)) & 2) != 0 ? "yes" : "no";
                case "remote.ownclient":
                    return remoteOwnClient.ToString(inv);
            }
            bool spawned = authority is { PmType: 0, WeaponData: not 0 };
            switch (key)
            {
                case "remote.spawned":
                    return spawned ? "yes" : "no";
                case "remote.origin":
                    return s.Client.Prediction.Predicted is { } p ? string.Create(inv, $"{p.Origin.X:F1}_{p.Origin.Y:F1}_{p.Origin.Z:F1}") : null;
                case "remote.moved":
                    return remoteMoved >= 10f ? "yes" : "no";
                case "remote.others":
                    return CountOtherPlayers(s).ToString(inv);
                case "remote.otherplayers":
                    return CountOtherPlayers(s) >= 1 ? "yes" : "no";
            }
            return null;
        }

        // --verbose: the client UI state of each remote session around its FirstSnapshot (the second level of a rotation shows no HUD / menus; compare the sessions).
        void DiagnoseRemoteUi(string when, T6ClientConnection listen)
        {
            if (!verbose)
                return;
            // Every field is read on its own and prints '?' when it cannot be read: a diagnostic never fails the run.
            static string Safe<T>(Func<T> read)
            {
                try { return read()?.ToString() ?? "null"; }
                catch (Exception) { return "?"; }
            }
            try
            {
                using (host.Enter())
                {
                    var e = host.Engine;
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"flow: UI[{when}] session {Matches + 1}: connectionState {Safe(() => host.ConnectionState)}, clientUIActiveFlags 0x{Safe(() => e.clientUIActiveFlags.ToString("x"))}, " +
                        $"keyCatchers 0x{Safe(() => e.keyCatchers.ToString("x"))}, currentMenuType 0x{Safe(() => e.currentMenuType.ToString("x"))}");
                    sb.Append($", splitscreen_playerCount {Safe(() => host.Dvars.Dvar_FindVar("splitscreen_playerCount"u8) is { } p ? T6.Content.LuiCod.Dvars.Dvar_GetInt(p) : -1)}");
                    sb.Append($", cgArray {Safe(() => e.cgArray is { } cg ? "time " + cg.time : "none")}, cgsArray {Safe(() => e.cgsArray is { } cgs ? "serverCommandSequence " + cgs.serverCommandSequence : "none")}");
                    sb.Append($", LUI isFrontend {Safe(() => LuiCod.LUI_CoD_isFrontend_desc)}, roots active [0]={Safe(() => LuiCod.LUI_CoD_rootActive(0))} [1]={Safe(() => LuiCod.LUI_CoD_rootActive(1))}");
                    sb.Append($", cgame map {Safe(() => listen.ClientGame.MapName)}");
                    Console.WriteLine(sb.ToString());
                    Console.WriteLine($"flow: UI[{when}] the last {Safe(() => listen.RecentServerCommands.Count)} server commands the cgame received: " +
                        Safe(() => string.Join(" | ", listen.RecentServerCommands.Select(c => c.Replace('\n', ' ')))));
                }
            }
            catch (Exception failure)
            {
                Console.WriteLine($"flow: UI[{when}] diagnostic failed: {failure.GetType().Name}: {failure.Message}");
            }
        }

        // The playerState's clientNum of the newest snapshot (our own slot, or the followed client's while spectating).
        static int? PsClientNum(T6RemoteClientSession s) =>
            s.Link.LastSnapshot is { } snapshot
                ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.clientNum))
                : null;

        // `$serverid` and `$menu(<name>)` of a flow `cmd` line: the server id the uplink carries and the index of a menu in the configstrings (0x80a + n, Cmd_MenuResponse_f).
        string ExpandFlowCommand(string text)
        {
            var inv = CultureInfo.InvariantCulture;
            if (remoteSession is not { } s)
                return text;
            text = text.Replace("$serverid", s.Link.ServerId.ToString(inv), StringComparison.Ordinal);
            int at;
            while ((at = text.IndexOf("$menu(", StringComparison.Ordinal)) >= 0)
            {
                int close = text.IndexOf(')', at);
                if (close < 0)
                    break;
                string name = text[(at + 6)..close];
                string[] cs = s.Link.GamestateConfigstrings;
                int index = -1;
                for (int n = 0; n < 0x20 && 0x80a + n < cs.Length; ++n)
                    if (cs[0x80a + n] == name) { index = n; break; }
                text = text[..at] + index.ToString(inv) + text[(close + 1)..];
            }
            return text;
        }

        // Player entities (eType 1) of the received snapshot other than our own slot (the playerState's clientNum).
        static int CountOtherPlayers(T6RemoteClientSession s)
        {
            if (s.Client.ClientScriptWorld is not { } world || s.Link.LastSnapshot is not { } snapshot)
                return 0;
            int own = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.clientNum));
            int count = 0;
            foreach (var entity in world.PacketEntities)
            {
                int number = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number));
                ushort type = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
                if (type == 1 && number != own)
                    ++count;
            }
            return count;
        }

        void ObserveRemote(T6RemoteClientSession s)
        {
            if (remoteFirstServerId < 0 && s.Link.SnapshotsReceived > 0)
                remoteFirstServerId = s.Link.ServerId;
            if (remoteOwnClient < 0 && PsClientNum(s) is { } own and >= 0)
                remoteOwnClient = own;                       // the first snapshot's player state is our own client (a spectator follows only after joining)
            if (s.Client.Prediction.ServerState is not { PmType: 0, WeaponData: not 0 } || s.Client.Prediction.Predicted is not { } p)
                return;
            if (!remoteHaveFirstOrigin)
            {
                remoteHaveFirstOrigin = true;
                remoteFirstOrigin = p.Origin;
                Console.WriteLine($"flow: remote player spawned at {p.Origin.X:F1} {p.Origin.Y:F1} {p.Origin.Z:F1} (frame {Frames})");
            }
            remoteMoved = Math.Max(remoteMoved, System.Numerics.Vector3.Distance(p.Origin, remoteFirstOrigin));
        }

        /// <summary>One match as a remote client: the connection's level is loaded, the cgame joins, the session runs to its end. True when it ended.</summary>
        bool RemoteMatch()
        {
            string map = level.Requested!;
            using var scope = host.Enter();
            var driver = T6RemoteClientDriver.ForHost(host);
            T6RemoteClientDriver.Handover handover = driver.Take();
            Console.WriteLine($"flow: remote join: {map} loaded, gametype '{handover.ServerInfo.Gametype}', {handover.Configstrings.Length} configstrings, endpoint {driver.Endpoint} (frame {Frames})");
            int milliseconds = 0;
            string? standin = T6ListenServerHost.StandinRoot(Console.WriteLine);
            T6ServerGame? content = null;
            T6RemoteClientSession? remote = null;
            T6ClientScriptFx? scriptFx = null;
            T6CgameOwnerMount? cgames = null;
            T6FxRuntime? fx = null;
            T6CgViewDriver? matchView = null;
            remoteHaveFirstOrigin = false;
            remoteMoved = 0;
            remoteEndReason = null;
            remoteOwnClient = -1;
            remoteFirstServerId = -1;
            try
            {
                var cg = matchView = new T6CgViewDriver(_ => { });
                var hud = new LuiCodCgameHudState(host.Engine);
                host.CgameSource = hud;
                remote = T6RemoteClientSessionFactory.Create(handover, database, host, assets, standin, () => milliseconds,
                    text => { if (verbose) Console.WriteLine("flow: " + text); },
                    clientWorld: new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])),
                    clipMapBlob: () => content!.LevelCollision.ClipMapBlob, hud, enterHost: null,
                    onSessionEnd: reason =>
                    {
                        remoteEndReason = reason;
                        if (reason is not ("PLATFORM_DISCONNECTED_FROM_SERVER" or "EXE_DISCONNECTED"))
                            host.QueueRemoteErrorPopup(reason);
                    },
                    onDispose: null,
                    contentWorld: shell => { content = shell; return new ServerPmoveWorld(shell); });
                remoteSession = remote;
                var listen = remote.Client;
                content = remote.Content;
                Console.WriteLine($"flow: remote client game built: {content.WeaponRegistry.bg_numWeapons} weapons from the configstrings, level '{listen.ClientGame.MapName}', no server game spawned");
                host.Engine.hudDraw.Gates = new T6HudWeaponGates(content.WeaponDefs, () => cg.Cg, host.Engine);
                host.Engine.HudWeaponQueries = new T6HudWeaponQueries(content.WeaponDefs, content.LiveWeaponDvars.Values);
                listen.ClientView = cg;
                hud.ViewProvider = target => T6ListenServerHost.PublishView(cg.Cg, listen, target, renderedCamera: null);
                cg.BindWeaponDefs(content.WeaponDefs);
                cg.DisplayAspect = () => host.Engine.hudDraw.ScrPlace_GetView(0).realViewportSize.X / host.Engine.hudDraw.ScrPlace_GetView(0).realViewportSize.Y;
                host.Engine.ClientCommands = listen;
                listen.FlowCommandExpander = ExpandFlowCommand;
                host.ClientViewAngles = listen.CommandViewAngles;
                listen.BindSpectatorCommandStage((ref uint buttons0) => host.ProcessSpectatorCommand(0, ref buttons0));
                listen.Prediction.Host.BindShellShockParameters(host.Engine.ShellShockParameters);
                host.ResetClientInput();
                var playerDObjs = new T6PlayerDObjCompositions(Console.WriteLine);
                T6FxGraph? graph = null;
                IDisposable BindScriptFx(T6ClientScriptWorld created, T6FxGraph effects, T6FxRuntime runtime)
                {
                    var owner = scriptFx = created.ScriptFx;
                    owner.Bind(runtime, header =>
                    {
                        if (!effects.Effects.ContainsKey(header)) throw new InvalidDataException("CSC requested an uncaptured FX definition.");
                    }, (entity, tag) => new T6FxBoltLifecycle.Binding(new(entity, 0, 0x3ff), default, 0, DiagnosticBoltOwner));
                    owner.Blocked = error => Console.WriteLine("flow: FX not played: " + error.Message);
                    return new CgameRelease(() =>
                    {
                        if (ReferenceEquals(scriptFx, owner)) scriptFx = null;
                        try { owner.Unbind(); }
                        finally { runtime.Clear(); }
                    });
                }
                cgames = new T6CgameOwnerMount(listen, created =>
                {
                    BindDiagnosticDObjs(created, content, playerDObjs);
                    return graph != null && fx != null ? BindScriptFx(created, graph, fx) : null;
                });
                // CL_ParseGamestate -> CG_Init: the gamestate the handshake queued is delivered.
                listen.ConnectRemoteClient();
                if (cgames.World is not { } connected || !ReferenceEquals(connected, listen.ClientScriptWorld))
                    throw new InvalidOperationException("The gamestate did not create the client script owner.");
                graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
                using var collision = CaptureCollision(content);
                var motion = new T6FxMotion(graph) { TraceSource = collision.Trace };
                fx = new T6FxRuntime(graph, HksCrt.rand, motion.Position) { ResetMotionForRewind = motion.ResetEffects };
                cgames.Remount();
                var mounts = cgames;
                fx.ResolveBolt = (_, _) => default;
                var aimFx = fx;
                listen.AimAssist.SightBlockingEffectsActive = () => aimFx.HasSightBlockingEffects;
                listen.AimAssist.TagSource = (entity, _, tag) => content.DiagnosticServerTagPos(entity, tag);   // NOT RETAIL, headless (see Match)
                listen.KillcamResetOwners = new((_, _) => { }, (_, _) => { }, () => { }, _ => { });
                host.Engine.BindLegacyUiAnimationContexts(new DiagnosticUiContext(() => milliseconds), new DiagnosticUiContext(() => milliseconds));
                Console.WriteLine($"flow: remote client joined {driver.Endpoint} (frame {Frames}); the gametype spawns the player after the menus");

                script.PlayerPose = () => listen.Prediction.Predicted is { } p
                    ? new LuiCodScriptedSession.Pose(p.Origin.X, p.Origin.Y, p.Origin.Z, p.Origin.Z + p.ViewHeightCurrent, p.ViewanglesPitch, p.ViewanglesYaw)
                    : null;
                script.GameState = filter => listen.Prediction.Predicted is { } p
                    ? string.Create(CultureInfo.InvariantCulture, $"remote origin {p.Origin.X:F1} {p.Origin.Y:F1} {p.Origin.Z:F1} others {CountOtherPlayers(remote)} snapshots {remote.Link.SnapshotsReceived}")
                    : "remote: no player state yet";
                var predictionBase = (Corrections: 0, Comparisons: 0);
                script.Probe = key => ProbeRemote(key) ?? ProbeCgames(mounts, listen, scriptFx, key) ?? ProbePrediction(listen, key, ref predictionBase) ??
                    ProbeClientEntities(mounts.World!, host, key) ?? ProbeHud(host, key);
                bool firstSnapshot = false;
                int matchFrames = 0;
                var timer = Stopwatch.StartNew();
                long last = timer.ElapsedMilliseconds;
                while (!remote.SessionEnded)
                {
                    if (Stop) return false;
                    Thread.Sleep(4);                                  // real time: the server of the other process runs on its own clock
                    long now = timer.ElapsedMilliseconds;
                    int step = (int)Math.Clamp(now - last, 1, 100);
                    last = now;
                    milliseconds += step;
                    clock += step;
                    ++Frames;
                    ++matchFrames;
                    script.Tick(host, clock);
                    listen.Prediction.Pm.ViewChange = 0.0f;
                    listen.Prediction.Pm.ViewChangeTime = cg.StepViewStart;
                    remote.Step(step / 1000.0, ScriptedInput(host, script));
                    if (remote.SessionEnded) break;
                    ObserveRemote(remote);
                    playerDObjs.Snapshot(listen.LastSnapshot);
                    if (listen.Prediction.Predicted is not null)
                    {
                        cg.PredictionFrame(listen.Prediction.Pm, listen.Prediction.ClientTime, listen.Prediction.PredictsCommands,
                            listen.Prediction.ServerState?.PmType, listen.Prediction.SnapshotServerTime, damageFeedback: false);
                        listen.AimAssistFrame();
                    }
                    listen.RunClientRandomSounds();
                    if (!firstSnapshot && hud.HasSnapshot)
                    {
                        DiagnoseRemoteUi("before FirstSnapshot", listen);
                        host.FirstSnapshot();
                        firstSnapshot = true;
                        DiagnoseRemoteUi("after FirstSnapshot", listen);
                        Console.WriteLine($"flow: remote first snapshot (frame {Frames}, server time {remote.Link.LastSnapshot?.ServerTime})");
                    }
                    ClientFrame(host, sink, clock);
                    host.RemoteClientFrame(clock);
                    var cgame = mounts.World ?? throw new InvalidOperationException("No cgame is mounted.");
                    scriptFx!.Frame(cgame.ClientTime);
                    motion.Retain(fx.Update(cgame.ClientTime));
                    sound.Pump(milliseconds);
                    if (matchFrames % 300 == 0)
                        Console.WriteLine($"flow: remote frame {matchFrames} snapshots {remote.Link.SnapshotsReceived} state {host.ConnectionState} spawned {ProbeRemote("remote.spawned")} " +
                            $"origin {ProbeRemote("remote.origin")} moved {remoteMoved:F1} others {CountOtherPlayers(remote)}");
                }
                ++Matches;
                Console.WriteLine($"flow: remote match {Matches} ended after {matchFrames} frames: {remote.EndReason}; moved {remoteMoved:F1} units, " +
                    $"{remote.Link.SnapshotsReceived} snapshots, {remote.Link.DecodeFailures} decode failures, {remote.Link.GamestatesReceived} gamestates, " +
                    $"{remote.Link.MapRestartCommands} map restart commands");
                if (remote.LevelChange is { } change)
                {
                    // C3: the server moved to another level on this connection: the session is gone, the connection stays; Play resumes it once the front end is back
                    remoteResume = handover;
                    ++remoteLevelChanges;
                    remoteEndReason = T6RemoteClientSession.LevelChangeReason;
                    Console.WriteLine($"flow: remote level change to {change.Map} (the server's new gamestate, server id {remote.Link.ServerId})");
                }
                host.ShutdownLocalMatch();
                return true;
            }
            catch (Exception failure)
            {
                Console.WriteLine("flow: remote match failed: " + failure);
                throw;
            }
            finally
            {
                script.PlayerPose = null;
                script.GameState = null;
                script.Probe = ProbeRemote;   // between sessions the remote.* probes that need no session (endreason, level, levelchanges ...) keep answering
                script.Route = null;
                try
                {
                    try { cgames?.Dispose(); }
                    finally { scriptFx?.Unbind(); fx?.Clear(); }
                    host.Engine.ClientCommands = null;
                    host.ClientViewAngles = null;
                    host.CgameSource = null;
                }
                finally
                {
                    try
                    {
                        if (remote is not null) remote.Dispose();
                        else handover.Socket.Dispose();
                    }
                    finally
                    {
                        remoteSession = null;
                        matchView?.Dispose();
                    }
                }
            }
        }
    }
}
