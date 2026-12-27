namespace T6.Game;

// ============================================================================
// The spawn system's globals in retail layout (g_spawnsystem_mp, Docs/T6SpawnSystem.md). t6mp keeps one SpawnSystem_t
// at 02431268 (0x4683c bytes; the types are the PDB-exact SpawnSystem_t of the dedicated server's header, and t6mp's
// addresses agree: SpawnSystem_Init 0067ef70 zeroes spawnPoints 02432ed0 = +0x1c68 x 0x9600, influencers 024404dc =
// +0xf274 x 0x9080, sortedInfluencers 0244955c = +0x182f4 x 0x440, demoClientBuffer 0244bb2c = +0x1a8c4 x 0x2bf20,
// demoClientBufferPos 02477a4c = +0x467e4 x 0x48, influencerPresets 0243c4dc = +0xb274 x 0x4000, clientData
// 024499b4 = +0x1874c x 0x318). The block is mapped at its t6mp address inside the game's address space so every
// pointer member (SpawnInfluencer.preset, sortedInfluencers[]) holds the same value retail holds.
//
// Three more globals live next to it in t6mp's .data/.bss and are constants for the whole run (no code writes them):
// g_sortAxis 02477ae0 (0: the spawn points and influencers are sorted along X) and g_legacySpawnPointRaiseHeight
// 02477ae4 (0.0).
// ============================================================================

/// <summary>Offsets inside SpawnSystem_t (the block starts at <see cref="Base"/>).</summary>
internal static class SS
{
    public const uint Base = 0x02431268;
    public const int Size = 0x4683c;

    public const int MAX_SPAWN_POINTS = 200;
    public const int MAX_INFLUENCERS = 272;
    public const int MAX_PRESETS = 256;
    public const int MAX_TEAMS = 9;

    // SortedPointArray sortedTeamSpawnPoints[9] (0x328 each: int spawnPointsByIndex[200], int count, int sortTime)
    public const int SortedStride = 0x328;
    public const int Sorted_count = 0x320;
    public const int Sorted_sortTime = 0x324;

    // SpawnPoint spawnPoints[200] (0xc0 each)
    public const int SpawnPoints = 0x1c68;
    public const int SpawnPointStride = 0xc0;
    public const int SP_origin = 0x00, SP_weight = 0x0c, SP_baseWeight = 0x30, SP_entNum = 0x54, SP_teamMask = 0x58,
        SP_yaw = 0x5c, SP_id = 0x60, SP_orderNum = 0x64, SP_dangerous = 0x68, SP_dangerTimestamp = 0x6c,
        SP_scoreCullTime = 0x90, SP_losCheckPos = 0xb4;

    public const int spawnPointCount = 0xb268;
    public const int spawnPointsArchived = 0xb26c;
    public const int influencerPresetCount = 0xb270;

    // SpawnInfluencerPreset influencerPresets[256] (0x40 each)
    public const int Presets = 0xb274;
    public const int PresetStride = 0x40;
    public const int PR_description = 0x00, PR_index = 0x20, PR_type = 0x24, PR_shape = 0x28, PR_radius = 0x2c,
        PR_originalLength = 0x30, PR_score = 0x34, PR_score_curve = 0x38, PR_markDangerous = 0x3c;

    // SpawnInfluencer influencers[272] (0x88 each)
    public const int Influencers = 0xf274;
    public const int InfluencerStride = 0x88;
    public const int IN_used = 0x00, IN_active = 0x01, IN_archived = 0x02, IN_influencerInstanceId = 0x04,
        IN_debugEntityNum = 0x08, IN_expireTime = 0x0c, IN_disableTime = 0x10, IN_teamMask = 0x14, IN_entity = 0x18,
        IN_preset = 0x1c, IN_boundingRadius = 0x20, IN_bounds = 0x24, IN_length = 0x2c, IN_origin = 0x30,
        IN_forward = 0x3c, IN_up = 0x48, IN_quat = 0x54, IN_worldQuat = 0x64, IN_midPoint = 0x74,
        IN_lastUpdateTime = 0x80, IN_lastScore = 0x84;

    public const int InfluencersEnd = Influencers + MAX_INFLUENCERS * InfluencerStride;   // 0x182f4

    public const int sortedInfluencers = 0x182f4;   // SpawnInfluencer *[272]
    public const int sortedInfluencerCount = 0x18734;
    public const int lastInfluencerSortTime = 0x18738;
    public const int debugMode = 0x1873c;
    public const int debugHighlightedSpawnPoint = 0x18740;
    public const int spawnInstanceCount = 0x18744;
    public const int influencerInstanceCount = 0x18748;

    // SpawnClientData clientData[18] (0x2c each)
    public const int ClientData = 0x1874c;
    public const int ClientDataStride = 0x2c;
    public const int CD_lastSpawnInstanceId = 0x00, CD_lastSpawnId = 0x04, CD_lastSpawnTime = 0x08, CD_flags = 0x0c,
        CD_pointTeam = 0x10, CD_influencerTeam = 0x14, CD_numInfluencers = 0x18, CD_numPresets = 0x1c,
        CD_numSpawnPoints = 0x20, CD_numClients = 0x24, CD_clientPosDataArchived = 0x28;

    // SpawnClientPosData clientsPosArchive[18][18] (0x18 each)
    public const int ClientsPosArchive = 0x18a64;
    public const int PosDataStride = 0x18;
    public const int PD_active = 0x00, PD_origin = 0x04, PD_yaw = 0x10, PD_team = 0x14;

    public const int demoClientBuffer = 0x1a8c4;       // uchar [18][10000]
    public const int demoClientBufferPos = 0x467e4;    // int [18]
    public const int demoRecordingEnabled = 0x4682c;
    public const int demoBytesWritten = 0x46830;
    public const int lastSpawnPointId = 0x46834;
    public const int spawnPointIdShift = 0x46838;

    // eInfluencerType
    public const int INFLUENCER_TYPE_NORMAL = 0, INFLUENCER_TYPE_PLAYER = 1, INFLUENCER_TYPE_WEAPON = 2,
        INFLUENCER_TYPE_DOG = 3, INFLUENCER_TYPE_VEHICLE = 4, INFLUENCER_TYPE_SQUAD = 5, INFLUENCER_TYPE_GAME_MODE = 6,
        INFLUENCER_TYPE_ENEMY_SPAWNED = 7, INFLUENCER_TYPE_UNUSED = 8;
    // eInfluencerShape
    public const int INFLUENCER_SHAPE_SPHERE = 0, INFLUENCER_SHAPE_CYLINDER = 1, INFLUENCER_SHAPE_BOX = 2;
    // eInfluencerScoreCurve
    public const int INFLUENCER_SC_CONSTANT = 0, INFLUENCER_SC_LINEAR = 1, INFLUENCER_SC_STEEP = 2,
        INFLUENCER_SC_INVERSE_LINEAR = 3, INFLUENCER_SC_NEGATIVE_TO_POSITIVE = 4;
    // eSpawnSystemDebugMode
    public const int SS_DEBUG_OFF = 0, SS_DEBUG_LIVE = 1, SS_DEBUG_ARCHIVE_LOADING = 2, SS_DEBUG_ARCHIVE_VIEW = 3;

    /// <summary>g_sortAxis (t6mp 02477ae0): never written, 0.</summary>
    public const int g_sortAxis = 0;
    /// <summary>g_legacySpawnPointRaiseHeight (t6mp 02477ae4): never written, 0.0.</summary>
    public const float g_legacySpawnPointRaiseHeight = 0.0f;
}
