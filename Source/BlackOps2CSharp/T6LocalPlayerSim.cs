using System.Numerics;

namespace T6.Game;

/// <summary>
/// The local player's simulation without the engine: the client's per-step sequence of the retail game (CL_FinishMove
/// builds the usercmd from the sampled input, CG_PredictPlayerState_Internal runs Pmove on it), over any
/// <see cref="IT6PmoveWorld"/>. <c>WalkingCharacter</c> drives it from the Ferrite fixed step with the Ferrite world, the
/// headless probe (<see cref="T6PmoveHeadless"/>) with the extracted level collision, so a probe exercises exactly the code
/// the game runs. Input sampling (devices, probes) stays outside, the camera (<see cref="T6CgViewDriver"/>) too.
/// </summary>
internal sealed class T6LocalPlayerSim
{
    readonly T6UserCmdBuilder commands = new();
    // ClientThink: pm.oldcmd is the client's previous raw usercmd (sess.oldcmd), not Pmove's last slice.
    T6UserCmd previousRawCmd = new();
    double clockMilliseconds;

    public T6LocalPlayerSim(IT6PmoveWorld world)
    {
        Pm = new T6Pmove();
        Host = new T6PmoveHost(world, Pm.Dvars) { SessionModeState = Pm.SessionModeState };
    }

    /// <summary>The pmove_t of the local client (cg_pmove).</summary>
    public T6Pmove Pm { get; }

    /// <summary>The shared pmove host (the routines and the world).</summary>
    public T6PmoveHost Host { get; }

    /// <summary>The playerState the simulation owns.</summary>
    public T6PlayerState Ps => Pm.Ps;

    /// <summary>The live weapon dvars of the attached weapon state machine (refreshed before every command); null without weapons.</summary>
    public T6LiveWeaponDvars? WeaponDvars { get; private set; }

    /// <summary>The weapon definitions the client's weapon-selection requests resolve against; null without weapons.</summary>
    public IT6WeaponDefs? WeaponDefs { get; private set; }

    /// <summary>
    /// True once a weapon state machine is attached. A simulation without one is MOVEMENT ONLY: the weapon hooks keep their
    /// permissive defaults, the playerState carries no weapon, ammo or loadout, and a weapon-selection request traps loudly.
    /// </summary>
    public bool HasWeapons => WeaponDefs is not null;

    /// <summary>
    /// Wires the shared weapon state machine over this simulation's host together with the definitions the selection requests
    /// resolve against and the live dvars it refreshes, as one unit (<see cref="T6PredictionClient.AttachWeapons"/> is the networked
    /// client's twin). The definitions must be the live registry of a session that also owns the player's weapon loadout and
    /// ammo (retail has no weapons without a game: the playerState's weapons come from a server snapshot); the world must answer
    /// the weapon-definition questions from the same definitions (<see cref="T6WeaponPmoveWorld"/>). Attaching twice is an error.
    /// </summary>
    public void AttachWeapons(IT6WeaponDefs defs, T6LiveWeaponDvars live)
    {
        ArgumentNullException.ThrowIfNull(defs);
        ArgumentNullException.ThrowIfNull(live);
        if (HasWeapons)
            throw new InvalidOperationException("the local simulation already has a weapon state machine");
        live.Refresh();
        Host.AttachWeapons(defs, live.Values);
        WeaponDefs = defs;
        WeaponDvars = live;
    }

    /// <summary>CG_SetInitialSnapshot for the local weapon selection: seeds the selected weapon from the playerState.</summary>
    public void InitialWeaponSnapshot() => commands.InitialSnapshot(Pm.Ps);

    /// <summary>The retail clipMap the GJK player traces walk (the "t6.clipmap" blob, <see cref="T6ClipMap.Parse"/>).</summary>
    public T6CollisionMap LoadClipMap(byte[] clipMapBlob)
    {
        var map = new T6CollisionMap(T6ClipMap.Parse(clipMapBlob));
        Pm.Gjk = new T6GjkContext(map, Pm.Ps.Origin);
        return map;
    }

    /// <summary>
    /// ClientSpawn for the local player: origin is the hull bottom, the view height starts at the standing height and the
    /// view at the spawn angles (delta_angles 0, so the first command's angles reproduce them).
    /// </summary>
    public void Spawn(Vector3 hullBottom, Vector3 velocity, float pitch, float yaw)
    {
        T6PlayerState ps = Pm.Ps;
        // No server and no HUD: the weapon selection's cgame is this simulation's clock.
        commands.Weapons.Cgame ??= new T6LocalWeaponSelectCgame(() => (int)clockMilliseconds);
        commands.ResetInput(ps);
        // A (re)spawn is a clean movement state. Retail ClientSpawn zeroes the whole
        // client (g_client_common.cpp:383, memset 0x5808: sess.oldcmd and every ps flag
        // go to zero; sess.cmd is then reseeded from the last received cmd, which the
        // transport owns — the local sim has none, so its previous-raw-command resets
        // to zero) and sets the standing entity bounds (r.mins/maxs, :364-370).
        // Weapon/perk/ammo state is the game's and is left alone.
        ps.PmFlags &= ~(T6PmFlags.Dive | T6PmFlags.Jumped | T6PmFlags.ProneBlocked |
            T6PmFlags.Prone | T6PmFlags.Ducked | T6PmFlags.Sprint);
        ps.PmTime = 0;
        ps.JumpTime = 0;
        ps.JumpOriginZ = 0f;
        ps.LastDtpEnd = 0;
        ps.DamageTimer = 0;
        ps.GroundEntityNum = 0x3ff;
        ps.ViewHeightLerpTime = 0;
        ps.ViewHeightLerpTarget = 0;
        ps.ViewHeightLerpDown = 0;
        ps.SprintState.SprintButtonUpRequired = 0;
        ps.SprintState.SprintDelay = 0;
        ps.SprintState.LastSprintStart = 0;
        ps.SprintState.LastSprintEnd = 0;
        ps.SprintState.SprintStartMaxLength = 0;
        previousRawCmd = new();
        T6PlayerHull.SetStanding(Pm);
        ps.Origin = hullBottom;
        ps.Velocity = velocity;
        ps.ClientNum = 0;
        ps.ViewHeightTarget = Pm.Dvars.PlayerStandingViewHeight;
        ps.ViewHeightCurrent = Pm.Dvars.PlayerStandingViewHeight;
        ps.ViewanglesPitch = pitch;
        ps.ViewanglesYaw = yaw;
        commands.SetViewAngles(pitch, yaw);
        // maps/mp/teams/_teams.gsc set_player_model (the gametype spawn path): setsprintduration(4), setsprintcooldown(0).
        // This stands in for the GSC call until the server gametype scripts run it.
        SetSprintDuration(4f);
        SetSprintCooldown(0f);
        // ClientSpawn's ClientEndFrame leaves the first gravity (ClientEndFrame, server 0x00575f60).
        T6PmoveDriver.ApplyEndFrameGravity(ps, Pm.Dvars);
    }

    /// <summary>One client step: builds the command for the input at the advanced client clock and runs the predicted Pmove.</summary>
    public T6UserCmd Step(in T6InputSample input, double deltaSeconds, T6CgViewDriver? view = null)
    {
        clockMilliseconds = Math.Min(clockMilliseconds + deltaSeconds * 1000.0, int.MaxValue - 1.0);
        int serverTime = (int)clockMilliseconds;
        T6UserCmd cmd = commands.Build(input, serverTime, (Pm.Ps.PmFlags & T6PmFlags.Sprint) != 0, Pm.Ps, WeaponDefs);
        T6UserCmd oldcmd = previousRawCmd;
        previousRawCmd = cmd.Copy();

        // CG_PredictPlayerState_Internal (server 0x0047076c..0x004709be): cg_pmove.viewChange = 0 and viewChangeTime =
        // cg.stepViewStart before the prediction's Pmove. The game is its own server: ClientThink_real's speed write, then
        // the same per-command Pmove step the networked client (T6PredictionClient) runs, then ClientEndFrame's gravity
        // write (seen by the next command, as in retail).
        Pm.ViewChange = 0.0f;
        Pm.ViewChangeTime = view?.StepViewStart ?? 0;
        WeaponDvars?.Refresh();
        T6PmoveDriver.ApplyThinkSpeed(Pm.Ps, Pm.Dvars);
        T6PmoveDriver.RunCommand(Pm, Host, Host, T6PmoveDriver.ServerHandler, Pm.Ps, cmd, oldcmd);
        T6PmoveDriver.ApplyEndFrameGravity(Pm.Ps, Pm.Dvars);
        return cmd;
    }

    /// <summary>A probe teleport: the player and the client's view move together, delta_angles reset so the view is the command's.
    /// This is a LOCAL probe/test-hook contract, not a retail path (retail has no position teleport inside
    /// Pmove; its spawn zeroes the whole client instead, g_client_common.cpp:381-384). An active dive's
    /// slide trajectory is meaningless at a new spot, so the dive flag and the dive's timers are dropped;
    /// the time-based post-dive pause (LastDtpEnd), the body stance and the input layer's preferred stance
    /// are preserved. A normal jump's timers are the jump's and are preserved (probe-hook limitation).</summary>
    public void Teleport(T6ProbeTeleport teleport)
    {
        T6PlayerState ps = Pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
        {
            ps.PmFlags &= ~T6PmFlags.Dive;
            ps.JumpTime = 0;
            ps.JumpOriginZ = 0f;
        }
        ps.Origin = teleport.Origin;
        ps.Velocity = Vector3.Zero;
        ps.DeltaAnglesPitch = 0f;
        ps.DeltaAnglesYaw = 0f;
        commands.SetViewAngles(teleport.Pitch, teleport.Yaw);
    }

    /// <summary>The move probe's log line: the playerState at the probe's time.</summary>
    public string ProbeLine(double probeTime)
    {
        T6PlayerState ps = Pm.Ps;
        return $"move-probe t={probeTime:F3} cmdtime={ps.CommandTime} origin={ps.Origin} velocity={ps.Velocity} " +
            $"xy={MathF.Sqrt(ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y):F2} " +
            $"pm_flags=0x{ps.PmFlags:x} pm_time={ps.PmTime} ground={ps.GroundEntityNum:x} " +
            $"sprintLeft={T6Sprint.GetSprintLeft(ps, ps.CommandTime, Pm, Host)} yaw={ps.ViewanglesYaw:F1} " +
            $"pitch={ps.ViewanglesPitch:F1} water={ps.Waterlevel} eflags=0x{ps.EFlags:x} vh={ps.ViewHeightCurrent:F2} " +
            $"vht={ps.ViewHeightTarget} lean={ps.Leanf:F2} weaponstate={ps.Weaponstate} weapanim={ps.WeapAnim} bob={ps.BobCycle} delta=({ps.DeltaAnglesPitch:F2},{ps.DeltaAnglesYaw:F2})";
    }

    /// <summary>PlayerCmd_SetSprintDuration (server 0x00588a70): (int)(seconds * 1000.0), 0 &lt;= seconds &lt; 16383.</summary>
    public void SetSprintDuration(float seconds) =>
        Pm.Ps.SprintState.SprintDuration = T6PmoveMath.Cvttss2si(seconds * 1000f);

    /// <summary>PlayerCmd_SetSprintCooldown (server 0x00588b70): (int)(seconds * 1000.0).</summary>
    public void SetSprintCooldown(float seconds) =>
        Pm.Ps.SprintState.SprintCooldown = T6PmoveMath.Cvttss2si(seconds * 1000f);
}
