using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// G4's headless rig (Docs/T6HudPort.md "Verification"): the server game booted without scripts (the retail client boot,
// the level's zones, the script system, scr_const, the configstrings of SV_SpawnServer) so that the HUD-family
// builtins can be called as the VM calls them -- parameters pushed with parameter 0 on top, outparamcount set, the
// registered handler run, the pushed result or the script error read back -- without waiting for a gametype to run.
//   BlackOps2CSharpTests hud <install> [map] [suite...]
// Suites: static methods marked [HudSuite("name")] taking the rig (found by reflection); a failed Check prints "FAIL ..." and fails the run.
// ============================================================================

internal sealed class T6HudRig : IDisposable
{
    /// <summary>The server game of the running suite. Every suite gets its own (<see cref="NewWorld"/>): a fresh game memory,
    /// script VM and string table, and fresh managed game state.</summary>
    public T6ServerGame Game { get; private set; }
    public GscInstance Inst { get; private set; }
    readonly T6ServerEnvironment env_;
    readonly int initialSessionModeState_, initialGameModeState_;
    readonly bool initialServerRunning_;
    public readonly List<string> Printed = [];
    readonly XAssetDatabase database_;
    readonly T6ImageSource images_;
    readonly LuiCodHost host_;
    /// <summary>The client host's engine (the cgame side of round-trip suites).</summary>
    public LuiCodEngine ClientEngine => host_.Engine;
    public void TaskFrame() => host_.TaskFrame();
    public void RegisterServerDvars() => host_.Dvars.Boot(host_, host_.Dvars.BG_RegisterServerDvars);
    internal void RegisterBgDvarsOnCurrentHost(Dvars registry) => registry.Boot(host_, registry.BG_RegisterDvars);
    public int Failures { get; private set; }
    public int Passed { get; private set; }

    sealed class NullLevelHost : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) { }
    }

    public static T6HudRig Create(string install, string map)
    {
        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        var images = new T6ImageSource(install, language);
        var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        var host = new LuiCodHost(ui, new LuiRenderRecordingSink());
        host.Print = _ => { };
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        host.LevelHost = new NullLevelHost();
        host.LoadedFraction = () => 1.0f;
        host.Engine.ServerCommands = host;
        host.SetTime(1000);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        database.LoadLevelFastFiles(map);
        var printed = new List<string>();
        var env = new T6ServerEnvironment
        {
            Database = database,
            Dvars = host.Dvars,
            StandinRoot = null,
            Sys_Milliseconds = () => 0,
            timeGetTime = () => 0,
            Print = (channel, text, type) => printed.Add(text.TrimEnd('\n')),
            SessionModeState = () => (uint)host.Engine.sessionModeState,
            DemoPlaybackInitialized = () => host.Engine.demoPlaybackInited,
            GameModeState = () => (uint)host.Engine.gameModeState,
            GameLobbyMemberCount = () =>
            {
                using var scope = host.Enter();
                return LuiCodSeam.LUI_CoD_MPSeam_PartyCountMembersEvenIfInactive(0);
            },
            GametypeSettings = host.Engine.GametypeSettings,
            StringTable_GetAsset = ui.GetStringTable,
            BG_GetCoreAsset = index => ui.GetStringTable(BgUnlockables.s_coreAssetNames[index]),
            RunDvarCatalogStage = stage => host.Dvars.Boot(host, stage),
            PhysWorld = T6PhysWorld.ForHost(host),
            ScriptProcess = T6ScriptProcess.ForHost(host),
            CgameGlobals = T6CgameGlobals.ForHost(host),
        };
        var rig = new T6HudRig(env, database, images, host, printed);
        rig.Boot();
        return rig;
    }

    T6HudRig(T6ServerEnvironment env, XAssetDatabase database, T6ImageSource images, LuiCodHost host, List<string> printed)
    {
        env_ = env;
        Game = new T6ServerGame(env);
        database_ = database;
        images_ = images;
        host_ = host;
        Printed = printed;
        Inst = null!;
        initialSessionModeState_ = host.Engine.sessionModeState;
        initialGameModeState_ = host.Engine.gameModeState;
        initialServerRunning_ = Dvars.Dvar_GetBool(env.Dvars.Dvar_FindVar("sv_running"));
    }

    /// <summary>A new world for the next suite: the previous server game is dropped whole (its game memory unmapped, its script
    /// VM, string table and every managed member with it) and a new one is booted exactly as the first was. A suite therefore
    /// cannot see what another suite left behind, in whatever order they run. Call inside the host scope (<see cref="Run"/>).
    /// What stays shared is what a process shares in retail too: the zone database, the client host and its dvars
    /// (`sv_running`, the one dvar a server's own lifetime owns, goes back to its boot value with the dropped server).</summary>
    public void NewWorld()
    {
        Game.ReleaseHostResources();
        Printed.Clear();
        host_.Engine.sessionModeState = initialSessionModeState_;
        host_.Engine.gameModeState = initialGameModeState_;
        // The dropped game is not taken down through SV_Shutdown, so a suite that started a real server (SV_SpawnServer ->
        // SV_Startup sets com_sv_running) would leave `sv_running` set in the shared dvars for whichever suite runs next.
        env_.Dvars.Dvar_SetBoolFromSource(env_.Dvars.Dvar_FindVar("sv_running"), initialServerRunning_, DvarSetSource.Internal);
        // The weapon registry is the host's too (bg_numWeapons and the tables of BgWeapons): the `map` command empties it before
        // every new server (SV_Map_f t6mp 00891d30: BG_ShutdownWeaponDefFiles 005b8930), which is what lets G_SetupWeaponDef load
        // the weapon table for that server. Without it a suite inherits the weapons some earlier suite's game registered.
        host_.Engine.Weapons.BG_ShutdownWeaponDefFiles();
        Game = new T6ServerGame(env_);
        BootInScope();
    }

    // Scr_InitSystemBoot, then the parts of G_InitGame / SV_SpawnServer the builtins read: scr_const (GScr_LoadConsts),
    // the script system, the game variables, every configstring an empty script string, the server in SS_GAME with the
    // level initializing (precaches allowed).
    void Boot()
    {
        using var enter = host_.Enter();
        BootInScope();
    }

    /// <summary>Boot inside an entered host scope (a running suite).</summary>
    void BootInScope()
    {
        Game.Scr_InitSystemBoot();
        GscConsts.GScr_LoadConsts(Game.sl, Game.scr_const);
        GscVm.Scr_InitSystem(Game.inst);
        Game.inst.gScrVmGlob.loading = 1;
        GscVariable.Scr_AllocGameVariable(Game.inst);
        // The six class maps, as GScr_LoadScripts allocates them (0048bef4..0048bf02, 00467a90). Without them every class's
        // entArrayId is 0: the objects of entity n, hud elem n and path node n all hang off variable 0 under the same key.
        Game.Scr_AllocClassMaps();
        Game.sv_emptyConfigString = (ushort)Game.sl.SL_GetString([0], 0, 0x13);
        for (int i = 0; i < Game.sv_configstrings.Length; ++i)
            Game.sv_configstrings[i] = (ushort)Game.sl.SL_GetString([0], 0, 0x13);
        // A builtin called outside a running thread: debugCode makes Scr_ErrorInternal throw back to the rig (the longjmp).
        Game.inst.gScrVmPub.debugCode = true;
        Game.sv_state = serverState_t.SS_GAME;
        Game.level_initializing = 1;
        Game.level_maxclients = 18;
        Game.level_num_entities = 0x6e;
        Game.LevelU32(GL.level_locals_t.clients) = T6GameMemory.ClientsAddress;
        Game.LevelU32(GL.level_locals_t.gentities) = T6GameMemory.EntitiesAddress;
        for (int i = 0; i < 18; ++i)
            Game.mem.U32(T6GameMemory.Ent(i) + GE.client) = T6GameMemory.Client(i);
        Inst = Game.inst;
    }

    /// <summary>Sets sSessionModeState (t6mp 02562ac4) and sGameModeState (02560890), which the server game's gates read.</summary>
    public void SetModes(int sessionModeState, int gameModeState)
    {
        host_.Engine.sessionModeState = sessionModeState;
        host_.Engine.gameModeState = gameModeState;
    }

    /// <summary>Runs <paramref name="body"/> inside the client host's scope (the dvar system and the zone database).</summary>
    public void Run(Action body)
    {
        using var enter = host_.Enter();
        body();
    }

    // ---- players ----

    /// <summary>Makes client slot <paramref name="n"/> a connected player (in use, eType ET_PLAYER, sess.connected 2,
    /// the server's client_t in state 4) on <paramref name="team"/> (clientState.team, t6mp client + 0x54f4).</summary>
    public void ConnectPlayer(int n, int team)
    {
        uint ent = T6GameMemory.Ent(n);
        Game.mem.U8(ent + GE.r_inuse) = 1;
        Game.mem.I32(ent + GE.s_number) = n;
        Game.mem.I16(ent + GE.s_eType) = 1;
        Game.mem.I32(ent + GE.health) = 100;
        uint client = T6GameMemory.Client(n);
        Game.mem.I32(client + GC.ps + GL.playerState_s.clientNum) = n;
        Game.mem.I32(client + GC.sess_connected) = 2;
        Game.mem.I32(client + GC.sess_cs + GL.clientState_s.clientIndex) = n;
        Game.mem.I32(client + GCH.ClientStateTeam) = team;
        Game.svs_clients[n].state = 4;
        if (n >= Game.level_num_entities)
            Game.level_num_entities = n + 1;
    }

    /// <summary>Test isolation: captures the game memory (level, entities, clients, sectors, ...) and the managed client slots;
    /// disposing restores them, so a suite that connects players and mutates entities leaves the shared rig as it found it.</summary>
    public IDisposable Isolate() => new Isolation(this);

    sealed class Isolation : IDisposable
    {
        readonly T6HudRig rig_;
        readonly T6ServerGame game_;
        readonly Dictionary<uint, byte[]> memory_;
        readonly ushort[] configstrings_;
        readonly T6ServerGame.client_t[] clients_;

        public Isolation(T6HudRig rig)
        {
            rig_ = rig;
            T6ServerGame game = rig.Game;
            game_ = game;
            memory_ = game.mem.Snapshot();
            configstrings_ = (ushort[])game.sv_configstrings.Clone();
            clients_ = game.svs_clients.Select(Copy).ToArray();
        }

        public void Dispose()
        {
            // the script system: the objects a suite's callbacks made (entity objects, argument references) are dropped by booting
            // the VM again, exactly as the rig did at creation
            configstrings_.CopyTo(game_.sv_configstrings, 0);                                     // the configstring table (weapon names, hud text, ...)
            game_.mem.Restore(memory_);
            for (int i = 0; i < clients_.Length; ++i)
                Assign(game_.svs_clients[i], clients_[i]);
        }

        // every managed client_t member (state, bot flags, the queued reliable server commands and their sequence, userinfo, usercmd, snapshot times)
        static T6ServerGame.client_t Copy(T6ServerGame.client_t c)
        {
            var copy = new T6ServerGame.client_t();
            Assign(copy, c);
            return copy;
        }

        static void Assign(T6ServerGame.client_t to, T6ServerGame.client_t from)
        {
            to.state = from.state;
            to.bIsTestClient = from.bIsTestClient;
            to.bIsSplitscreenClient = from.bIsSplitscreenClient;
            to.scriptId = from.scriptId;
            from.name.CopyTo(to.name, 0);
            to.reliableCommands.Clear();
            to.reliableCommands.AddRange(from.reliableCommands);
            to.gamestateMessageNum = from.gamestateMessageNum;
            to.reliableSequence = from.reliableSequence;
            to.userinfo = from.userinfo;
            to.isLocalAddress = from.isLocalAddress;
            to.lastCmd = from.lastCmd;
            to.nextSnapshotTime = from.nextSnapshotTime;
            to.lastSnapshotTime = from.lastSnapshotTime;
        }
    }

    // ---- calling builtins ----

    /// <summary>An entity object parameter (class 0) for entity <paramref name="entnum"/>.</summary>
    public readonly record struct EntityArg(int Entnum, uint Classnum = 0);

    /// <summary>A vector parameter.</summary>
    public readonly record struct VectorArg(float X, float Y, float Z);

    /// <summary>The undefined value.</summary>
    public readonly record struct AnimationArg(uint Value);

    public sealed class Undefined { public static readonly Undefined Value = new(); }

    VariableValue MakeValue(object arg)
    {
        switch (arg)
        {
            case AnimationArg animation:
                return new VariableValue(VAR_ANIMATION, animation.Value);
            case int i:
                return new VariableValue(VAR_INTEGER, unchecked((uint)i));
            case float f:
                return new VariableValue(VAR_FLOAT, BitConverter.SingleToUInt32Bits(f));
            case double d:
                return new VariableValue(VAR_FLOAT, BitConverter.SingleToUInt32Bits((float)d));
            case string s:
                return new VariableValue(VAR_STRING, Inst.sl.SL_GetString([.. Encoding.Latin1.GetBytes(s), 0], 0, 0xe));
            case VectorArg v:
                return new VariableValue(VAR_VECTOR, GscVariable.Scr_AllocVector(Inst, v.X, v.Y, v.Z));
            case EntityArg e:
            {
                uint id = GscVariable.Scr_GetEntityId(Inst, e.Entnum, e.Classnum, 0);
                GscVariable.AddRefToObject(Inst, id);
                return new VariableValue(VAR_POINTER, id);
            }
            case Undefined:
                return new VariableValue(VAR_UNDEFINED, 0);
            default:
                throw new ArgumentException($"rig argument {arg.GetType()}");
        }
    }

    /// <summary>The outcome of a builtin call: the value it pushed (formatted) or the script error text.</summary>
    public sealed record Result(string Value, string? Error, int Pushed)
    {
        /// <summary>Actual VM error state captured before Invoke restores its caller's stack.</summary>
        public int ErrorIndex { get; init; }
        public bool TerminalError { get; init; }
        public bool Failed => Error != null;
        public override string ToString() => Error != null ? "error:" + Error : Value;
    }

    Result Invoke(Action call, object[] args)
    {
        scrVmPub_t vm = Inst.gScrVmPub;
        int bottom = vm.top;
        var values = args.Select(MakeValue).ToArray();
        for (int i = values.Length - 1; i >= 0; --i)
            Inst.vmValues[++vm.top] = values[i];
        // The caller's own hold on every argument. In a running script the value passed to a builtin is also referenced by the
        // calling thread (its local, a field, the string literal), so the builtin's out parameters are never the last
        // reference. Without this hold the first value a builtin pushes clears the out parameters (the push every Scr_Add*
        // inlines), frees an entity object or string whose id the builtin has already read, and the builtin goes on to use
        // the freed id: Scr_AddEntity(attacker) in a damage notify, Scr_AddConstString of a parameter. That corrupted the
        // VM's free lists for every suite that ran afterwards.
        foreach (VariableValue value in values)
            GscVariable.AddRefToValue(Inst, value.type, value.u);
        vm.outparamcount = (uint)values.Length;
        vm.inparamcount = 0;
        string result;
        string? error = null;
        int errorIndex = 0;
        bool terminalError = false;
        int pushed = 0;
        try
        {
            call();
            pushed = (int)vm.inparamcount;
            result = vm.inparamcount >= 1 ? Format(Inst.vmValues[vm.top]) : "none";
        }
        catch (GscScriptErrorException)
        {
            result = "";
            error = Inst.gScrVarPub.error_message ?? "";
            errorIndex = Inst.gScrVarPub.error_index;
            terminalError = vm.terminal_error;
        }
        finally
        {
            // Also on a trap a suite catches: the stack and the error state go back to where the call found them.
            if (vm.outparamcount != 0)
                GscVm.Scr_ClearOutParams(Inst);
            while (vm.top > bottom)
            {
                GscVariable.RemoveRefToValue(Inst, Inst.vmValues[vm.top].type, Inst.vmValues[vm.top].u);
                --vm.top;
            }
            vm.inparamcount = 0;
            foreach (VariableValue value in values)
                GscVariable.RemoveRefToValue(Inst, value.type, value.u);
            Inst.gScrVarPub.error_message = null;
            Inst.gScrVarPub.error_index = 0;
            vm.terminal_error = false;
        }
        return new Result(result, error, pushed) { ErrorIndex = errorIndex, TerminalError = terminalError };
    }

    /// <summary>Calls the registered builtin function at <paramref name="t6mpAddress"/> with the parameters.</summary>
    public Result CallFn(uint t6mpAddress, params object[] args) =>
        Invoke(() => GscNatives.Function(t6mpAddress)(Inst), args);

    /// <summary>Calls the registered builtin method at <paramref name="t6mpAddress"/> on <paramref name="self"/>.</summary>
    public Result CallMethod(uint t6mpAddress, EntityArg self, params object[] args) =>
        Invoke(() => GscNatives.Method(t6mpAddress)(Inst, new scr_entref_t((ushort)self.Entnum, (ushort)self.Classnum, 0)), args);

    /// <summary>Sets a native field of a class object the way the VM does (the game's Scr_SetObjectField): the value is
    /// parameter 0.</summary>
    public Result SetField(EntityArg target, int fieldOffset, object value) =>
        Invoke(() =>
        {
            if (!Game.Scr_SetObjectField((uint)target.Classnum, target.Entnum, fieldOffset))
                throw new InvalidOperationException("Scr_SetObjectField: the object has no such field");
        }, [value]);

    /// <summary>Reads a native field of a class object (Scr_GetObjectField): the value it pushes.</summary>
    public Result GetField(EntityArg target, int fieldOffset) =>
        Invoke(() => Game.Scr_GetObjectField((uint)target.Classnum, target.Entnum, fieldOffset), []);

    /// <summary>The value on top of the stack in the oracle's text form (see GscBuiltinsCommand.Format).</summary>
    public string Format(VariableValue v)
    {
        switch (v.type)
        {
            case VAR_FLOAT:
                return $"float:{BitConverter.UInt32BitsToSingle(v.u).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";
            case VAR_INTEGER:
                return $"int:{unchecked((int)v.u)}";
            case VAR_STRING:
                return "string:" + Encoding.Latin1.GetString(Inst.sl.SL_ConvertToString(v.u));
            case VAR_ISTRING:
                return "istring:" + Encoding.Latin1.GetString(Inst.sl.SL_ConvertToString(v.u));
            case VAR_VECTOR:
            {
                Span<byte> bytes = Inst.sl.mt.nodes.AsSpan((int)(v.u - GscVariable.MT_BUFFER_ADDRESS), 12);
                var c = System.Globalization.CultureInfo.InvariantCulture;
                return $"vector:({BitConverter.ToSingle(bytes).ToString("R", c)}, {BitConverter.ToSingle(bytes[4..]).ToString("R", c)}, " +
                    $"{BitConverter.ToSingle(bytes[8..]).ToString("R", c)})";
            }
            case VAR_POINTER:
            {
                scrVarGlob_t g = Inst.gScrVarGlob;
                return $"object{g.objectVariableValue[v.u].w & 0x7f}";
            }
            case VAR_UNDEFINED:
                return "undefined";
            default:
                return $"type{v.type}:{v.u:x8}";
        }
    }

    // ---- checks ----

    public void Check(bool condition, string what)
    {
        if (condition)
        {
            ++Passed;
            return;
        }
        ++Failures;
        Console.WriteLine($"FAIL {what}");
    }

    public void CheckEqual<T>(T actual, T expected, string what)
    {
        if (EqualityComparer<T>.Default.Equals(actual, expected))
        {
            ++Passed;
            return;
        }
        ++Failures;
        Console.WriteLine($"FAIL {what}: got {actual}, expected {expected}");
    }

    public void CheckResult(Result r, string expected, string what) => CheckEqual(r.ToString(), expected, what);

    public void Dispose()
    {
        host_.Dispose();
        database_.Dispose();
        images_.Dispose();
    }
}

/// <summary>BlackOps2CSharpTests hud: runs the G4 suites against the rig.</summary>
public static class T6HudHeadless
{
    public static int Run(string[] args)
    {
        var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (positional.Count < 1)
        {
            Console.Error.WriteLine("usage: hud <install> [map] [suite...]  (suites: " + string.Join(", ", AllSuites().Select(s => s.Name)) + ")");
            return 2;
        }
        string install = positional[0];
        string map = positional.Count > 1 && !AllSuites().Any(s => s.Name == positional[1]) ? positional[1] : "mp_raid";
        int suiteStart = positional.Count > 1 && !AllSuites().Any(s => s.Name == positional[1]) ? 2 : 1;
        var unknown = positional.Skip(suiteStart).Where(a => !AllSuites().Any(s => s.Name == a)).ToArray();
        if (unknown.Length != 0)
        {
            Console.Error.WriteLine("unknown HUD suite(s): " + string.Join(", ", unknown));
            return 2;
        }
        var wanted = positional.Skip(1).Where(a => AllSuites().Any(s => s.Name == a)).ToHashSet();
        var watch = Stopwatch.StartNew();
        using var rig = T6HudRig.Create(install, map);
        Console.WriteLine($"rig booted in {watch.ElapsedMilliseconds} ms");
        var suites = AllSuites().ToList();
        if (args.Contains("--reverse"))
            suites.Reverse();                                                                // suites must pass in any order
        if (args.FirstOrDefault(a => a.StartsWith("--shuffle=", StringComparison.Ordinal)) is { } shuffle)
        {
            // --shuffle=SEED: a reproducible random order (Fisher-Yates over System.Random(SEED)).
            var random = new Random(int.Parse(shuffle["--shuffle=".Length..]));
            for (int i = suites.Count - 1; i > 0; --i)
            {
                int j = random.Next(i + 1);
                (suites[i], suites[j]) = (suites[j], suites[i]);
            }
        }
        foreach (var (name, run) in suites)
        {
            if (wanted.Count != 0 && !wanted.Contains(name))
                continue;
            int before = rig.Failures;
            try
            {
                rig.Run(() =>
                {
                    rig.NewWorld();                                                          // each suite builds its own world
                    run(rig);
                });
            }
            catch (Exception e) when (e is T6GameTrap or T6ComError or GscTrapException or GscComErrorException or GscScriptErrorException)
            {
                Console.WriteLine($"FAIL suite {name}: {e.GetType().Name}: {e.Message}");
                Console.WriteLine(e.StackTrace);
                rig.CheckEqual(true, false, $"suite {name} stopped");
            }
            Console.WriteLine($"suite {name}: {(rig.Failures == before ? "ok" : "FAILED")}");
        }
        Console.WriteLine($"{rig.Passed} checks passed, {rig.Failures} failed");
        Console.WriteLine(rig.Failures == 0 ? "hud checks passed" : $"{rig.Failures} hud check(s) failed");
        return rig.Failures == 0 ? 0 : 1;
    }

    static IEnumerable<(string Name, Action<T6HudRig> Run)> AllSuites() => HudSuiteRegistry.All();
}

/// <summary>Marks a static method <c>void M(T6HudRig rig)</c> as a hud suite (found by reflection: lane files never
/// edit a shared list).</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class HudSuiteAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

internal static class HudSuiteRegistry
{
    public static IEnumerable<(string Name, Action<T6HudRig> Run)> All()
    {
        foreach (Type type in typeof(HudSuiteRegistry).Assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic))
            {
                var attribute = (HudSuiteAttribute?)Attribute.GetCustomAttribute(method, typeof(HudSuiteAttribute));
                if (attribute != null)
                    yield return (attribute.Name, (Action<T6HudRig>)Delegate.CreateDelegate(typeof(Action<T6HudRig>), method));
            }
        }
    }

    [HudSuite("rig")]
    static void Rig(T6HudRig rig) => rig.CheckEqual(rig.Game.sv_state, serverState_t.SS_GAME, "rig boots the server in SS_GAME");
}
