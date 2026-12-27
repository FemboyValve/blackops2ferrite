using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00826630: spawn(origin, angles [, name]) -- the player method (server PlayerCmd_spawn 005859d0) =====
    // The script spawns the player at the given origin and angles: ClientSpawn (which also changes the session state through the script's
    // sessionstate). The third parameter (the spawn point name of the reference's SpawnSystem_ArchiveManualSpawn) is not read by t6mp. In an online
    // session (sSessionModeState bit 2) with the server running, a player left in the playing state is recorded (MatchRecordSpawn 005efd90: an
    // online-only arm, a trap).
    void PlayerCmd_Spawn(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        float[] origin = new float[3], angles = new float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 0082668c 006be970
        GscVm.Scr_GetVector(inst, 1, angles);                                                   // 0082669a
        ApplyProfileSpawnFixture(ent, origin, angles);                                       // explicit authored benchmark selection only
        ClientSpawn(ent, origin, angles);                                                       // 008266aa 00696160
        if ((env_.SessionModeState() & 4) != 0 && DvarBool("com_sv_running")                    // 008266b2 0043e970, 008266c1 00478710
            && mem.I32(mem.U32(ent + GE.client) + GC.sess) == SESS_STATE_PLAYING)
            OnlineGap(0x005efd90, "MatchRecordSpawn: the online match recorder is not ported");
    }
}
