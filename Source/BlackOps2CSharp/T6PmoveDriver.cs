using System.Numerics;

namespace T6.Game;

/// <summary>
/// bg_pmove::Pmove (server 0x008521f0) and Pmove_1 (0x00852170): the entry every host runs one usercmd through, the
/// dedicated server's ClientThink_real, the client's local prediction and any later command replay. It splits the command
/// into at most 66-ms PmoveSingle slices over the shared state (<see cref="T6Pmove"/>), with the GJK collision prolog and
/// epilog around them. The caller owns the host (<see cref="IT6PmoveHooks"/> and <see cref="IT6MoveEnvironment"/>), the
/// per-client <see cref="T6Pmove"/> (so its GJK context persists) and the command.
/// </summary>
internal static class T6PmoveDriver
{
    /// <summary>The player contents mask (G_ClientThink / CG_PredictPlayerState: 0x2818011).</summary>
    internal const uint PlayerClipMask = 0x2818011u;
    /// <summary>The contents a dead player stops colliding with, added to the mask as ((pm_type &lt; 10) - 1 &amp; 0xfdff8000).</summary>
    internal const uint DeadMaskRemoved = 0xfdff8000u;
    /// <summary>The pmove handler id of the server thread (pmoveHandlers[1]).</summary>
    internal const byte ServerHandler = 1;
    /// <summary>The pmove handler id of the client thread (pmoveHandlers[0]).</summary>
    internal const byte ClientHandler = 0;
    const int MaxBacklogMilliseconds = 0x96;
    const int MaxSliceMilliseconds = 0x42;
    const int MoverStickMilliseconds = 0x7d0;
    const int FirstEntityClient = 0x12;

    /// <summary>
    /// The pmove contents mask of ClientThink_real and CG_PredictPlayerState_Internal (g_active_mp.obj source.cpp:516-517):
    /// ((pm_type &lt; 10) - 1 &amp; 0xfdff8000) + 0x2818011, i.e. 0x2818011 alive and 0x810011 dead. The one definition the
    /// server think, the networked client and the local single-process game share.
    /// </summary>
    internal static uint Tracemask(int pmType) =>
        unchecked((pmType < (int)T6PmType.Dead ? 0u : DeadMaskRemoved) + PlayerClipMask);

    /// <summary>
    /// One command through Pmove, with the pmove_t a client thread builds per command (CG_PredictPlayerState_Internal, and
    /// ClientThink_real for the server's copy): the playerState, copies of the command and the previous one, the handler and
    /// the contents mask. The caller owns <paramref name="pm"/> (its GJK context persists across commands), the host and
    /// the playerState's gravity / speed (the server's think writes them, a client reads them from its snapshot).
    /// </summary>
    internal static void RunCommand(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env, byte handler, T6PlayerState ps,
        T6UserCmd cmd, T6UserCmd oldcmd)
    {
        pm.Ps = ps;
        pm.Cmd = cmd.Copy();
        pm.Oldcmd = oldcmd.Copy();
        pm.Handler = handler;
        pm.Tracemask = Tracemask(ps.PmType);
        Pmove(pm, hooks, env);
    }

    /// <summary>
    /// The one playerState write ClientThink_real makes before Pmove (server 0x0057512d): ps.speed = g_speed (the perk
    /// scale follows when the perk is set). The server game does this in its own ClientThink_real; the local single-process
    /// game, which is both server and client, calls this.
    /// </summary>
    internal static void ApplyThinkSpeed(T6PlayerState ps, T6MovementDvars dvars) => ps.Speed = dvars.GSpeed;

    /// <summary>
    /// ps.gravity = (int)bg_gravity, which retail writes in ClientEndFrame (server 0x00575f60), after the frame's Pmove, so a
    /// command sees the gravity of the previous frame's end (and ClientSpawn's first EndFrame for the first one). The local
    /// single-process game calls this at spawn and after each command, in that position.
    /// </summary>
    internal static void ApplyEndFrameGravity(T6PlayerState ps, T6MovementDvars dvars) =>
        ps.Gravity = T6PmoveMath.Cvttss2si(dvars.BgGravity);

    /// <summary><see cref="ApplyThinkSpeed"/> plus the server handler and the contents mask, for callers that run
    /// <see cref="Pmove"/> directly on a pmove_t (the gravity is <see cref="ApplyEndFrameGravity"/>'s).</summary>
    internal static void ApplyClientThinkState(T6Pmove pm)
    {
        ApplyThinkSpeed(pm.Ps, pm.Dvars);
        pm.Handler = ServerHandler;
        pm.Tracemask = Tracemask(pm.Ps.PmType);
    }

    /// <summary>Pmove(pm): mover bookkeeping, the GJK prolog, Pmove_1, the GJK epilog.</summary>
    internal static void Pmove(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        UpdateMover(pm);

        // BG_AdjustPositionForMover: the position and view of a player riding a mover follow it; its yaw and (scaled)
        // pitch change moves delta_angles. The angles are a copy of all three viewangles (0085226e..00852283); the world
        // carries them (the server's mover pose history, IT6PmoveWorld.AdjustPositionForMover).
        Vector3 angles = new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll);
        Vector3 origin = ps.Origin;
        hooks.AdjustPositionForMover(pm, ref origin, ref angles);
        ps.Origin = origin;
        // The yaw sum stays on the x87 stack (fmul 360; fadd delta; fstp): one rounding of the exact sum.
        float yawTurns = (angles.Y - ps.ViewanglesYaw) * T6Angles.Inv360;
        double yawDelta = T6Angles.SignedWrapDegrees(yawTurns);
        ps.DeltaAnglesYaw = (float)(yawDelta + (double)ps.DeltaAnglesYaw);
        float pitchTurns = (angles.X - ps.ViewanglesPitch) * T6Angles.Inv360;
        float pitchDelta = T6Angles.WrapSignedTurns(pitchTurns);
        ps.DeltaAnglesPitch = pm.Dvars.BgMovingPlatformPitchScale * pitchDelta + ps.DeltaAnglesPitch;
        hooks.AdjustMovers(pm, pm.Cmd.ServerTime, false);

        pm.Gjk?.Prolog(ps.Origin);
        Pmove1(pm, hooks, env);
        pm.Gjk?.Epilog(ps.Origin);
        hooks.RestoreMovers(pm, false);
    }

    // The head of Pmove (0x008521f0..0x0085226e): which entity the player stands on and since when, cleared when it is the
    // world, when the player has been airborne too long, or on a linked / dead-linked type.
    static void UpdateMover(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & (T6PmFlags.Mantle | T6PmFlags.Ladder)) != 0)
            return;
        int ground = ps.GroundEntityNum;
        int serverTime = pm.Cmd.ServerTime;
        if (ground != 0x3ff)
        {
            if (ground == 0x3fe)
            {
                ps.MoverEntityNum = 0x3ff;
                return;
            }
            if (ground >= FirstEntityClient)
            {
                if (ps.MoverEntityNum == ground)
                {
                    if (serverTime > ps.MoverTimestamp)
                        ps.MoverTimestamp = serverTime;
                }
                else
                {
                    ps.MoverEntityNum = ground;
                    ps.MoverTimestamp = serverTime;
                }
            }
        }
        if (ground == 0x3fe || serverTime > ps.MoverTimestamp + MoverStickMilliseconds ||
            ps.PmType == (int)T6PmType.NormalLinked || ps.PmType == (int)T6PmType.DeadLinked)
            ps.MoverEntityNum = 0x3ff;
    }

    /// <summary>
    /// Pmove_1: the backlog beyond 150 ms is dropped, then the command runs as PmoveSingle slices of at most 66 ms, each
    /// with the command's serverTime rewritten to the slice end and copied to oldcmd afterwards. The target time is the
    /// command's serverTime at entry.
    /// </summary>
    internal static void Pmove1(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        int target = pm.Cmd.ServerTime;
        if (ps.CommandTime > target)
            return;
        if (ps.CommandTime + MaxBacklogMilliseconds < target)
            ps.CommandTime = target - MaxBacklogMilliseconds;
        pm.Numtouch = 0;
        pm.NumGlassTouch = 0;
        int current = ps.CommandTime;
        while (current != target)
        {
            int msec = Math.Min(target - ps.CommandTime, MaxSliceMilliseconds);
            pm.Cmd.ServerTime = ps.CommandTime + msec;
            T6PmoveSingle.Run(pm, hooks, env);
            pm.Oldcmd = pm.Cmd.Copy();
            current = ps.CommandTime;
        }
    }
}
