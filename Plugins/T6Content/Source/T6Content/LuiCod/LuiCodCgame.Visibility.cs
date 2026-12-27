namespace T6.Content.LuiCod;

// ============================================================================
// The cgame fields the per-frame visibility-bit computation (t6mp 006ad2f0, LuiCodVisibilityBits.cs) and the scene
// filter bindings read, with their t6mp offsets. See LuiCodCgame.cs for the model's rules (a field the host's game
// does not provide keeps its zeroed value and is named in cg.Unsourced).
// ============================================================================

internal sealed partial class LuiCodClientInfo
{
    /// <summary>+0x65c: the per-client UI visibility flags the server sends with the client's info (bits 0..3 of the
    /// visibility word: BIT_HUD_VISIBLE, BIT_G_COMPASS_SHOW_ENEMIES, BIT_RADAR_CLIENT, BIT_NEMESIS_KILLCAM; the
    /// gametype scripts' setclientuivisibilityflag).</summary>
    public uint uiVisibilityFlags;
}

internal sealed partial class LuiCodPlayerState
{
    public byte thirdPerson_desc;   // +0x84 (a byte 0043f000 ORs with cg +0x4809c: the third-person view)
    public float fWeaponPosFrac;    // +0x1e0
    public float float5dc_desc;     // +0x5dc (the float 004e14a0 compares against 0.25)
}

internal sealed partial class LuiCodCgame
{
    /// <summary>+0x68958: the level's UI visibility word (from the client's 01226cf4, the server's value the snapshot
    /// / gamestate parse writes; CG_Init copies it at 00507314): shifted into the visibility bits 4.. .</summary>
    public uint serverVisibilityBits;
    public byte renderingThirdPerson_desc;   // +0x4809c
    public bool positionToAds;              // playerEntity.bPositionToADS (+0x4ae38)
    public uint weaponSelect_desc;           // +0x69674 (the weapon 006ad2f0 tests before ps->weapon)
    public uint shellShockParms_desc;        // +0x6988c (a pointer; +0x10 == 1 marks a flash)
    public int shellShockStartTime_desc;     // +0x69890
    public int shellShockDuration_desc;      // +0x69894
    public int extraCam81e20_desc;           // +0x81e20
    public int extraCam81e24_desc;           // +0x81e24
    public readonly int[] localObjectiveStates_desc = new int[32];   // +0x68f60 (the cgame's local objectives, 0x30 each: state)

    // The scene filter passes (cg +0x8122c .. ; [8 filters][4 passes]; the HUD's Lua sets pass 0).
    public readonly bool[] genericFilterPassEnabled = new bool[8 * 4];       // +0x8122c
    public readonly uint[] genericFilterPassMaterial = new uint[8 * 4];      // +0x8124c
    public readonly int[] genericFilterPassTarget = new int[8 * 4];          // +0x812cc
    public readonly int[] genericFilterPassSampler0 = new int[8 * 4];        // +0x8134c
    public readonly int[] genericFilterPassSampler1 = new int[8 * 4];        // +0x813cc
    public readonly float[] genericFilterPassParam = new float[8 * 4 * 16];  // +0x8144c
}

internal sealed partial class LuiCodEngine
{
    /// <summary>t6mp 029862a8: the visibility bits forced by the console (004dd7a0, from the command 008a7280), ORed
    /// into the computed word every frame. The port registers no such command: 0.</summary>
    public readonly ulong[] visibilityBitsForced = new ulong[4];
}
