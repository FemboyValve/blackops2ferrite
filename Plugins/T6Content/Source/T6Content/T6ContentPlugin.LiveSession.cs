using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.Ui;
using T6.Content.LuiCod;
using System.Numerics;

namespace T6.Content;

// ============================================================================
// The live client session the game module's listen server boots from. The plugin owns the client (T6Client: the LUI host with the
// retail dvars, engine state and console) and the database (the startup zones plus the level's zones, loaded before the world
// is captured); the game module (BlackOps2CSharp, which sees this assembly's internals) asks for them when the world begins play
// and the project runs the listen server (T6_LISTEN_SERVER=1). Main thread only (the same thread the client frames and the
// game's per-step callbacks run on).
// ============================================================================

/// <summary>What a listen server needs of the running client.</summary>
internal sealed record T6LiveSession(T6Client Client, XAssetDatabase Database, T6UiAssets Assets, string Map, Func<int> RealTimeMs)
{
    internal LuiCodModifierVolumesLifecycle ModifierVolumesLifecycle =>
        (Client.ClientEngine.cgArray ?? throw new InvalidOperationException("Live session has no allocated cgame world")).ModifierVolumesLifecycle;
}

public sealed partial class T6ContentPlugin
{
    static T6ContentPlugin? current_;
    readonly T6SessionExit sessionExit_ = new();
    object? activeServerOwner_;
    T6Client? activeServerClient_;
    ulong sessionWorldGeneration_;
    ulong activeServerGeneration_;

    internal static void RegisterSessionServer(T6Client client, object owner)
    {
        var plugin = current_ ?? throw new InvalidOperationException("No T6 plugin owns the session.");
        if (!plugin.OnMainThread) throw new InvalidOperationException("Server registration must run on the client thread.");
        lock (plugin.clientGate_)
        {
            if (!ReferenceEquals(plugin.client_, client)) throw new InvalidOperationException("Server boot used a retired client.");
            if (plugin.sessionExit_.Owner is { } pending && !ReferenceEquals(pending, owner))
                plugin.sessionExit_.Reset(); // displaced world's handoff has no authority over this server
            plugin.activeServerOwner_ = owner;
            plugin.activeServerClient_ = client;
            plugin.activeServerGeneration_ = plugin.sessionWorldGeneration_;
        }
    }

    internal static void RequestSessionExit(T6Client client, object owner, string reason)
    {
        var plugin = current_ ?? throw new InvalidOperationException("No T6 plugin owns the session.");
        if (!plugin.OnMainThread) throw new InvalidOperationException("Session exit must run on the client thread.");
        lock (plugin.clientGate_)
        {
            if (!ReferenceEquals(plugin.client_, client) || !ReferenceEquals(plugin.activeServerClient_, client) ||
                !ReferenceEquals(plugin.activeServerOwner_, owner)) return;
            plugin.sessionExit_.Request(owner, reason);
        }
    }

    internal static void SessionServerReleased(object owner)
    {
        if (current_ is not { } plugin) return;
        lock (plugin.clientGate_) plugin.sessionExit_.ServerReleased(owner);
    }

    // Sys_Milliseconds (timeGetTime() - sys_timeBase): the one real-time clock of the live client and the listen server. A
    // process clock like retail's, not Engine.RealTime: the listen server steps from the game's per-step (actor) callbacks,
    // where the engine's services are not available (Ferrite.Managed.Engine: GameInstance / viewport-client callbacks only).
    static readonly long sysTimeBase_ = System.Diagnostics.Stopwatch.GetTimestamp();
    // NOT RETAIL, off by default: repeatable benchmarks read a frame-stepped clock instead (T6ProfileFrameClock).
    internal static int SysMilliseconds() => T6ProfileFrameClock.Process is { } clock ? clock.Read()
        : (int)System.Diagnostics.Stopwatch.GetElapsedTime(sysTimeBase_).TotalMilliseconds;

    /// <summary>The running client's saved mouse sensitivity and invert-pitch profile settings (main thread only).</summary>
    internal static (float MouseSensitivity, bool InvertPitch) ClientLookSettings
    {
        get
        {
            if (current_ is not { } plugin || !plugin.OnMainThread)
                return (5.0f, false);
            lock (plugin.clientGate_)
            {
                if (plugin.client_ is not { } client)
                    return (5.0f, false);
                using var scope = client.Enter();
                var profile = client.ClientEngine.GamerProfile;
                float sensitivity = profile.GamerProfile_GetFloat(0x29, 0); // mouseSensitivity (default 5.0)
                if (!float.IsFinite(sensitivity) || sensitivity <= 0f)
                    sensitivity = 5.0f;
                bool invertPitch = profile.GamerProfile_GetInt(0x03, 0) != 0; // input_invertpitch
                return (sensitivity, invertPitch);
            }
        }
    }

    /// <summary>The running client's vidConfig display width / height (the size its LUI booted with), or 0 without a client
    /// (main thread only).</summary>
    internal static float ClientDisplayAspect
    {
        get
        {
            if (current_ is not { } plugin || !plugin.OnMainThread)
                return 0.0f;
            lock (plugin.clientGate_)
                return plugin.client_ is { DisplayHeight: > 0 } client ? (float)client.DisplayWidth / client.DisplayHeight : 0.0f;
        }
    }

    /// <summary>
    /// The running client's input for the local player's next usercmd (CL_CmdButtons' two button words, kb 9, the toggle-ADS
    /// flag, the weapon-selection requests the bindings raised). Consumes the press latches and the requests: call it once
    /// per command. Default (all clear) without a client or off the main thread.
    /// </summary>
    internal static LuiCod.ClientCommandInput TakeClientCommandInput()
    {
        if (current_ is not { } plugin || !plugin.OnMainThread)
            return new LuiCod.ClientCommandInput(0, 0, false, false, 0, false, -1, 0);
        lock (plugin.clientGate_)
            return plugin.client_ is { } client
                ? client.TakeCommandInput()
                : new LuiCod.ClientCommandInput(0, 0, false, false, 0, false, -1, 0);
    }

    // Explicit CL_CreateCmd post-movement stage: do not consume spectator
    // pulses in TakeClientCommandInput, before the game's look input is applied.
    internal static void ProcessClientSpectatorCommand(ref uint buttons0)
    {
        if (current_ is not { } plugin || !plugin.OnMainThread)
            throw new Hks.HksTrapException(0x007e75b0, "spectator command requires the live main-thread client owner");
        lock (plugin.clientGate_)
        {
            var client = plugin.client_ ??
                throw new Hks.HksTrapException(0x007e75b0, "spectator command requires the live client owner");
            client.ProcessSpectatorCommand(ref buttons0);
        }
    }

    /// <summary>A new local session (connect, spawn, reconnect): the client's key state and input-owned fields reset.</summary>
    internal static void ResetClientInput()
    {
        if (current_ is not { } plugin || !plugin.OnMainThread)
            return;
        lock (plugin.clientGate_)
            plugin.client_?.ResetClientInput();
    }

    /// <summary>The retail UI key catcher owns gameplay while a team, class, or pause menu is open.</summary>
    internal static bool GameplayInputBlocked
    {
        get
        {
            if (current_ is not { } plugin || !plugin.OnMainThread)
                return false;
            lock (plugin.clientGate_)
                return plugin.client_ is { } client && client.GameplayInputOwned;
        }
    }

    /// <summary>The local game's simulated player origin for the standalone client's HUD (main thread only).</summary>
    internal static void PublishClientPlayerOrigin(Vector3 origin)
    {
        if (current_ is not { } plugin || !plugin.OnMainThread)
            return;
        lock (plugin.clientGate_)
            if (plugin.client_?.CgameSource is GameStateCgameSource source)
                source.SetLocalPlayerOrigin(origin);
    }

    /// <summary>The running client's session once its level load reached the hand-over (null before, after the client retired, or off the main thread).</summary>
    internal static T6LiveSession? LiveSession => current_?.GetLiveSession();

    /// <summary>Why <see cref="LiveSession"/> is null for the calling thread (diagnostics).</summary>
    internal static string DescribeMissingLiveSession()
    {
        if (current_ is not { } plugin)
            return "no started T6Content instance is visible to this assembly";
        if (!plugin.OnMainThread)
            return $"not on the client's main thread (thread {Environment.CurrentManagedThreadId}, client {plugin.mainThreadId_})";
        lock (plugin.clientGate_)
        {
            if (plugin.client_ is null) return $"no running client (phase {plugin.Phase})";
            if (plugin.clientAssets_ is null) return "the client has no asset owner";
            if (plugin.preparedLevel_ is null) return "the client has not prepared a level";
        }
        return "available";
    }

    T6LiveSession? GetLiveSession()
    {
        if (!OnMainThread)
            return null;
        lock (clientGate_)
        {
            if (client_ is not { } client || clientAssets_ is not { } assets || preparedLevel_ is not { } map)
                return null;
            return new T6LiveSession(client, assets.Database, assets, map, SysMilliseconds);
        }
    }
}
