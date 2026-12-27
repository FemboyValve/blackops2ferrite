using T6.Content.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// com_gametypesettings as the t6mp client runs it: the gametype settings buffer (ddl_mp/gametype_settings.ddl) that
// Com_Init sets up (Com_GametypeSettings_Init, 0088da07), the console commands it registers, and the gametype switch
// (Com_GametypeSettings_SetGametype) that default_mp_gamesettings.cfg's "set_gametype" runs at boot. Transcribed from
// the decrypted t6mp image; the dedicated server's recovered com_gametypesettings.obj (Engine/Modules, a different
// build: its SetGametype picks "zm/gamesettings_" by session mode, t6mp always execs "mp/gamesettings_", and raises
// no LUI event) was read for the names.
//
// Globals (t6mp .bss): s_restrictedAttachmentsState 02560898, s_restrictedItemsState 025608ac, s_cacLoadoutStates[7]
// 025608c0 (0x14 each), s_settingStates[9] 02560958, s_currentGametypeSettings 02560a10 (0xc00),
// s_defaultGametypeSettings 02561610 (0xc00), s_gametypeSettingsDDL 02562210; the setting-name table 00d52bec (9
// names, .data); g_gametypeSettingsEditingPresetClass_desc 00d52c10 (LuiCodEngine.gametypeSettingsEditingPresetClass).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>The gametype settings state (t6mp 02560898..02562210).</summary>
    public readonly ComGametypeSettings GametypeSettings = new();
}

internal sealed class ComGametypeSettings
{
    public LuiCodDdlState s_restrictedAttachmentsState;                          // 02560898
    public LuiCodDdlState s_restrictedItemsState;                                // 025608ac
    public readonly LuiCodDdlState[] s_cacLoadoutStates = new LuiCodDdlState[7];  // 025608c0
    public readonly LuiCodDdlState[] s_settingStates = new LuiCodDdlState[9];     // 02560958
    public readonly byte[] s_currentGametypeSettings = new byte[0xc00];          // 02560a10
    public readonly byte[] s_defaultGametypeSettings = new byte[0xc00];          // 02561610
    public uint s_gametypeSettingsDDL;                                           // 02562210

    // t6mp 00d52bec..00d52c10: the settings whose states 00889940 resolves once.
    static readonly byte[][] s_settingNames =
    [
        "disallowaimslowdown"u8.ToArray(), "disallowprone"u8.ToArray(), "allowSpectating"u8.ToArray(),
        "autoTeamBalance"u8.ToArray(), "teamCount"u8.ToArray(), "presetClassesPerTeam"u8.ToArray(),
        "maxAllocation"u8.ToArray(), "hardcoreMode"u8.ToArray(), "disableThirdPersonSpectating"u8.ToArray(),
    ];

    /// <summary>The t6mp .bss address of s_currentGametypeSettings (the buffer word of its DDL userdata).</summary>
    public const uint s_currentGametypeSettings_Address = 0x02560a10;

    static LuiCodEngine E => LuiCodEngine.Current;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0052c560: Com_GametypeSettings_Init: s_gametypeSettingsDDL = 0, then DDL_LoadAsset
    // ("ddl_mp/gametype_settings.ddl") (004ca0d0); none: nothing more. Else DDL_ResetBuffer(s_currentGametypeSettings,
    // 0xc00, ddl) (00570ce0), the setting states (00889940), the commands (Cmd_AddCommand 006b4b20): set_gametype
    // (0088a010), gametype_setting and gts (00889a10), restrict_item (0088a070), restrict_attachment (0088a100),
    // gamesettings_upload (00889f50), gamesettings_download (0088a260), gamesettings_clearuploadinfo (00889fb0); and
    // g_gametypeSettingsEditingPresetClass_desc = 10 (0052c63f).
    // ---------------------------------------------------------------------------------------------------------------
    public void Com_GametypeSettings_Init()
    {
        s_gametypeSettingsDDL = 0;
        s_gametypeSettingsDDL = DDL_LoadAsset("ddl_mp/gametype_settings.ddl");
        if (s_gametypeSettingsDDL == 0)
            return;
        DDL_ResetBuffer(s_currentGametypeSettings, 0xc00, s_gametypeSettingsDDL);
        Com_GametypeSettings_InitStates_desc();
        var cmd = E.Cmd;
        cmd.Cmd_AddCommand("set_gametype", 0x0088a010, Com_GametypeSettings_SetGametype_f);
        cmd.Cmd_AddCommand("gametype_setting", 0x00889a10, Com_GametypeSettings_SetGametypeSetting_f);
        cmd.Cmd_AddCommand("gts", 0x00889a10, Com_GametypeSettings_SetGametypeSetting_f);
        cmd.Cmd_AddCommand("restrict_item", 0x0088a070, _ => Trap(0x0088a070, "Com_GametypeSettings_RestrictItem_f"));
        cmd.Cmd_AddCommand("restrict_attachment", 0x0088a100, _ => Trap(0x0088a100, "Com_GametypeSettings_RestrictAttachment_f"));
        cmd.Cmd_AddCommand("gamesettings_upload", 0x00889f50, _ => Trap(0x00889f50, "Com_GametypeSettings_Upload_f"));
        cmd.Cmd_AddCommand("gamesettings_download", 0x0088a260, _ => Trap(0x0088a260, "Com_GametypeSettings_Download_f"));
        cmd.Cmd_AddCommand("gamesettings_clearuploadinfo", 0x00889fb0, _ => Trap(0x00889fb0, "Com_GametypeSettings_ClearUploadInfo_f"));
        E.gametypeSettingsEditingPresetClass = 10;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Com_GametypeSettings_Read 006646d0 (recomp Engine/src/Core/com_gametypesettings.cpp:205-372), the part after the
    // stream read: the previous buffer is kept, the inflated settings (n bytes) overwrite s_currentGametypeSettings, and
    // when bytes 0x30..n differ from the previous ones: with gts_validation_enabled in a public or league match
    // (sGameModeState & 0x41) the previous settings are restored, else s_currentGametypeSettings[8] |= 1 (modified).
    // NOT RETAIL: DDL_AssociateBufferNonDestructive ("ddl_mp/gametype_settings.ddl") is not ported; the buffer is used as
    // the host sent it. The stream read itself is T6RetailGamestateReader.ReadGametypeSettings (BlackOps2CSharp).
    // ---------------------------------------------------------------------------------------------------------------
    public bool Com_GametypeSettings_ApplyRead(ReadOnlySpan<byte> inflated)
    {
        int n = Math.Min(inflated.Length, s_currentGametypeSettings.Length);
        if (n <= 0)
            return false;
        byte[] previous = (byte[])s_currentGametypeSettings.Clone();
        inflated[..n].CopyTo(s_currentGametypeSettings);
        if (n > 0x30 && !s_currentGametypeSettings.AsSpan(0x30, n - 0x30).SequenceEqual(previous.AsSpan(0x30, n - 0x30)))
        {
            var validation = Dvars.Current.Dvar_FindVar("gts_validation_enabled"u8);
            if (validation is not null && Dvars.Dvar_GetBool(validation) && (LuiCodParty.GameModeIsMode(0) || LuiCodParty.GameModeIsMode(6)))
            {
                previous.AsSpan(0, n).CopyTo(s_currentGametypeSettings);   // memcpy(s_currentGametypeSettings, previous, n)
                return true;
            }
            s_currentGametypeSettings[8] |= 1;
        }
        return true;
    }

    static void Trap(uint address, string what) =>
        throw new HksTrapException(address, $"console command body {what} is not transcribed yet");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00889940 (descriptive): for each setting name (00d52bec..): DDL_GetRootState(&s_settingStates[i], ddl)
    // (004770c0), DDL_MoveTo(state, state, 1, name) (005f3ae0). For k = 0..6: the root state, then DDL_MoveTo(state,
    // state, 2, "cacLoadouts", va("%d", k)). Then the roots moved to "restrictedItems" and "restrictedAttachments".
    // The results of the moves are not checked.
    // ---------------------------------------------------------------------------------------------------------------
    void Com_GametypeSettings_InitStates_desc()
    {
        for (int i = 0; i < s_settingStates.Length; ++i)
        {
            DDL_GetRootState(ref s_settingStates[i], s_gametypeSettingsDDL);
            var from = s_settingStates[i];
            DDL_MoveTo(from, ref s_settingStates[i], s_settingNames[i]);
        }
        for (int k = 0; k < s_cacLoadoutStates.Length; ++k)
        {
            DDL_GetRootState(ref s_cacLoadoutStates[k], s_gametypeSettingsDDL);
            var from = s_cacLoadoutStates[k];
            DDL_MoveTo(from, ref s_cacLoadoutStates[k], "cacLoadouts"u8.ToArray(), Decimal(k));
        }
        DDL_GetRootState(ref s_restrictedItemsState, s_gametypeSettingsDDL);
        var items = s_restrictedItemsState;
        DDL_MoveTo(items, ref s_restrictedItemsState, "restrictedItems"u8.ToArray());
        DDL_GetRootState(ref s_restrictedAttachmentsState, s_gametypeSettingsDDL);
        var attachments = s_restrictedAttachmentsState;
        DDL_MoveTo(attachments, ref s_restrictedAttachmentsState, "restrictedAttachments"u8.ToArray());
    }

    // va("%d", n) (00539660).
    static byte[] Decimal(int n) => System.Text.Encoding.ASCII.GetBytes(n.ToString(System.Globalization.CultureInfo.InvariantCulture));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088a010: Com_GametypeSettings_SetGametype_f ("set_gametype"): fewer than 2 arguments: nothing. Else
    // Com_GametypeSettings_SetGametype(argv(1), 1, 0) (00488f40).
    // ---------------------------------------------------------------------------------------------------------------
    void Com_GametypeSettings_SetGametype_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2)
            return;
        Com_GametypeSettings_SetGametype(cmd.Cmd_Argv(1), true, false);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00889a10: Com_GametypeSettings_SetGametypeSetting_f ("gametype_setting" / "gts"): fewer than 2 arguments:
    // nothing. The root state moved to argv(1) (DDL_GetRootState 004770c0, DDL_MoveTo 005f3ae0); a failed move, a NULL
    // member, a member type of -1 or fewer than 3 arguments: nothing. A FLOAT (5) or FIXEDPOINT (6) member:
    // Com_GametypeSettings_SetFloat(name, (float)atof(argv(2))) (00487470, atof 00a749b5); any other:
    // Com_GametypeSettings_SetUInt(name, atoi(argv(2))) (006aca40, atoi 00a7300a).
    // ---------------------------------------------------------------------------------------------------------------
    void Com_GametypeSettings_SetGametypeSetting_f(LuiCodCmd cmd)
    {
        int argc = cmd.Cmd_Argc();
        if (argc < 2)
            return;
        byte[] name = cmd.Cmd_Argv(1).ToArray();
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name) || state.member == 0)
            return;
        int type = MemberType(state.member);
        if (type == -1 || argc < 3)
            return;
        if (type == DDL_FLOAT_TYPE || type == DDL_FIXEDPOINT_TYPE)
            Com_GametypeSettings_SetFloat(name, (float)HksCrt.strtod(cmd.Cmd_Argv(2), out _));
        else
            Com_GametypeSettings_SetUInt(name, LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(2))));
    }

    // t6mp 006c43c0: Com_GametypeSettings_GetUInt(setting): a setting above 8: 0; else DDL_GetUInt of
    // s_settingStates[setting] (00889940's cached states, 0x14 each) on s_currentGametypeSettings (0067de00).
    public uint Com_GametypeSettings_GetSettingUInt(int setting)
    {
        if ((uint)setting > 8)
            return 0;
        return DDL_GetUInt(ref s_settingStates[setting], s_currentGametypeSettings);
    }

    // t6mp 0061dae0: Com_GametypeSettings_GetMemberType(name): the root state moved to name; a failed move or a NULL
    // member: -1; else the member's type (+0xc).
    public int Com_GametypeSettings_GetMemberType(ReadOnlySpan<byte> name)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name.ToArray()) || state.member == 0)
            return -1;
        return MemberType(state.member);
    }

    // t6mp 00444340: Com_GametypeSettings_GetUInt(name, useDefault): the root state moved to name (a failure: 0);
    // DDL_GetUInt (0067de00) on s_defaultGametypeSettings (useDefault) or s_currentGametypeSettings.
    public uint Com_GametypeSettings_GetUInt(ReadOnlySpan<byte> name, bool useDefault)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name.ToArray()))
            return 0;
        return DDL_GetUInt(ref state, useDefault ? s_defaultGametypeSettings : s_currentGametypeSettings);
    }

    // t6mp 0064c810: Com_GametypeSettings_GetFloat(name, useDefault): the root state moved to name (a failure: 0.0);
    // DDL_GetFixedPoint (006f6f00) on the default or current buffer (for FLOAT members too, as retail).
    public float Com_GametypeSettings_GetFloat(ReadOnlySpan<byte> name, bool useDefault)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name.ToArray()))
            return 0.0f;
        return DDL_GetFixedPoint(ref state, useDefault ? s_defaultGametypeSettings : s_currentGametypeSettings);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0056cba0: Com_GametypeSettings_IsSettingDefault(name): the root state moved to name (DDL_GetRootState
    // 004770c0, DDL_MoveTo 005f3ae0); a failed move: true. Else DDL_StateValuesEqual(&state,
    // s_currentGametypeSettings, &state, s_defaultGametypeSettings) (005dd710) == 1.
    // ---------------------------------------------------------------------------------------------------------------
    public bool Com_GametypeSettings_IsSettingDefault(byte[] name)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name))
            return true;
        return DDL_StateValuesEqual_desc(state, s_currentGametypeSettings, state, s_defaultGametypeSettings);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005dd710: DDL_StateValuesEqual_desc(a, bufferA, b, bufferB): different ddl, member types (+0xc), element
    // sizes (size / arraySize, idiv) or externalIndex (+0x10): false. bits = a's member size (+4) when a.arrayIndex is
    // -1 (the whole array), else its element size; words = bits / 32, rest = bits % 32 (signed, toward zero). a's
    // offset negative, or b's offset failing 005b49a0 (offset >= 0 and 32 in 1..32): false. Then each 32-bit word
    // (DDL_Buffer_ReadBits 0049d2e0) of a at a's offset and of b at b's offset, advancing both by 32, must be equal,
    // then the rest bits (when not 0); true.
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool DDL_StateValuesEqual_desc(in LuiCodDdlState a, byte[] bufferA, in LuiCodDdlState b, byte[] bufferB)
    {
        var z = (E.Assets ?? throw new InvalidOperationException("LuiCodEngine.Assets is not set")).Database.Memory;
        if (a.ddl != b.ddl)
            return false;
        uint ma = a.member, mb = b.member;
        if (z.I32(ma + 0xc) != z.I32(mb + 0xc))
            return false;
        if (z.I32(ma + 4) / z.I32(ma + 0x20) != z.I32(mb + 4) / z.I32(mb + 0x20))
            return false;
        if (z.I32(ma + 0x10) != z.I32(mb + 0x10))
            return false;
        int bits = a.arrayIndex == -1 ? z.I32(ma + 4) : z.I32(ma + 4) / z.I32(ma + 0x20);
        int words = bits / 32;
        int rest = bits % 32;
        int offsetA = a.absoluteOffset;
        int offsetB = b.absoluteOffset;
        if (offsetA < 0 || offsetB < 0)
            return false;
        for (; words != 0; --words)
        {
            if (DDL_Buffer_ReadBits(bufferA, offsetA, 0x20) != DDL_Buffer_ReadBits(bufferB, offsetB, 0x20))
                return false;
            offsetA += 0x20;
            offsetB += 0x20;
        }
        if (rest != 0 && DDL_Buffer_ReadBits(bufferA, offsetA, rest) != DDL_Buffer_ReadBits(bufferB, offsetB, rest))
            return false;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005693c0 (restrictedItems, s_restrictedItemsState 025608ac) and 00457770 (restrictedAttachments,
    // s_restrictedAttachmentsState 02560898): Com_GametypeSettings_Is{Item,Attachment}Restricted(index, useDefault):
    // DDL_MoveTo(state, &st, 1, va("%d", index)) (005f3ae0); a failed move: false; else DDL_GetUInt (0067de00) on
    // s_defaultGametypeSettings (useDefault) or s_currentGametypeSettings != 0.
    // ---------------------------------------------------------------------------------------------------------------
    public bool Com_GametypeSettings_IsItemRestricted(int index, bool useDefault) =>
        IsRestricted(s_restrictedItemsState, index, useDefault);

    public bool Com_GametypeSettings_IsAttachmentRestricted(int index, bool useDefault) =>
        IsRestricted(s_restrictedAttachmentsState, index, useDefault);

    bool IsRestricted(in LuiCodDdlState list, int index, bool useDefault)
    {
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(list, ref st, Decimal(index)))
            return false;
        return DDL_GetUInt(ref st, useDefault ? s_defaultGametypeSettings : s_currentGametypeSettings) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006c4360 (restrictedItems) and 0042be80 (restrictedAttachments):
    // Com_GametypeSettings_Set{Item,Attachment}Restricted(index, restricted): DDL_MoveTo(state, &st, 1,
    // va("%d", index)); found: DDL_SetInt(&st, restricted ? 1 : 0, s_currentGametypeSettings) (0043b230).
    // ---------------------------------------------------------------------------------------------------------------
    public void Com_GametypeSettings_SetItemRestricted(int index, bool restricted) =>
        SetRestricted(s_restrictedItemsState, index, restricted);

    public void Com_GametypeSettings_SetAttachmentRestricted(int index, bool restricted) =>
        SetRestricted(s_restrictedAttachmentsState, index, restricted);

    void SetRestricted(in LuiCodDdlState list, int index, bool restricted)
    {
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(list, ref st, Decimal(index)))
            return;
        DDL_SetInt(ref st, restricted ? 1 : 0, s_currentGametypeSettings);
    }

    // t6mp 006b3b20: Com_GametypeSettings_AreDirty_desc: the modified bit of s_currentGametypeSettings' header
    // (byte 02560a18 & 1).
    public bool Com_GametypeSettings_AreDirty_desc() => (s_currentGametypeSettings[8] & 1) != 0;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006995e0: Com_GametypeSettings_IsPresetClassDefault(team, classIndex): the team's CAC loadout state
    // (s_cacLoadoutStates 025608c0 + team * 0x14; the root state is computed and not used) moved by DDL_MoveTo(2,
    // "customclass", va("%d", classIndex)); a failed move: true; else DDL_StateValuesEqual_desc(&st, default, &st,
    // current) (005dd710). Retail does not bound team (a team outside 0..6 reads past the array: a loud trap here).
    // ---------------------------------------------------------------------------------------------------------------
    public bool Com_GametypeSettings_IsPresetClassDefault(int team, int classIndex)
    {
        if ((uint)team >= (uint)s_cacLoadoutStates.Length)
            throw new HksTrapException(0x006995f3, $"Com_GametypeSettings_IsPresetClassDefault: team {team} outside s_cacLoadoutStates");
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(s_cacLoadoutStates[team], ref st, "customclass"u8.ToArray(), Decimal(classIndex)))
            return true;
        return DDL_StateValuesEqual_desc(st, s_defaultGametypeSettings, st, s_currentGametypeSettings);
    }

    // t6mp 006aca40: Com_GametypeSettings_SetUInt(name, value): the root state moved to name (a failure: false);
    // DDL_SetInt(&state, value, s_currentGametypeSettings) (0043b230) == 1.
    public bool Com_GametypeSettings_SetUInt(byte[] name, int value)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name))
            return false;
        return DDL_SetInt(ref state, value, s_currentGametypeSettings);
    }

    // t6mp 00487470: Com_GametypeSettings_SetFloat(name, value): the root state moved to name (a failure: false); a
    // FIXEDPOINT (6) member: DDL_SetFixedPoint (004bee70), else DDL_SetFloat (0069e0c0), on s_currentGametypeSettings;
    // the result == 1.
    public bool Com_GametypeSettings_SetFloat(byte[] name, float value)
    {
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, s_gametypeSettingsDDL);
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(root, ref state, name))
            return false;
        return MemberType(state.member) == DDL_FIXEDPOINT_TYPE
            ? DDL_SetFixedPoint(ref state, value, s_currentGametypeSettings)
            : DDL_SetFloat(ref state, value, s_currentGametypeSettings);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00488f40: Com_GametypeSettings_SetGametype(gametype, loadDefaultSettings, isModified): a NULL gametype:
    // nothing. ui_gametype (0294e1b8) and g_gametype (02366ae0), when registered, are set to it (Dvar_SetString
    // 0047f0a0). With loadDefaultSettings: s_currentGametypeSettings cleared (memset 0xc00) and reset
    // (DDL_ResetBuffer 00570ce0), Com_GametypeSettings_ResetClassesToDefault (00889af0), then
    // Cbuf_ExecuteBuffer(0, 0, "exec mp/gamesettings_default.cfg") and "exec mp/gamesettings_<gametype>.cfg"
    // (004e78c0), and the result copied to s_defaultGametypeSettings (0x300 dwords). Then the LUI event
    // "gametype_update" on the primary controller's root (LUI_BeginEvent 004d0cd0 with
    // LUI_CoD_GetRootNameForController(Com_ControllerIndexes_GetPrimary()) 0057bcc0 / 00576cc0) with {gametype,
    // isModified} (LUI_SetTableString 0066afa0, LUI_SetTableBool 00461410, LUI_EndEvent 0059ace0).
    // ---------------------------------------------------------------------------------------------------------------
    public void Com_GametypeSettings_SetGametype(ReadOnlySpan<byte> gametype, bool loadDefaultSettings, bool isModified)
    {
        var dvars = Dvars.Current;
        if (dvars.ui_gametype != null)
            dvars.Dvar_SetStringFromSource(dvars.ui_gametype, gametype);
        if (dvars.g_gametype != null)
            dvars.Dvar_SetStringFromSource(dvars.g_gametype, gametype);
        if (loadDefaultSettings)
        {
            Array.Clear(s_currentGametypeSettings);
            DDL_ResetBuffer(s_currentGametypeSettings, 0xc00, s_gametypeSettingsDDL);
            Com_GametypeSettings_ResetClassesToDefault();
            LuiCodSeam.LUI_CoD_T0Seam_CbufExecuteBuffer(0, 0, LuiCodSeam.va("exec %sdefault.cfg"u8, HksPrintfArg.Str(System.Text.Encoding.Latin1.GetBytes(E.ModeProfile.GamesettingsPrefix))));
            LuiCodSeam.LUI_CoD_T0Seam_CbufExecuteBuffer(0, 0, LuiCodSeam.va("exec %s%s.cfg"u8, HksPrintfArg.Str(System.Text.Encoding.Latin1.GetBytes(E.ModeProfile.GamesettingsPrefix)), HksPrintfArg.Str(gametype)));
            s_currentGametypeSettings.CopyTo(s_defaultGametypeSettings, 0);
        }
        uint L = LUI_luaVM;
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(LuiCodSeam.Com_ControllerIndexes_GetPrimary())),
                "gametype_update"u8, L) != 0)
        {
            LUI_SetTableString("gametype"u8, gametype, LUI_luaVM);
            LUI_SetTableBool("isModified"u8, isModified, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00889af0: Com_GametypeSettings_ResetClassesToDefault: for each CAC loadout k = 0..6 (root {buffer
    // s_currentGametypeSettings, state s_cacLoadoutStates[k]}) and class i = 0..4:
    // BG_UnlockablesEquipDefaultClass(&root, i, i + 10, 1) (00424680); then DDL_MoveTo(state, &st, 2,
    // "customClassName", va("%d", i)) and, when found, DDL_SetString(&st, s_loadoutClassNames[i + 10] (0063ae10),
    // buffer) (0040c760).
    // ---------------------------------------------------------------------------------------------------------------
    void Com_GametypeSettings_ResetClassesToDefault()
    {
        var unlockables = E.Unlockables;
        for (int k = 0; k < s_cacLoadoutStates.Length; ++k)
        {
            var root = new BgCacRoot(s_currentGametypeSettings, s_cacLoadoutStates[k]);
            for (int i = 0; i < 5; ++i)
            {
                unlockables.BG_UnlockablesEquipDefaultClass(root, i, i + 10, true);
                var st = new LuiCodDdlState();
                if (DDL_MoveTo(s_cacLoadoutStates[k], ref st, "customClassName"u8.ToArray(), Decimal(i)))
                    DDL_SetString(ref st, BgUnlockables.s_loadoutClassNames[i + 10], s_currentGametypeSettings);
            }
        }
    }
}
