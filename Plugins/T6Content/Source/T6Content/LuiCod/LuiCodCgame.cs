namespace T6.Content.LuiCod;

// ============================================================================
// The cgame state the in-game LUI reads (t6mp cgArray 0113f18c -> cg_t, cgsArray 0113f168 -> cgs_t), modelled as the
// fields the transcribed HUD bindings and element callbacks read, each with the t6mp offset its readers use. Retail
// allocates both arrays with the per-local-client memory (CL_AllocatePerLocalClientMemory 00651a50, zeroed) and the
// cgame fills them from the server's snapshots (the snapshot transition: cg.snap / cg.nextSnap, cgs.gameEndTime from
// the CS_GAME_ENDTIME configstring, cg.bgs.clientinfo from the player configstrings). The port has no t6 cgame or
// server: the host's game (the Ferrite world) is the server, and an ILuiCodCgameSource writes its generic state into
// these fields once per in-game client frame (LuiCodHost.CG_ProcessSnapshots_desc). A field the host's game has no
// source for keeps the value of the zeroed memory (what a t6 server that never set it would give) and is named in
// LuiCodCgame.Unsourced; the first binding that reads it reports that once (LuiCodCgame.Read).
// ============================================================================

/// <summary>playerState_s (the snapshot's ps at snapshot_s +0x10): the fields the HUD reads.</summary>
internal sealed partial class LuiCodPlayerState
{
    public int pm_type;             // +0x04
    public uint weapFlags;          // +0x10
    public uint otherFlags;         // +0x18
    public uint eFlags;             // +0xfc
    public uint eFlags2;            // +0x100
    public int clientNum;           // +0x1a0
    public int momentum;            // +0x1b4
    public uint offHandWeapon;      // +0x1a4
    public uint meleeWeapon;        // +0x1cc
    public uint weapon;             // +0x1b8 (Weapon: weaponIdx = the low byte)
    public readonly uint[] heldWeapons = new uint[15];       // +0x248, 0x1c each (.weapon)
    public readonly int[] ammoNotInClip = new int[15];       // +0x3ec
    public readonly int[] ammoInClip = new int[15];          // +0x428
    public int grenadeTimeLeft;                            // +0x60
    public uint lastWeaponAltModeSwitch;                    // +0x1c0
    public readonly int[] actionSlotType = new int[4];       // +0x550
    public readonly uint[] actionSlotWeapon = new uint[4];   // +0x560 (actionSlotParam[i].specifyWeapon.weapon)
    public uint inventoryWeapon;    // +0x570
    public short viewlockedEntNum;  // +0x474
    public int vehiclePos;
    public string vehicleType = ""; // vehicle def name for hud_update_vehicle (e.g. "rc_car_medium_mp")
    public int linkFlags;           // +0x484
    public int deltaTime; // +0xbec: archived replay timing, transition admission
    public int killCamEntity; // +0xbf0
    public int killCamTargetEntity; // +0xbf4

    public void CopyFrom(LuiCodPlayerState o)
    {
        pm_type = o.pm_type;
        weapFlags = o.weapFlags;
        otherFlags = o.otherFlags;
        eFlags = o.eFlags;
        eFlags2 = o.eFlags2;
        thirdPerson_desc = o.thirdPerson_desc;
        fWeaponPosFrac = o.fWeaponPosFrac;
        float5dc_desc = o.float5dc_desc;
        clientNum = o.clientNum;
        momentum = o.momentum;
        weapon = o.weapon;
        offHandWeapon = o.offHandWeapon;
        meleeWeapon = o.meleeWeapon;
        o.heldWeapons.CopyTo(heldWeapons, 0);
        o.ammoNotInClip.CopyTo(ammoNotInClip, 0);
        o.ammoInClip.CopyTo(ammoInClip, 0);
        grenadeTimeLeft = o.grenadeTimeLeft;
        lastWeaponAltModeSwitch = o.lastWeaponAltModeSwitch;
        o.actionSlotType.CopyTo(actionSlotType, 0);
        o.actionSlotWeapon.CopyTo(actionSlotWeapon, 0);
        inventoryWeapon = o.inventoryWeapon;
        viewlockedEntNum = o.viewlockedEntNum;
        vehiclePos = o.vehiclePos;
        vehicleType = o.vehicleType;
        linkFlags = o.linkFlags;
        deltaTime = o.deltaTime;
        killCamEntity = o.killCamEntity;
        killCamTargetEntity = o.killCamTargetEntity;
        CopyCompassFrom(o);
        CopyHudFrom(o);   // G4: hud elems + objectives (GHudState.cs)
    }
}

/// <summary>objective_t (0x30; predictedPlayerState.objective[32] at cg+0x48694): state 0 is OBJST_EMPTY.</summary>
internal sealed partial class LuiCodObjective
{
    public int state;                                   // +0x00
    public readonly float[] origin = new float[3];      // +0x04
    public short entNum;                                // +0x10
    public readonly float[] size = new float[2];        // +0x14 (objective_setsize; the compass icon's world size)
    public int icon;                                    // +0x1c (server: the CS_MATERIALS index of objective_icon;
                                                        //  client script objectives: the Material objective_seticon set)
    public short ownerNum;                              // +0x20
    public ushort name;                                 // +0x22 (CS_OBJECTIVES index)
    public short teamMask;                              // +0x24
    public byte progress;                               // +0x26
    public readonly int[] clientUseMask = new int[1];   // +0x28
    public byte gamemodeFlags;                          // +0x2c
    public byte teamNum;                                // +0x2e
}

/// <summary>objectiveMapInfo_t (cg+0x68960, [64][2] x 0xc): the icon, the icon size and the flags byte (+8) the HUD's Lua
/// and the client script objective builtins set. Flags: bit 0 ignoreEntity, 1 rotateWithEntity, 2 flipIcon, 3 clipToMap,
/// 4 colorMaterialInCode, 5 stencilToPartialMap. Reader: the compass objective draw (004b4690).</summary>
internal sealed class LuiCodObjectiveMapInfo
{
    public uint icon;                                   // +0x00 (Material, zone address)
    public float iconSize;                              // +0x04 (0: the compass's own size)
    public byte flags;                                  // +0x08
}

/// <summary>MatchState (snapshot_s +0x23b00): archivedState.roundsPlayed (+0x10) and unarchivedState.teamScores[0..9]
/// (+0x34).</summary>
internal sealed partial class LuiCodMatchState
{
    public uint matchUIVisibilityFlags;
    public int roundsPlayed;
    public readonly int[] teamScores = new int[10];

    public void CopyFrom(LuiCodMatchState o)
    {
        matchUIVisibilityFlags = o.matchUIVisibilityFlags;
        roundsPlayed = o.roundsPlayed;
        o.teamScores.CopyTo(teamScores, 0);
        CopyImageFrom(o);   // G4: the raw image (GHudClientFields.cs)
    }
}

/// <summary>snapshot_s (cg.snap +0x24 / cg.nextSnap +0x28).</summary>
internal sealed class LuiCodSnapshot
{
    public int snapFlags;           // +0x00
    public int serverTime;          // +0x08
    public readonly LuiCodPlayerState ps = new();          // +0x10
    public readonly LuiCodMatchState matchState = new();   // +0x23b00
    public readonly List<LuiCodClientStateMessage> clients = [];   // +0x21a28 (numClients +0x2a1c)

    public void CopyClientsFrom(IReadOnlyList<LuiCodClientStateMessage> source)
    {
        clients.Clear();
        for (int i = 0; i < source.Count; ++i)
        {
            var s = source[i];
            clients.Add(new LuiCodClientStateMessage
            {
                clientIndex = s.clientIndex,
                team = s.team,
                ffaTeam = s.ffaTeam,
                score = s.score.Copy(),
            });
        }
    }

    public void CopyFrom(LuiCodSnapshot o)
    {
        snapFlags = o.snapFlags;
        serverTime = o.serverTime;
        ps.CopyFrom(o.ps);
        matchState.CopyFrom(o.matchState);
        CopyClientsFrom(o.clients);
    }
}

/// <summary>clientInfo_t (cg.bgs.clientinfo[i], cg_t +0x69a60, 0x808 each): the fields the HUD reads.</summary>
internal sealed partial class LuiCodClientInfo
{
    public bool infoValid;          // +0x00
    public bool nextValid;          // +0x04 (CG_SetNextSnap sets it; CG_TransitionSnapshot frees a client without it)
    public byte[] name = [];        // +0x0c (char[32])
    public int team;                // +0x2c
    public int oldteam;             // +0x30
    public int ffaTeam;             // +0x34
    public readonly uint[] perks = new uint[2]; // +0x6c / +0x70, copied from clientState_s
    public byte[] clanAbbrev = [];  // +0x80
    public int attachedVehEntNum = 0x3ff; // +0x5f0 (ENTITYNUM_NONE when on foot)
    public bool needsRevive;        // +0x5f8
}

/// <summary>centity_t (cg_entitiesArray[lcn][i], 0x380 each): the words the HUD reads of a client's entity.</summary>
internal sealed class LuiCodCEntity
{
    public System.Numerics.Vector3 poseOrigin;
    public bool poseOriginValid;
    public System.Numerics.Vector3 prevPoseOrigin;
    public bool prevPoseOriginValid;
    public float poseYaw;
    public short nextStateType;     // entityState_s.eType from the authoritative entity snapshot
    public uint nextStateWeapon;    // centity +0x2c0 (nextState.weapon), received packed Weapon
    public uint nextStateLerpEFlags; // centity +0x1e0 (nextState.lerp.eFlags)
    public uint nextStateLerpEFlags2; // centity +0x1e4 (nextState.lerp.eFlags2)
    public uint flags378;           // +0x378 (bit 1: the entity is valid in the current snapshot)
    public uint prevStateFlags164;  // +0x164 (bit 0: carrying the flag, previous state)
    public uint nextStateFlags1e4;  // +0x1e4 (bit 0: carrying the flag, next state)
}

/// <summary>cgs_t (cgsArray): the fields the HUD reads.</summary>
internal sealed partial class LuiCodCgs
{
    public int gameEndTime;         // +0x1b8 (CS_GAME_ENDTIME)
    // The compass menu's rect, written by CG_LoadHudMenu's tail (t6mp 007aa6e0, t6zm 007a8941) from the registered
    // "Compass" / "Compass_mp" menuDef's window.rect; left unchanged (zero after the allocation) when no such menu exists.
    public float compassWidth;      // +0x138c (window.rect.w)
    public float compassHeight;     // +0x1390 (window.rect.h)
    public float compassY;          // +0x1394 (window.rect.y)
}

/// <summary>cg_t (cgArray): the fields the HUD reads.</summary>
internal sealed partial class LuiCodCgame
{
    public const int MAX_CLIENTS = 18;

    public int clientNum;           // +0x00
    public LuiCodSnapshot? snap;    // +0x24
    public LuiCodSnapshot? nextSnap;   // +0x28
    // CL's current parsed snapshot clients, distinct from retained bgs clientinfo.
    internal bool parseClientSnapshotValid;
    internal LuiCodClientStateMessage[] parseClientSnapshot = [];
    public int time;                // +0x4808c
    public readonly float[] predictedViewAngles = new float[3];   // +0x482a0 (predictedPlayerState.viewangles)
    public readonly LuiCodPlayerState lastUIPlayerState = new();   // +0x4ae78 (the HUD hook's previous state)
    public int inKillCam;           // +0x69928
    public uint matchUIVisibilityFlags; // cg.matchUIVisibilityFlags (0x200 = hardcore)
    public readonly LuiCodObjective[] predictedObjectives = Create<LuiCodObjective>(32);         // +0x48694
    public readonly LuiCodObjectiveMapInfo[] objectiveMapInfo = Create<LuiCodObjectiveMapInfo>(128);   // +0x68960
    public readonly int[] teamPlayerMask = new int[10];   // +0x686d8 ([team][0])
    public bool playerTeleported;   // +0x80b4c
    public readonly int[] ctfFlagState = new int[2];   // +0x81f6c / +0x81f70 (1: that team's flag is away)
    public readonly LuiCodCEntity[] clientEntities = CreateEntities();   // cg_entitiesArray[lcn][0 .. MAX_CLIENTS)
    public readonly System.Numerics.Vector2[] compassObituaryPositions = new System.Numerics.Vector2[MAX_CLIENTS];
    public readonly int[] compassObituaryTimes = new int[MAX_CLIENTS]; // CompassObituary.pos/updateTime

    internal void PublishRenderedEntityPose(int client, System.Numerics.Vector3 origin)
    {
        if ((uint)client >= MAX_CLIENTS) return;
        clientEntities[client].poseOrigin = origin;
        clientEntities[client].poseOriginValid = true;
    }
    public readonly LuiCodClientInfo[] clientinfo = CreateClientInfo();   // bgs.clientinfo, +0x69a60

    // The two snapshot buffers the transition alternates between (retail's cg.activeSnapshots[2]).
    public readonly LuiCodSnapshot[] activeSnapshots = [new(), new()];

    /// <summary>The fields the host's game does not provide (see the file comment).</summary>
    public readonly HashSet<string> Unsourced = new(StringComparer.Ordinal);

    readonly HashSet<string> reported_ = new(StringComparer.Ordinal);

    /// <summary>A binding reads <paramref name="field"/>: when the host's game has no source for it, the field is reported
    /// once (the LUI_CoD print sink) with the binding that read it; the binding goes on with the zeroed value.</summary>
    public void Read(string field, string reader)
    {
        if (Unsourced.Contains(field) && reported_.Add(field))
            LuiCodSeam.Print($"T6 cgame: {reader} reads {field}, which the host's game does not provide: it keeps its unset value\n");
    }

    static T[] Create<T>(int n) where T : new()
    {
        var a = new T[n];
        for (int i = 0; i < n; ++i)
            a[i] = new T();
        return a;
    }

    static LuiCodCEntity[] CreateEntities()
    {
        var entities = new LuiCodCEntity[MAX_CLIENTS];
        for (int i = 0; i < entities.Length; ++i)
            entities[i] = new LuiCodCEntity();
        return entities;
    }

    static LuiCodClientInfo[] CreateClientInfo()
    {
        var infos = new LuiCodClientInfo[MAX_CLIENTS];
        for (int i = 0; i < infos.Length; ++i)
            infos[i] = new LuiCodClientInfo();
        return infos;
    }
}

/// <summary>
/// The host's game as the cgame's snapshot source (see the file comment). <see cref="GetSnapshot"/> writes the host's
/// current snapshot into <paramref name="snapshot"/>, the client configstring state into <paramref name="cg"/>
/// (clientNum, clientinfo) and <paramref name="cgs"/> (gameEndTime), and lists every field it cannot source in
/// cg.Unsourced; false while the host has no snapshot yet (nothing is written).
/// </summary>
internal interface ILuiCodCgameSource
{
    bool GetSnapshot(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs);

    /// <summary>Whether the host has a snapshot to send (the client's CA_PRIMED -> CA_ACTIVE edge, CL_FirstSnapshot,
    /// happens only once the first snapshot arrived).</summary>
    bool HasSnapshot { get; }

    /// <summary>cgs sceneViewport {x, y, width, height} (+0x14..+0x20, fractions of the display): the part of the
    /// display the host's world scene covers (the cgame's view layout; LUI_CoD_Render and GetUserSafeAreaForController
    /// read it). Written every in-game client frame.</summary>
    void GetSceneViewport(Span<float> viewport);

    /// <summary>The frame's view as CG_CalcViewValues left it: refdef.vieworg (+0x4d8c4), refdefViewAngles (+0x648f0)
    /// and predictedPlayerState.viewangles (+0x482a0). Written every in-game client frame, before the HUD reads them.
    /// A host without a camera source leaves them unset.</summary>
    void GetView(LuiCodCgame cg) { }
}

/// <summary>matchScoreBoardData[lcn] (t6mp 01149dc8, 0x34e dwords each): the scoreboard the cgame keeps from the server's
/// scoreboard messages. The fields the HUD reads.</summary>
internal sealed partial class LuiCodMatchScoreBoard
{
    public readonly int[] scoreboardColumnTypes = new int[5];   // +0x000
    public int numClients;                                      // +0x104
    public readonly long[] leagueTeamIDs = new long[10];        // +0x110 (8 bytes per team)
    public readonly int[] teamScores = new int[10];             // +0x160
}

internal sealed partial class LuiCodEngine
{
    /// <summary>matchScoreBoardData (t6mp 01149dc8), one per local client (PC: 1). CG_SetNextSnapClients
    /// publishes the hydrated client scores, match-state column types and reliable-command team scores.</summary>
    public readonly LuiCodMatchScoreBoard[] matchScoreBoardData = [new()];

    /// <summary>cgArray (t6mp 0113f18c): allocated with the per-local-client memory; NULL on the front end.</summary>
    public LuiCodCgame? cgArray;

    /// <summary>cgsArray (t6mp 0113f168): allocated with the per-local-client memory; NULL on the front end.</summary>
    public LuiCodCgs? cgsArray;
}
