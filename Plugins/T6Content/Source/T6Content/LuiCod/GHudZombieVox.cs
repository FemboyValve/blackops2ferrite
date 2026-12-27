namespace T6.Content.LuiCod;

internal sealed partial class LuiCodClientInfo
{
    public int turnedHumanTime;     // clientInfo_t, copied from clientState_s +0x78 in CG_SetNextSnap (cg_snapshot_mp.cpp:422-426)
}

internal sealed partial class LuiCodCgameHudState
{
    /// <summary>CG_StopZombieVoxSounds(localClientNum, clientIndex's centity) (t6mp 0049fc40, cg_sound.cpp:1731): CG_SetNextSnap
    /// calls it when a client's turnedHumanTime changes (cg_snapshot_mp.cpp:427-432). The sound owner stops the two zombie
    /// sprint vocal aliases on that entity.</summary>
    internal Action<int, int>? StopZombieVoxSounds { get; set; }
}
