using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The T6 server game (Docs/T6ServerGame.md, milestone G2 of Plugins/T6Content/Docs/T6GameplayScope.md): the listen
// server half of t6mp -- SV_SpawnServer's server statements, G_InitGame, G_RunFrame, the entities, the server script
// instance and its callbacks -- transcribed from t6mp (the retail client, which hosts system-link games) with the
// dedicated server's reference reconstruction (E:\GitHub\BlackOps2, CoDMPServer_s_PC.exe) as the guide. Every function
// carries its address banner: `t6mp XXXXXXXX: Name (server YYYYYYYY)`.
//
// The game is authoritative and owns no client state: clients reach it through usercmds and client commands and
// receive snapshots / configstrings / server commands through one transport (T6SnapshotTransport), as retail's
// loopback netchan. Nothing here reads Ferrite: the host (T6ServerEnvironment) supplies the plugin's zone database,
// the retail dvar system and the parse context.
//
// Retail subsystems the port has not transcribed yet are called at their retail position through PortOmitted (a
// subsystem whose state no ported code reads: listed once per run in Omissions, and in Docs/T6ServerGame.md) or
// Trap (a path whose result would matter: a loud T6GameTrap naming the address). Nothing is guessed.
// ============================================================================

/// <summary>What the host gives the server game (the plugin's objects, the engine's time).</summary>
internal sealed class T6ServerEnvironment
{
    /// <summary>The zone database with the resident zones and the level's zones loaded.</summary>
    public required XAssetDatabase Database { get; init; }

    /// <summary>The retail dvar system (the client boot registered it: LuiCodHost.ComInit).</summary>
    public required Dvars Dvars { get; init; }

    /// <summary>The folder with the NOT RETAIL _globallogic stand-in (&lt;project&gt;/main/standin), or null.</summary>
    public string? StandinRoot { get; init; }

    /// <summary>Sys_Milliseconds (t6mp 005bd480).</summary>
    public required Func<int> Sys_Milliseconds { get; init; }

    /// <summary>timeGetTime (the import t6mp calls at 00536be0).</summary>
    public required Func<uint> timeGetTime { get; init; }

    /// <summary>The console (Com_PrintMessage: channel, text, type).</summary>
    public required Action<int, string, int> Print { get; init; }

    /// <summary>sSessionModeState (t6mp 02562ac4) / sGameModeState (t6mp 02560890): the session the lobby set up.</summary>
    public required Func<uint> SessionModeState { get; init; }
    public required Func<uint> GameModeState { get; init; }
    /// <summary>Distinct demo.playbackInited owner, not Demo_IsPlaying.</summary>
    public required Func<bool> DemoPlaybackInitialized { get; init; }
    /// <summary>The existing game-lobby Party_CountMembersEvenIfInactive owner.</summary>
    public required Func<int> GameLobbyMemberCount { get; init; }

    /// <summary>The gametype settings buffer (Com_GametypeSettings, t6mp 0255f2c8).</summary>
    public required ComGametypeSettings GametypeSettings { get; init; }

    /// <summary>StringTable_GetAsset_FastFile / BG_GetCoreAsset (the host's tables, shared with the client code).</summary>
    public required Func<string, T6.Content.Ui.T6StringTable> StringTable_GetAsset { get; init; }
    public required Func<int, T6.Content.Ui.T6StringTable> BG_GetCoreAsset { get; init; }

    /// <summary>Runs a dvar catalog stage (Dvars.Boot with the client host as the IDvarBootHost: the registrations
    /// that reach boot steps, e.g. BG_RegisterDvars -> Perks_CalculateStringHashes).</summary>
    public required Action<Action> RunDvarCatalogStage { get; init; }

    /// <summary>G_LogPrintf's log file (g_log, games_mp.log): the host writes the lines where retail's file is.</summary>
    public Action<string>? LogFile { get; init; }

    /// <summary>The process's one physics world (physGlob, Server/GPhysWorld.cs): T6PhysWorld.ForHost of the client
    /// host, the same object for every server game and cgame of that host.</summary>
    public required T6PhysWorld PhysWorld { get; init; }

    /// <summary>The process's script system owner (T6ScriptProcess.ForHost of the client host): the string list, memory tree, script
    /// memory, canonical strings and the client script instance every server game of that host shares.</summary>
    public required T6ScriptProcess ScriptProcess { get; init; }

    /// <summary>The cgame process globals (T6CgameGlobals.ForHost of the client host): the CRT seed G_InitGame seeds.</summary>
    public required T6CgameGlobals CgameGlobals { get; init; }
}

internal sealed partial class T6ServerGame
{
    readonly T6ServerEnvironment env_;

    /// <summary>The server game's globals (level, g_entities, g_clients) in retail layout.</summary>
    public readonly T6GameMemory mem;

    /// <summary>Subsystems skipped at their retail call position (PortOmitted), in the order met.</summary>
    public readonly List<string> Omissions = [];
    readonly HashSet<(uint Address, string Name)> omitted_ = [];

    public T6ServerGame(T6ServerEnvironment env)
    {
        env_ = env;
        Dvars = env.Dvars;
        mem = new T6GameMemory();
    }

    public Dvars Dvars { get; }
    public XAssetDatabase Database => env_.Database;

    /// <summary>A retail call whose subsystem the port has not transcribed and whose state no ported code reads.</summary>
    void PortOmitted(uint t6mpAddress, string name, string why)
    {
        // Keyed on the (address, name) pair so a repeat call on the per-frame path allocates nothing; the text is built once.
        if (omitted_.Add((t6mpAddress, name)))
            Omissions.Add($"{t6mpAddress:x8} {name}: {why}");
    }

    /// <summary>An untranscribed path whose result would matter: a loud trap.</summary>
    static T6GameTrap Trap(uint t6mpAddress, string what) => new(t6mpAddress, what);

    // ===== t6mp 004ecfd0: Com_Error =====
    // The server game's fatal / drop errors end the map: the port throws them to the host.
    static T6ComError Com_Error(int code, string text) => new(code, text.TrimStart('\u0015'));

    // ===== t6mp 004d8b20 (Com_Printf) / Com_PrintMessage =====
    void Com_Printf(int channel, string text) => env_.Print(channel, text, 0);

    // ===== t6mp ?: G_LogPrintf (server 0059d390) =====
    // Only with a log file open (level.logFile). g_logTimeStampInSeconds: "%d %s" of _time64(0); else "%3i:%i%i %s" of
    // level.time / 1000 as minutes and seconds (seconds as two digits). FS_Write of the line: the host's sink.
    public void G_LogPrintf(string text)
    {
        if (LevelI32(GL.level_locals_t.logFile) == 0)
            return;
        if (DvarBool("g_logTimeStampInSeconds"))
        {
            env_.LogFile?.Invoke($"{(int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {text}");
            return;
        }
        int t = level_time / 1000;
        int sec = t % 60;
        env_.LogFile?.Invoke($"{t / 60,3}:{sec / 10}{sec % 10} {text}");
    }

    // ---- level_locals_t members (t6mp level 02366b80) ----

    public ref int LevelI32(int offset) => ref mem.I32(T6GameMemory.Level(offset));
    public ref uint LevelU32(int offset) => ref mem.U32(T6GameMemory.Level(offset));

    public ref int level_time => ref LevelI32(GL.level_locals_t.time);
    public ref int level_maxclients => ref LevelI32(GL.level_locals_t.maxclients);
    public ref int level_num_entities => ref LevelI32(GL.level_locals_t.num_entities);
    public ref int level_initializing => ref LevelI32(GL.level_locals_t.initializing);

    // ---- dvar access as the retail code spells it ----

    Dvar? Dvar(string name) => Dvars.Dvar_FindVar(name);
    int DvarInt(string name) => Dvars.Dvar_GetInt(Dvar(name));
    bool DvarBool(string name) => Dvars.Dvar_GetBool(Dvar(name));
    float DvarFloat(string name) => Dvars.Dvar_GetFloat(Dvar(name));
    byte[] DvarString(string name) => Dvars.Dvar_GetString(Dvar(name)).ToArray();

    static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>A C string: the Latin-1 bytes and their NUL (the SL_* and Scr_Add* APIs read to the NUL).</summary>
    /// <summary>level.teamScores[team] (the rig compares the snapshot's match state with it).</summary>
    internal int TeamScore(int team) => LevelI32(GL.level_locals_t.teamScores + team * 4);

    static byte[] Z(string s) => [.. Encoding.Latin1.GetBytes(s), 0];
    static string S(ReadOnlySpan<byte> s) => Encoding.Latin1.GetString(s);
}
