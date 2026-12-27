using System.Numerics;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodEngine
{
    public byte demoCameraInitialized; // 031a4a04, Demo camera owner 004cc8f0
    public int demoCameraMode; // *(031a4a00)+0xd4c00; free=1, third-person=2
    /// <summary>playerKeys[0].locSelInputState (0 = NONE, 1 = CONFIRM, 2 = YAW, 3 = CANCEL).</summary>
    public int locSelInputState;
}

// ============================================================================
// The cgame fields the LUI compass (Lui/LuiElementCompass.cs) reads, with the t6mp offsets its readers use (see
// LuiCodCgame.cs for the model's rules: a field the host's game does not source keeps its zeroed value and is read
// through LuiCodCgame.Read, which reports it once).
// ============================================================================

internal sealed partial class LuiCodPlayerState
{
    public readonly float[] origin = new float[3];   // +0x28
    public int weaponstate;                          // +0x1d0
    public int iCompassPlayerInfo;                   // +0x4a4 (compressed nearby-player compass info)
    public int radarEnabled;                         // +0x4a8
    public int locationSelectionInfo;                // +0x4b0
    public int locationSelectionType;                // +0x4b4
    public readonly uint[] perks = new uint[2];      // +0x548 (perk n: perks[n >> 5] bit n & 31)
    public int compassPlayerInfo;                    // +0x5d8 (the incoming artillery / mortar bits)

    void CopyCompassFrom(LuiCodPlayerState o)
    {
        o.origin.CopyTo(origin, 0);
        weaponstate = o.weaponstate;
        iCompassPlayerInfo = o.iCompassPlayerInfo;
        radarEnabled = o.radarEnabled;
        satelliteTypeEnabled = o.satelliteTypeEnabled;
        locationSelectionInfo = o.locationSelectionInfo;
        locationSelectionType = o.locationSelectionType;
        o.perks.CopyTo(perks, 0);
        compassPlayerInfo = o.compassPlayerInfo;
    }
}

internal sealed partial class LuiCodCgame
{
    /// <summary>cg.predictedPlayerState (+0x480a8): the fields the compass reads (the view angles are
    /// <see cref="predictedViewAngles"/>).</summary>
    public readonly LuiCodPlayerState predictedPlayerState = new();

    public readonly float[] refdefVieworg = new float[3];      // +0x4d8c4 (refdef.vieworg)
    // refdef.worldFogMode, the active world fog bank mask (t6zm cg +0x64632): R_InitModifierVolumes 0x0088de70 sets 1;
    // CScr_SetWorldFogActiveBank 0x004911d0 (setworldfogactivebank) and CG_ServerCommand 'r' replace it.
    public ushort refdefWorldFogMode = 1;
    public float playerYaw;                                    // +0x4acd0 (the local player's yaw the compass arrow uses)
    public readonly float[] refdefViewAngles = new float[3];   // +0x648f0
    public byte colorBlindAssist;                              // +0x686d4
    public float compassNorthYaw;                              // +0x69838
    public readonly float[] compassNorth = new float[2];       // +0x6983c
    public uint compassMapMaterial;                            // +0x69844 (Material*, a zone address)
    public uint compassMapScrambledMaterial;                   // +0x69848
    public readonly float[] compassMapUpperLeft = new float[2]; // +0x6984c
    public readonly float[] compassMapWorldSize = new float[2]; // +0x69854
    public int compassFadeTime;                                // +0x69868

    /// <summary>+0x695b4: CG_Init sets it to 1 (t6mp 00506c65); nothing else in the image writes it. The port's cgame
    /// object stands for an initialised cgame, so it starts at 1.</summary>
    public int drawHud = 1;

    public int gpsJammerFadeStartTime;                         // +0x695e8
    public int hasLocalRadar;                                  // +0x81e40
    public readonly float[] localRadarPos = new float[2];       // +0x81e44; client script writes XY, discards Z
    public int globalScramblerActive;                          // +0x81e50
    public float scramblerEnemyAlpha;                          // +0x81e54
    public readonly int[] compassScramblerHandles = new int[16];   // +0x81e68.. (CompassScrambler.handle, +0xc)
    public readonly float[] compassScramblerPos = new float[32];   // +0x81e60.. (CompassScrambler.pos XY per slot)

    // Scorestreak location-selector client state (cg.selectedLocation, cg.selectedLocations[3], cg.selectedYaw, cg.lastTimeSelected).
    public readonly float[] selectedLocation = [0.5f, 0.5f];
    public readonly Vector2[] selectedLocations = [new(-1f, -1f), new(-1f, -1f), new(-1f, -1f)];
    public Vector3 selectedYaw = Vector3.UnitX;
    public int lastTimeSelected;

    public void ResetLocationSelection()
    {
        selectedLocation[0] = 0.5f;
        selectedLocation[1] = 0.5f;
        for (int i = 0; i < selectedLocations.Length; ++i)
            selectedLocations[i] = new(-1f, -1f);
        selectedYaw = Vector3.UnitX;
        lastTimeSelected = 0;
    }
}
