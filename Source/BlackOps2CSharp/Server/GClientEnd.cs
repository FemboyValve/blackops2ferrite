using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_active: ClientEvents (the server half of the playerState's predictable events) and g_active_mp: ClientEndFrame.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp (server 0056a430): ClientEvents(ent, oldEventSequence) =====
    // Every predictable event the pmove added since oldEventSequence (at most the last four): 0xa9..0xc8 are fall damage
    // (G_Damage: combat is G5), 9 / 0x16 / 0x17 / 0x32 / 0x33 / 0x34 / 0x6c notify the script, the weapon, grenade,
    // melee, deploy, turret and offhand events belong to weapons (G5). The footstep AI events need a sentient.
    void ClientEvents(uint ent, int oldEventSequence)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        short sequence = mem.I16(client + GL.playerState_s.predictableEventSequence);
        int lo = oldEventSequence;
        if (lo < sequence - 4)
            lo = sequence - 4;
        if (lo > 0xfb && sequence < 4)
            lo -= 0x100;
        for (; lo < sequence; ++lo)
        {
            int ev = mem.I32(client + GL.playerState_s.predictableEvents + (uint)((lo & 3) * 4));
            uint parm = mem.U32(client + GL.playerState_s.predictableEventParms + (uint)((lo & 3) * 4));
            if ((uint)(ev - PlayerEvent.FallDamageFirst) < PlayerEvent.FallDamageCount)
            {
                if (mem.I16(ent + GL.entityState_s.eType) != 1)
                    return;
                // g_active.cpp: parm is percent of ps.stats[2], capped to a lethal 1.1 for >=100.
                float scale = (int)parm < 100 ? (int)parm * 0.01f : 1.1f;
                if (((SessionModeStateForPmove & 0x10) == 0 || (mem.U32(client + GL.playerState_s.pm_flags) & 0x400000) == 0) && scale != 0f)
                    G_Damage(ent, 0, 0, null, null, (int)(mem.I32(client + GL.playerState_s.stats + 8) * scale),
                        0, 0xc, 0xff, 0, 0, 0, 0, 0);
                continue;
            }
            switch (ev)
            {
                case 1: case 0x29: case 0x2c: case 0xdc:
                    break;
                case PlayerEvent.ForceCrouch:
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["force_crouch"], 0);
                    break;
                case PlayerEvent.ReloadStart:
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["reload_start"], 0);
                    break;
                case PlayerEvent.Reload:
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["reload"], 0);
                    break;
                case PlayerEvent.RaiseRiotshield:
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["raise_riotshield"], 0);
                    break;
                case PlayerEvent.DeployRiotshield:
                    GscVm.Scr_AddInt(inst, 1);
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["deploy_riotshield"], 1);
                    break;
                case PlayerEvent.Detonate:
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["detonate"], 0);
                    break;
                case 0x20: case 0x21: case 0x38: case 0x3a: case 0x3b: case 0x22: case 0x23:   // G5b: the fire events (parm = shot count)
                    FireEventDiagnostic?.Invoke(number, ev, (int)parm);
                    FireWeapon(ent, mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)), (int)parm);
                    break;
                case 0x1d:                                                                      // NotifyWeaponSwitchStarted (t6mp 0081cd50)
                    AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, parm));
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["weapon_switch_started"], 1);
                    break;
                case 0x1e: case 0x2f:                                                           // the grenade pullback (t6mp 006b35e0)
                    AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, parm));
                    GscVm.Scr_NotifyNum(inst, number, 0, scr_const["grenade_pullback"], 1);
                    break;
                case 0x2b:                                                                      // t6mp 00561740: a turret the player let go of
                    if (mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStand)) == 0 &&
                        mem.U32(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)) + (uint)GL.gentity_t.pTurretInfo) != 0)
                        G_ClientStopUsingTurret(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)));   // 00561770 006d0980 (GTurretPlayer.cs)
                    break;
                case 0x31:                                                                      // a live grenade pickup (t6mp 006b362d)
                    if (mem.I32(client + GL.playerState_s.cursorHintEntIndex) != 0 &&
                        T6BgWeaponsPs.GetFirstAvailableOffhand(WeaponDefs, LoadPlayerState(ent), 1, (SessionModeStateForPmove & 0x10) != 0) == parm)
                        AttemptLiveGrenadePickup(ent);
                    break;
                case 0x34:                                                                      // t6mp 006b369a
                    if (WeaponDefs.Def(mem.U32(client + GL.playerState_s.weapon)).weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
                    {
                        GscVm.Scr_AddInt(inst, 0);
                        GscVm.Scr_NotifyNum(inst, number, 0, scr_const["deploy_riotshield"], 1);
                    }
                    break;
                case 0x28:
                    FireWeaponMelee(ent, mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)));
                    break;
                case 0x2a:
                    DeployWeapon(ent);
                    break;
                case 0x30:
                    G_UseOffHand(ent);                                                          // 006b3... 00416640 (GProjectile.cs)
                    break;
                case 0x6a:
                    CookedGrenadeDropEvent(ent);                                                // 006b36ed (GProjectile.cs)
                    break;
                case 0x6b:
                    CookedGrenadeExplosionEvent(ent, parm);
                    break;
                default:
                    // Footstep events (0x80..0x82, 0x88..0xa8): the AI hears them through the player's sentient,
                    // which is not allocated (Sentient_Alloc is omitted), so there is nothing to broadcast.
                    break;
            }
        }
    }

    // ===== t6mp (server 00575ec0): ClientEndFrame(ent) =====
    // Per player, at the end of every server frame: gravity (bg_gravity), move-speed scale, pm_flags 0x800 and
    // otherFlags 0x400 from client.flags; a not-connected client only clears its button edges; a player whose
    // ps.clientNum is not the entity number is respawned (ClientSpawn at its origin / yaw); the playing player's svFlags,
    // takedamage, contents, pm_type from the session / lastStand / revive state, the satellite / spyplane flags, the
    // entity state from the playerState and the lastPlayerPS copy.
    public void ClientEndFrame(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        mem.U8(ent + GE.handler) = EntityHandler.Player;
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        mem.I32(client + GL.playerState_s.deltaTime) = 0;
        // 00575f11..00575f60: a zombies session with a per-client gravity override uses it (g_pmove[n].gravityOverride); otherwise
        // ps.gravity = (int)bg_gravity (T6PmoveDriver.ApplyEndFrameGravity's value).
        mem.I32(client + GL.playerState_s.gravity) = ClientGravity(clientNum, DvarFloat("bg_gravity"));
        uint flags = mem.U32(CF(client, GL.gclient_t.flags));
        mem.F32(client + GL.playerState_s.moveSpeedScaleMultiplier) = mem.F32(client + GC.sess_moveSpeedScaleMultiplier);
        if ((flags & 4) == 0)
            mem.U32(client + GL.playerState_s.pm_flags) &= ~T6PmFlags.WeaponFrozen2;
        else
            mem.U32(client + GL.playerState_s.pm_flags) |= T6PmFlags.WeaponFrozen2;
        if ((flags & 0x10) == 0)
            mem.U32(client + GL.playerState_s.otherFlags) &= 0xfffffbff;
        else
            mem.U32(client + GL.playerState_s.otherFlags) |= 0x400;
        UpdatePlayerModel(ent);
        uint sinceLastFrame = CF(client, GL.gclient_t.button_bitsSinceLastFrame);
        if (mem.I32(client + GC.sess_connected) != CON_CONNECTED)
        {
            mem.U32(sinceLastFrame) = 0;
            mem.U32(sinceLastFrame + 4) = 0;
            return;
        }
        int sessionState = mem.I32(client + GC.sess);
        if (sessionState == 3)
        {
            IntermissionClientEndFrame(ent);                                                    // 00490846 0041afe0 (GSpectator.cs)
            mem.U32(sinceLastFrame) = 0;
            mem.U32(sinceLastFrame + 4) = 0;
            return;
        }
        if (sessionState == SESS_STATE_SPECTATOR)
        {
            SpectatorClientEndFrame(ent);                                                       // 00490873 0044b2e0 (GSpectator.cs)
            mem.U32(sinceLastFrame) = 0;
            mem.U32(sinceLastFrame + 4) = 0;
            return;
        }
        if (clientNum != mem.I32(ent + GE.s_number))
        {
            Span<float> origin = stackalloc float[3];
            for (int i = 0; i < 3; ++i)
                origin[i] = mem.F32(client + GL.playerState_s.origin + (uint)i * 4);
            ClientSpawn(ent, origin, [0f, mem.F32(client + GL.playerState_s.viewangles + 4), 0f]);
            mem.U32(sinceLastFrame) = 0;
            mem.U32(sinceLastFrame + 4) = 0;
            return;
        }
        byte svFlags = mem.U8(ent + GE.r_svFlags);
        mem.I32(ent + GE.takedamage) = 1;
        mem.U8(ent + GE.r_svFlags) = (byte)((svFlags & 0xfe) | 2);
        mem.I32(client + GL.playerState_s.viewmodelIndex) = mem.I32(client + GC.sess + GL.clientSession_t.viewmodelIndex - 0x10);
        mem.U32(client + GL.playerState_s.otherFlags) = (mem.U32(client + GL.playerState_s.otherFlags) & 0xffffffe7u) | 4;
        mem.U32(ent + GE.r_contents) = sessionState != SESS_STATE_DEAD ? PlayerCollision.BodyContents : 0u;
        mem.I32(CF(client, GL.gclient_t.dropWeaponTime)) = 0;
        if (mem.I32(CF(client, GL.gclient_t.compassPingTime)) <= level_time)
            mem.U32(client + GL.playerState_s.eFlags) &= ~EntityFlags.CompassPing;
        bool tagged = mem.U32(ent + GL.gentity_t.tagInfo) != 0;
        bool linkedFixed = (mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0;
        if (sessionState == SESS_STATE_DEAD)
        {
            if (!linkedFixed)
                mem.I32(client + GL.playerState_s.pm_type) = (tagged ? 1 : 0) + 10;
            mem.U8(ent + GE.r_svFlags) &= 0xfd;
            if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.InVehicle) == 0 || mem.I32(client + GL.playerState_s.vehicleType) != 6)
                mem.U8(ent + GE.r_svFlags) |= 1;
            mem.I32(ent + GE.takedamage) = 0;
        }
        else if (mem.I32(CF(client, GL.gclient_t.revive)) == 0)
        {
            if (mem.I32(CF(client, GL.gclient_t.lastStand)) == 0)
            {
                if (mem.I32(client + GL.playerState_s.pm_type) != 9)
                    mem.I32(client + GL.playerState_s.pm_type) = (!tagged || linkedFixed) ? 0 : 1;
            }
            else
                mem.I32(client + GL.playerState_s.pm_type) = 7;
        }
        else
            mem.I32(client + GL.playerState_s.pm_type) = 8;
        mem.F32(CF(client, GL.gclient_t.currentAimSpreadScale)) = mem.F32(client + GL.playerState_s.aimSpreadScale) * (1f / 255f);
        if (!tagged)
            mem.U8(CF(client, GL.gclient_t.prevLinkAnglesSet)) = 0;
        else
        {
            // t6zm 00585dec..00585e32: a living linked player moves with the link (pm_type 1, a dead one 11) unless it is
            // a weapon-view delta link; the fixed-link pose, then ps.origin from the entity.
            if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) == 0)
                mem.I32(client + GL.playerState_s.pm_type) = mem.I32(client + GL.playerState_s.stats) > 0 ? 1 : 11;
            G_SetFixedLinkPlayer(ent);                                                          // 00585e09 00428b10 (GPlayerFixedLink.cs)
            for (int i = 0; i < 3; ++i)
                mem.F32(client + GL.playerState_s.origin + (uint)i * 4) = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
        }
        Player_UpdateCursorHints(ent);                                                          // t6zm 00585e68 005f9020 (GPlayerUse.cs)
        PortOmitted(0x00000000, "blend.changed / Player_UpdateLookAtEntity",
            "the look-at entity is not ported (G5)");
        P_DamageFeedback(ent);
        mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) =
            level_time - mem.I32(CF(client, GL.gclient_t.lastCmdTime)) < 0x3e9
                ? mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) & ~EntityFlags.NoRecentCommands
                : mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) | EntityFlags.NoRecentCommands;
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        mem.I32(client + GL.playerState_s.stats) = mem.I32(ent + GE.health);
        mem.I32(client + GL.playerState_s.satelliteTypeEnabled) = mem.I32(T6GameMemory.Level(GL.level_locals_t.teamHasSatellite + team * 4));
        if (mem.I32(CF(client, GL.gclient_t.hasSatellite)) != 0)
            mem.I32(client + GL.playerState_s.satelliteTypeEnabled) = mem.I32(CF(client, GL.gclient_t.hasSatellite));
        mem.I32(client + GL.playerState_s.spyplaneTypeEnabled) = mem.I32(T6GameMemory.Level(GL.level_locals_t.teamHasSpyplane + team * 4));
        if (mem.I32(CF(client, GL.gclient_t.hasSpyplane)) != 0)
            mem.I32(client + GL.playerState_s.spyplaneTypeEnabled) = mem.I32(CF(client, GL.gclient_t.hasSpyplane));
        mem.I32(client + GL.playerState_s.loopSoundId) = mem.I32(ent + GL.entityState_s.loopSoundId);
        mem.I32(client + GL.playerState_s.loopSoundFade) = mem.I16(ent + GL.entityState_s.loopSoundFade);
        G_PlayerStateToEntityStateExtrapolate(client, ent, mem.I32(client + GL.playerState_s.commandTime));
        G_AdjustPlayerEntityForMover(ent, client);                                              // t6mp 00490b43..00490c69 (GMoverAdjust.cs)
        // g_active_mp.cpp (server 005764a0): a player remotely controlling a vehicle turret outside gunner seats (1..4)
        // updates its view-angle clamp about the locked vehicle's currentAngles when turretClampPlayerView is set.
        if ((mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) & EntityFlags.InVehicle) != 0
            && (mem.U32(client + GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) != 0)
        {
            uint locked = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
            uint vehDef = VehDef(mem.U8(locked + VehUn2 + 2));
            int vehPos = mem.I32(client + GL.playerState_s.vehiclePos);
            if (Database.Memory.I32(vehDef + T6.Content.Loader.L.VehicleDef.turretClampPlayerView) != 0
                && (vehPos < 1 || vehPos > 4))
            {
                Span<float> vehAngles = [
                    mem.F32(locked + GE.r_currentAngles),
                    mem.F32(locked + GE.r_currentAngles + 4),
                    mem.F32(locked + GE.r_currentAngles + 8)
                ];
                G_UpdateViewAngleClamp(client, vehAngles);                                      // server 00632af0 (GPlayerFixedLink.cs)
            }
        }
        if ((mem.U32(client + GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) != 0 || linkedFixed)
            for (int i = 0; i < 3; ++i)
                mem.F32(ent + GE.s_apos + GL.trajectory_t.trBase + (uint)i * 4) = mem.F32(ent + GE.r_currentAngles + (uint)i * 4);
        PortOmitted(0x00000000, "StuckInClient / G_GetNonPVSPlayerInfo", "player-in-player push-out and the compass player info are not ported");
        if (mem.I16(ent + GL.entityState_s.eType) == 1)
        {
            mem.U8(ent + GE.handler) = (byte)((mem.I32(ent + GE.health) < 1 ? 2 : 0) + EntityHandler.PlayerAnimating);
            UpdatePlayerModel(ent);
            // 00490e90..00490eb6: a player in the world on a turret (ps.eFlags 0x300) drives it (turret_think_client 00625350).
            if ((mem.U32(client + GL.playerState_s.otherFlags) & 4) != 0 && (mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0)
                turret_think_client(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)));   // GTurretPlayer.cs
            mem.U32(sinceLastFrame) = 0;
            mem.U32(sinceLastFrame + 4) = 0;
            mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size).Clear();
            mem.Bytes(client, GL.playerState_s.Size).CopyTo(mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size));
            return;
        }
        mem.U32(sinceLastFrame) = 0;
        mem.U32(sinceLastFrame + 4) = 0;
    }
}
