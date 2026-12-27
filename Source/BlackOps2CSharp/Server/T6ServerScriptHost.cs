using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// IGscHost for the server script instance: the engine state the GSC VM reads (Docs/T6GscVmContract.md, "Engine
// seam"), answered from the server game and its environment.
// ============================================================================

internal sealed class T6ServerScriptHost(T6ServerGame game, T6ServerEnvironment env) : IGscHost
{
    public int Sys_Milliseconds() => env.Sys_Milliseconds();
    public uint timeGetTime() => env.timeGetTime();

    /// <summary>level.time (t6mp 02367318).</summary>
    public int levelTime => game.level_time;

    /// <summary>com_sv_running: the sv_running dvar (SV_Startup sets it before G_InitGame loads the scripts).</summary>
    public bool com_sv_running => Dvars.Dvar_GetBool(env.Dvars.Dvar_FindVar("sv_running"));

    /// <summary>The port plays no demos.</summary>
    public bool Demo_IsPlaying() => false;

    public void Com_PrintMessage(int channel, string text, int type) => env.Print(channel, text, type);

    public string XAnimGetAnimName(uint anims, int index) =>
        throw new GscTrapException(0x004d1120, "XAnimGetAnimName: XAnim is G6");

    /// <summary>primaryLocalClient (t6mp [00d52b40]): the listen server's local client 0.</summary>
    public int primaryLocalClient => 0;

    public Dvars Dvars => env.Dvars;

    public uint sSessionModeState => env.SessionModeState();
    public uint sGameModeState => env.GameModeState();
    public ComGametypeSettings GametypeSettings => env.GametypeSettings;
    public T6.Content.Ui.T6StringTable StringTable_GetAsset(string name) => env.StringTable_GetAsset(name);
    public T6.Content.Ui.T6StringTable BG_GetCoreAsset(int index) => env.BG_GetCoreAsset(index);

    /// <summary>Scr_ConstructMessageString (t6mp 00475cb0): the game's (GMessageString.cs).</summary>
    public string Scr_ConstructMessageString(int first, int last, string errorContext, uint stringLimit) =>
        game.Scr_ConstructMessageString(first, last, errorContext, stringLimit);

    public void Scr_GetObjectField(GscInstance inst, uint classnum, int entnum, int offset) =>
        game.Scr_GetObjectField(classnum, entnum, offset);

    public bool Scr_SetObjectField(GscInstance inst, uint classnum, int entnum, int offset) =>
        game.Scr_SetObjectField(classnum, entnum, offset);

    public void CScr_GetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset) =>
        throw new GscTrapException(0x0042f170, "CScr_GetEntityField: the client script instance (the cgame) is not run yet");

    public bool CScr_SetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset) =>
        throw new GscTrapException(0x005e6610, "CScr_SetEntityField: the client script instance (the cgame) is not run yet");
}
