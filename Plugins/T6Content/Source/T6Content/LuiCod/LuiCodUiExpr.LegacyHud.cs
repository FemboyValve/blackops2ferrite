using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// The expression functions the legacy HUD menus (ui_mp/hud*.txt, cgDC) call in their visibility and rectangle
// statements and LUI does not: transcribed from t6mp's rpnFunctions table (00d621e8 + index * 4). The suite
// legacy-hud-expressions lists every function those menus call, from the zone.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    static LuiCodCgame LegacyHudCg(uint address) => LuiCodEngine.Current.cgArray ??
        throw new HksTrapException(address, "a HUD expression function ran without cgArray");

    static void PushFloat(LUI_CoD_OperandStack stack, float value) =>
        lui_t0_expr_push(stack, VAL_FLOAT, BitConverter.SingleToInt32Bits(value));

    // ===== t6mp 008b3910: InKillCam (rpnFunctions[45]): INT cg.inKillCam (+0x69928). =====
    static void InKillCam(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LegacyHudCg(0x008b3910).inKillCam);

    // ===== t6mp 008b5310: AdsJavelin (rpnFunctions[63]): 0 while the connection state (011c7848) is below 8, else
    // CG_IsADSJavelin (006aaf90): the view weapon is nonzero, fully aimed, with the Javelin overlay interface. =====
    static void AdsJavelin(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        int value = 0;
        if (engine.ClientConnectionState >= 8)
        {
            var cg = LegacyHudCg(0x006aaf90);
            value = LuiCod.CG_IsADSJavelin_desc(cg, cg.predictedPlayerState) ? 1 : 0;
        }
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // ===== t6mp 008b5a60: SpectatingClient (rpnFunctions[88]): INT (predictedPlayerState.otherFlags & 0x1a) != 0. =====
    static void SpectatingClient(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, (LegacyHudCg(0x008b5a60).predictedPlayerState.otherFlags & 0x1a) != 0 ? 1 : 0);

    // ===== t6mp 008bd280 / t6zm 008bb6c0 (bytes 1.0): GetKeyBinding (rpnFunctions[89], KeyBinding): a STRING operand
    // is the command whose bound keys UI_GetKeyBindingLocalizedString(lcn, command, resultString, 0, 0, 0, 0, 1, 0, 1)
    // writes to the shared result buffer (t6zm 029c59a0), pushed as a STRING; any other operand is the Expression_Error
    // " Must use a string as KeyBinding() parameter, not a %s\n" ("Int" / "Float" / "String" / "") and pushes "". =====
    static readonly byte[] s_keyBindingResult = new byte[0x100];
    static void KeyBinding(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        if (op.dataType != VAL_STRING)
        {
            ReadOnlySpan<byte> name = op.dataType == VAL_INT ? "Int"u8 : op.dataType == VAL_FLOAT ? "Float"u8 : ""u8;
            Expression_Error(" Must use a string as KeyBinding() parameter, not a %s\n"u8, HksPrintfArg.Str(name));
            lui_t0_expr_push_string(stack, s_empty);
            return;
        }
        Array.Clear(s_keyBindingResult);
        UI_GetKeyBindingLocalizedString_t6(localClientNum, op.@string, s_keyBindingResult, 0, false, false, false, true, false, true);
        lui_t0_expr_push_string(stack, LuiCStr.At(s_keyBindingResult));
    }

    // ===== t6mp 008b8880: GetLocalClientNum (rpnFunctions[266]): INT localClientNum. =====
    static void GetLocalClientNum(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, localClientNum);

    // ===== t6mp 008b3c10: IsInGuidedMissile (rpnFunctions[296]) =====
    // With a TV-guided weapon (WeaponDef.guidedMissileType 6) aimed at least 0.95, or eFlags2 0x40000: true when aimed at
    // least 0.95, when view-locked to an entity, or when the weapon's clip is empty (004346f0: the missile is away).
    // Otherwise on a turret (eFlags 0x300) whose entity's weapon is TV-guided.
    static void IsInGuidedMissile(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        var cg = LegacyHudCg(0x008b3c10);
        var ps = cg.predictedPlayerState;
        var z = engine.Assets!.Database.Memory;
        int Guidance(uint weapon) => z.I32(engine.Weapons.BG_GetWeaponDef(weapon) + L.WeaponDef.guidedMissileType);
        int value = 0;
        if ((Guidance(ps.weapon) == 6 && ps.fWeaponPosFrac >= 0.95f) || (ps.eFlags2 & 0x40000) != 0)
        {
            if (ps.fWeaponPosFrac >= 0.95f)
                value = 1;
            if (ps.viewlockedEntNum != 0x3ff)
                value = 1;
            else if ((engine.HudWeaponQueries ?? throw new HksTrapException(0x004346f0,
                "IsInGuidedMissile: the weapon's clip ammo needs the HUD weapon queries")).AmmoInClip(ps, ps.weapon) == 0)
                value = 1;
        }
        else if ((ps.eFlags & 0x300) != 0)
        {
            // cg_entitiesArray[viewlocked_entNum].nextState.weapon (+0x2c0).
            int entity = ps.viewlockedEntNum;
            if ((uint)entity >= (uint)cg.clientEntities.Length)
                throw new HksTrapException(0x008b3cd9, $"IsInGuidedMissile: the turret entity {entity} has no cgame entity state here");
            if (Guidance(cg.clientEntities[entity].nextStateWeapon) == 6)
                value = 1;
        }
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // ===== t6mp 008c5b80: GameMode_IsMode (rpnFunctions[426]): an INT operand in 1..8, else Expression_Error
    // "GameMode_IsMode needs a valid gamemode passed in.\n" (the test still runs); INT Com_GameMode_IsMode (005b44c0). =====
    static void GameMode_IsMode(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int mode = op.intVal;
        if (op.dataType != VAL_INT || mode <= 0 || mode > 8)
            Expression_Error("GameMode_IsMode needs a valid gamemode passed in.\n"u8);
        lui_t0_expr_push(stack, VAL_INT, LuiCodParty.GameModeIsMode(mode) ? 1 : 0);
    }

    // ===== t6mp 008b5490: IsInputLockedByLUI (rpnFunctions[437]): INT 00645a70(lcn): the controller's LUI input-lock
    // byte (034263b8 + controller * 0x24) or key catcher 0x10. =====
    static void IsInputLockedByLUI(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        bool locked = LuiCod.LUI_CoD_ControllerInputByte(controller, LuiCod.ControllerInput_stickEvents) != 0 ||
            (engine.keyCatchers & 0x10) != 0;
        lui_t0_expr_push(stack, VAL_INT, locked ? 1 : 0);
    }

    // ===== t6mp 008b3e60 / 008b3d50: GetAirburstMeters (439) / GetCrosshairTraceMeters (441): FLOAT: the unsigned
    // distance at cg +0x695d8 / +0x695d4 in inches times 0.0254 (x87), 0.0 for a zero distance. =====
    static void GetAirburstMeters(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        PushFloat(stack, Meters(LegacyHudCg(0x008b3e60).airburstMarkDistance));

    static void GetCrosshairTraceMeters(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        PushFloat(stack, Meters(LegacyHudCg(0x008b3d50).crosshairTraceDistance));

    static float Meters(uint inches) => inches == 0 ? 0.0f : (float)((double)inches * (double)0.0254f);

    // ===== t6mp 008b3dd0: IsAirburstWeapon (rpnFunctions[440]): 0 with linkFlags (+0x484) bit 2 (remote eyes), else INT
    // the weapon's WeaponDef.bAirburstWeapon (+0x633). =====
    static void IsAirburstWeapon(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        var ps = LegacyHudCg(0x008b3dd0).predictedPlayerState;
        int value = 0;
        if ((ps.linkFlags & 4) == 0)
            value = engine.Assets!.Database.Memory.U8(engine.Weapons.BG_GetWeaponDef(ps.weapon) + L.WeaponDef.bAirburstWeapon);
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    static readonly LUI_CoD_ExpressionFunction s_InKillCam = InKillCam, s_AdsJavelin = AdsJavelin,
        s_SpectatingClient = SpectatingClient, s_GetLocalClientNum = GetLocalClientNum, s_IsInGuidedMissile = IsInGuidedMissile,
        s_GameMode_IsMode = GameMode_IsMode, s_IsInputLockedByLUI = IsInputLockedByLUI, s_GetAirburstMeters = GetAirburstMeters,
        s_IsAirburstWeapon = IsAirburstWeapon, s_GetCrosshairTraceMeters = GetCrosshairTraceMeters, s_KeyBinding = KeyBinding;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_LegacyHud_ExpressionFunction(int index) => index switch
    {
        45 => s_InKillCam,                  // 008b3910
        63 => s_AdsJavelin,                 // 008b5310
        88 => s_SpectatingClient,           // 008b5a60
        89 => s_KeyBinding,                 // 008bd280 (t6zm 008bb6c0)
        266 => s_GetLocalClientNum,         // 008b8880
        296 => s_IsInGuidedMissile,         // 008b3c10
        426 => s_GameMode_IsMode,           // 008c5b80
        437 => s_IsInputLockedByLUI,        // 008b5490
        439 => s_GetAirburstMeters,         // 008b3e60
        440 => s_IsAirburstWeapon,          // 008b3dd0
        441 => s_GetCrosshairTraceMeters,   // 008b3d50
        _ => null,
    };
}

internal sealed partial class LuiCodCgame
{
    /// <summary>cg +0x695d4: the crosshair trace's distance in inches (the crosshair entity scan writes it).</summary>
    public uint crosshairTraceDistance;
    /// <summary>cg +0x695d8: the airburst weapon's marked distance in inches.</summary>
    public uint airburstMarkDistance;
}
