namespace T6.Content.LuiCod;

// cg_t members the client script builtins write (the game's T6Client*Builtins). Each lists its retail readers.
internal sealed partial class LuiCodCgame
{
    /// <summary>cg.clientObjectives (objective_t[32], cg + 0x68f60): the objectives client scripts own
    /// (CScr_Objective_* 007cc6b0 ...). Readers: the compass (LUIElement_Compass_Objectives 0087adf0 draws those in
    /// state 1 through objectiveMapInfo[32 + i] (004b4690); the builtins keep <see cref="localObjectiveStates_desc"/>
    /// equal to these states). objective_seticon stores its Material in each objective's icon (+0x1c).</summary>
    public readonly LuiCodObjective[] clientObjectives = Create<LuiCodObjective>(32);

    /// <summary>cg.ambientRoomOverride (cg + 0x87658): the SND hash of the ambient room forceambientroom selects, 0 for
    /// none. Reader: the ambient room pick of CG_SoundUpdateAmbient (recovered cg_sound.cpp 1156), which also clears
    /// it (CG_SoundInitAmbientColliders 0049f400 clears it; T6ClientSoundAmbient.cs).</summary>
    public uint ambientRoomOverride;

    /// <summary>cg.ambientPackageOverride (the word after ambientRoomOverride): the SND hash forceambientpackage selects.
    /// Reader: CG_SoundAmbientCheckOverrides (0049f820). CG_SoundInitAmbientColliders leaves it.</summary>
    public uint ambientPackageOverride;

    /// <summary>cg.cameraData.scriptExtraCam.entNum[4] (0x3ff: none; CG_Init and CG_MapRestart 004959b0 set them) and
    /// .multiCamRequest. Readers: the extra camera views of cg_camera.cpp (recovered 1412, 2818); the port has no
    /// extra camera.</summary>
    public readonly int[] scriptExtraCamEntNum = [0x3ff, 0x3ff, 0x3ff, 0x3ff];
    public bool scriptExtraCamMultiCamRequest;
}

internal static partial class LuiCod
{
    /// <summary>The call CScr_SetTeamFlagAsAway (t6mp 007ce630) and CScr_SetFlagAsAway (007cefd0) end with: the CTF
    /// carrier HUD update, forced (0069b790(controller, 1)).</summary>
    internal static void CG_FlagAwayChanged(int controllerIndex) => LUIX_HUD_CheckCTFCarriers(controllerIndex, true);
}
