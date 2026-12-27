using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// LUI in the client frame (retail t6mp LUI_CoD.obj / LUI_CoD_Systems.obj): LUI_CoD_Layout and its per-root driver,
// LUI_CoD_UpdateSystems. C# transcription of the BlackOps2 reconstruction's modules/lui_pc/lui_client_hooks.cpp
// (unit S9-WIRE; t6mp addresses in every banner).
// ============================================================================

/// <summary>One entry of s_systemUpdateFunctions (t6mp 00d527d4): bool (*)(ControllerIndex_t).</summary>
internal delegate bool LuiSystemUpdateFn(int controllerIndex);

internal static partial class Lui
{
    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0067bc30: Com_LocalClient_LastInput_Get (lui.h's LUI_CoD_GetLocalClientMode_desc): `return [02560884 +
    // lc * 0x18]`, clientGameStates[lc].lastInput.
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_CoD_GetLocalClientMode_desc(int localClientNum) =>
        LuiCodEngine.Current.clientGameStates[localClientNum].lastInput;

    // =========================================================================================================
    // LUI_CoD_UpdateSystems (LUI_CoD_Systems.obj)
    // =========================================================================================================

    /// <summary>t6mp 02530fb8: one 64-bit pending mask per controller (descriptive name). Bit i is set by the
    /// system-refresh requests (LUI_CoD_SystemNeedsUpdate 005e7bf0) and cleared when system i's update returns
    /// true.</summary>
    public static readonly ulong[] LUI_CoD_systemUpdatePending_desc = new ulong[4];

    /// <summary>
    /// t6mp 00d527d4: s_systemUpdateFunctions, the seven per-system updates named by the request table 00d527b8:
    /// "party", "lobby", "theater", "game_options", "webmstreaming", "hud_refresh", "matchmaking_progress". The
    /// party / lobby (008787c0 / 00878870) and hud_refresh (00878740) bodies belong to the LuiCod layer, which
    /// installs them with <see cref="LUI_CoD_SetSystemUpdateFunction"/>; until then, and for the three the reference
    /// does not transcribe (theater 00878450, webmstreaming 008786a0, matchmaking_progress 00878060: Live session
    /// state, out of scope offline where no request bit is set), a set bit is a loud trap.
    /// </summary>
    static readonly LuiSystemUpdateFn[] s_systemUpdateFunctions =
    [
        c => LUI_CoD_SystemTrap("party", 0x008787c0),
        c => LUI_CoD_SystemTrap("lobby", 0x00878870),
        c => LUI_CoD_SystemTrap("theater", 0x00878450),
        LUI_CoD_UpdateGameOptions,
        c => LUI_CoD_SystemTrap("webmstreaming", 0x008786a0),
        c => LUI_CoD_SystemTrap("hud_refresh", 0x00878740),
        c => LUI_CoD_SystemTrap("matchmaking_progress", 0x00878060),
    ];

    static bool LUI_CoD_SystemTrap(string system, uint address) =>
        throw new HksTrapException(address, $"LUI system update \"{system}\" is not transcribed yet");

    /// <summary>Installs the body of system <paramref name="system"/> (0 party, 1 lobby, 5 hud_refresh) from the
    /// layer that transcribes it.</summary>
    public static void LUI_CoD_SetSystemUpdateFunction(int system, LuiSystemUpdateFn fn) => s_systemUpdateFunctions[system] = fn;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878660 (prototype LUI_CoD_UpdateGameOptions): the empty LUI event "game_options_update" on the
    // controller's root (LUI_BeginEvent / LUI_EndEvent); returns true whether or not the event began.
    // ---------------------------------------------------------------------------------------------------------
    static bool LUI_CoD_UpdateGameOptions(int controllerIndex)
    {
        if (LUI_BeginEvent(LUI_CoD_GetRootNameForController(controllerIndex), "game_options_update"u8, LUI_luaVM) != 0)
            LUI_EndEvent(LUI_luaVM);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0057bcc0: LUI_CoD_GetRootNameForController (lui_cod_t1.h): the full root on the frontend or when the
    // controller's root is inactive, else the controller's root.
    // ---------------------------------------------------------------------------------------------------------
    static ReadOnlySpan<byte> LUI_CoD_GetRootNameForController(int controllerIndex)
    {
        int i = LuiCod.LuiCod.LUI_CoD_isFrontend_desc || !LuiCod.LuiCod.LUI_CoD_rootActive(1 + controllerIndex)
            ? 0
            : 1 + controllerIndex;
        return CStr(LuiCod.LuiCod.LUI_CoD_rootName(i));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005c0230: LUI::LUI_CoD_UpdateSystems (the 7-entry loop, bit = 1 << i, the per-controller 64-bit mask,
    // the bit cleared only when the update returns true).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_UpdateSystems(int controllerIndex)
    {
        for (int i = 0; i < 7; ++i)
        {
            ulong bit = 1ul << i;
            if ((LUI_CoD_systemUpdatePending_desc[controllerIndex] & bit) != 0)
            {
                if (s_systemUpdateFunctions[i](controllerIndex))
                    LUI_CoD_systemUpdatePending_desc[controllerIndex] &= ~bit;
            }
        }
    }

    // t6mp 005e7bf0: LUI::LUI_CoD_SystemNeedsUpdate(ControllerIndex_t, LUISystem) (the pending mask |= 1 << system;
    // _allshl, so systems >= 64 set nothing).
    public static void LUI_CoD_SystemNeedsUpdate(int controllerIndex, int system) =>
        LUI_CoD_systemUpdatePending_desc[controllerIndex] |= (uint)system < 64 ? 1ul << system : 0ul;

    // =========================================================================================================
    // LUI_CoD_Layout (LUI_CoD.obj)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // LUI::LUI_CalculateTimeDelta (inlined twice in t6mp 0096e4d0): 0 when the previous time is negative or the
    // difference is not positive; otherwise lui_timescale times the difference (x87 FIMUL: the product of a float
    // and a 32-bit int, exact in double), truncated (_ftol2), at least 1.
    // ---------------------------------------------------------------------------------------------------------
    static int LUI_CalculateTimeDelta(int previous, int now)
    {
        if (previous < 0)
            return 0;
        int delta = now - previous;
        if (delta <= 0)
            return 0;
        int scaled = LUI_ftol2((double)Dvars.Dvar_GetFloat(Dvars.Current.lui_timescale) * (double)delta);
        if (scaled < 1)
            scaled = 1;
        return scaled;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e4d0: LUI::LUI_CoD_Layout(LocalClientNum_t, RootData *) (root in ESI):
    //   1. "process_events" on the root (LUI_BeginEvent) with immediate = true, LUI_EndEvent;
    //   2. under the LUI critical section: real time = Sys_Milliseconds, game time = cgArray->time when a cg exists
    //      and its nextSnap is set, else 0; on the root's first layout both "last" times are seeded with the current
    //      ones; the two scaled deltas, the new times stored, and LUI_Layout(lc, root name, gameDelta, realDelta).
    // ---------------------------------------------------------------------------------------------------------
    static void LUI_CoD_LayoutRoot(int localClientNum, uint root)
    {
        var mem = M;
        ReadOnlySpan<byte> rootName = CStr(root + LuiCod.LuiCod.RootData_name);
        using (Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiHksProcessEvents))
            if (LUI_BeginEvent(rootName, "process_events"u8, LUI_luaVM) != 0)
            {
                LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
                LUI_EndEvent(LUI_luaVM);
            }
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            int realTime = Sys_Milliseconds();
            int gameTime = 0;
            var host = RequireRenderHost();
            if (host.CgHasSnapshot)
                gameTime = host.CgTime;
            uint lastReal = root + LuiCod.LuiCod.RootData_lastRealTime;
            uint lastGame = root + LuiCod.LuiCod.RootData_lastGameTime;
            if (mem.I32(lastReal) == 0)
            {
                mem.W32(lastReal, realTime);
                mem.W32(lastGame, gameTime);
            }
            int gameDelta = LUI_CalculateTimeDelta(mem.I32(lastGame), gameTime);
            int realDelta = LUI_CalculateTimeDelta(mem.I32(lastReal), realTime);
            mem.W32(lastReal, realTime);
            mem.W32(lastGame, gameTime);
            using (Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiLayoutWalk))
                LUI_Layout(localClientNum, CStr(root + LuiCod.LuiCod.RootData_name), gameDelta, realDelta, LUI_luaVM);
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006fc680: LUI::LUI_CoD_Layout(LocalClientNum_t) (LUI critical section, nothing without a state,
    // LUI_CoD_UpdateSystems(controller), LUI_CoD_UpdateStickInput, then frontend: the full root (the primary-client
    // test's result is unused on PC); in game: the controller's root, then the full root for the primary local
    // client unless (controller != 03426374 and connectionState == CA_ACTIVE)).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_Layout(int localClientNum)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiLayout);
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            if (LUI_luaVM == 0)
                return;
            var engine = LuiCodEngine.Current;
            int controller = engine.clientGameStates[localClientNum].controllerIndex;
            LUI_CoD_UpdateSystems(controller);
            LuiCod.LuiCod.LUI_CoD_UpdateStickInput(localClientNum);
            if (LuiCod.LuiCod.LUI_CoD_isFrontend_desc)
            {
                LUI_CoD_LayoutRoot(localClientNum, LuiCod.LuiCod.LUI_CoD_rootData(0));
                return;
            }
            LUI_CoD_LayoutRoot(localClientNum, LuiCod.LuiCod.LUI_CoD_rootData(1 + controller));
            if (controller == LuiCod.LuiCod.LUI_CoD_dword_03426374 || RequireRenderHost().ClientConnectionState != 10)
                LUI_CoD_LayoutRoot(engine.primaryLocalClient, LuiCod.LuiCod.LUI_CoD_rootData(0));
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
    }
}
