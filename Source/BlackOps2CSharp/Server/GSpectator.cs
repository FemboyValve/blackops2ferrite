using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Spectating: a client in sess.sessionState 2 follows another client (or flies free). SpectatorThink (the per-command
// think), SpectatorClientEndFrame (the follow state machine: the followed client's playerState is copied over the
// spectator's own), Cmd_FollowCycle_f (cycle to the next/previous followable client), StopFollowing (drop out of a follow to
// a free camera behind the followed player's view), and the playerState readers they use (GetFollowPlayerState, the
// "archived client info" accessors). t6mp is the authority; the callee names come from the reference.
//
// Immutable bounded archived state is recorded after sends (T6SnapshotArchive.cs).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // otherFlags bits the spectator state machine sets (playerState_s.otherFlags): 2 following, 4 alive-player copy,
    // 8 can still follow, 0x10 may only cycle through the allowed teams (SpectatorClientEndFrame 0044b63b..0044b674).
    const uint OtherFlagFollowing = 2, OtherFlagLivePlayer = 4, OtherFlagCanFollow = 8, OtherFlagLimitedFollow = 0x10;
    /// <summary>sess.noSpectate bits (G_ClientCanOnlySpectateLocalPlayer 00414950, SpectatorThink 00509a7c): 10 free fly
    /// is not allowed (the client is locked to following), 11 the local-player rule.</summary>
    const int NoSpectateLockedToFollow = 10, NoSpectateLocalPlayerRule = 11;
    /// <summary>sess.noSpectate teams checked by G_ClientCanOnlySpectateLocalPlayer: team bits 1..8 (mask 0x1fe, 00414950).</summary>
    const uint PlayingTeamsMask = 0x1fe;
    /// <summary>The trace mask StopFollowing uses for the camera pull-back (t6mp 00420fda) and SpectatorThink's pmove (00509b5e).</summary>
    const uint StopFollowingTraceMask = 0x810011, SpectatorTraceMask = 0x800811;
    /// <summary>StopFollowing's camera: 40 units behind the view origin along the view forward, 10 units up the view up vector,
    /// pitched 15 degrees down, with an 8-unit trace box (t6mp constants c49424, c6c030, c3a6ec, c18480 / bd02b4).</summary>
    const float StopFollowingBackDistance = 40f, StopFollowingUpDistance = 10f, StopFollowingPitchDown = 15f, StopFollowingTraceHalfBox = 8f;
    const int PlayerStateSize = 0x2a08;

    // ---------------------------------------------------------------------------------------------------------------
    // playerState readers
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The scratch playerState / clientState the spectator code works in (the retail frames' 0x2a08-byte locals).</summary>
    uint SpectatorScratchPs => T6GameMemory.SpectatorScratchAddress;
    uint SpectatorScratchCs => T6GameMemory.SpectatorScratchAddress + PlayerStateSize;

    // ===== t6mp 0055f370: SV_GetClientPlayerState / GetFollowPlayerState(clientNum, ps, allowLastActive) (server 00568cd0) =====
    // A client whose playerState has the live-player flag (otherFlags 4) gives its own playerState; otherwise the last
    // live copy (lastPlayerPS) when allowed and valid, restamped with level.time and the current objectives; else nothing
    // (ps zeroed). The current hudelems of the copy are cleared (its hud.current).
    internal bool GetFollowPlayerState(int clientNum, uint ps, bool allowLastActive)
    {
        uint client = T6GameMemory.Client(clientNum);
        if ((mem.U32(client + GL.playerState_s.otherFlags) & OtherFlagLivePlayer) != 0)
        {
            mem.Bytes(client, PlayerStateSize).CopyTo(mem.Bytes(ps, PlayerStateSize));
        }
        else if ((mem.U32(client + GL.gclient_t.lastPlayerPS + GL.playerState_s.otherFlags) & OtherFlagLivePlayer) != 0 && allowLastActive)
        {
            mem.Bytes(client + GL.gclient_t.lastPlayerPS, PlayerStateSize).CopyTo(mem.Bytes(ps, PlayerStateSize));
            mem.I32(ps + GL.playerState_s.commandTime) = level_time;
            G_UpdateObjectivesForClient(clientNum, ps);                                       // 0055f3b8 0059c2c0 (GObjectiveUpdate.cs)
        }
        else
        {
            mem.Bytes(ps, PlayerStateSize).Clear();
            return false;
        }
        HudElem_ClearPlayerStateHud(ps, HudClearCurrent);
        return true;
    }

    /// <summary>The hud sets 00489ae0 clears: bit 2 the current hudelems (ps + 0xbfc, 31 of 0x7c bytes), bit 1 the archival ones (ps + 0x1b00).</summary>
    const int HudClearArchival = 1, HudClearCurrent = 2;
    const int PlayerStateHudElemSize = 0x7c, PlayerStateHudElemCount = 0x1f, HudElemTypeOffset = 0x70;
    const uint PlayerStateHudCurrent = 0xbfc, PlayerStateHudArchival = 0x1b00;

    // ===== t6mp 00489ae0: the playerState's hudelem clear (reference: the loops inlined in GetFollowPlayerState / SpectatorClientEndFrame) =====
    // Each set is cleared from its first entry on until the first entry whose type byte (+0x70) is 0.
    void HudElem_ClearPlayerStateHud(uint ps, int which)
    {
        if ((which & HudClearCurrent) != 0)
            ClearHudSet(ps + PlayerStateHudCurrent);
        if ((which & HudClearArchival) != 0)
            ClearHudSet(ps + PlayerStateHudArchival);
    }

    void ClearHudSet(uint first)
    {
        for (int i = 0; i < PlayerStateHudElemCount; ++i)
        {
            uint he = first + (uint)(i * PlayerStateHudElemSize);
            if (mem.U8(he + HudElemTypeOffset) == 0)
                break;
            mem.Bytes(he, PlayerStateHudElemSize).Clear();
        }
    }

    // ===== t6mp 00895740: SV_GetCurrentClientInfo(clientNum, ps, cs, allowLastActive) (server 0069a950) =====
    // An active client's follow playerState and (when asked) its clientState (sess.cs, 0x120 bytes).
    bool SV_GetCurrentClientInfo(int clientNum, uint ps, uint cs, bool allowLastActive)
    {
        if (svs_clients[clientNum].state != CS_ACTIVE || !GetFollowPlayerState(clientNum, ps, allowLastActive))
            return false;
        if (cs != 0)
            mem.Bytes(T6GameMemory.Client(clientNum) + (uint)GC.sess_cs, GL.clientState_s.Size).CopyTo(mem.Bytes(cs, GL.clientState_s.Size));
        return true;
    }

    // ===== t6mp 005c6a00: SV_GetArchivedClientInfo(clientNum, allowLastActive, pArchiveTime, ps, cs, ?, health, otherFlags) (server 0069b700) =====
    internal bool SV_GetArchivedClientInfo(int clientNum, bool allowLastActive, uint archiveTimeAddress, uint ps, uint cs, out int health, out int otherFlags)
    {
        health = otherFlags = 0;
        int delay = mem.I32(archiveTimeAddress);
        T6SnapshotArchive.Client? archived = snapshotArchive.SelectClient(ref delay, clientNum, archiveClientGenerations[clientNum], out int archivedTime);
        mem.I32(archiveTimeAddress) = delay;
        if (delay > 0)
        {
            if (archived?.PlayerState is not { } state) return false;
            if (cs != 0) archived.State.CopyTo(mem.Bytes(cs, GL.clientState_s.Size));
            health = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(GL.playerState_s.stats));
            otherFlags = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(GL.playerState_s.otherFlags));
            if (ps != 0)
            {
                state.CopyTo(mem.Bytes(ps, PlayerStateSize));
                T6SnapshotArchive.RetimePlayerState(mem.Bytes(ps, PlayerStateSize), unchecked(svs_time - archivedTime));
            }
            return true;
        }
        if (ps == 0) ps = SpectatorScratchPs;
        if (delay < 1 && SV_GetCurrentClientInfo(clientNum, ps, cs, allowLastActive))
        {
            health = mem.I32(ps + GL.playerState_s.stats);
            otherFlags = mem.I32(ps + GL.playerState_s.otherFlags);
            return true;
        }
        return false;
    }

    // ===== t6mp 004f35a0: oldest decodable archive frame, expressed as a delay =====
    int SV_GetEarliestArchivedClientInfoTime() => snapshotArchive.EarliestDelay;

    // ---------------------------------------------------------------------------------------------------------------
    // who may follow whom
    // ---------------------------------------------------------------------------------------------------------------

    bool NoSpectateBit(uint client, int bit) => ((mem.U32(client + (uint)GC.AfterSess(GL.clientSession_t.noSpectate + GL.gclient_t.sess)) >> bit) & 1) != 0;

    // ===== t6mp 006ec310: G_ClientCanSpectateTeam(client, team) =====
    bool G_ClientCanSpectateTeam(uint client, int team) => !NoSpectateBit(client, team);

    // ===== t6mp 00414950: the playing-team scan of G_ClientCanOnlySpectateLocalPlayer =====
    // ===== t6mp 0046a780: G_ClientCanOnlySpectateLocalPlayer(client) (server 00575a70) =====
    // False when any playing team (1..8) may be spectated; otherwise true unless the local-player rule bit (11) is set.
    bool G_ClientCanOnlySpectateLocalPlayer(uint client)
    {
        for (int team = 0; team <= 8; ++team)
            if (((PlayingTeamsMask >> team) & 1) != 0 && !NoSpectateBit(client, team))
                return false;
        return !NoSpectateBit(client, NoSpectateLocalPlayerRule);
    }

    // ===== t6mp 00469660: G_ClientCanSpectateTeamOrLocalPlayer(client, cs) (server 005759c0) =====
    // A spectator cannot be followed; a team that may be spectated can; else, when the local-player rule is on (bit 11
    // clear) only a client on the same address as the spectator (split screen) can.
    bool G_ClientCanSpectateTeamOrLocalPlayer(uint client, uint cs)
    {
        int team = mem.I32(cs + GL.clientState_s.team);
        if (team == TEAM_SPECTATOR)
            return false;
        if (G_ClientCanSpectateTeam(client, team))
            return true;
        if (!G_ClientCanSpectateTeam(client, NoSpectateLocalPlayerRule))
            return false;
        return SV_ClientsShareAddress(mem.I32(cs + GL.clientState_s.clientIndex), mem.I32(client + (uint)GC.sess_cs + GL.clientState_s.clientIndex));
    }

    // ===== t6mp 0081f9f0: IsTheSameAddr(a, b) over svs.clients[n].netchan.remoteAddress =====
    // Two loopback addresses (netadr type 2) are the same (0081f9f5..0081f9ff). The managed client_t keeps no remote address, only
    // whether it is local; two local clients are taken as loopback, any other pair as different addresses (the IP compare is not
    // modelled).
    bool SV_ClientsShareAddress(int a, int b) => a == b || (svs_clients[a].isLocalAddress && svs_clients[b].isLocalAddress);

    // ---------------------------------------------------------------------------------------------------------------
    // following
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 0082ae50: UpdateTeamSortedClients() (server 0058cf50) =====
    // level.teamSortedClients = 0..maxclients-1 sorted by the CRT qsort with CompareClients.
    void UpdateTeamSortedClients()
    {
        byte[] sorted = new byte[level_maxclients * 4];
        for (int i = 0; i < level_maxclients; ++i)
            BitConverter.TryWriteBytes(sorted.AsSpan(i * 4), i);
        T6.Content.LuiCod.BgParse.qsort(sorted, 0, level_maxclients, 4, (a, b) => CompareClients(BitConverter.ToInt32(sorted, a), BitConverter.ToInt32(sorted, b)));
        for (int i = 0; i < level_maxclients; ++i)
            mem.I32(T6GameMemory.Level(GL.level_locals_t.teamSortedClients + i * 4)) = BitConverter.ToInt32(sorted, i * 4);
    }

    // ===== t6mp 005127f0: Cmd_FollowCycle_f(ent, dir) (server 0058cf90) =====
    // A spectator not forced onto a client steps through teamSortedClients from its current target (client 0 when it has none)
    // in direction dir until a client whose archived info is available and may be spectated is found: it follows it
    // (sessionState 2 again) and the "spectator_cycle" notify carries the followed entity. Returns whether it followed one.
    bool Cmd_FollowCycle_f(uint ent, int dir)
    {
        if (dir != 1 && dir != -1)
            throw Com_Error(1, $"\u0015Cmd_FollowCycle_f: bad dir {dir}");
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + GC.sess) != SESS_STATE_SPECTATOR || mem.I32(client + GC.sess_forceSpectatorClient) >= 0)
            return false;
        UpdateTeamSortedClients();
        int spectatorClientAddress = (int)CF(client, GL.gclient_t.spectatorClient);
        int target = mem.I32((uint)spectatorClientAddress);
        if (target < 0)
            target = 0;
        int start = target;
        do
        {
            int i = 0;
            int maxClients = level_maxclients;
            while (i < maxClients && mem.I32(T6GameMemory.Level(GL.level_locals_t.teamSortedClients + i * 4)) != target)
                ++i;
            i += dir;
            if (i < 0)
                i = maxClients - 1;
            if (i >= maxClients)
                i = 0;
            target = mem.I32(T6GameMemory.Level(GL.level_locals_t.teamSortedClients + i * 4));
            bool spectatorTeam = mem.I32(client + (uint)GC.sess_cs + GL.clientState_s.team) == TEAM_SPECTATOR;      // 005c3600
            if (SV_GetArchivedClientInfo(target, spectatorTeam, client + GC.sess_archiveTime, SpectatorScratchPs, SpectatorScratchCs, out _, out _)
                && G_ClientCanSpectateTeamOrLocalPlayer(client, SpectatorScratchCs))
            {
                mem.I32((uint)spectatorClientAddress) = target;
                mem.I32(client + GC.sess) = SESS_STATE_SPECTATOR;
                Scr_AddEntity(T6GameMemory.Ent(target));                                       // 006a4790
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["spectator_cycle"], 1);
                return true;
            }
        } while (target != start);
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // view origin
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 004b72f0: BG_GetPlayerViewOrigin(ps, origin, time) (server 00843cf0) =====
    // The eye: origin + viewHeightCurrent, plus the vertical and horizontal view bob (x87 sums stored as floats), plus the lean
    // (not in a vehicle), never below origin.z + 8. The bob uses the retail default bob dvars (the server keeps no live copy).
    Vector3 BG_GetPlayerViewOrigin(uint psAddress, int time)
    {
        var ps = new T6PlayerState();
        T6PlayerStateBridge.Load(mem, psAddress, ps);
        var d = new T6ViewDvars();
        var org = new Vector3(ps.Origin.X, ps.Origin.Y, ps.Origin.Z);
        org.Z = ps.ViewHeightCurrent + org.Z;
        float cycle = (float)T6View.BgGetBobCycle(ps);
        float speed;
        if ((ps.PmFlags & 8) != 0)
            speed = time - mem.I32(psAddress + GL.playerState_s.jumpTime) < 500 ? 0f : ps.Velocity.Z;
        else
            speed = MathF.Sqrt(ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y);      // 004b7350..004b7366
        org.Z = (float)(T6View.VerticalBobFactor(ps, cycle, speed, d) + (double)org.Z);
        float h = (float)T6View.HorizontalBobFactor(ps, cycle, speed, d);
        T6View.AngleVectors(new Vector3(mem.F32(psAddress + GL.playerState_s.viewangles), mem.F32(psAddress + GL.playerState_s.viewangles + 4),
            mem.F32(psAddress + GL.playerState_s.viewangles + 8)), out _, out Vector3 right, out _);
        org = new Vector3((float)((double)right.X * h + org.X), (float)((double)right.Y * h + org.Y), (float)((double)right.Z * h + org.Z));
        if ((ps.EFlags & EntityFlags.InVehicle) == 0)
            T6Angles.AddLeanToPosition(ref org, mem.F32(psAddress + GL.playerState_s.viewangles + 4), ps.Leanf);
        float floor = ps.Origin.Z + 8f;
        if (floor > org.Z)
            org.Z = floor;
        return org;
    }

    // ===== t6mp 005e2020: G_IsClientControlledMissile(ps) (server 005e1d80 area) =====
    // eFlags2 bit 0x10000000 with a view-locked entity in use of eType 4 (a missile) whose weapon is guided.
    bool G_IsClientControlledMissile(uint ps)
    {
        if ((mem.U32(ps + GL.playerState_s.eFlags2) & 0x10000000) == 0)
            return false;
        int entNum = mem.I16(ps + GL.playerState_s.viewlocked_entNum);
        if (entNum == 0x3ff)
            return false;
        uint e = T6GameMemory.Ent(entNum);
        if (mem.U8(e + GE.r_inuse) == 0 || mem.I16(e + GE.s_eType) != 4)
            return false;
        // 005e2063..005e207e: BG_GetWeaponDef(e.weapon) (005846f0), guidedMissileType == the hellfire (controlled) missile.
        return WeaponDefs.Def(mem.U32(e + GL.gentity_t.s + GL.entityState_s.weapon)).guidedMissileType == PlayerScriptBits.GuidedMissileControlled;
    }

    // ===== t6mp 00469d86..00469dc2 (and 004c7e01..004c7e3d): the view origin of a player on a turret =====
    // tag_player of the view-locked turret (G_DObjGetWorldTagPos 0062c2a0); a turret without it: the player's origin
    // raised by ps.viewHeightCurrent (004dd5e0).
    Vector3 G_GetPlayerTurretViewOrigin(uint ps)
    {
        uint turret = T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum));
        if (G_DObjGetWorldTagPos(turret, scr_const["tag_player"], out Vector3 tag))
            return tag;
        return new Vector3(mem.F32(ps + GL.playerState_s.origin), mem.F32(ps + GL.playerState_s.origin + 4),
            mem.F32(ps + GL.playerState_s.origin + 8) + mem.F32(ps + GL.playerState_s.viewHeightCurrent));
    }

    // ===== t6mp 00469d00: G_GetPlayerViewOrigin(ps, origin) (server 00579dc0) =====
    // With a time offset (deltaTime != 0) the plain bg origin; a view-linked player the parent's tag_player; a turret the
    // turret tag (or the eye when there is none); a vehicle rider the vehicle view (G_GetPlayerVehicleViewOrigin 0054c770);
    // a controlled missile the missile's origin; else the bg origin at level.time.
    internal Vector3 G_GetPlayerViewOrigin(uint ps)
    {
        if (mem.I32(ps + GL.playerState_s.deltaTime) == 0)
        {
            if ((mem.U32(ps + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0)
                throw Trap(0x00469d4e, "G_GetPlayerViewOrigin: a view-linked player's tag_player (G_DObjGetWorldTagPos 0062c2a0) needs server DObjs (G6)");
            if ((mem.U32(ps + GL.playerState_s.eFlags) & EntityFlags.TurretMask) != 0)
                return G_GetPlayerTurretViewOrigin(ps);                                         // 00469d86
            if ((mem.U32(ps + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0)
                return G_GetPlayerVehicleViewOrigin(ps);                                        // 00469dcc -> 0054c770
            if (G_IsClientControlledMissile(ps))
                return new Vector3(mem.F32(T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum)) + GE.r_currentOrigin),
                    mem.F32(T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum)) + GE.r_currentOrigin + 4),
                    mem.F32(T6GameMemory.Ent(mem.I16(ps + GL.playerState_s.viewlocked_entNum)) + GE.r_currentOrigin + 8));
        }
        return BG_GetPlayerViewOrigin(ps, level_time);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // StopFollowing
    // ---------------------------------------------------------------------------------------------------------------

    ServerPmoveWorld? gTraceWorld_;
    /// <summary>The server's G_TraceCapsule (pmoveHandlers[1].trace): the static world and the entities.</summary>
    ServerPmoveWorld GTraceWorld => gTraceWorld_ ??= new ServerPmoveWorld(this);

    // ===== t6mp 00420e60: StopFollowing(ent) (server 0058cab0) =====
    // The forced-follow and kill-cam state is reset and the spectator stops following. A spectator that was following
    // (otherFlags 2) is put in a free camera: 40 units behind its view origin along the view forward and 10 up the view up,
    // pulled in by a 0x810011 box trace (half-extent 8), looking 15 degrees further down; its follow flags, event queue and
    // shellshock are cleared and its playerState is detached from the followed client (clientNum = its own).
    void StopFollowing(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        uint flags = mem.U32(client + GL.playerState_s.otherFlags);
        mem.I32(client + GC.sess_forceSpectatorClient) = -1;                                  // 00420e8c..00420ea7
        mem.I32(client + GC.sess_killCamEntity) = -1;
        mem.I32(client + (uint)GC.sess + GL.clientSession_t.killCamTargetEntity) = number;
        mem.I32(CF(client, GL.gclient_t.spectatorClient)) = -1;
        if ((flags & OtherFlagFollowing) == 0)
            return;

        Vector3 origin = G_GetPlayerViewOrigin(client);
        float pitch = mem.F32(client + GL.playerState_s.viewangles), yaw = mem.F32(client + GL.playerState_s.viewangles + 4),
            roll = mem.F32(client + GL.playerState_s.viewangles + 8);
        T6View.AngleVectors(new Vector3(pitch, yaw, roll), out Vector3 forward, out _, out Vector3 up);
        var angles = new Vector3(pitch + StopFollowingPitchDown, yaw, roll);
        var end = new Vector3(up.X * StopFollowingUpDistance + (origin.X - forward.X * StopFollowingBackDistance),
            up.Y * StopFollowingUpDistance + (origin.Y - forward.Y * StopFollowingBackDistance),
            up.Z * StopFollowingUpDistance + (origin.Z - forward.Z * StopFollowingBackDistance));
        var mins = new Vector3(-StopFollowingTraceHalfBox);
        var maxs = new Vector3(StopFollowingTraceHalfBox);
        int passEntity = mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity);
        float fraction = GTraceWorld.HandlerTrace(origin, mins, maxs, end, passEntity, StopFollowingTraceMask).Fraction;
        float[] position =
        [
            (end.X - origin.X) * fraction + origin.X,
            (end.Y - origin.Y) * fraction + origin.Y,
            (end.Z - origin.Z) * fraction + origin.Z,
        ];

        mem.U32(client + GL.playerState_s.eFlags) &= 0xffffbcff;                              // 00421078..0042108d
        mem.U32(client + GL.playerState_s.pm_flags) &= 0xfffeffef;
        mem.U32(client + GL.playerState_s.otherFlags) &= ~OtherFlagFollowing;
        mem.U32(client + GL.playerState_s.weapFlags) &= 0xffffffbf;
        mem.I32(client + GL.playerState_s.clientNum) = number;
        mem.I32(client + GL.playerState_s.viewlocked) = 0;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = 0x3ff;
        mem.I32(client + GL.playerState_s.linkFlags) = 0;
        mem.F32(client + GL.playerState_s.fWeaponPosFrac) = 0f;
        G_SetOrigin(ent, position);                                                           // 004210cb 006c4420
        for (int i = 0; i < 3; ++i)
            mem.F32(client + GL.playerState_s.origin + (uint)i * 4) = position[i];
        SetClientViewAngle(ent, angles.X, angles.Y, angles.Z);                                // 004210f7 005633f0
        if (mem.U32(ent + (uint)GL.gentity_t.tagInfo) == 0)
            mem.F32(ent + GE.r_currentAngles) = 0f;
        mem.I32(client + GL.playerState_s.shellshockIndex) = 0;                               // 00421114..00421154
        mem.I32(client + GL.playerState_s.shellshockTime) = 0;
        mem.I32(client + GL.playerState_s.shellshockDuration) = 0;
        mem.I32(client + GL.playerState_s.predictableEventSequence) = 0;                      // sequence and sequenceOld, one dword
        mem.Bytes(client + GL.playerState_s.predictableEvents, 16).Clear();
        mem.I32(client + GL.playerState_s.unpredictableEventSequence) = 0;
        mem.Bytes(client + GL.playerState_s.unpredictableEvents, 16).Clear();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // the think and the end frame
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 00509a00: SpectatorThink(ent, cmd) (server 00569e20) =====
    // The button edges from the session command (oldbutton = button_bits, button_bits = sess.cmd.button_bits, sinceLastFrame |=
    // the newly pressed), a free spectator whose +attack-like bit (29) changed stops following, bits 18 / 30 pressed cycle the
    // followed client forward / back; a spectator not following flies: pm_type 5, speed 400 (0 when locked), a Pmove over
    // the command with the spectator tracemask, the entity follows the playerState's origin and is unlinked.
    void SpectatorThink(uint ent, T6UserCmd cmd)
    {
        uint client = mem.U32(ent + GE.client);
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        uint bb = CF(client, GL.gclient_t.button_bits), old = CF(client, GL.gclient_t.oldbutton_bits);
        uint since = CF(client, GL.gclient_t.button_bitsSinceLastFrame);
        mem.U32(old) = mem.U32(bb);
        mem.U32(old + 4) = mem.U32(bb + 4);
        uint b0 = mem.U32(client + (uint)GC.sess_cmd + GC.UserCmd.button_bits), b1 = mem.U32(client + (uint)GC.sess_cmd + GC.UserCmd.button_bits + 4);
        mem.U32(bb) = b0;
        mem.U32(bb + 4) = b1;
        mem.U32(since + 4) |= ~mem.U32(old + 4) & b1;
        mem.U32(since) |= ~mem.U32(old) & b0;
        uint oldBits = mem.U32(old);
        if (mem.I32(client + GC.sess_forceSpectatorClient) < 0 && !NoSpectateBit(client, NoSpectateLockedToFollow)
            && mem.I32(CF(client, GL.gclient_t.spectatorClient)) >= 0 && (((b0 >> 29) ^ (oldBits >> 29)) & 1) != 0)
            StopFollowing(ent);
        if (((b0 >> 18) & 1) != 0 && ((oldBits >> 18) & 1) == 0)
            Cmd_FollowCycle_f(ent, 1);
        else if (((b0 >> 30) & 1) != 0 && ((oldBits >> 30) & 1) == 0)
            Cmd_FollowCycle_f(ent, -1);
        if ((mem.U32(client + GL.playerState_s.otherFlags) & OtherFlagFollowing) != 0)
            return;

        mem.I32(client + GL.playerState_s.pm_type) = 5;
        mem.I32(client + GL.playerState_s.viewmodelIndex) = 0;
        mem.I32(client + GL.playerState_s.speed) = NoSpectateBit(client, NoSpectateLockedToFollow) ? 0 : 400;
        T6Pmove previous = g_pmove[clientNum];
        var pm = new T6Pmove { Gjk = previous.Gjk, Dvars = previous.Dvars, LocalClientNum = -1, Handler = EntityHandler.ServerPmove,
            HasGravityOverride = previous.HasGravityOverride, GravityOverride = previous.GravityOverride };
        g_pmove[clientNum] = pm;
        T6PlayerStateBridge.Load(mem, client, pm.Ps);
        pm.Cmd = cmd;
        pm.Tracemask = SpectatorTraceMask;
        ServerPmove.Pmove(clientNum, pm);
        T6PlayerStateBridge.Store(mem, client, pm.Ps);
        for (int i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = mem.F32(client + GL.playerState_s.origin + (uint)i * 4);
        SV_UnlinkEntity(ent);                                                                 // 00509b91 0062f350
    }

    // ===== t6mp 0044b2e0: SpectatorClientEndFrame(ent) (server 0056ab70) =====
    void SpectatorClientEndFrame(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        uint scratchPs = SpectatorScratchPs, scratchCs = SpectatorScratchCs;
        mem.U8(ent + GE.r_svFlags) = (byte)((mem.U8(ent + GE.r_svFlags) & 0xfd) | 1);
        mem.U8(ent + GE.takedamage) = 0;
        mem.U32(ent + GE.r_contents) = 0;
        mem.U32(client + GL.playerState_s.otherFlags) &= ~OtherFlagLivePlayer;
        mem.U16(ent + GE.s_eType) = 5;
        mem.F32(CF(client, GL.gclient_t.fGunPitch)) = 0f;
        mem.F32(CF(client, GL.gclient_t.fGunYaw)) = 0f;
        uint spectatorClient = CF(client, GL.gclient_t.spectatorClient);
        uint archiveTime = client + GC.sess_archiveTime;
        uint psOffsetTime = client + GC.sess_psOffsetTime;
        uint noSpectate = client + (uint)GC.AfterSess(GL.clientSession_t.noSpectate + GL.gclient_t.sess);
        int forced = mem.I32(client + GC.sess_forceSpectatorClient);

        bool Archived(int target, uint timeAddress) =>
            SV_GetArchivedClientInfo(target, mem.I32(client + (uint)GC.sess_cs + GL.clientState_s.team) == TEAM_SPECTATOR, timeAddress,
                scratchPs, scratchCs, out _, out _);

        bool copy = false;
        if (forced >= 0)
        {
            int target = forced;
            mem.I32(spectatorClient) = target;
            int earliest = SV_GetEarliestArchivedClientInfoTime();
            while (true)
            {
                if (mem.I32(archiveTime) < 0)
                    mem.I32(archiveTime) = 0;
                int local = mem.I32(archiveTime) - mem.I32(psOffsetTime);
                if (earliest - 1000 < local)
                {
                    mem.I32(archiveTime) = mem.I32(psOffsetTime) - 1000 + earliest;
                    local = mem.I32(archiveTime) - mem.I32(psOffsetTime);
                }
                int timeLocal = local;
                // SV_GetArchivedClientInfo takes the time by pointer: a local copy here, as the retail frame's.
                uint timeScratch = scratchCs + GL.clientState_s.Size;
                mem.I32(timeScratch) = timeLocal;
                bool ok = Archived(target, timeScratch);
                if (ok)
                {
                    int killCam = mem.I32(client + GC.sess_killCamEntity);
                    mem.I32(scratchPs + GL.playerState_s.killCamEntity) = killCam == -1 ? 0x3ff : killCam;
                    mem.I32(scratchPs + GL.playerState_s.killCamTargetEntity) = mem.I32(client + (uint)GC.sess + GL.clientSession_t.killCamTargetEntity);
                    if (!NoSpectateBit(client, mem.I32(scratchCs + GL.clientState_s.team)))
                    {
                        copy = true;
                        break;
                    }
                }
                int at = mem.I32(archiveTime);
                if (at < 1)
                {
                    mem.I32(client + GC.sess_forceSpectatorClient) = -1;
                    mem.I32(client + GC.sess_killCamEntity) = -1;
                    mem.I32(client + (uint)GC.sess + GL.clientSession_t.killCamTargetEntity) = mem.U8(ent + GE.s_clientNum);
                    mem.I32(spectatorClient) = -1;
                    break;
                }
                int killCamEntity = mem.I32(client + GC.sess_killCamEntity);
                if (killCamEntity >= 0)
                {
                    int killTarget = mem.I32(client + (uint)GC.sess + GL.clientSession_t.killCamTargetEntity);
                    int next = number;
                    if (killTarget >= 0 && killTarget < 0x12)
                        next = killTarget;
                    if (target != next)
                    {
                        target = next;
                        mem.I32(spectatorClient) = next;
                        continue;
                    }
                }
                mem.I32(archiveTime) = at - 0x32;
            }
        }

        if (!copy)
        {
            if (mem.I32(spectatorClient) < 0 && NoSpectateBit(client, NoSpectateLockedToFollow))
                Cmd_FollowCycle_f(ent, 1);
            int followed = mem.I32(spectatorClient);
            bool stop = false;
            uint timeScratch = scratchCs + GL.clientState_s.Size;
            if ((mem.U32(client + GL.playerState_s.otherFlags) & OtherFlagCanFollow) != 0)
            {
                if (followed < 0)
                    stop = true;
                else
                {
                    mem.I32(timeScratch) = mem.I32(psOffsetTime) + mem.I32(archiveTime);
                    if (!Archived(followed, timeScratch))
                    {
                        Cmd_FollowCycle_f(ent, 1);
                        followed = mem.I32(spectatorClient);
                    }
                }
            }
            if (!stop && followed >= 0)
            {
                mem.I32(timeScratch) = mem.I32(psOffsetTime) + mem.I32(archiveTime);
                copy = Archived(followed, timeScratch) && G_ClientCanSpectateTeamOrLocalPlayer(client, scratchCs);
            }
        }

        if (copy)
        {
            uint eFlagsMerged = ((mem.U32(scratchPs + GL.playerState_s.eFlags) ^ mem.U32(client + GL.playerState_s.eFlags)) & 0x100000)
                ^ mem.U32(scratchPs + GL.playerState_s.eFlags);
            mem.Bytes(scratchPs, PlayerStateSize).CopyTo(mem.Bytes(client, PlayerStateSize));        // 0044b5b1 (memcpy wrapper)
            int hudClient = number;
            if (mem.I32(client + GC.sess_cs + GL.clientState_s.team) == TEAM_SPECTATOR)
            {
                int copiedClient = mem.I32(scratchPs + GL.playerState_s.clientNum);
                hudClient = mem.I32(T6GameMemory.Client(copiedClient) + GC.sess_archiveTime) > 0 ? number : copiedClient;
            }
            HudElem_UpdateClient(client, hudClient, 2);                                           // 0044b5ee 005446c0
            if (mem.I32(archiveTime) != 0 && mem.I32(client + GC.sess_killCamEntity) >= 0)
                HudElem_ClearPlayerStateHud(client, HudClearArchival);                            // 0044b60b 00489ae0
            uint of = (mem.U32(client + GL.playerState_s.otherFlags) & ~OtherFlagLivePlayer) | OtherFlagFollowing;
            mem.U32(client + GL.playerState_s.eFlags) = eFlagsMerged;
            mem.U32(client + GL.playerState_s.otherFlags) = of;
            if (mem.I32(client + GC.sess_forceSpectatorClient) < 0 && !G_ClientCanOnlySpectateLocalPlayer(client))
            {
                of |= OtherFlagCanFollow;
                of = NoSpectateBit(client, NoSpectateLockedToFollow) ? of & ~OtherFlagLimitedFollow : of | OtherFlagLimitedFollow;
                mem.U32(client + GL.playerState_s.otherFlags) = of;
                return;
            }
            mem.U32(client + GL.playerState_s.otherFlags) &= 0xffffffe3;
            return;
        }

        StopFollowing(ent);                                                                   // 0044b683 00420e60
        mem.U32(client + GL.playerState_s.otherFlags) &= ~OtherFlagLimitedFollow;
        bool restricted = !NoSpectateBit(client, 1) || !NoSpectateBit(client, 2) || !NoSpectateBit(client, 0);
        if (restricted)
            mem.U32(client + GL.playerState_s.otherFlags) |= OtherFlagCanFollow;
        else
            mem.U32(client + GL.playerState_s.otherFlags) &= ~OtherFlagCanFollow;
    }
    // ===== t6mp 0056a950: ClientIntermissionThink(ent) (server 0056a160) =====
    // Only the button edges: oldbutton = button_bits, button_bits = sess.cmd.button_bits, sinceLastFrame |= the newly pressed.
    void ClientIntermissionThink(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint bb = CF(client, GL.gclient_t.button_bits), old = CF(client, GL.gclient_t.oldbutton_bits);
        uint since = CF(client, GL.gclient_t.button_bitsSinceLastFrame);
        mem.U32(old) = mem.U32(bb);
        mem.U32(old + 4) = mem.U32(bb + 4);
        mem.U32(bb) = mem.U32(client + (uint)GC.sess_cmd + GC.UserCmd.button_bits);
        mem.U32(bb + 4) = mem.U32(client + (uint)GC.sess_cmd + GC.UserCmd.button_bits + 4);
        mem.U32(since) |= ~mem.U32(old) & mem.U32(bb);
        mem.U32(since + 4) |= ~mem.U32(old + 4) & mem.U32(bb + 4);
    }

    /// <summary>The eFlags an intermission client keeps (t6mp 0041b00e: and 0xffdfffbf) and its pm_type 6 (PM_INTERMISSION).</summary>
    const uint IntermissionEFlagsClear = 0xffdfffbf;
    const int PmTypeIntermission = 6;

    // ===== t6mp 0041afe0: IntermissionClientEndFrame(ent) (server 005758e0) =====
    // The entity is flagged and non-solid like a spectator (svFlags |= 1, no damage, no contents), the follow / live-player flags (otherFlags
    // 0x1c) go, eFlags loses 0x00200040, pm_type is intermission, no viewmodel, eType 5.
    void IntermissionClientEndFrame(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        mem.U8(ent + GE.r_svFlags) = (byte)((mem.U8(ent + GE.r_svFlags) & 0xfd) | 1);
        mem.U8(ent + GE.takedamage) = 0;
        mem.U32(ent + GE.r_contents) = 0;
        mem.U32(client + GL.playerState_s.otherFlags) &= 0xffffffe3;
        mem.U32(client + GL.playerState_s.eFlags) &= IntermissionEFlagsClear;
        mem.I32(client + GL.playerState_s.pm_type) = PmTypeIntermission;
        mem.I32(client + GL.playerState_s.viewmodelIndex) = 0;
        mem.U16(ent + GE.s_eType) = 5;
    }
}
