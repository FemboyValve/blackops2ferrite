using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_active_mp: ClientThink / ClientThink_real / ClientEndFrame and the playerState bridge they run Pmove through.
//
// Pmove itself is behind IServerPmove: the retail movement code (T6PmoveSingle and its callees) works on the managed
// playerState model (T6PlayerState); the server game owns the playerState in game memory (gclient_t.ps, t6mp layout),
// so each think loads it into the model, runs Pmove, and stores it back. The implementation is lane H's shared driver
// (T6PmoveDriver over T6PmoveHost, the same code as the client's prediction) over the server's world (GServerPmove.cs).
//
// The usercmd the transport delivers is the managed T6UserCmd. The game-memory copy (sess.cmd) holds
// the members T6UserCmd models at the t6mp offsets of GC.UserCmd (usercmd_s is 0x3c bytes in t6mp); the managed copies
// are the authority.
// ============================================================================

/// <summary>Pmove for one client: bg_pmove::Pmove (t6mp 008521f0) over the bridged playerState.</summary>
internal interface IServerPmove
{
    /// <summary>
    /// GJK prolog, Pmove_1 (the 150 ms backlog cap, the 66 ms PmoveSingle slices, cmd copied to oldcmd after each
    /// slice) and GJK epilog over <paramref name="pm"/>.Ps with <paramref name="pm"/>.Cmd / .Oldcmd, handler 1 and the
    /// tracemask already set. The implementation owns the per-client collision context (pm.Gjk carries over between
    /// thinks) and the retail hooks.
    /// </summary>
    void Pmove(int clientNum, T6Pmove pm);

    /// <summary>
    /// BG_AnimScriptEvent(pm, event, isContinue, force, holdrand) (t6mp 00453db0): the event through the player animation
    /// script of this pmove's host; the forced animation duration, or -1 when the host has no animation script.
    /// </summary>
    int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand);
}

/// <summary>gclient_t.ps (t6mp layout) to and from the managed playerState the movement, weapon and animation code works on.</summary>
internal static class T6PlayerStateBridge
{
    /// <summary>
    /// One lane's slice of the playerState: the movement members (this class), the weapon members
    /// (T6PlayerStateWeaponBridge), the animation members (T6PlayerStateAnimBridge). A lane that adds playerState members
    /// adds its own section here; sections own disjoint members and run in this order.
    /// </summary>
    internal readonly record struct Section(string Name, Action<T6GameMemory, uint, T6PlayerState> Load, Action<T6GameMemory, uint, T6PlayerState> Store);

    internal static readonly Section[] Sections =
    [
        new("movement", (m, c, ps) => Sync(m, c, ps, false), (m, c, ps) => Sync(m, c, ps, true)),
        new("weapon", T6PlayerStateWeaponBridge.Load, T6PlayerStateWeaponBridge.Store),
        new("animation", T6PlayerStateAnimBridge.Load, T6PlayerStateAnimBridge.Store),
    ];

    internal static void Load(T6GameMemory mem, uint client, T6PlayerState ps)
    {
        foreach (Section s in Sections)
            s.Load(mem, client, ps);
    }

    internal static void Store(T6GameMemory mem, uint client, T6PlayerState ps)
    {
        foreach (Section s in Sections)
            s.Store(mem, client, ps);
    }

    static void Sync(T6GameMemory m, uint c, T6PlayerState ps, bool store)
    {
        void I(ref int v, int off) { if (store) m.I32(c + (uint)off) = v; else v = m.I32(c + (uint)off); }
        void U(ref uint v, int off) { if (store) m.U32(c + (uint)off) = v; else v = m.U32(c + (uint)off); }
        void F(ref float v, int off) { if (store) m.F32(c + (uint)off) = v; else v = m.F32(c + (uint)off); }
        void S(ref int v, int off) { if (store) m.I16(c + (uint)off) = (short)v; else v = m.I16(c + (uint)off); }
        void B(ref bool v, int off) { if (store) m.U8(c + (uint)off) = (byte)(v ? 1 : 0); else v = m.U8(c + (uint)off) != 0; }
        void V(ref Vector3 v, int off) { F(ref v.X, off); F(ref v.Y, off + 4); F(ref v.Z, off + 8); }

        const int P = 0; // gclient_t.ps
        I(ref ps.CommandTime, P + GL.playerState_s.commandTime);
        I(ref ps.DeltaTime, P + GL.playerState_s.deltaTime);
        I(ref ps.PmType, P + GL.playerState_s.pm_type);
        I(ref ps.BobCycle, P + GL.playerState_s.bobCycle);
        U(ref ps.PmFlags, P + GL.playerState_s.pm_flags);
        U(ref ps.OtherFlags, P + GL.playerState_s.otherFlags);
        I(ref ps.PmTime, P + GL.playerState_s.pm_time);
        V(ref ps.Origin, P + GL.playerState_s.origin);
        V(ref ps.Velocity, P + GL.playerState_s.velocity);
        I(ref ps.WeaponTime, P + GL.playerState_s.weaponTime);
        I(ref ps.WeaponTimeLeft, P + GL.playerState_s.weaponTimeLeft);
        I(ref ps.WeaponIdleTime, P + GL.playerState_s.weaponIdleTime);
        B(ref ps.MountAvailable, P + GL.playerState_s.mountAvailable);
        B(ref ps.BRunLeftGun, P + GL.playerState_s.bRunLeftGun);
        V(ref ps.MountPos, P + GL.playerState_s.mountPos);
        F(ref ps.MountDir, P + GL.playerState_s.mountDir);
        I(ref ps.Gravity, P + GL.playerState_s.gravity);
        F(ref ps.Leanf, P + GL.playerState_s.leanf);
        I(ref ps.Speed, P + GL.playerState_s.speed);
        F(ref ps.DeltaAnglesPitch, P + GL.playerState_s.delta_angles);
        F(ref ps.DeltaAnglesYaw, P + GL.playerState_s.delta_angles + 4);
        F(ref ps.DeltaAnglesRoll, P + GL.playerState_s.delta_angles + 8);
        F(ref ps.ViewAngleClampBase.X, P + GL.playerState_s.viewAngleClampBase);
        F(ref ps.ViewAngleClampBase.Y, P + GL.playerState_s.viewAngleClampBase + 4);
        F(ref ps.ViewAngleClampRange.X, P + GL.playerState_s.viewAngleClampRange);
        F(ref ps.ViewAngleClampRange.Y, P + GL.playerState_s.viewAngleClampRange + 4);
        I(ref ps.Stats1, P + GL.playerState_s.stats + 4);
        F(ref ps.ProneDirectionPitch, P + GL.playerState_s.proneDirectionPitch);
        F(ref ps.ProneTorsoPitch, P + GL.playerState_s.proneTorsoPitch);
        I(ref ps.VehiclePos, P + GL.playerState_s.vehiclePos);
        I(ref ps.VehicleType, P + GL.playerState_s.vehicleType);
        I(ref ps.LastDtpEnd, P + GL.playerState_s.lastDtpEnd);
        I(ref ps.GroundEntityNum, P + GL.playerState_s.groundEntityNum);
        I(ref ps.MoverEntityNum, P + GL.playerState_s.moverEntityNum);
        I(ref ps.MoverTimestamp, P + GL.playerState_s.moverTimestamp);
        I(ref ps.GroundType, P + GL.playerState_s.groundType);
        V(ref ps.VLadderVec, P + GL.playerState_s.vLadderVec);
        I(ref ps.JumpTime, P + GL.playerState_s.jumpTime);
        F(ref ps.JumpOriginZ, P + GL.playerState_s.jumpOriginZ);
        I(ref ps.SlideTime, P + GL.playerState_s.slideTime);
        I(ref ps.LegsTimer, P + GL.playerState_s.legsTimer);
        I(ref ps.TorsoTimer, P + GL.playerState_s.torsoTimer);
        I(ref ps.DamageTimer, P + GL.playerState_s.damageTimer);
        I(ref ps.DamageDuration, P + GL.playerState_s.damageDuration);
        I(ref ps.MovementDir, P + GL.playerState_s.movementDir);
        U(ref ps.EFlags, P + GL.playerState_s.eFlags);
        U(ref ps.EFlags2, P + GL.playerState_s.eFlags2);
        const int Vs = P + GL.playerState_s.vehicleState;
        V(ref ps.VehicleStateVelocity, Vs + GL.PlayerVehicleState.velocity);
        V(ref ps.VehicleStateOrigin, Vs + GL.PlayerVehicleState.origin);
        V(ref ps.VehicleStateAngles, Vs + GL.PlayerVehicleState.angles);
        V(ref ps.VehicleStateAngVelocity, Vs + GL.PlayerVehicleState.angVelocity);
        F(ref ps.VehicleStateTilt.X, Vs + GL.PlayerVehicleState.tilt);
        F(ref ps.VehicleStateTilt.Y, Vs + GL.PlayerVehicleState.tilt + 4);
        F(ref ps.VehicleStateTiltVelocity.X, Vs + GL.PlayerVehicleState.tiltVelocity);
        F(ref ps.VehicleStateTiltVelocity.Y, Vs + GL.PlayerVehicleState.tiltVelocity + 4);
        F(ref ps.VehicleStateTargetHeightDelta, Vs + GL.PlayerVehicleState.targetHeightDelta);
        F(ref ps.VehicleStateLastGroundHeight, Vs + GL.PlayerVehicleState.lastGroundHeight);
        B(ref ps.VehicleStateFullPhysics, Vs + GL.PlayerVehicleState.fullPhysics);
        I(ref ps.VehicleStateEntity, Vs + GL.PlayerVehicleState.entity);
        U(ref ps.VehicleStateFlags, Vs + GL.PlayerVehicleState.flags);
        S(ref ps.PredictableEventSequence, P + GL.playerState_s.predictableEventSequence);
        for (int i = 0; i < 4; ++i)
        {
            I(ref ps.PredictableEvents[i], P + GL.playerState_s.predictableEvents + i * 4);
            int parm = (int)ps.PredictableEventParms[i];
            I(ref parm, P + GL.playerState_s.predictableEventParms + i * 4);
            ps.PredictableEventParms[i] = parm;
        }
        I(ref ps.ClientNum, P + GL.playerState_s.clientNum);
        U(ref ps.OffHandWeaponData, P + GL.playerState_s.offHandWeapon);
        U(ref ps.WeaponData, P + GL.playerState_s.weapon);
        U(ref ps.MeleeWeaponData, P + GL.playerState_s.meleeWeapon);
        I(ref ps.Weaponstate, P + GL.playerState_s.weaponstate);
        I(ref ps.WeaponstateLeft, P + GL.playerState_s.weaponstateLeft);
        F(ref ps.FWeaponPosFrac, P + GL.playerState_s.fWeaponPosFrac);
        F(ref ps.ViewanglesPitch, P + GL.playerState_s.viewangles);
        F(ref ps.ViewanglesYaw, P + GL.playerState_s.viewangles + 4);
        F(ref ps.ViewanglesRoll, P + GL.playerState_s.viewangles + 8);
        I(ref ps.ViewHeightTarget, P + GL.playerState_s.viewHeightTarget);
        F(ref ps.ViewHeightCurrent, P + GL.playerState_s.viewHeightCurrent);
        I(ref ps.ViewHeightLerpTime, P + GL.playerState_s.viewHeightLerpTime);
        I(ref ps.ViewHeightLerpTarget, P + GL.playerState_s.viewHeightLerpTarget);
        I(ref ps.ViewHeightLerpDown, P + GL.playerState_s.viewHeightLerpDown);
        F(ref ps.ProneDirection, P + GL.playerState_s.proneDirection);
        U(ref ps.LinkFlags, P + GL.playerState_s.linkFlags);
        V(ref ps.LinkAngles, P + GL.playerState_s.linkAngles);
        I(ref ps.CursorHint, P + GL.playerState_s.cursorHint);
        I(ref ps.CursorHintString, P + GL.playerState_s.cursorHintString);
        I(ref ps.CursorHintEntIndex, P + GL.playerState_s.cursorHintEntIndex);
        I(ref ps.LocationSelectionInfo, P + GL.playerState_s.locationSelectionInfo);
        I(ref ps.LocationSelectionType, P + GL.playerState_s.locationSelectionType);
        const int Sp = P + GL.playerState_s.sprintState;
        I(ref ps.SprintState.SprintButtonUpRequired, Sp + GL.SprintState.sprintButtonUpRequired);
        I(ref ps.SprintState.SprintDelay, Sp + GL.SprintState.sprintDelay);
        I(ref ps.SprintState.LastSprintStart, Sp + GL.SprintState.lastSprintStart);
        I(ref ps.SprintState.LastSprintEnd, Sp + GL.SprintState.lastSprintEnd);
        I(ref ps.SprintState.SprintStartMaxLength, Sp + GL.SprintState.sprintStartMaxLength);
        I(ref ps.SprintState.SprintDuration, Sp + GL.SprintState.sprintDuration);
        I(ref ps.SprintState.SprintCooldown, Sp + GL.SprintState.sprintCooldown);
        F(ref ps.FTorsoPitch, P + GL.playerState_s.fTorsoPitch);
        F(ref ps.FWaistPitch, P + GL.playerState_s.fWaistPitch);
        F(ref ps.MoveSpeedScaleMultiplier, P + GL.playerState_s.moveSpeedScaleMultiplier);
        const int Mt = P + GL.playerState_s.mantleState;
        F(ref ps.MantleYaw, Mt + GL.MantleState.yaw);
        I(ref ps.MantleTimer, Mt + GL.MantleState.timer);
        I(ref ps.MantleTransIndex, Mt + GL.MantleState.transIndex);
        I(ref ps.MantleStateFlags, Mt + GL.MantleState.flags);
        U(ref ps.Perks0, P + GL.playerState_s.perks);
        U(ref ps.Perks1, P + GL.playerState_s.perks + 4);
        F(ref ps.AimSpreadScale, P + GL.playerState_s.aimSpreadScale);
        I(ref ps.ShellshockIndex, P + GL.playerState_s.shellshockIndex);
        I(ref ps.ShellshockTime, P + GL.playerState_s.shellshockTime);
        I(ref ps.ShellshockDuration, P + GL.playerState_s.shellshockDuration);
        F(ref ps.VisionSetLerpRatio, P + GL.playerState_s.visionSetLerpRatio);
        I(ref ps.Waterlevel, P + GL.playerState_s.waterlevel);
    }
}

internal sealed partial class T6ServerGame
{
    IServerPmove? serverPmove_;

    /// <summary>The Pmove implementation: lane H's shared driver over the server's world (<see cref="T6ServerPmove"/>).</summary>
    public IServerPmove ServerPmove
    {
        get => serverPmove_ ??= new T6ServerPmove(this);
        set => serverPmove_ = value;
    }

    /// <summary>g_pmove[n] (t6mp 021b6690, 0xc70 each): the pmove_t of each client, kept so its GJK context persists.</summary>
    readonly T6Pmove[] g_pmove = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new T6Pmove())];

    /// <summary>The managed copies of sess.cmd / sess.oldcmd (see the file header).</summary>
    readonly T6UserCmd[] sessCmd = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new T6UserCmd())];
    readonly T6UserCmd[] sessOldCmd = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new T6UserCmd())];

    static uint CF(uint client, int serverOffset) => client + (uint)GC.AfterSess(serverOffset);

    // button_bits arrays (two dwords) in the client.
    uint ButtonBits(uint client, int serverOffset, int word) => mem.U32(CF(client, serverOffset) + (uint)word * 4);

    /// <summary>The managed usercmd's serverTime and button_bits into sess.cmd (the measured members).</summary>
    void StoreSessCmd(uint client, T6UserCmd cmd)
    {
        uint at = client + GC.sess_cmd;
        mem.I32(at + GC.UserCmd.serverTime) = cmd.ServerTime;
        mem.U32(at + GC.UserCmd.button_bits) = cmd.ButtonBits0;
        mem.U32(at + GC.UserCmd.button_bits + 4) = cmd.ButtonBits1;
        mem.I32(at + GC.UserCmd.angles) = cmd.AnglesPitch;
        mem.I32(at + GC.UserCmd.angles + 4) = cmd.AnglesYaw;
        mem.I32(at + GC.UserCmd.angles + 8) = cmd.AnglesRoll;
        mem.U32(at + GC.UserCmd.weapon) = cmd.WeaponData;
        // The weapon fields CL_FinishMove (t6mp client 00614710) writes next to the weapon: the equipped offhand, the last
        // alt-mode weapon and the client's last input source.
        mem.U32(at + GC.UserCmd.offHandWeapon) = cmd.OffHandWeapon;
        mem.U32(at + GC.UserCmd.lastWeaponAltModeSwitch) = cmd.LastWeaponAltModeSwitch;
        mem.I16(at + GC.UserCmd.lastInput) = (short)cmd.LastInput;
        mem.U8(at + GC.UserCmd.forwardmove) = (byte)cmd.Forwardmove;
        mem.U8(at + GC.UserCmd.rightmove) = (byte)cmd.Rightmove;
        mem.I16(at + GC.UserCmd.meleeChargeEnt) = (short)cmd.MeleeChargeEnt;
        mem.I16(at + 0x30) = cmd.DamageKickPitch;
        mem.I16(at + 0x32) = cmd.DamageKickRoll;
    }

    // ===== t6mp 0056af80 (server): ClientThink(clientNum) =====
    // sess.oldcmd = sess.cmd; sess.cmd = the client's last usercmd; lastCmdTime = level.time; with g_synchronousClients the
    // think is G_RunClient's; else ClientThink_real(ent, &sess.cmd).
    public void ClientThink(int clientNum)
    {
        uint ent = T6GameMemory.Ent(clientNum);
        uint client = mem.U32(ent + GE.client);
        sessOldCmd[clientNum] = sessCmd[clientNum];
        sessCmd[clientNum] = svs_clients[clientNum].lastCmd.Copy();
        StoreSessCmd(client, sessCmd[clientNum]);
        mem.I32(CF(client, GL.gclient_t.lastCmdTime)) = level_time;
        if (DvarBool("g_synchronousClients"))
            return;
        ClientThink_real(ent, sessCmd[clientNum]);
    }

    // ===== t6mp 0056af80 area (server 0068afd0): SV_ClientThink(cl, cmd) =====
    // A command more than 20000 ms ahead of svs.time is refused. It becomes the client's last usercmd; for an active
    // client lastServerTime follows it (the cmd time clamped to level.time - 1000, only moving forward unless it is not
    // behind level.time) and ClientThink runs.
    public void SV_ClientThink(int slot, T6UserCmd cmd)
    {
        client_t cl = svs_clients[slot];
        if (cmd.ServerTime - svs_time > 20000)
        {
            Com_Printf(0x1a, $"Invalid command time {cmd.ServerTime} from client {S(cl.name)}, current server time is {svs_time}\n");
            return;
        }
        cl.lastCmd = cmd.Copy();
        if (cl.state != CS_ACTIVE)
            return;
        int t = cmd.ServerTime;
        if (level_time - t > 1000)
            t = level_time - 1000;
        uint lastServerTime = CF(mem.U32(T6GameMemory.Ent(slot) + GE.client), GL.gclient_t.lastServerTime);
        if (mem.I32(lastServerTime) <= t || level_time <= t)
            mem.I32(lastServerTime) = t;
        ClientThink(slot);
    }

    // ===== t6mp 0069f1f0 (server 00569ff0): ClientInactivityTimer(client) =====
    // 0 and 1 are the retail results. Without g_inactivity the timer is pushed 60 s ahead. An idle (no move, no
    // buttons bit 31 / bit 21) non-local client past its time would be dropped (SV_GameDropClient, trap), and is warned
    // 10 s before.
    bool ClientInactivityTimer(uint client)
    {
        int inactivity = DvarInt("g_inactivity");
        uint timeAt = CF(client, GL.gclient_t.inactivityTime), warnAt = CF(client, GL.gclient_t.inactivityWarning);
        if (inactivity == 0)
        {
            mem.I32(timeAt) = level_time + 60000;
            mem.I32(warnAt) = 0;
            return true;
        }
        int n = T6GameMemory.ClientNum(client);
        T6UserCmd cmd = sessCmd[n];
        if (cmd.Forwardmove == 0 && cmd.Rightmove == 0 && (int)cmd.ButtonBits0 >= 0 && (cmd.ButtonBits0 & T6ButtonBits.Jump) == 0)
        {
            if (mem.I32(client + GC.sess_localClient) == 0)
            {
                if (mem.I32(timeAt) < level_time)
                {
                    SV_GameDropClient(n);                                   // 00569ff0: SV_GameDropClient(clientNum), then 0 (the caller skips the think)
                    return false;
                }
                if (mem.I32(timeAt) - 10000 < level_time && mem.I32(warnAt) == 0)
                {
                    mem.I32(warnAt) = 1;
                    SV_SendServerCommand(svs_clients[n], 0, ")" + " \"GAME_INACTIVEDROPWARNING\"");
                    return true;
                }
            }
        }
        else
        {
            mem.I32(warnAt) = 0;
            mem.I32(timeAt) = inactivity * 1000 + level_time;
        }
        return true;
    }

    // ===== t6mp 0043f9a0: ClientThink_real(ent, cmd) (server 00574d00) =====
    // The command time is clamped to [level.time - 1000, level.time + 200]; msec = cmd.serverTime - ps.commandTime is
    // capped at 200 and a command that does not advance the time is ignored for the client's own entity.
    // Intermission / spectator sessions have their own thinks (not ported). A playing client: the inactivity timer, the
    // button edge masks (oldbutton / latched / since-last-frame, useButtonDone), the doubletap_detonate notify, then the
    // pmove_t is built (tracemask, handler 1, cmd and oldcmd), Pmove runs through the seam, the players's entity state
    // follows the playerState (G_PlayerStateToEntityStateExtrapolate), its bounds / origin come from the pmove and the
    // predictable events are processed (ClientEvents).
    void ClientThink_real(uint ent, T6UserCmd cmd)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        if (mem.I32(client + GC.sess_connected) != CON_CONNECTED)
            return;
        if (level_time + 200 < cmd.ServerTime)
            cmd.ServerTime = level_time + 200;
        if (cmd.ServerTime < level_time - 1000)
            cmd.ServerTime = level_time - 1000;
        int msec = cmd.ServerTime - mem.I32(client + GL.playerState_s.commandTime);
        if (msec < 1 && clientNum == number)
            return;
        if (msec > 200)
            msec = 200;
        int sessionState = mem.I32(client + GC.sess);
        if (sessionState == 3)
        {
            ClientIntermissionThink(ent);                                                       // 0043fa54 0056a950 (GSpectator.cs)
            return;
        }
        if (sessionState == SESS_STATE_SPECTATOR)
        {
            SpectatorThink(ent, cmd);                                                           // 0043fa6e 00509a00 (GSpectator.cs)
            return;
        }
        if (!ClientInactivityTimer(client))
            return;

        // 0043fa92..0043fb36: the button edges. oldbutton = button_bits (without the use-button bits unless
        // useButtonDone); button_bits = sess.cmd.button_bits; useButtonDone cleared when neither +use bit is held;
        // latched = button_bits & ~oldbutton; sinceLastFrame |= latched.
        uint bb = CF(client, GL.gclient_t.button_bits), old = CF(client, GL.gclient_t.oldbutton_bits);
        uint latched = CF(client, GL.gclient_t.latched_button_bits), since = CF(client, GL.gclient_t.button_bitsSinceLastFrame);
        uint useDone = CF(client, GL.gclient_t.useButtonDone);
        mem.U32(old) = mem.U32(bb);
        mem.U32(old + 4) = mem.U32(bb + 4);
        if (mem.I32(useDone) == 0)
            mem.U32(old) &= ~UserButtons.UseMask;
        uint b0 = cmd.ButtonBits0, b1 = cmd.ButtonBits1;
        mem.U32(bb) = b0;
        mem.U32(bb + 4) = b1;
        if ((b0 & UserButtons.UseMask) == 0)
            mem.I32(useDone) = 0;
        mem.U32(latched) = mem.U32(bb) & ~mem.U32(old);
        mem.U32(latched + 4) = mem.U32(bb + 4) & ~mem.U32(old + 4);
        mem.U32(since) |= mem.U32(latched);
        mem.U32(since + 4) |= mem.U32(latched + 4);
        if ((SessionModeStateForPmove & 0x10) != 0 && g_pmove[clientNum].HasGravityOverride)
            mem.I32(client + GL.playerState_s.gravity) = g_pmove[clientNum].GravityOverride;
        if ((mem.U32(latched + 4) & UserButtons.DoubleTapDetonate) != 0)
            GscVm.Scr_NotifyNum(inst, number, 0, scr_const["doubletap_detonate"], 0);
        ClientVehicleInteraction(ent);
        if (mem.I32(client + GL.playerState_s.locationSelectionInfo) != 0)
            ClientThink_LocationSelection(ent, client, cmd);                                    // 0043fb79..0043fcbc (GLocationSelect.cs)

        // 0043fcc2..0043fd2c: pmove_t (the t6mp pm is 0xc70 bytes; the first 0x270 are cleared, localClientNum -1, ps,
        // cmd and oldcmd copied, handler 1, tracemask). Reuse the per-client T6Pmove and Ps in place.
        T6Pmove pm = g_pmove[clientNum];
        pm.ResetForClientThink(EntityHandler.ServerPmove);
        ushort oldPredictableSequence = mem.U16(client + GL.playerState_s.predictableEventSequence);
        T6PlayerStateBridge.Load(mem, client, pm.Ps);
        pm.Cmd = cmd;
        pm.Oldcmd = sessOldCmd[clientNum];
        pm.Tracemask = T6PmoveDriver.Tracemask(pm.Ps.PmType);
        pm.Ps.Speed = DvarInt("g_speed");
        if (BG_HasPerk(pm.Ps, 0x28))
            pm.Ps.Speed = T6PmoveMath.Cvttss2si(pm.Ps.Speed * Perk_GetSpeedMultiplier());
        // Source0043fdc4..0043ff2f, before Pmove and its fire-event processing.
        UpdateWeaponMotion(client, pm.Ps, cmd, msec, pm.Dvars);
        mem.U8(client + GL.playerState_s.vehicleDefIndex) = 0x20;
        if ((pm.Ps.EFlags & EntityFlags.InVehicle) != 0)
            throw Trap(0x0043ff38, "vehicle def index for a driven vehicle: vehicles are not ported");
        if (Player_IsPlayerUsingTurretNearby(ent))                                             // 0043ff6e 005e1390 (GTurretPlayer.cs)
            mem.U32(client + GL.playerState_s.mantleState + GL.MantleState.flags) |= 0x200;
        else
            mem.U32(client + GL.playerState_s.mantleState + GL.MantleState.flags) &= 0xfffffdff;
        PortOmitted(0x005d9fd0, "BG_UsingTacticalInsertion", "tactical insertion is a weapon feature (G5)");
        ServerPmove.Pmove(clientNum, pm);
        T6PlayerStateBridge.Store(mem, client, pm.Ps);
        if (pm.MantleStarted)
            G_AddPlayerMantleBlockage(pm);
        if (mem.I32(client + GL.playerState_s.shellshockDuration) + mem.I32(client + GL.playerState_s.shellshockTime) < level_time)
            mem.U32(client + GL.playerState_s.pm_flags) &= ~PlayerPmFlags.Shellshock;
        if (mem.U16(client + GL.playerState_s.predictableEventSequence) != oldPredictableSequence)
        {
            mem.I32(ent + GE.eventTime) = level_time;
            mem.I32(ent + GL.entityShared_t.eventTime + GL.gentity_t.r) = level_time;
        }
        G_PlayerStateToEntityStateExtrapolate(client, ent, mem.I32(client + GL.playerState_s.commandTime));
        G_AdjustPlayerEntityForMover(ent, client);                                              // 0044007d..00440194 (GMoverAdjust.cs)
        bool inVehicleSeat = (mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0
            && mem.I32(client + GL.playerState_s.vehiclePos) is >= 1 and <= 4;
        if (inVehicleSeat)
            throw Trap(0x0052cdc0, "G_PlayerVehiclePositionAndBlend: vehicles are not ported");
        // 004401e2..00440245: r.currentOrigin = s.lerp.pos.trBase, r.mins / maxs = the pmove hull.
        for (int i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = mem.F32(ent + GE.s_pos + GL.trajectory_t.trBase + (uint)i * 4);
        mem.F32(ent + GE.r_mins) = pm.Mins.X; mem.F32(ent + GE.r_mins + 4) = pm.Mins.Y; mem.F32(ent + GE.r_mins + 8) = pm.Mins.Z;
        mem.F32(ent + GE.r_maxs) = pm.Maxs.X; mem.F32(ent + GE.r_maxs + 4) = pm.Maxs.Y; mem.F32(ent + GE.r_maxs + 8) = pm.Maxs.Z;
        if ((mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) & EntityFlags2.LinkedControl) != 0 || (mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0)
            for (int i = 0; i < 3; ++i)
                mem.F32(ent + GE.s_apos + GL.trajectory_t.trBase + (uint)i * 4) = mem.F32(ent + GE.r_currentAngles + (uint)i * 4);
        ClientEvents(ent, (short)oldPredictableSequence);
        SV_LinkEntity(ent);
        for (int i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = mem.F32(client + GL.playerState_s.origin + (uint)i * 4);
        if (ClientThink_ShouldUpdateAngleFromViewangle(ent))
        {
            mem.F32(ent + GE.r_currentAngles) = 0f;
            mem.F32(ent + GE.r_currentAngles + 8) = 0f;
            mem.F32(ent + GE.r_currentAngles + 4) = mem.F32(client + GL.playerState_s.viewangles + 4);
        }
        ClientImpacts(ent, pm);
        Player_WaterUpdate(ent);                                                                // 00699840 (server 005693e0)
        if (mem.U16(client + GL.playerState_s.predictableEventSequence) != oldPredictableSequence)
            mem.I32(ent + GE.eventTime) = level_time;
        Player_UpdateActivate(ent);                                                             // t6zm 005a8b86 0046a400 (GPlayerUse.cs)
        UpdateClientControlledMissile(client, msec);                                            // bg_misc.cpp 00844fe0 (GMissileRemote.cs)
        if (mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) != 0x3ff
            && (mem.U32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.flags) & 4) != 0)
            G_UpdateVehicleControlledEntity(ent);                                               // 0081f960 (GVehiclePlayer.cs)
        // Source non-bot clients are stubborn moving obstacles; bot goal updates own their records.
        if (!svs_clients[mem.I32(client + GL.playerState_s.clientNum)].bIsTestClient)
        {
            if (mem.I32(client + GL.playerState_s.pm_type) != 0) AvoidDisableEntity(ent);
            else avoidance.UpdateNoGoal(mem.U8(ent + GL.gentity_t.avoidHandle),
                BotVector(client + GL.playerState_s.origin), BotVector(client + GL.playerState_s.velocity));
        }
    }

    bool BG_HasPerk(T6PlayerState ps, int perk) =>
        perk < 32 ? ((ps.Perks0 >> perk) & 1) != 0 : perk < 64 && ((ps.Perks1 >> (perk - 32)) & 1) != 0;

    /// <summary>eFlags 0x10000, tested by ClientVehicleInteraction (00573c30) with the vehicle bit; its setter is the vehicle system.</summary>
    const uint VehicleEntityFlagNoSeatSwitch = 0x10000;

    // ===== t6mp 00573c30 (server): ClientVehicleInteraction(ent) =====
    void ClientVehicleInteraction(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        if ((eFlags & EntityFlags.InVehicle) != 0 && (eFlags & VehicleEntityFlagNoSeatSwitch) == 0 && mem.I32(ent + GE.health) > 0)
            throw Trap(0x0057bee0, "ClientVehicleInteraction: vehicles are not ported");
    }

    // ===== t6mp (server 00574cb0): ClientThink_ShouldUpdateAngleFromViewangle(ent) =====
    // True unless the player is linked (linkFlags 4), on a turret (eFlags 0x300), or in a vehicle seat 1..4 / with eFlags2
    // 0x10000000 while eFlags has 0x4000.
    bool ClientThink_ShouldUpdateAngleFromViewangle(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0 || (eFlags & EntityFlags.TurretMask) != 0)
            return false;
        if ((eFlags & EntityFlags.InVehicle) == 0)
            return true;
        int vehiclePos = mem.I32(client + GL.playerState_s.vehiclePos);
        return (vehiclePos < 1 || vehiclePos > 4) && (mem.U32(client + GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) == 0;
    }

    // ===== t6mp 0087fa60 (server): entity_is_a_mover(entnum, num_entities) =====
    internal bool EntityIsAMover(int entnum) =>
        entnum >= 0 && entnum < level_num_entities && (mem.U32(T6GameMemory.Ent(entnum) + GE.s_lerp + GL.LerpEntityState.eFlags2) & EntityFlags2.Mover) != 0;

    // ===== t6mp 00569980 (server): ClientImpacts(ent, pm) =====
    // G_TouchEnts(ent, numtouch, touchents) and the glass touches.
    void ClientImpacts(uint ent, T6Pmove pm)
    {
        G_TouchEnts(ent, pm.Numtouch, pm.Touchents);                                            // 00569980 00478f40 (GTouch.cs)
        for (int i = 0; i < pm.NumGlassTouch; ++i)
            GlassSv_Touch((uint)pm.TouchGlasses[i], ent);                                       // GlassSv_Touch (t6zm 00629f70, GGlassServer.cs)
    }

    // ===== t6mp 00699840 (server 005693e0): Player_WaterUpdate(ent) =====
    // Tracks outWaterTime while waterlevel < 5; once submerged (waterlevel >= 5) past (int)player_swimTime * 1000 ms,
    // advances outWaterTime by (int)player_swimDamagerInterval * 1000 ms and applies player_swimDamage as MOD_DROWN (0x13).
    void Player_WaterUpdate(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint outWaterTimeAt = CF(client, GL.gclient_t.outWaterTime);
        if (mem.I32(client + GL.playerState_s.waterlevel) < 5)
        {
            mem.I32(outWaterTimeAt) = level_time;
            return;
        }
        float swimTime = DvarFloat("player_swimTime");
        float swimDamageInterval = DvarFloat("player_swimDamagerInterval");
        if ((int)swimTime * 1000 < level_time - mem.I32(outWaterTimeAt))
        {
            int damage = DvarInt("player_swimDamage");
            mem.I32(outWaterTimeAt) += (int)swimDamageInterval * 1000;
            float[] dir = [0.0f, 0.0f, -1.0f];
            float[] point = ReadVec(ent + GE.r_currentOrigin);
            G_Damage(ent, 0, 0, dir, point, damage, 6, Mod.Drown, 0, HitLocNone, 0, 0, 0, 0);
        }
    }
}
