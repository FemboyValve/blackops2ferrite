using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;

namespace T6.Content.LuiCod;

internal readonly record struct LuiCodEntityEvent(int Slot, int Generation, short Type,
    int Victim, int Attacker, uint EventParm, byte WeaponModel, uint ReviveClient);

internal sealed partial class LuiCodCgameHudState
{
    readonly Dictionary<int, int> obituaryGenerations_ = new();
    readonly Dictionary<int, int> eventClientTeams_ = new();
    LuiCodSnapshotMessage? appliedClientSnapshot_;
    int? lastEventSnapFlags_;

    // ===== 0049c9f0: CG_ProcessSnapshots (cg_snapshot_mp.cpp:21..126) =====
    // The cgame consumes the client's snapshot ring (pendingEntitySnapshots_: CL_ParseSnapshot appends, CG_ReadNextSnapshot
    // takes the oldest) at the frame's cg.time, which CG_DrawActiveFrame set from cl.serverTime before this runs:
    //   * no snap yet: the first active snapshot is CG_SetInitialSnapshot + CG_SetNextSnap + CG_TransitionSnapshot (inactive
    //     ones are discarded);
    //   * frameInterpolation of the pair the previous frame left (0 for a held pair);
    //   * loop: once nextSnap == snap (a transition happened), read the next snapshot: none is the hold (exit); a restart
    //     snapshot (snapFlags bit 4 toggled) re-initialises; one older than nextSnap drops; else CG_SetNextSnap
    //     (g_processEvents = 1). Exit while snap.serverTime - 1000 < cg.time < nextSnap.serverTime, else
    //     CG_TransitionSnapshot;
    //   * on exit, a cg.time behind snap.serverTime is clamped up to it (time / oldTime / physicsTime / bgs.time).
    // Returns g_processEvents: whether a CG_SetNextSnap ran in this frame (its commands, client states, player transition
    // and entity events ran in it). PORT-OMITTED: CG_UpdateViewWeaponAnim on cg.newPlayerViewmodel, CG_BuildItemList,
    // the cubemap-shot read, Demo_GetJumpTimeFlag (no demo client), CG_AddLagometerSnapshotInfo, the restart arm's FX
    // system restart (the client FX owner restarts on RestartSnapshotSystems).
    bool CG_ProcessSnapshots(LuiCodCgame cg, bool publishHud = false)
    {
        bool processEvents = false;                                                         // g_processEvents = 0
        while (lastEventSnapFlags_ is null)                                                 // while (cg.snap == NULL)
        {
            if (!CG_ReadNextSnapshot(out var first)) return false;
            if ((first.snapFlags & 2) != 0) continue;                                       // an inactive snapshot is dropped
            SetSnapshot(cg, first, initial: true, restart: false, publishHud);              // :49..50
            CG_TransitionSnapshot(cg);                                                      // :51
            processEvents = true;
            // CG_ProcessSnapshots: AimAssist_Setup(lcn, &cg.predictedPlayerState) follows (the listen client's
            // InitialSnapshot consumer runs it on the snapshot's player state).
        }
        cg.CG_SetFrameInterpolation();                                                      // :60..71
        while (true)
        {
            if (ReferenceEquals(cg.nextSnap, cg.snap))                                      // :74
            {
                if (!CG_ReadNextSnapshot(out var message))
                {
                    ClampHeldTime(cg);                                                      // :82..92
                    return processEvents;
                }
                if (!engine_.demoPlaying)
                {
                    if (((message.snapFlags ^ cg.nextSnap!.snapFlags) & 4) != 0)            // :95
                    {
                        priorEntityLerpFlags_.Clear();
                        SetSnapshot(cg, message, initial: false, restart: true, publishHud); // :101..102
                        CG_TransitionSnapshot(cg);                                          // :103
                        processEvents = true;
                        continue;
                    }
                    if (message.serverTime - cg.nextSnap.serverTime < 0)                    // :109
                        throw new HksTrapException(0x0049c9f0, "CG_ProcessSnapshots: Server time went backwards");
                }
                SetSnapshot(cg, message, initial: false, restart: false, publishHud);       // :113 CG_SetNextSnap
                processEvents = true;                                                       // :118 g_processEvents = 1
            }
            if (-1001 < cg.time - cg.snap!.serverTime && cg.time - cg.nextSnap!.serverTime < 0) // :121..123
            {
                ClampHeldTime(cg);
                return processEvents;
            }
            CG_TransitionSnapshot(cg);                                                      // :124
        }
    }

    // CG_ProcessSnapshots' exit (LAB_0049cc31, :87..92): cg.time never presents a time before cg.snap.
    void ClampHeldTime(LuiCodCgame cg)
    {
        int snapTime = cg.snap!.serverTime;
        if (cg.time - snapTime >= 0) return;
        cg.time = snapTime;
        cg.oldTime = snapTime;
        // physicsTime = snap->physicsTime and bgs.time = cg.time: the client hosts own those clocks (PhysicsTimeClamped).
        TimeClamped?.Invoke(cg);
    }

    // ===== 0049c940: CG_ReadNextSnapshot (source_part23.cpp:2752) =====
    // The next snapshot of the ring after cgs.processedSnapshotNum. CL_GetSnapshot refuses one the ring has overwritten
    // (cl->snapshot.messageNum - n >= packetBackupCount): those are skipped (the lagometer's -1 sample). The receipt keeps at
    // most PacketBackupCount entries, so every entry here is still readable.
    bool CG_ReadNextSnapshot(out LuiCodSnapshotMessage message) => pendingEntitySnapshots_.TryDequeue(out message!);

    /// <summary>cl.packetBackupCount (cl_client_memory.cpp:314: 16 without flag 1, else 8). Inference: the listen /
    /// remote MP client allocates without flag 1 (the flag selects the reduced split-screen budget).</summary>
    internal const int PacketBackupCount = 16;

    // ===== 0049a210: CG_TransitionSnapshot (cg_snapshot_mp.cpp:1645..1767) =====
    // The clientinfo of each client in the old snap that the next snapshot did not list (nextValid 0) is freed (memset,
    // keeping its XAnim tree; CG_SafeDObjFree); the others' nextValid is cleared. The fake entities marked for deletion are
    // freed (the client script world's TransitionClientEntities) and every entity's prevState takes its nextState.lerp
    // (SnapshotTransitioned: the presentation owners). snap = nextSnap.
    void CG_TransitionSnapshot(LuiCodCgame cg)
    {
        SnapshotTransitioning?.Invoke(cg);
        foreach (var client in cg.snap!.clients)
        {
            if ((uint)client.clientIndex >= (uint)cg.clientinfo.Length) continue;
            var info = cg.clientinfo[client.clientIndex];
            if (!info.nextValid)
            {
                info.infoValid = false;                                                     // memset(clientinfo, 0, 0x808)
                info.name = []; info.clanAbbrev = [];
                info.team = info.oldteam = info.ffaTeam = 0;
                info.perks[0] = info.perks[1] = 0;
                info.attachedVehEntNum = 0; info.needsRevive = false; info.beingRevived = false; info.turnedHumanTime = 0;
                eventClientTeams_.Remove(client.clientIndex);
                ClientInfoFreed?.Invoke(client.clientIndex);                                // CG_SafeDObjFree
            }
            else info.nextValid = false;
        }
        cg.snap = cg.nextSnap;
        SnapshotTransitioned?.Invoke(cg);
    }

    /// <summary>CG_TransitionSnapshot, before snap moves: the owners of the fake entities' deferred frees.</summary>
    internal Action<LuiCodCgame>? SnapshotTransitioning { get; set; }
    /// <summary>CG_TransitionSnapshot, after snap = nextSnap: prevState = nextState.lerp for every entity owner.</summary>
    internal Action<LuiCodCgame>? SnapshotTransitioned { get; set; }
    /// <summary>CG_TransitionSnapshot's CG_SafeDObjFree of a client that left.</summary>
    internal Action<int>? ClientInfoFreed { get; set; }
    /// <summary>CG_ProcessSnapshots' exit clamp moved cg.time up to snap.serverTime (physicsTime and bgs.time follow).</summary>
    internal Action<LuiCodCgame>? TimeClamped { get; set; }

    // CG_SetInitialSnapshot (004996a0) + CG_SetNextSnap (0049a8d0) for an initial / restart snapshot, or CG_SetNextSnap
    // alone. For the initial and restart forms the transition that follows (snap = nextSnap = the snapshot) is part of this
    // call; the caller raises the transition hooks.
    void SetSnapshot(LuiCodCgame cg, LuiCodSnapshotMessage message, bool initial, bool restart, bool publishHud)
    {
        {
            bool restartSnapshot = restart;
            SnapshotAdmitting?.Invoke(message);
            if (restartSnapshot)
            {
                var owned = new LuiCodPlayerState(); owned.CopyFrom(message.ps);
                if (owned.image is { } image) owned.image = image.ToArray();
                TransitionConsumer?.Invoke(new(LuiCodSnapshotTransition.ActionKind.RestartSnapshotSystems,
                    owned.clientNum, 0, 0, owned));
            }
            // CG_ReadNextSnapshot reads into the active snapshot buffer cg.snap does not use.
            var next = ReferenceEquals(cg.snap, cg.activeSnapshots[0]) ? cg.activeSnapshots[1] : cg.activeSnapshots[0];
            next.snapFlags = message.snapFlags; next.serverTime = message.serverTime;
            next.ps.CopyFrom(message.ps); next.matchState.CopyFrom(message.matchState);
            next.CopyClientsFrom(message.clients);
            if (initial || restartSnapshot)
            {
                // CG_SetInitialSnapshot (004996a0): snap = nextSnap = the snapshot, cg.time = bgs.time = oldTime = its
                // serverTime; the clientinfo reset of the new snapshot's entities follows in CG_SetNextSnap.
                cg.snap = next;
                cg.time = message.serverTime;
                cg.oldTime = message.serverTime;
            }
            cg.nextSnap = next;
            if (initial) cg.clientNum = message.ps.clientNum;
            if (initial || restartSnapshot)
            {
                // CG_SetInitialSnapshot installs snap/time before listener,
                // Respawn and view initialization consumers read those owners.
                var owned = new LuiCodPlayerState(); owned.CopyFrom(next.ps);
                if (owned.image is { } image) owned.image = image.ToArray();
                TransitionConsumer?.Invoke(new(LuiCodSnapshotTransition.ActionKind.InitialSnapshot,
                    owned.clientNum, 0, 0, owned));
            }
            // CG_SetNextSnap (0049a8d0): nextSnap = the snapshot, then frameInterpolation of the new pair (:333..347).
            cg.CG_SetFrameInterpolation();
            // CG_SetNextSnap installs nextSnap and matchState before executing
            // its reliable commands; clientinfo and teleport decisions follow.
            BeforeSnapshotCommands?.Invoke(message);
            CG_ExecuteNewServerCommands(LocalClientNum, message.serverCommandSequence);
            if (restartSnapshot)
            {
                obituaryGenerations_.Clear();
                eventClientTeams_.Clear();
            }
            lastEventSnapFlags_ = message.snapFlags;
            CG_SetNextSnapClients(cg, message, copyScores: false);
            // Initial UI hydration may already have copied the newest snapshot.
            // Event oldteam must follow the ordered admitted snapshot history,
            // rather than that future UI copy.
            foreach (var client in message.clients)
            {
                cg.clientinfo[client.clientIndex].oldteam = eventClientTeams_.TryGetValue(client.clientIndex, out int team)
                    ? team : client.team;
                eventClientTeams_[client.clientIndex] = client.team;
            }
            bool wasDemoJump = cg.demoJumpPending;
            // CG_ProcessSnapshots calls SetNextSnap(the installed snapshot)
            // immediately after SetInitialSnapshot returns. Its absent-entity
            // decision is real source behavior, including on initialization.
            ApplyPlayerTransition(cg, message);
            ApplyKillcamTransition(cg);
            CG_CopySnapshotScores(cg, message);
            SnapshotAdmitted?.Invoke(message);
            for (int i = 0; i < cg.predictedObjectives.Length; ++i)
                cg.predictedObjectives[i].CopyFrom(message.ps.objective[i]);
            // CG_SetNextSnap resets an entity when it was absent from the prior
            // snapshot, even if its useCount did not change on reappearance.
            var present = message.entityEvents.Select(e => e.Slot).ToHashSet();
            foreach (int slot in obituaryGenerations_.Keys.Where(slot => !present.Contains(slot)).ToArray())
                obituaryGenerations_.Remove(slot);
            foreach (var e in message.entityEvents)
            {
                if (obituaryGenerations_.TryGetValue(e.Slot, out int generation) && generation == e.Generation) continue;
                // CG_CheckEvents marks previousEventSequence before dispatch: even
                // suppressed killcam/spectator events cannot reappear later.
                obituaryGenerations_[e.Slot] = e.Generation;
                DispatchObituary(cg, message, e);
            }
            if (publishHud) LuiCod.CG_UpdateHUD(LocalClientNum, wasDemoJump);
        }
    }

    internal void DispatchObituary(LuiCodCgame cg, LuiCodSnapshotMessage message, LuiCodEntityEvent e)
    {
        // CG_Obituary copies the existing client entity pose before its
        // spectator gate. The pose is published by the actual render owner,
        // never inferred from a server trajectory base.
        if (e.Type == 0x8b && cg.inKillCam == 0 && (uint)e.Victim < cg.clientEntities.Length &&
            cg.clientEntities[e.Victim].poseOriginValid)
        {
            var origin = cg.clientEntities[e.Victim].poseOrigin;
            cg.compassObituaryPositions[e.Victim] = new(origin.X, origin.Y);
            cg.compassObituaryTimes[e.Victim] = cg.time;
        }
        if ((message.ps.otherFlags & 0x40) != 0) return;
        if (e.Type == 0x8c)
        {
            int victim = e.ReviveClient == uint.MaxValue ? cg.clientNum : (int)e.ReviveClient;
            if ((uint)victim >= cg.clientinfo.Length || !cg.clientinfo[victim].infoValid) return;
            if (cg.inKillCam == 0)
            {
                var icon = ResolveObituaryIcon(new(e.Slot, e.Generation, 0x8b, victim, 1022, 0, 0, 0), true);
                byte[] suffix = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("CGAME_NEEDS_REVIVE"u8)).Bytes.ToArray();
                byte[] text = [.. EncodeMessageIcon(icon.Name, icon.Width, icon.Height, false),
                    .. ObituaryName(cg.clientinfo[victim]), (byte)' ', .. suffix, (byte)'\n'];
                PrintObituary(text, message.serverTime);
            }
            return;
        }
        int maxClients = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8));
        if ((uint)e.Victim >= maxClients || (uint)e.Victim >= cg.clientinfo.Length)
            throw new HksTrapException(0x0043ba60, "CG_Obituary: target out of range");
        if (!cg.clientinfo[e.Victim].infoValid || !cg.clientinfo[message.ps.clientNum].infoValid) return;
        bool hasAttacker = (uint)e.Attacker < maxClients && (uint)e.Attacker < cg.clientinfo.Length;
        if (hasAttacker && !cg.clientinfo[e.Attacker].infoValid) return;
        if (hasAttacker && e.Attacker != e.Victim)
        {
            if (e.Attacker == message.ps.clientNum)
            {
                cg.recentVictimClientNums[cg.recentVictimIndex] = e.Victim;
                cg.recentVictimTimes[cg.recentVictimIndex] = message.serverTime;
                cg.recentVictimIndex = (cg.recentVictimIndex + 1) & 7;
            }
            else if (e.Victim == message.ps.clientNum)
            { cg.recentKilledByClientNum = e.Attacker; cg.recentKilledByTime = message.serverTime; }
        }
        if (cg.inKillCam != 0) return;
        var resolved = ResolveObituaryIcon(e, false);
        byte[] attacker = hasAttacker && e.Attacker != e.Victim ? ObituaryName(cg.clientinfo[e.Attacker]) : [];
        byte[] victimName = ObituaryName(cg.clientinfo[e.Victim]);
        byte localColorTeam = (byte)cg.clientinfo[message.ps.clientNum].team;
        byte victimColor = ObituaryColor(cg.clientinfo[e.Victim].oldteam, localColorTeam);
        byte attackerColor = hasAttacker ? ObituaryColor(cg.clientinfo[e.Attacker].oldteam, localColorTeam) : (byte)'7';
        byte[] suicide = attacker.Length == 0 ? LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("CGAME_QUAKE_SUICIDE"u8)).Bytes.ToArray() : [];
        PrintObituary(
            FormatDeathMessage(attacker, attackerColor, victimName, victimColor, resolved.Name,
                resolved.Width, resolved.Height, resolved.Flip, suicide), message.serverTime);
    }

    // CL_ConsolePrint_AddLine channel 6 (obituary), routed by the same
    // authored per-window filter strings used by Con_InitGameMsgChannels.
    void PrintObituary(byte[] text, int time)
    {
        for (int window = 0; window < 4; ++window)
        {
            string filter = Encoding.Latin1.GetString(Dvars.Dvar_GetString(
                Dvars.Current.Dvar_FindVar(Encoding.ASCII.GetBytes($"con_gameMsgWindow{window}Filter")))).TrimEnd('\0');
            if (filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("obituary"))
                engine_.AddGameMessage(LocalClientNum, window, text, 0, 0, time);
        }
    }

    internal static byte[] ObituaryName(LuiCodClientInfo info)
    {
        // CL_GetClientName(...,38,true) uses plain clan brackets, truncates
        // before I_CleanStr, and strips color escapes/non-ASCII bytes repeatedly.
        var plain = new LuiCodClientInfo { name = info.name, clanAbbrev = info.clanAbbrev };
        byte[] bytes = LuiCodMatchScoreBoard.FullGamertag(plain).Take(37).ToArray();
        bool removed;
        do
        {
            removed = false;
            var clean = new List<byte>();
            for (int i = 0; i < bytes.Length; ++i)
            {
                if (bytes[i] == '^' && i + 1 < bytes.Length && bytes[i + 1] is >= (byte)'0' and <= (byte)'9')
                { ++i; removed = true; }
                else if (bytes[i] is >= 32 and <= 126) clean.Add(bytes[i]);
            }
            bytes = clean.ToArray();
        } while (removed);
        return bytes;
    }
    internal static byte ObituaryColor(int team, int localTeam) =>
        team is 1 or 2 && localTeam is 1 or 2 ? (byte)(team == localTeam ? '8' : '9') : (byte)'7';

    (string Name, float Width, float Height, bool Flip) ResolveObituaryIcon(LuiCodEntityEvent e, bool revive)
    {
        var assets = engine_.Assets ?? throw new InvalidOperationException("Obituary requires assets");
        uint material; float width = 1.4f, height = 1.4f; bool flip = false;
        string? fontIcon = null;
        if (revive) material = assets.RegisterMaterial("hud_icon_syrette").Header;
        else if (e.WeaponModel != 0)
        {
            uint def = engine_.Weapons.BG_GetWeaponDef(e.EventParm);
            var z = assets.Database.Memory;
            material = z.U32(def + L.WeaponDef.killIcon);
            if (material == 0) material = assets.RegisterMaterial("hud_obit_death_suicide").Header;
            else
            {
                flip = z.U8(def + L.WeaponDef.flipKillIcon) != 0;
                int ratio = z.I32(def + L.WeaponDef.killIconRatio);
                if (ratio != 0) { width = 2.8f; if (ratio != 1) height = 0.7f; }
            }
        }
        else
        {
            material = assets.RegisterMaterial("killicondied").Header;
            fontIcon = e.EventParm switch {
                7 => "hud_obit_knife", 9 => "killiconheadshot", 10 => "hud_obit_death_crush",
                12 => "hud_obit_death_falling", 13 or 14 => "hud_obit_death_suicide",
                16 => "hud_obit_death_grenade_round", _ => null };
        }
        if (fontIcon != null)
        {
            var icon = assets.GetFontIconEntryInfo(fontIcon, 0);
            material = icon.Material.Header; width = icon.Width; height = icon.Height;
        }
        return (assets.MaterialAt(material).Name, width, height, flip);
    }

    internal static byte[] EncodeMessageIcon(string material, float width, float height, bool flip)
    {
        static byte Dimension(float value) => unchecked((byte)(Math.Clamp((int)MathF.Round(value * 32 + 9.313225746e-10f, MidpointRounding.ToEven), 16, 111) + 16));
        byte[] name = Encoding.Latin1.GetBytes(material);
        return [(byte)'^', (byte)(flip ? 'I' : 'H'), Dimension(width), Dimension(height), unchecked((byte)name.Length), .. name];
    }

    internal static byte[] FormatDeathMessage(byte[] attacker, byte attackerColor, byte[] victim,
        byte victimColor, string icon, float width, float height, bool flip, byte[] suicide)
    {
        byte[] prefix = attacker.Length == 0 ? [] : [(byte)'^', attackerColor, .. attacker, (byte)'^', (byte)'7', (byte)' '];
        byte[] suffix = attacker.Length == 0 ? [(byte)' ', .. suicide] : [];
        return [.. prefix, .. EncodeMessageIcon(icon, width, height, flip), (byte)' ', (byte)'^', victimColor, .. victim, .. suffix, (byte)'\n'];
    }
}

internal sealed partial class LuiCodCgame
{
    public readonly int[] recentVictimClientNums = new int[8], recentVictimTimes = new int[8];
    public int recentVictimIndex, recentKilledByClientNum, recentKilledByTime;
}
