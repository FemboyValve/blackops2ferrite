using System.Globalization;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. BENCHMARK: the repeatable combat scenario (tools/bench, scenario "combat"). Off unless T6_PROFILE_COMBAT=1,
// which requires the profile fixture (T6_PROFILE_AUTOJOIN=1).
// While on:
//   - once the local client has joined and spawned, it becomes a spectator (session state 2, team 9) and is forced
//     to follow the lowest-numbered live bot of the followed team (spectatorclient = that client). Its camera is that
//     bot's first-person view, the bot walks into combat on its own, and a spectator is no bot's enemy, so the local
//     player needs no shield, pin or scripted input;
//   - when the followed bot dies or leaves, the forced client is set to -1 for one server frame and the next lowest
//     live bot is chosen on the following frame (counted as a re-target);
//   - once per probe second one "profile combat: sample" line reports counters and the match state fingerprint.
// Bots, bullets, damage, deaths and respawns stay the game's own; nothing writes the local player's state while following.
// A comparable run also needs the engine's --deterministic and T6_PROFILE_FIXED_CLOCK=1 (T6ProfileFrameClock).
// ============================================================================

internal static class T6ProfileCombatFixture
{
    internal const string Switch = "T6_PROFILE_COMBAT";
    /// <summary>The team whose bots are followed.</summary>
    internal const int FollowTeam = 1;
    /// <summary>Server frames of the followed-speed window (the server runs at 20 frames per second).</summary>
    internal const int SpeedWindowFrames = 20;

    /// <summary>One bot as the follow logic sees it.</summary>
    internal readonly record struct Bot(int Client, int Team, bool InPlay, Vector3 Origin);

    /// <summary>The forced spectator client to set this server frame and whether a lost target was just cleared.</summary>
    internal readonly record struct FollowStep(int Forced, bool Lost);

    /// <summary>Whether the combat fixture is on. Throws when it is requested without the profile fixture.</summary>
    internal static bool Read(Func<string, string?> environment)
    {
        if (environment(Switch) != "1") return false;
        if (environment("T6_PROFILE_AUTOJOIN") != "1")
            throw new InvalidOperationException("The combat fixture requires T6_PROFILE_AUTOJOIN=1.");
        return true;
    }

    internal static bool FromEnvironment() => Read(Environment.GetEnvironmentVariable);

    /// <summary>The lowest client number of a live, in-play bot on <paramref name="team"/>; -1 when there is none.</summary>
    internal static int ChooseTarget(IReadOnlyList<Bot> bots, int team = FollowTeam)
    {
        int best = -1;
        foreach (Bot bot in bots)
            if (bot.InPlay && bot.Team == team && (best < 0 || bot.Client < best))
                best = bot.Client;
        return best;
    }

    /// <summary>True when <paramref name="client"/> is still a live, in-play bot of <paramref name="team"/>.</summary>
    internal static bool CanFollow(IReadOnlyList<Bot> bots, int client, int team = FollowTeam)
    {
        foreach (Bot bot in bots)
            if (bot.Client == client)
                return bot.InPlay && bot.Team == team;
        return false;
    }

    /// <summary>
    /// The follow state machine, one step per server frame. A still valid forced target stays. A lost one is cleared
    /// to -1 for this frame (the next frame picks). With nothing forced, the lowest live bot is chosen (-1 when none).
    /// </summary>
    internal static FollowStep NextFollow(int forced, IReadOnlyList<Bot> bots, int team = FollowTeam)
    {
        if (forced >= 0)
            return CanFollow(bots, forced, team) ? new(forced, false) : new(-1, true);
        return new(ChooseTarget(bots, team), false);
    }

    /// <summary>True when both sides have the given number of bots, in either order (the host's team is not known).</summary>
    internal static bool BalancedSides(int teamOne, int teamTwo, int bots) =>
        Math.Min(teamOne, teamTwo) == bots / 2 && Math.Max(teamOne, teamTwo) == bots - bots / 2;
}

/// <summary>
/// The path of the followed bot: the distance walked and the speed over the last second, in game units. A change of the
/// followed client restarts the path (no jump is counted between two bots).
/// </summary>
internal sealed class T6ProfileFollowMotion
{
    readonly Queue<double> history = new();
    readonly double frameSeconds;
    int client = -1;
    Vector3 last;

    public T6ProfileFollowMotion(double frameSeconds = 0.05) => this.frameSeconds = frameSeconds;

    /// <summary>Path length of every observed step of one followed bot.</summary>
    public double Distance { get; private set; }

    /// <summary>Units per second over the last <see cref="T6ProfileCombatFixture.SpeedWindowFrames"/> observations.</summary>
    public double Speed => history.Count < 2 ? 0 : (Distance - history.Peek()) / ((history.Count - 1) * frameSeconds);

    /// <summary>One server frame of the followed bot.</summary>
    public void Observe(int followed, Vector3 origin)
    {
        if (followed == client) Distance += Vector3.Distance(last, origin);
        client = followed;
        last = origin;
        history.Enqueue(Distance);
        while (history.Count > T6ProfileCombatFixture.SpeedWindowFrames + 1) history.Dequeue();
    }
}

/// <summary>The client half: the evidence that every client frame had the fixed step.</summary>
internal sealed class T6ProfileCombatView
{
    /// <summary>The client-state fingerprint (fed by WalkingCharacter.CalcCamera; printed as <c>client=</c> in the sample line).</summary>
    internal readonly T6ClientStateHash State = new();
    public int ClientFrames { get; private set; }
    public double MinimumFrameSeconds { get; private set; } = double.MaxValue;
    public double MaximumFrameSeconds { get; private set; }

    internal static T6ProfileCombatView? FromEnvironment() => T6ProfileCombatFixture.FromEnvironment() ? new() : null;

    /// <summary>One probe-driven client frame.</summary>
    public void ClientFrame(double seconds)
    {
        ++ClientFrames;
        MinimumFrameSeconds = Math.Min(MinimumFrameSeconds, seconds);
        MaximumFrameSeconds = Math.Max(MaximumFrameSeconds, seconds);
    }
}

internal sealed class T6ProfileCombatState
{
    internal readonly T6MatchStateHash StateHash = new();
    internal readonly T6ProfileFollowMotion Motion = new();
    internal readonly List<T6ProfileCombatFixture.Bot> Bots = new(T6GameMemory.MAX_CLIENTS);
    /// <summary>The local client became a spectator.</summary>
    internal bool Spectating;
    /// <summary>The forced spectator client the fixture last set (-1: none).</summary>
    internal int Forced = -1;
    internal bool HadTarget;
    internal long Retargets, BotShots, Damage, BotDeaths;
}

internal sealed partial class T6ServerGame
{
    // Misconfiguration throws InvalidOperationException from the constructor: the listen host reports a failed boot.
    readonly T6ProfileCombatState? profileCombat = T6ProfileCombatFixture.FromEnvironment() ? new() : null;

    /// <summary>True once the local client became the benchmark's spectator.</summary>
    internal bool ProfileCombatSpectating => profileCombat is { Spectating: true };

    bool ProfileCombatLocalPlayer(uint entity) => entity == T6GameMemory.Ent(0) &&
        svs_clients[0] is { isLocalAddress: true, bIsTestClient: false };

    bool ProfileCombatBotEntity(uint entity)
    {
        int slot = mem.I32(entity + GE.s_number);
        return (uint)slot < (uint)level_maxclients && svs_clients[slot].bIsTestClient;
    }

    void ProfileCombatDamage()
    {
        if (profileCombat is { } combat) ++combat.Damage;
    }

    void ProfileCombatShot(uint entity)
    {
        if (profileCombat is { } combat && ProfileCombatBotEntity(entity)) ++combat.BotShots;
    }

    void ProfileCombatDeath(uint entity)
    {
        if (profileCombat is { } combat && ProfileCombatBotEntity(entity)) ++combat.BotDeaths;
    }

    // Every joined bot, ascending by client number, into the state's reusable list.
    List<T6ProfileCombatFixture.Bot> ProfileCombatBots(T6ProfileCombatState combat)
    {
        var bots = combat.Bots;
        bots.Clear();
        for (int slot = 1; slot < level_maxclients; ++slot)
        {
            if (!svs_clients[slot].bIsTestClient || svs_clients[slot].state != CS_ACTIVE) continue;
            uint ent = T6GameMemory.Ent(slot), client = T6GameMemory.Client(slot);
            int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
            bool inPlay = mem.I32(client + GC.sess) == SESS_STATE_PLAYING && mem.I32(ent + GE.health) >= 1 &&
                mem.I32(client + GL.playerState_s.pm_type) == 0;
            bots.Add(new(slot, team, inPlay, BotVector(client + GL.playerState_s.origin)));
        }
        return bots;
    }

    // After G_RunFrame and before the snapshot. The local client becomes a spectator after its first spawn, then the
    // forced spectator client follows the lowest live bot of the followed team. Only session fields the game's own
    // setters write (sessionstate, sessionteam, spectatorclient) change; the local playerState is never written here.
    void ProfileCombatSpectate()
    {
        if (profileCombat is not { } combat) return;
        uint ent = T6GameMemory.Ent(0);
        if (!ProfileCombatLocalPlayer(ent)) return;
        uint client = mem.U32(ent + GE.client);
        if (client == 0) return;
        var bots = ProfileCombatBots(combat);
        if (!combat.Spectating)
        {
            if (mem.I32(client + GC.sess) != SESS_STATE_PLAYING || mem.I32(ent + GE.health) < 1 ||
                mem.I32(client + GL.playerState_s.pm_type) != 0 ||
                T6ProfileCombatFixture.ChooseTarget(bots) < 0)
                return;
            mem.I32(client + GC.sess_sessionState) = SESS_STATE_SPECTATOR;
            mem.I32(client + GC.sess_cs + GL.clientState_s.team) = TEAM_SPECTATOR;
            ClientUserinfoChanged(0);
            CalculateRanks();
            combat.Spectating = true;
            Com_Printf(0, FormattableString.Invariant(
                $"profile combat: enabled mode=spectate followTeam={T6ProfileCombatFixture.FollowTeam}\n"));
        }
        var step = T6ProfileCombatFixture.NextFollow(combat.Forced, bots);
        if (step.Forced != combat.Forced)
        {
            if (step.Forced >= 0)
            {
                if (combat.HadTarget) ++combat.Retargets;
                combat.HadTarget = true;
                Com_Printf(0, FormattableString.Invariant(
                    $"profile combat: follow client={step.Forced} retargets={combat.Retargets}\n"));
            }
            combat.Forced = step.Forced;
            mem.I32(client + GC.sess_forceSpectatorClient) = step.Forced;
        }
        if (combat.Forced >= 0)
            foreach (var bot in bots)
                if (bot.Client == combat.Forced)
                    combat.Motion.Observe(bot.Client, bot.Origin);
    }

    void ProfileCombatFrameEnd() => profileCombat?.StateHash.Frame(this);

    /// <summary>The once-per-probe-second evidence line tools/bench/summarize_bo2_combat.py reads; reads game state only.</summary>
    internal string ProfileCombatSample(double probeSeconds, string engineTick, T6ProfileCombatView view)
    {
        var combat = profileCombat ?? throw new InvalidOperationException("The combat fixture is off.");
        uint local = T6GameMemory.Client(0);
        int spectated = mem.I32(CF(local, GL.gclient_t.spectatorClient));
        bool following = combat.Spectating && mem.I32(local + GC.sess) == SESS_STATE_SPECTATOR && spectated >= 0 &&
            (mem.U32(local + GL.playerState_s.otherFlags) & OtherFlagFollowing) != 0;
        var bots = combat.Bots;
        int[] joined = new int[3], alive = new int[3];
        Vector3 origin = Vector3.Zero;
        bool followedAlive = false;
        foreach (var bot in bots)
        {
            if (bot.Team is 1 or 2)
            {
                ++joined[bot.Team];
                if (bot.InPlay) ++alive[bot.Team];
            }
            if (following && bot.Client == spectated)
            {
                followedAlive = bot.InPlay;
                origin = bot.Origin;
            }
        }
        // clientHashFrames is read here, in StepListenServer, before this frame's client hash is fed (CalcCamera runs after),
        // so it is always clientFrames - 1 (the hash has folded every earlier frame).
        return string.Create(CultureInfo.InvariantCulture,
            $"profile combat: sample t={probeSeconds:F3} engineTick={engineTick} levelTime={level_time} " +
            $"serverFrames={combat.StateHash.Frames} clientFrames={view.ClientFrames} dtMin={view.MinimumFrameSeconds:R} " +
            $"dtMax={view.MaximumFrameSeconds:R} clockMs={env_.Sys_Milliseconds()} following={(following ? 1 : 0)} " +
            $"followedClient={(following ? spectated : -1)} followedAlive={(followedAlive ? 1 : 0)} " +
            $"followedOrigin={origin.X:F1},{origin.Y:F1},{origin.Z:F1} followedSpeed={combat.Motion.Speed:F1} " +
            $"followedDistance={combat.Motion.Distance:F1} retargets={combat.Retargets} botsTeam1={joined[1]} botsTeam2={joined[2]} " +
            $"aliveTeam1={alive[1]} aliveTeam2={alive[2]} botShots={combat.BotShots} damage={combat.Damage} " +
            $"botDeaths={combat.BotDeaths} state={combat.StateHash.Current()} client={view.State.Current()} " +
            $"clientHashFrames={view.State.Frames} stateVersion={T6MatchStateHash.Version} clientVersion={T6ClientStateHash.Version}");
    }
}
