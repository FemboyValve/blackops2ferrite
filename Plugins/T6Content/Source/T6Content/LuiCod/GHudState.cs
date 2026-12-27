using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 (Docs/T6HudPort.md): the client end of the transport contract of T6GameplayScope.md 3. The server (G2) never
// shares an object with the client: it sends a gamestate (the configstrings), reliable server commands and one
// snapshot per frame. LuiCodCgameHudState is what the transport calls on the client side --
//     ReceiveGamestate(configstrings)         CL_ParseGamestate: the whole table, then CG_Init's CG_SetConfigValues
//     ReceiveServerCommand(text)              a reliable server command ("2 12 123456", "i 1 25", ";" ...)
//     ReceiveSnapshot(LuiCodSnapshotMessage)  the snapshot (player state, match state, client states) with the count of
//                                             server commands the server had queued when it built it
// -- and it is the ILuiCodCgameSource the host's cgame frame (LuiCodHost.CG_ProcessSnapshots_desc) pulls: the pulled
// snapshot first executes the server commands up to its sequence (CG_ExecuteNewServerCommands 00497ad0's position in
// CG_ProcessSnapshots), then CG_SetNextSnap's client-state copy fills cg.bgs.clientinfo, and the snapshot is handed to
// the cgame's transition. Nothing here reads the server game.
// ============================================================================

/// <summary>hudelem_s (0x7c): one hud elem of playerState_s.hud (current[31] / archival[31]), the server's
/// game_hudelem_s.elem as HudElem_UpdateClient copies it. Field offsets in the comments.</summary>
internal sealed class LuiCodHudElem
{
    public float x, y, z;                   // +0x00 .. +0x08
    public float fontScale;                 // +0x0c
    public float fromFontScale;             // +0x10
    public int fontScaleStartTime;          // +0x14
    public uint color;                      // +0x18 (rgba bytes: r, g, b, a)
    public uint fromColor;                  // +0x1c
    public int fadeStartTime;               // +0x20
    public int scaleStartTime;              // +0x24
    public float fromX, fromY;              // +0x28, +0x2c
    public int moveStartTime;               // +0x30
    public int time;                        // +0x34
    public int duration;                    // +0x38
    public float value;                     // +0x3c
    public float sort;                      // +0x40
    public uint glowColor;                  // +0x44
    public int fxBirthTime;                 // +0x48
    public uint flags;                      // +0x4c
    public short targetEntNum;              // +0x50
    public short fontScaleTime;             // +0x52
    public short fadeTime;                  // +0x54
    public short label;                     // +0x56
    public short width, height;             // +0x58, +0x5a
    public short fromWidth, fromHeight;     // +0x5c, +0x5e
    public short scaleTime;                 // +0x60
    public short moveTime;                  // +0x62
    public short text;                      // +0x64 (configstring 0x1e8 + text)
    public ushort fxLetterTime;             // +0x66
    public ushort fxDecayStartTime;         // +0x68
    public ushort fxDecayDuration;          // +0x6a
    public ushort fxRedactDecayStartTime;   // +0x6c
    public ushort fxRedactDecayDuration;    // +0x6e
    public byte type;                       // +0x70
    public byte font;                       // +0x71
    public byte alignOrg;                   // +0x72
    public byte alignScreen;                // +0x73
    public byte materialIndex;              // +0x74
    public byte offscreenMaterialIdx;       // +0x75
    public byte fromAlignOrg;               // +0x76
    public byte fromAlignScreen;            // +0x77
    public byte soundID;                    // +0x78
    public byte ui3dWindow;                 // +0x79

    public void Clear() => CopyFrom(new LuiCodHudElem());

    public void CopyFrom(LuiCodHudElem o)
    {
        x = o.x; y = o.y; z = o.z;
        fontScale = o.fontScale; fromFontScale = o.fromFontScale; fontScaleStartTime = o.fontScaleStartTime;
        color = o.color; fromColor = o.fromColor; fadeStartTime = o.fadeStartTime; scaleStartTime = o.scaleStartTime;
        fromX = o.fromX; fromY = o.fromY; moveStartTime = o.moveStartTime; time = o.time; duration = o.duration;
        value = o.value; sort = o.sort; glowColor = o.glowColor; fxBirthTime = o.fxBirthTime; flags = o.flags;
        targetEntNum = o.targetEntNum; fontScaleTime = o.fontScaleTime; fadeTime = o.fadeTime; label = o.label;
        width = o.width; height = o.height; fromWidth = o.fromWidth; fromHeight = o.fromHeight;
        scaleTime = o.scaleTime; moveTime = o.moveTime; text = o.text; fxLetterTime = o.fxLetterTime;
        fxDecayStartTime = o.fxDecayStartTime; fxDecayDuration = o.fxDecayDuration;
        fxRedactDecayStartTime = o.fxRedactDecayStartTime; fxRedactDecayDuration = o.fxRedactDecayDuration;
        type = o.type; font = o.font; alignOrg = o.alignOrg; alignScreen = o.alignScreen;
        materialIndex = o.materialIndex; offscreenMaterialIdx = o.offscreenMaterialIdx;
        fromAlignOrg = o.fromAlignOrg; fromAlignScreen = o.fromAlignScreen; soundID = o.soundID; ui3dWindow = o.ui3dWindow;
    }
}

internal sealed partial class LuiCodPlayerState
{
    public const int MAX_HUDELEMS = 31;

    /// <summary>ps.hud.current[31] (the per-frame hud elems) and ps.hud.archival[31] (the ones that survive a
    /// killcam / demo seek): type 0 is an empty slot.</summary>
    public readonly LuiCodHudElem[] hudCurrent = NewHudElems();
    public readonly LuiCodHudElem[] hudArchival = NewHudElems();

    /// <summary>ps.objective[32] (objective_t 0x30 each, playerState_s +1516): what the server's
    /// G_UpdateObjectiveToClients wrote for this client.</summary>
    public readonly LuiCodObjective[] objective = NewObjectives();

    static LuiCodHudElem[] NewHudElems()
    {
        var a = new LuiCodHudElem[MAX_HUDELEMS];
        for (int i = 0; i < a.Length; ++i)
            a[i] = new LuiCodHudElem();
        return a;
    }

    static LuiCodObjective[] NewObjectives()
    {
        var a = new LuiCodObjective[32];
        for (int i = 0; i < a.Length; ++i)
            a[i] = new LuiCodObjective();
        return a;
    }

    /// <summary>The G4 members of CopyFrom.</summary>
    void CopyHudFrom(LuiCodPlayerState o)
    {
        image = o.image;
        for (int i = 0; i < MAX_HUDELEMS; ++i)
        {
            hudCurrent[i].CopyFrom(o.hudCurrent[i]);
            hudArchival[i].CopyFrom(o.hudArchival[i]);
        }
        for (int i = 0; i < objective.Length; ++i)
            objective[i].CopyFrom(o.objective[i]);
    }
}

internal sealed partial class LuiCodObjective
{
    public void CopyFrom(LuiCodObjective o)
    {
        state = o.state;
        o.origin.CopyTo(origin, 0);
        entNum = o.entNum;
        o.size.CopyTo(size, 0);
        icon = o.icon;
        ownerNum = o.ownerNum;
        name = o.name;
        teamMask = o.teamMask;
        progress = o.progress;
        clientUseMask[0] = o.clientUseMask[0];
        gamemodeFlags = o.gamemodeFlags;
        teamNum = o.teamNum;
    }
}

internal sealed partial class LuiCodClientInfo
{
    public bool beingRevived;       // +0x558 (copied from clientState_s +0x7c in CG_SetNextSnap, cg_snapshot_mp.cpp:435)
}

/// <summary>clientState_s (the snapshot's clients[], 0x120 bytes): the members CG_SetNextSnap (t6mp twin of the
/// reference 0049a8d0) copies into cg.bgs.clientinfo[clientIndex].</summary>
internal sealed class LuiCodClientStateMessage
{
    public int clientIndex;                 // +0x00
    public int team;                        // +0x04
    public int ffaTeam;                     // +0x08
    public uint perks0, perks1;             // +0xa4 / +0xa8
    public byte[] name = [];                // +0x44, char[32]
    public int rank;                        // +0x68
    public byte[] clanAbbrev = [];          // +0xb0, char[8]
    public uint clientUIVisibilityFlags;    // +0x114
    public int prestige;
    public ulong xuid, leagueTeamID;
    public bool clanAbbrevEV;
    public int lastStandStartTime;          // +0x74
    public int turnedHumanTime;             // +0x78 (CG_SetNextSnap compares it, cg_snapshot_mp.cpp:422-432)
    public bool beingRevived;               // +0x7c
    public int leagueDivisionID;            // +0x90
    public int leagueSubdivisionRank;       // +0xa0
    public LuiCodScore score = new();       // clientState +0xcc (not +0xec)
    public int modelindex;                  // +0x0c
    public int attachedVehEntNum = 0x3ff;   // +0xb8
    public bool needsRevive;                // +0xc0
}

/// <summary>snapshot_s as far as the cgame model reads it: ps (+0x10), matchState (+0x23b00), the clients (clientState_s
/// array), plus serverCommandSequence (the number of server commands sent to this client when the snapshot was built).</summary>
internal sealed class LuiCodSnapshotMessage
{
    public int snapFlags;                                   // +0x00
    public int serverTime;                                  // +0x08
    public int serverCommandSequence;
    public LuiCodPlayerState ps = new();
    public LuiCodMatchState matchState = new();
    public List<LuiCodClientStateMessage> clients = [];
    public List<(int Slot, short Type)> entityTypes = [];
    public List<(int Slot, uint Weapon)> entityWeapons = [];
    public List<(int Slot, uint Flags)> entityLerpFlags = [];
    public List<(int Slot, System.Numerics.Vector3 Origin, float Yaw, uint EFlags2)> entityPoses = [];
    public List<LuiCodEntityEvent> entityEvents = [];
}

/// <summary>The client end of the transport (see the file comment).</summary>
internal sealed partial class LuiCodCgameHudState(LuiCodEngine engine) : ILuiCodCgameSource
{
    readonly LuiCodEngine engine_ = engine;
    readonly List<byte[]> serverCommands_ = [];
    LuiCodSnapshotMessage? latest_;
    LuiCodSnapshotMessage? parsedClientSnapshotSource_;
    LuiCodCgame? parsedClientSnapshotCgame_;
    LuiCodClientStateMessage[]? parsedClientSnapshotImage_;
    readonly Queue<LuiCodSnapshotMessage> pendingEntitySnapshots_ = new();

    /// <summary>The scene viewport the host's world scene covers (cgs sceneViewport); the whole display by default.</summary>
    public float[] SceneViewport { get; } = [0.0f, 0.0f, 1.0f, 1.0f];

    /// <summary>The frame's view (CG_CalcViewValues): the host fills cg.refdef.vieworg / refdefViewAngles /
    /// predictedPlayerState.viewangles; none: they stay unset (ILuiCodCgameSource.GetView).</summary>
    public Action<LuiCodCgame>? ViewProvider { get; set; }
    // The source prediction/event owner runs only after this snapshot's
    // reliable commands and player lifecycle have completed, before HUD/event
    // publication. The message is the retained admitted transport image.
    internal Action<LuiCodSnapshotMessage>? SnapshotAdmitted { get; set; }
    internal Action<LuiCodSnapshotMessage>? SnapshotAdmitting { get; set; }
    internal Action<LuiCodSnapshotMessage>? BeforeSnapshotCommands { get; set; }

    public int LocalClientNum { get; set; }

    // ---- the transport's entry points ----

    /// <summary>CL_ParseGamestate's configstrings; the gamestate pass (00610db1) and CG_Init's CG_SetConfigValues (006f4d80) run at the next pulled
    /// snapshot.</summary>
    /// <param name="serverCommandSequence">clc.serverCommandSequence as CL_ParseGamestate reads it (cl_parse.cpp: the long after
    /// the gamestate header): the number of reliable commands the server had queued for this client when it sent the
    /// gamestate. CG_Init stores it as cgs.serverCommandSequence, and command n of later snapshots is numbered from it
    /// (so a slot that was used before starts mid-sequence).</param>
    public void ReceiveGamestate(IReadOnlyList<string> configstrings, int serverCommandSequence)
    {
        engine_.gameState.SetAll(configstrings);
        gamestateCommandSequence_ = serverCommandSequence;
        serverCommands_.Clear();
        latest_ = null;
        InvalidateParsedClientSnapshot();
        pendingEntitySnapshots_.Clear();
        obituaryGenerations_.Clear();
        eventClientTeams_.Clear();
        appliedClientSnapshot_ = null;
        lastEventSnapFlags_ = null;
        priorEntityLerpFlags_.Clear();
        configValuesPending_ = true;
    }

    // clc.serverCommandSequence of the gamestate: command n (n > this) is serverCommands_[n - this - 1].
    int gamestateCommandSequence_;

    // The gamestate pass and CG_Init's CG_SetConfigValues run once the cgame's memory exists (the map load's CL_AllocatePerLocalClientMemory):
    // at the first frame that pulls a snapshot.
    bool configValuesPending_;

    /// <summary>A reliable server command, in order (SV_SendServerCommand's text).</summary>
    public void ReceiveServerCommand(string text) => serverCommands_.Add(Encoding.Latin1.GetBytes(text));

    public void ReceiveSnapshot(LuiCodSnapshotMessage snapshot)
    {
        if ((uint)snapshot.ps.clientNum >= LuiCodCgame.MAX_CLIENTS)
            throw new InvalidDataException("Snapshot local client is out of range.");
        var entitySlots = new HashSet<int>();
        foreach (var state in snapshot.entityLerpFlags)
            if ((uint)state.Slot >= 1024 || !entitySlots.Add(state.Slot))
                throw new InvalidDataException("Snapshot lerp entity identity is invalid or duplicated.");
        var clientEntitySlots = new HashSet<int>();
        foreach (var state in snapshot.entityTypes)
            if ((uint)state.Slot >= LuiCodCgame.MAX_CLIENTS || !clientEntitySlots.Add(state.Slot))
                throw new InvalidDataException("Snapshot client entity identity is invalid or duplicated.");
        var weaponSlots = new HashSet<int>();
        foreach (var state in snapshot.entityWeapons)
            if (!clientEntitySlots.Contains(state.Slot) || !weaponSlots.Add(state.Slot))
                throw new InvalidDataException("Snapshot client entity weapon lacks a unique received entity identity.");
        // The deferred actor admission cannot borrow the caller's mutable
        // transport image. Copy every retained collection and nested image once
        // at receipt, so later UI pulls can cache by this owned identity.
        snapshot = OwnSnapshot(snapshot);
        latest_ = snapshot;
        // CL_ParseSnapshot must retain transient entities even when several server
        // frames arrive before the next rendered cgame frame.
        pendingEntitySnapshots_.Enqueue(snapshot);
        // cl.snapshots[packetBackupCount]: a snapshot the ring has overwritten is unreadable (CL_GetSnapshot returns 0
        // for messageNum - n >= packetBackupCount), so CG_ReadNextSnapshot skips it. Its reliable commands are not lost:
        // CG_ExecuteNewServerCommands runs every command up to the next snapshot's sequence.
        while (pendingEntitySnapshots_.Count > PacketBackupCount) pendingEntitySnapshots_.Dequeue();
    }

    static LuiCodSnapshotMessage OwnSnapshot(LuiCodSnapshotMessage source)
    {
        var owned = new LuiCodSnapshotMessage
        {
            snapFlags = source.snapFlags, serverTime = source.serverTime,
            serverCommandSequence = source.serverCommandSequence,
            entityTypes = source.entityTypes.ToList(), entityWeapons = source.entityWeapons.ToList(),
            entityLerpFlags = source.entityLerpFlags.ToList(),
            entityPoses = source.entityPoses.ToList(),
            entityEvents = source.entityEvents.ToList(),
            clients = source.clients.Select(state => new LuiCodClientStateMessage
            {
                clientIndex = state.clientIndex, team = state.team, ffaTeam = state.ffaTeam,
                perks0 = state.perks0, perks1 = state.perks1,
                name = state.name.ToArray(), clanAbbrev = state.clanAbbrev.ToArray(),
                rank = state.rank, prestige = state.prestige, xuid = state.xuid, leagueTeamID = state.leagueTeamID,
                lastStandStartTime = state.lastStandStartTime, turnedHumanTime = state.turnedHumanTime,
                beingRevived = state.beingRevived, leagueDivisionID = state.leagueDivisionID,
                leagueSubdivisionRank = state.leagueSubdivisionRank,
                clanAbbrevEV = state.clanAbbrevEV, clientUIVisibilityFlags = state.clientUIVisibilityFlags,
                score = state.score.Copy(), modelindex = state.modelindex,
                attachedVehEntNum = state.attachedVehEntNum, needsRevive = state.needsRevive
            }).ToList()
        };
        owned.ps.CopyFrom(source.ps);
        owned.ps.image = source.ps.image?.ToArray();
        owned.matchState.CopyFrom(source.matchState);
        owned.matchState.image = source.matchState.image?.ToArray();
        return owned;
    }

    void InvalidateParsedClientSnapshot()
    {
        if (parsedClientSnapshotCgame_ is { } previous)
        {
            previous.parseClientSnapshotValid = false;
            previous.parseClientSnapshot = [];
        }
        if (engine_.cgArray is { } current)
        {
            current.parseClientSnapshotValid = false;
            current.parseClientSnapshot = [];
        }
        parsedClientSnapshotSource_ = null;
        parsedClientSnapshotCgame_ = null;
        parsedClientSnapshotImage_ = null;
    }

    // ---- ILuiCodCgameSource ----

    public bool HasSnapshot => latest_ != null && (lastEventSnapFlags_ != null || pendingEntitySnapshots_.Any(s => (s.snapFlags & 2) == 0));

    public void GetSceneViewport(Span<float> viewport) => SceneViewport.CopyTo(viewport);

    public void GetView(LuiCodCgame cg) => ViewProvider?.Invoke(cg);

    public bool GetSnapshot(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs) =>
        GetSnapshotCore(snapshot, cg, cgs, executeCommands: true);

    internal bool GetSnapshotForFrame(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs) =>
        GetSnapshotCore(snapshot, cg, cgs, executeCommands: true, publishHud: true);

    // CL_FirstSnapshot runs before the first active cgame frame (cl_cgame_mp.cpp:1418).
    // The managed host needs initial PS/clientinfo/config for that event, but reliable UI commands
    // remain in original order until the event has created their consumers (CG_SetNextSnap:347).
    internal bool HydrateInitialSnapshot(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs) =>
        GetSnapshotCore(snapshot, cg, cgs, executeCommands: false);

    internal void ExecuteInitialSnapshotCommands(Action? completed = null)
    {
        if (snapshotAdmissionOwner is { } owner)
        {
            owner.RequestInitialCommands(completed);
            return;
        }
        if (latest_ is null) return;
        if (engine_.cgArray is { } cg)
        {
            cg.time = latest_.serverTime;   // the owner-less feed's clock (GetSnapshotCore)
            CG_ProcessSnapshots(cg, publishHud: true);
        }
        completed?.Invoke();
    }

    bool GetSnapshotCore(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs, bool executeCommands, bool publishHud = false)
    {
        // A viewport must never invoke consumers retaining actor capabilities.
        // Its view reads the cgame state already published by the gameplay owner.
        if (executeCommands && snapshotAdmissionOwner is { IsAdmitting: false }) return false;
        // CG_ProcessSnapshots discards inactive snapshots while no initial
        // snapshot has been established; their commands/events never transition.
        while (lastEventSnapFlags_ is null && pendingEntitySnapshots_.TryPeek(out var inactive) && (inactive.snapFlags & 2) != 0)
            pendingEntitySnapshots_.Dequeue();
        if (lastEventSnapFlags_ is null && pendingEntitySnapshots_.Count == 0) return false;
        LuiCodSnapshotMessage? message = executeCommands ? latest_ : pendingEntitySnapshots_.TryPeek(out var initial) ? initial : latest_;
        if (message == null)
            return false;
        // CL's current parsed snapshot can be newer than the initial snapshot
        // cgame is hydrating. Name/clan lookup follows CL, not that older slot.
        if (!ReferenceEquals(parsedClientSnapshotSource_, latest_) ||
            !ReferenceEquals(parsedClientSnapshotCgame_, cg) || !cg.parseClientSnapshotValid ||
            !ReferenceEquals(parsedClientSnapshotImage_, cg.parseClientSnapshot))
        {
            cg.parseClientSnapshot = latest_!.clients.Select(state => new LuiCodClientStateMessage
            {
                clientIndex = state.clientIndex, name = state.name.ToArray(), clanAbbrev = state.clanAbbrev.ToArray()
            }).ToArray();
            cg.parseClientSnapshotValid = true;
            parsedClientSnapshotSource_ = latest_;
            parsedClientSnapshotCgame_ = cg;
            parsedClientSnapshotImage_ = cg.parseClientSnapshot;
        }
        if (configValuesPending_ && engine_.cgsArray != null)
        {
            configValuesPending_ = false;
            cgs.serverCommandSequence = gamestateCommandSequence_;   // CG_Init (cg_main_mp.cpp: cgs->serverCommandSequence = param_3)
            CL_ParseGamestatePass(LocalClientNum);
            CG_SetConfigValues(LocalClientNum);   // CG_Init (t6mp 00506980 at 0050736f)
        }
        if (executeCommands)
        {
            // A feed without a gameplay owner has no client clock (CL_SetCGameTime runs in the gameplay owner's frame):
            // PORT-DIVERGENCE (the HUD-only hosts and fixtures, which have no network): its cgame frame presents at the
            // newest received snapshot, cl.serverTime with a zero delay.
            if (snapshotAdmissionOwner is null && latest_ is not null) cg.time = latest_.serverTime;
            if (!CG_ProcessSnapshots(cg, publishHud)) return false;
            if (!ReferenceEquals(snapshot, cg.activeSnapshots[0]) && !ReferenceEquals(snapshot, cg.activeSnapshots[1]))
                snapshot.CopyFrom(cg.nextSnap!);
            return true;
        }
        // CG_ReadNextSnapshot returns no new snapshot between server updates. Do not
        // overwrite the alternating historical slot while refreshing the live view.
        if (cg.nextSnap != null && message.serverTime == cg.nextSnap.serverTime)
            return false;
        snapshot.snapFlags = message.snapFlags;
        snapshot.serverTime = message.serverTime;
        snapshot.ps.CopyFrom(message.ps);
        snapshot.matchState.CopyFrom(message.matchState);
        snapshot.CopyClientsFrom(message.clients);
        if (!executeCommands)
        {
            cg.clientNum = message.ps.clientNum;
            // CG_SetNextSnap (t6mp 00648670) copies the client scores, parses the match state (007d2940) and
            // rebuilds the scoreboard data (0042a540 at 00649d79) for the initial snapshot too, inside CG_Init:
            // the LUI HUD the first_snapshot event creates reads the scoreboard column types from it when it
            // builds its column headers and rows. The owner's later admission of the same snapshot repeats the copy.
            CG_SetNextSnapClients(cg, message, copyScores: true);
        }
        for (int i = 0; i < cg.predictedObjectives.Length; ++i)
            cg.predictedObjectives[i].CopyFrom(message.ps.objective[i]);
        return true;
    }

    // ===== CG_SetNextSnap (reference 0049a8d0), the client-state copy =====
    // Per clientState in the snapshot: oldteam = the previous team when the slot was valid, else the new one; infoValid
    // and nextValid 1; team, ffaTeam, rank; the clan abbreviation (8 bytes, the last forced to NUL); the name; the
    // client's UI visibility flags (clientinfo +0x65c). Slots the snapshot does not list keep their state.
    void CG_SetNextSnapClients(LuiCodCgame cg, LuiCodSnapshotMessage message, bool copyScores = true)
    {
        if (ReferenceEquals(message, appliedClientSnapshot_)) return;
        appliedClientSnapshot_ = message;
        foreach (var entity in cg.clientEntities)
            entity.flags378 &= ~2u;
        foreach (var (slot, type) in message.entityTypes)
        {
            cg.clientEntities[slot].nextStateType = type;
            cg.clientEntities[slot].flags378 |= 2;
        }
        foreach (var (slot, weapon) in message.entityWeapons)
            cg.clientEntities[slot].nextStateWeapon = weapon;
        foreach (var (slot, flags) in message.entityLerpFlags)
            if (slot < LuiCodCgame.MAX_CLIENTS)
                cg.clientEntities[slot].nextStateLerpEFlags = flags;
        foreach (var (slot, origin, yaw, eFlags2) in message.entityPoses)
        {
            var cent = cg.clientEntities[slot];
            if (cent.poseOriginValid)
            {
                cent.prevPoseOrigin = cent.poseOrigin;
                cent.prevPoseOriginValid = true;
            }
            cent.poseOrigin = origin;
            cent.poseOriginValid = true;
            cent.poseYaw = yaw;
            cent.nextStateLerpEFlags2 = eFlags2;
        }
        cg.matchUIVisibilityFlags = message.matchState.matchUIVisibilityFlags;
        foreach (LuiCodClientStateMessage client in message.clients)
        {
            if ((uint)client.clientIndex >= LuiCodCgame.MAX_CLIENTS)
                throw new HksTrapException(0x0049a8d0, $"CG_SetNextSnap: client index {client.clientIndex} (retail indexes clientinfo[18] unchecked)");
            LuiCodClientInfo info = cg.clientinfo[client.clientIndex];
            info.oldteam = info.infoValid ? info.team : client.team;
            info.infoValid = true;
            info.nextValid = true;
            info.team = client.team;
            info.ffaTeam = client.ffaTeam;
            info.perks[0] = client.perks0;
            info.perks[1] = client.perks1;
            info.clanAbbrev = Truncate(client.clanAbbrev, 7);
            info.name = Truncate(client.name, 31);
            info.rank = client.rank;
            info.prestige = client.prestige;
            info.xuid = client.xuid;
            info.leagueTeamID = client.leagueTeamID;
            info.lastStandStartTime = client.lastStandStartTime;
            // cg_snapshot_mp.cpp:422-432: a changed turnedHumanTime stops the zombie sprint vocals on the client's centity
            // (CG_StopZombieVoxSounds(lcn, cg_entities[clientIndex].nextState.number), t6mp 0049fc40).
            int oldTurnedHumanTime = info.turnedHumanTime;
            info.turnedHumanTime = client.turnedHumanTime;
            if (oldTurnedHumanTime != client.turnedHumanTime)
                StopZombieVoxSounds?.Invoke(0, client.clientIndex);
            info.beingRevived = client.beingRevived;
            info.leagueDivisionID = client.leagueDivisionID;
            info.leagueSubdivisionRank = client.leagueSubdivisionRank;
            info.clanAbbrevEV = client.clanAbbrevEV;
            info.attachedVehEntNum = client.attachedVehEntNum;
            info.needsRevive = client.needsRevive;
            // CG_SetNextSnap (cg_snapshot_mp.cpp:560): clientinfo.model (+0xe0, char[64]) is the game model configstring
            // (0x436 + modelindex), copied when its checksum changes.
            info.model = Truncate(engine_.gameState.Get(0x436 + client.modelindex).ToArray(), 63);
        }
        if (copyScores) CG_CopySnapshotScores(cg, message);
    }

    void CG_CopySnapshotScores(LuiCodCgame cg, LuiCodSnapshotMessage message)
    {
        foreach (var client in message.clients)
        {
            var info = cg.clientinfo[client.clientIndex];
            if (cg.inKillCam == 0)
            {
                info.uiVisibilityFlags = client.clientUIVisibilityFlags;
                int oldIcon = info.score.statusIcon;
                info.score = client.score.Copy();
                info.score.ping = unchecked(info.score.ping * Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("cg_ScoresPing_Interval"u8)!));
                if (oldIcon != info.score.statusIcon)
                {
                    if (info.score.statusIcon == 0) info.hStatusIcon = 0;
                    else if (info.score.statusIcon is >= 1 and <= 8)
                    {
                        ReadOnlySpan<byte> name = engine_.gameState.Get(info.score.statusIcon + 0xa29);
                        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is absent");
                        info.hStatusIcon = name.IsEmpty ? assets.DefaultMaterial : assets.FindMaterial(name);
                    }
                }
            }
        }
        LuiCodMatchScoreBoard.Update(engine_.matchScoreBoardData[0], cg, message);
    }

    static byte[] Truncate(byte[] text, int max)
    {
        int length = Array.IndexOf(text, (byte)0);
        if (length < 0)
            length = text.Length;
        return text.AsSpan(0, Math.Min(length, max)).ToArray();
    }
}
