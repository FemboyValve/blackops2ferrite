using T6.Content.LuiCod;

namespace T6.Content.Gsc;

// ============================================================================
// IGscHost: the engine around the GSC VM (Docs/T6GscVmContract.md, "Engine seam"; owned by lane D, other lanes ask the
// contract owner to add a member). Every member names the t6mp code it stands for: the VM calls it exactly where retail
// calls that code, and the host answers with the engine's state (the game module, or a test host).
// ============================================================================

internal interface IGscHost
{
    /// <summary>Sys_Milliseconds (t6mp 005bd480: timeGetTime - the first call's timeGetTime): the VM stamps
    /// gScrVmGlob.starttime with it (Scr_ExecThread, VM_Resume, the waits).</summary>
    int Sys_Milliseconds();

    /// <summary>timeGetTime (t6mp 00536be0, the import): Scr_IncTime's gScrNextElapsedTime and VM_Resume's realwait
    /// countdown.</summary>
    uint timeGetTime();

    /// <summary>level.time (t6mp 02367318, the server game's level_locals_t): OP_GetTime pushes it on both
    /// instances; gettime reads it.</summary>
    int levelTime { get; }

    /// <summary>The com_sv_running dvar (the linker's and the VM's server-running tests). Retail SV_SpawnServer sets it
    /// before G_InitGame loads the server scripts.</summary>
    bool com_sv_running { get; }

    /// <summary>Demo playback (the port plays no demos: false until demos are ported).</summary>
    bool Demo_IsPlaying();

    /// <summary>The print sink (Com_PrintMessage: retail prints to the console channels; the host logs).</summary>
    void Com_PrintMessage(int channel, string text, int type);

    /// <summary>XAnimGetAnimName of the XAnim precache (anims, index): answered by the animation lane when XAnim is
    /// transcribed; until then the host traps with the t6mp address.</summary>
    string XAnimGetAnimName(uint anims, int index);

    /// <summary>The primary local client (t6mp 006b40f0: [00d52b40]): OP_Object's and the server notify helpers'
    /// LocalClientNum.</summary>
    int primaryLocalClient { get; }

    /// <summary>The dvar system the GetDvar* opcodes read (dvar.obj: Dvar_FindVar t6mp 0042d410, Dvar_FindMalleableVar
    /// 005afaf0).</summary>
    Dvars Dvars { get; }

    /// <summary>sSessionModeState (t6mp 02562ac4, com_sessionmodes): bit 0 offline, 1 system link, 2 online, 3 private,
    /// 4 zombies. The session builtins test its bits exactly as Com_SessionMode_IsMode (0064a740),
    /// Com_SessionMode_IsOnlineGame (0043e970) and Com_SessionMode_IsPrivateOnlineGame (0052f750) do.</summary>
    uint sSessionModeState { get; }

    /// <summary>sGameModeState (t6mp 02560890, com_gamemodes): bit n = game mode n (Com_GameMode_IsMode 005b44c0,
    /// Com_GameMode_IsUsingXP 006b9370: bit 0, Com_GameMode_IsUsingStats 00503640: bits 0 or 6).</summary>
    uint sGameModeState { get; }

    /// <summary>The gametype settings (t6mp 02560898..02562210, com_gametypesettings) the getgametypesetting /
    /// setgametypesetting builtins read and write.</summary>
    ComGametypeSettings GametypeSettings { get; }

    /// <summary>Scr_ConstructMessageString (t6mp 00475cb0, server 005cd970): the text of parameters first..last as a
    /// message (istrings by reference with their 0x14/0x15 markers, player names, strings with the escape and
    /// localization checks), at most stringLimit - 1 bytes; errorContext names the caller in its errors. It reads
    /// player entities and the loc_warnings dvars, so the game module answers it. Returns the text (Latin-1, no NUL).
    /// </summary>
    string Scr_ConstructMessageString(int first, int last, string errorContext, uint stringLimit);

    /// <summary>StringTable_GetAsset_FastFile (t6mp 00519f20: the 16-entry cache over DB_FindXAssetHeader; a missing
    /// table is the default stub, never NULL): the tablelookup builtins' table by name.</summary>
    T6.Content.Ui.T6StringTable StringTable_GetAsset(string name);

    /// <summary>The core asset cache (t6mp s_coreAssets 029fbe28, 17 entries over s_coreAssetNames 00d63370; an empty
    /// entry is filled by StringTable_GetAsset_FastFile): the tablelookup builtins' table by core asset index, 0..16.
    /// </summary>
    T6.Content.Ui.T6StringTable BG_GetCoreAsset(int index);

    /// <summary>The server's native object field getter (t6mp 0053d270 Scr_GetObjectField(classnum, entnum, offset)):
    /// pushes the field's value with the Scr_Add* API on instance 0 (GetEntityFieldValue collects it).</summary>
    void Scr_GetObjectField(GscInstance inst, uint classnum, int entnum, int offset);

    /// <summary>The client's native entity field getter (t6mp 0042f170 (classnum, entnum, clientNum, offset)).</summary>
    void CScr_GetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset);

    /// <summary>The server's native object field setter (t6mp: Scr_SetObjectField(classnum, entnum, offset), the value
    /// is the VM's top with outparamcount 1): true when the field took it.</summary>
    bool Scr_SetObjectField(GscInstance inst, uint classnum, int entnum, int offset);

    /// <summary>The client's native entity field setter (classnum, entnum, clientNum, offset).</summary>
    bool CScr_SetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset);
}
