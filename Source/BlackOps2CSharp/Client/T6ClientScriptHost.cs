using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed class T6ClientScriptHost(T6ClientScriptRuntime runtime, T6ServerEnvironment env) : IGscHost
{
    internal T6ClientScriptRuntime Runtime => runtime;
    public int Sys_Milliseconds() => env.Sys_Milliseconds();
    public uint timeGetTime() => env.timeGetTime();
    public int levelTime => runtime.ScriptLevelTime;
    public bool com_sv_running => Dvars.Dvar_GetBool(env.Dvars.Dvar_FindVar("sv_running"));
    public bool Demo_IsPlaying() => false;
    public void Com_PrintMessage(int channel, string text, int type) => env.Print(channel, text, type);
    public string XAnimGetAnimName(uint anims, int index) => runtime.World.XAnimGetAnimName(anims, index);
    public int primaryLocalClient => runtime.LocalClientNum;
    public Dvars Dvars => env.Dvars;
    public uint sSessionModeState => env.SessionModeState();
    public uint sGameModeState => env.GameModeState();
    public ComGametypeSettings GametypeSettings => env.GametypeSettings;
    public T6.Content.Ui.T6StringTable StringTable_GetAsset(string name) => env.StringTable_GetAsset(name);
    public T6.Content.Ui.T6StringTable BG_GetCoreAsset(int index) => env.BG_GetCoreAsset(index);
    public string Scr_ConstructMessageString(int first, int last, string context, uint limit) =>
        runtime.World.ConstructMessageString(runtime.Instance, first, last, context, limit);
    public void Scr_GetObjectField(GscInstance instance, uint classnum, int entnum, int offset) =>
        throw new GscTrapException(0x0053d270, "Server object field requested from the cgame script host");
    public bool Scr_SetObjectField(GscInstance instance, uint classnum, int entnum, int offset) =>
        throw new GscTrapException(0x0053d270, "Server object field requested from the cgame script host");
    public void CScr_GetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset)
    {
        runtime.World.RequireGameplayPhase();
        runtime.World.GetEntityField(instance, classnum, entnum, clientNum, offset);
    }
    public bool CScr_SetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset)
    {
        runtime.World.RequireGameplayPhase();
        return runtime.World.SetEntityField(instance, classnum, entnum, clientNum, offset);
    }
}
