using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the session / game-mode queries and the gametype-setting builtins of common_functions, transcribed from
// t6mp over the host's engine state (IGscHost.sSessionModeState 02562ac4, sGameModeState 02560890, GametypeSettings).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    const int DDL_FLOAT_TYPE = 5, DDL_FIXEDPOINT_TYPE = 6;

    static void RegisterSession()
    {
        // t6zm 0083bd30: push 1; push SCRIPTINSTANCE_SERVER; Scr_AddInt; ret.
        GscNatives.Register(0x0083bd30, (GscBuiltinFunction)(inst => Scr_AddInt(inst, 1)));
        GscNatives.Register(0x00841bd0, GScr_SessionModeIsOnlineGame);
        GscNatives.Register(0x00841bf0, GScr_SessionModeIsPrivateOnlineGame);
        GscNatives.Register(0x00841c10, GScr_SessionModeIsPrivate);
        GscNatives.Register(0x00841c30, GScr_SessionModeIsSystemlink);
        GscNatives.Register(0x00841c50, GScr_GameModeIsMode);
        GscNatives.Register(0x00841ca0, GScr_GameModeIsUsingXP);
        GscNatives.Register(0x00841cc0, GScr_GameModeIsUsingStats);
        GscNatives.Register(0x0083d7e0, GScr_GetGametypeSetting);
        GscNatives.Register(0x0083d850, GScr_SetGametypeSetting);
    }

    static IGscHost EngineHost(GscInstance inst, uint address) =>
        inst.host ?? throw new GscTrapException(address, "session builtins: no IGscHost attached (engine state)");

    // ===== t6mp 0064a740: Com_SessionMode_IsMode(mode): (1 << mode) & sSessionModeState (shl: count mod 32) =====
    static bool Com_SessionMode_IsMode(GscInstance inst, int mode) =>
        (EngineHost(inst, 0x0064a740).sSessionModeState & (1u << (mode & 0x1f))) != 0;

    // ===== t6mp 005b44c0: Com_GameMode_IsMode(mode): (1 << mode) & sGameModeState =====
    static bool Com_GameMode_IsMode(GscInstance inst, int mode) =>
        (EngineHost(inst, 0x005b44c0).sGameModeState & (1u << (mode & 0x1f))) != 0;

    // ===== t6mp 00841bd0: GScr_SessionModeIsOnlineGame =====  Com_SessionMode_IsOnlineGame (0043e970): bit 2.
    static void GScr_SessionModeIsOnlineGame(GscInstance inst) =>
        Scr_AddInt(inst, ((EngineHost(inst, 0x0043e970).sSessionModeState >> 2) & 1) != 0 ? 1 : 0);

    // ===== t6mp 00841bf0: GScr_SessionModeIsPrivateOnlineGame =====
    // Com_SessionMode_IsPrivateOnlineGame (0052f750): bit 2 clear: false; else bit 3.
    static void GScr_SessionModeIsPrivateOnlineGame(GscInstance inst)
    {
        uint state = EngineHost(inst, 0x0052f750).sSessionModeState & 0xff;
        Scr_AddInt(inst, (state & 4) != 0 && ((state >> 3) & 1) != 0 ? 1 : 0);
    }

    // ===== t6mp 00841c10: GScr_SessionModeIsPrivate =====  Com_SessionMode_IsMode(3).
    static void GScr_SessionModeIsPrivate(GscInstance inst) => Scr_AddInt(inst, Com_SessionMode_IsMode(inst, 3) ? 1 : 0);

    // ===== t6mp 00841c30: GScr_SessionModeIsSystemlink =====  Com_SessionMode_IsMode(1).
    static void GScr_SessionModeIsSystemlink(GscInstance inst) => Scr_AddInt(inst, Com_SessionMode_IsMode(inst, 1) ? 1 : 0);

    // ===== t6mp 00841c50: GScr_GameModeIsMode =====
    // mode = Scr_GetInt(0); outside 0..7: Scr_Error va("GameModeIsMode: Invalid argument %i. Not a valid gamemode\n")
    // (retail carries on when it returns); Com_GameMode_IsMode(mode).
    static void GScr_GameModeIsMode(GscInstance inst)
    {
        int mode = Scr_GetInt(inst, 0);
        if (mode < 0 || mode >= 8)
            Scr_Error(inst, GscFormat.va("GameModeIsMode: Invalid argument %i. Not a valid gamemode\n", mode), false);
        Scr_AddInt(inst, Com_GameMode_IsMode(inst, mode) ? 1 : 0);
    }

    // ===== t6mp 00841ca0: GScr_GameModeIsUsingXP =====  Com_GameMode_IsUsingXP (006b9370): bit 0.
    static void GScr_GameModeIsUsingXP(GscInstance inst) =>
        Scr_AddInt(inst, (EngineHost(inst, 0x006b9370).sGameModeState & 1) != 0 ? 1 : 0);

    // ===== t6mp 00841cc0: GScr_GameModeIsUsingStats =====  Com_GameMode_IsUsingStats (00503640): bits 0 or 6 (0x41).
    static void GScr_GameModeIsUsingStats(GscInstance inst) =>
        Scr_AddInt(inst, (EngineHost(inst, 0x00503640).sGameModeState & 0x41) != 0 ? 1 : 0);

    // ===== t6mp 0083d7e0: GScr_GetGametypeSetting =====
    // name = Scr_GetString(0); Com_GametypeSettings_GetMemberType (0061dae0): -1 pushes nothing (undefined); FLOAT (5)
    // or FIXEDPOINT (6): Scr_AddFloat(Com_GametypeSettings_GetFloat(name, 0)) (0064c810); else
    // Scr_AddInt(Com_GametypeSettings_GetUInt(name, 0)) (00444340).
    static void GScr_GetGametypeSetting(GscInstance inst)
    {
        byte[] name = Scr_GetString(inst, 0).ToArray();
        LuiCod.ComGametypeSettings settings = EngineHost(inst, 0x0061dae0).GametypeSettings;
        int type = settings.Com_GametypeSettings_GetMemberType(name);
        if (type == -1)
            return;
        if (type == DDL_FLOAT_TYPE || type == DDL_FIXEDPOINT_TYPE)
            Scr_AddFloat(inst, settings.Com_GametypeSettings_GetFloat(name, false));
        else
            Scr_AddInt(inst, unchecked((int)settings.Com_GametypeSettings_GetUInt(name, false)));
    }

    // ===== t6mp 0083d850: GScr_SetGametypeSetting =====
    // (name, value): member type -1: nothing. FLOAT / FIXEDPOINT: Scr_GetFloat(1) twice (the first discarded),
    // Com_GametypeSettings_SetFloat(name, (float)value) (00487470); else Com_GametypeSettings_SetUInt(name,
    // Scr_GetInt(1)) (006aca40).
    static void GScr_SetGametypeSetting(GscInstance inst)
    {
        byte[] name = Scr_GetString(inst, 0).ToArray();
        LuiCod.ComGametypeSettings settings = EngineHost(inst, 0x0061dae0).GametypeSettings;
        int type = settings.Com_GametypeSettings_GetMemberType(name);
        if (type == -1)
            return;
        if (type == DDL_FLOAT_TYPE || type == DDL_FIXEDPOINT_TYPE)
        {
            Scr_GetFloat(inst, 1);
            settings.Com_GametypeSettings_SetFloat(name, (float)Scr_GetFloat(inst, 1));
        }
        else
        {
            settings.Com_GametypeSettings_SetUInt(name, Scr_GetInt(inst, 1));
        }
    }
}
