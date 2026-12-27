using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The Zombies arms of the LUI HUD snapshot publication (t6zm only; t6mp has neither event): the force refresh of t6zm
// 0058f2a0, the zombie team scoreboard (0097ff90) and the competitive player scoreboard (00980070 / 00981330, also
// checked every CG_DrawActiveFrame through 00507230). The reconstruction's
// Game/Client/src/PC/lui_cod_pc/lui_cod_hud_snapshot_client.cpp carries the same bodies.
// ============================================================================
internal static partial class LuiCod
{
    // t6zm 0058f2a0: LUI_CoD_HUD_ForceRefresh. Against t6mp 006ac580 the Zombies image publishes no rewards and no
    // "hud_force_kill_killstreak_hud", and ends with the zombie scoreboard (0097ff90) and a forced competitive
    // scoreboard check (00981330(controller, 0, 1)).
    static void LUIX_HUD_ForceRefreshZombies(int controllerIndex, LuiCodPlayerState ps, int team, LuiCodMatchState matchState)
    {
        if (LUIX_HUD_BeginEvent(controllerIndex, "hud_update_refresh"u8))
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        LUIX_HUD_UpdateTeamChange(controllerIndex, team);
        LUIX_HUD_UpdateWeaponSelect(controllerIndex, ps, ps.weapon);
        LUIX_HUD_UpdateAmmo(ps, controllerIndex, ps.weapon, true);
        LUIX_HUD_UpdateOffhand(ps, controllerIndex);
        LUIX_HUD_UpdateActionSlots(controllerIndex, ps);
        LUIX_HUD_UpdateMomentum(controllerIndex, ps, true);
        LUIX_HUD_UpdateInventoryWeapon(controllerIndex, ps, true);
        LUIX_HUD_UpdateRounds(controllerIndex, matchState, false);
        LUIX_HUD_UpdateScores(controllerIndex, team, matchState);
        LUIX_HUD_CheckCTFCarriers(controllerIndex, true);
        LUIX_HUD_UpdateVehicle(controllerIndex, ps);
        if ((ps.eFlags2 & 0x0e) != 0 || (ps.otherFlags & 0x1000) != 0)
            LUIX_HUD_UpdateKillstreakHUD(controllerIndex, ps);
        LUIX_HUD_UpdateGameTimer(controllerIndex);
        LUIX_HUD_UpdateScoreboardZombie(controllerIndex, team, matchState);
        LUIX_HUD_CheckCompetitiveScoreboard(controllerIndex, false, true);
    }

    // matchState.unarchivedState.sideHasMeat (+0x70): 1 allies, 2 axis.
    static byte LUIX_HUD_SideHasMeat(LuiCodMatchState matchState) =>
        matchState.image is { } image ? image[0x70] : throw new HksTrapException(0x0097ff9a,
            "the zombie scoreboard reads matchState.sideHasMeat (+0x70), but the snapshot carries no match state image");

    // t6zm 0097ff90 (EAX = matchState, ESI = controller, [esp+4] team): "hud_update_scoreboard_zombie" {controller,
    // alliesScore = teamScores[1] (+0x38), axisScore = teamScores[2] (+0x3c), team = the team-name table entry (00d3a980,
    // 0054c570), alliesHasMeat = sideHasMeat == 1, axisHasMeat = sideHasMeat == 2}.
    static void LUIX_HUD_UpdateScoreboardZombie(int controllerIndex, int team, LuiCodMatchState matchState)
    {
        byte meat = LUIX_HUD_SideHasMeat(matchState);
        if ((uint)team >= (uint)s_hudTeamNames.Length)
            throw new HksTrapException(0x0054c570, $"the zombie scoreboard's team {team} lies outside the team-name table");
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_scoreboard_zombie"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("alliesScore"u8, matchState.teamScores[1], LUI_luaVM);
        LUI_SetTableInt("axisScore"u8, matchState.teamScores[2], LUI_luaVM);
        LUI_SetTableString("team"u8, s_hudTeamNames[team], LUI_luaVM);
        LUI_SetTableInt("alliesHasMeat"u8, meat == 1 ? 1 : 0, LUI_luaVM);
        LUI_SetTableInt("axisHasMeat"u8, meat == 2 ? 1 : 0, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6zm 034000d8 / 034000f8 / 03400118 / 03400138: the per-slot clientNum, infoValid and score caches (one local
    // client on PC) and the local cg clientNum of the last check. A slot left by its client scores -1 (01026840).
    static readonly int[] s_zmScoreClientNum = new int[8], s_zmScoreValid = new int[8], s_zmScore = new int[8];
    static int s_zmSelfClientNum;

    // t6zm 00981330(controller, wasDemoJump, force): with cgArray, refresh the caches from the same-team clientinfo
    // (infoValid +0, clientNum +8, score.score +0x94) of every com_maxclients slot; publish 00980070 when anything changed.
    internal static void LUIX_HUD_CheckCompetitiveScoreboard(int controllerIndex, bool wasDemoJump, bool force)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var cg = HudE.cgArray;
        if (cg == null)
            return;
        s_zmSelfClientNum = cg.clientNum;
        int team = cg.clientinfo[s_zmSelfClientNum].team;
        int count = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8));
        if (count <= 0)
            return;
        if (count > s_zmScore.Length)
            throw new HksTrapException(0x00981330, $"com_maxclients {count} exceeds the eight competitive scoreboard slots");
        bool changed = false;
        for (int i = 0; i < count; ++i)
        {
            var info = cg.clientinfo[i];
            if (info.infoValid && info.team == team)
            {
                bool update = false;
                if (force || s_zmScoreValid[i] != 1)
                {
                    s_zmScoreValid[i] = 1;
                    changed = true;
                    update = force;
                }
                if (update || s_zmScore[i] != info.score.value)
                {
                    s_zmScore[i] = info.score.value;
                    s_zmScoreClientNum[i] = i;   // clientinfo.clientNum is the slot's own number (CG_NewClientInfo)
                    changed = true;
                }
            }
            else
            {
                if (s_zmScoreValid[i] == 1)
                    changed = true;
                s_zmScore[i] = -1;
                s_zmScoreValid[i] = 0;
            }
        }
        if (changed)
            LUIX_HUD_UpdateCompetitiveScoreboard(controllerIndex, wasDemoJump);
    }

    // t6zm 00980070: "hud_update_competitive_scoreboard" {controller, bWasDemoJump, competitivescores = {[n] = {score,
    // clientNum}} over the valid cached slots in slot order (1-based), selfindex = the local client's array index,
    // modelName = clientinfo[predictedPlayerState.clientNum].model when that clientinfo is valid}.
    static void LUIX_HUD_UpdateCompetitiveScoreboard(int controllerIndex, bool wasDemoJump)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_competitive_scoreboard"u8))
            return;
        var cg = HudCg();
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableBool("bWasDemoJump"u8, wasDemoJump, LUI_luaVM);
        LUI_BeginTable("competitivescores"u8, 0, 0, LUI_luaVM);
        int index = 0, selfIndex = 0;
        int count = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8));
        for (int i = 0; i < count; ++i)
        {
            if (s_zmScoreValid[i] == 0)
                continue;
            LUI_BeginTableIndexed(++index, LUI_luaVM);
            if (s_zmSelfClientNum == i)
                selfIndex = index;
            LUI_SetTableInt("score"u8, s_zmScore[i], LUI_luaVM);
            LUI_SetTableInt("clientNum"u8, s_zmScoreClientNum[i], LUI_luaVM);
            LUI_EndTable(LUI_luaVM);
        }
        LUI_EndTable(LUI_luaVM);
        LUI_SetTableInt("selfindex"u8, selfIndex, LUI_luaVM);
        var info = cg.clientinfo[cg.predictedPlayerState.clientNum];
        if (info.infoValid)
            LUI_SetTableString("modelName"u8, info.model, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    /// <summary>t6zm 00507230 (through 0061f980), called by CG_DrawActiveFrame after CG_AddPacketEntities: the per-frame
    /// competitive scoreboard check while the next snapshot's flags lack 0x10. Zombies only.</summary>
    internal static void CG_DrawActiveFrame_ZombieHUDHook(int localClientNum, bool wasDemoJump)
    {
        var cg = HudE.cgArray;
        if (!HudE.ModeProfile.IsZombies || cg?.nextSnap is not { } next || (next.snapFlags & 0x10) != 0)
            return;
        LUIX_HUD_CheckCompetitiveScoreboard(LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum), wasDemoJump, false);
    }
}
