using System.Text;
using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The S8-T0 seam (lui_cod_t0.h:104-145): the engine services lui_cod_functions_t0.cpp / lui_cod_uiexpr_t0.cpp call,
// ported from the reference's client implementation (lui_cod_t0_seam_client.cpp) and the engine bodies it names.
// String tables and localized strings come from the live XAsset database through T6UiAssets (the Ui API owns
// StringTable_GetAsset_FastFile's cache, the StringTable lookups, Com_HashString and SEH_StringEd_GetString).
// ============================================================================

/// <summary>ConversionArguments (Localize's frame: argCount, then 9 pointers; lui_cod_t0.h:95-99).</summary>
internal sealed class LUI_CoD_ConversionArguments
{
    public int argCount;
    public readonly LuiCStr[] args = new LuiCStr[9];
}

internal sealed partial class LuiCodEngine
{
    /// <summary>SEH_GetCurrentLanguage() (the loaded language index; 0 = English). The host sets it with the
    /// database's language.</summary>
    public int currentLanguage;
}

internal static partial class LuiCodSeam
{
    static T6UiAssets Assets =>
        E.Assets ?? throw new HksTrapException(0x00519f20, "no XAsset database is attached (LuiCodEngine.Assets)");

    static string Latin1(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    // =============================================================================================================
    // String tables (com_stringtable)
    // =============================================================================================================

    /// <summary>
    /// t6mp 00519f20: StringTable_GetAsset_FastFile (T6UiAssets.GetStringTable: the 16-entry cache, then
    /// DB_FindXAssetHeader(0x2a), whose missing-table result is a default stub, never NULL). A NULL name is
    /// dereferenced by retail (strlen): a trap here.
    /// </summary>
    public static T6StringTable LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr name)
    {
        if (name.IsNull)
            throw new HksTrapException(0x00519f20, "StringTable_GetAsset_FastFile(NULL)");
        return Assets.GetStringTable(Latin1(name.Bytes));
    }

    /// <summary>StringTable_LookupRowNumForValue, one key (server 006fad40).</summary>
    public static int LUI_CoD_T0Seam_StringTableLookupRowNumForValue(T6StringTable table, int column, LuiCStr value) =>
        table.LookupRowNumForValue(column, Latin1(value.Bytes));

    /// <summary>t6mp 006d1330: StringTable_LookupRowNumForValue, three keys (server 006fae20); an unused key is
    /// column -1 with a NULL value.</summary>
    public static int LUI_CoD_T0Seam_StringTableLookupRowNumForValues(T6StringTable table, int column1, LuiCStr value1,
        int column2, LuiCStr value2, int column3, LuiCStr value3) =>
        table.LookupRowNumForValues(column1, Latin1(value1.Bytes), column2, value2.IsNull ? null : Latin1(value2.Bytes),
                                    column3, value3.IsNull ? null : Latin1(value3.Bytes));

    /// <summary>t6mp 0049b6e0: Com_HashString(s, 0) (NULL -> 0).</summary>
    public static int LUI_CoD_T0Seam_ComHashString(LuiCStr s) => s.IsNull ? 0 : T6UiAssets.ComHashString(s.Bytes);

    // =============================================================================================================
    // Localisation (stringed_hooks / ui_main)
    // =============================================================================================================

    /// <summary>
    /// t6mp 00677bd0: SEH_StringEd_GetString (server 006a0ed0): a reference that is empty, one character long or
    /// starts with '^' is returned unchanged; any other is SE_GetString_FastFile's LocalizeEntry value, NULL when no
    /// loaded zone defines it.
    /// </summary>
    public static LuiCStr LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr reference)
    {
        var r = reference.Bytes;
        if (r.Length != 0 && r.Length != 1 && r[0] != '^')
            return LuiCStr.CopyOrNull(Assets.SeGetStringFastFile(Latin1(r)));
        return reference;
    }

    /// <summary>
    /// t6mp 00456ac0: UI_ReplaceConversions (server 006b1c00, ui_main.obj:1846-1925). out is cleared (outSize bytes);
    /// a NULL source leaves it empty; a source without "&amp;&amp;" is copied with I_strncpyz. Otherwise, with at
    /// most 9 arguments, "&amp;&amp;&lt;digit n&gt;" is replaced by argument n (1-based) while both indices stay inside
    /// the buffer; a digit outside 1..argCount (or above 9) or a NULL argument stops the copy there (nothing more is
    /// written, and the button-animation filter is not run). A completed copy ends with
    /// UI_FilterStringForButtonAnimation(out, outSize).
    /// </summary>
    public static void LUI_CoD_T0Seam_UI_ReplaceConversions(LuiCStr source, LUI_CoD_ConversionArguments? args, byte[] output, int outSize)
    {
        Array.Clear(output, 0, outSize);
        if (source.IsNull)
            return;
        var src = source.Bytes;
        if (src.IndexOf("&&"u8) < 0)
        {
            I_strncpyz(output, source, outSize);
            return;
        }
        if (args is null || args.argCount >= 10)
            return;
        int length = src.Length;
        if (length <= 0)
            return;
        int o = 0;
        int i = 0;
        do
        {
            if (outSize <= o)
                break;
            // strncmp(source + i, "&&", 2) == 0 && isdigit((int)(signed char)source[i + 2]): bytes 0x80..0xff are
            // negative and not digits in the "C" locale's signed-index ctype table.
            if (i + 1 < length && src[i] == '&' && src[i + 1] == '&' && i + 2 < length && src[i + 2] >= '0' && src[i + 2] <= '9')
            {
                int n = src[i + 2] - '1';
                if (n < 0 || args.argCount <= n || 8 < n)
                    return;
                var a = args.args[n];
                if (a.IsNull)
                    return;
                var ab = a.Bytes;
                for (int k = 0; k < ab.Length; ++k)
                {
                    if (outSize <= o)
                        break;
                    output[o++] = ab[k];
                }
                i += 3;
            }
            else
            {
                output[o++] = src[i++];
            }
        } while (i < length);
        UI_FilterStringForButtonAnimation(output, (uint)outSize);
    }

    /// <summary>
    /// UI_FilterStringForButtonAnimation (server 006b1b70, ui_main.obj:603-633): unless the language is 10, during the
    /// last 200 ms of every second (Sys_Milliseconds % 1000 &gt; 800) the button glyph bytes 0x10 / 0x11 become their
    /// pressed forms 0xbc / 0xbd.
    /// </summary>
    public static void UI_FilterStringForButtonAnimation(byte[] str, uint strMaxSize)
    {
        if (E.currentLanguage == 10)
            return;
        if (800 < T6.Content.Lui.Lui.Sys_Milliseconds() % 1000)
        {
            for (uint i = 0; i < strMaxSize && str[i] != 0; ++i)
            {
                if (str[i] == 0x10)
                    str[i] = 0xbc;
                else if (str[i] == 0x11)
                    str[i] = 0xbd;
            }
        }
    }

    /// <summary>Com_sprintf(dest, size, fmt, s) with one string argument.</summary>
    public static void LUI_CoD_T0Seam_ComSprintfString(byte[] dest, int size, ReadOnlySpan<byte> fmt, LuiCStr s) =>
        Com_sprintf(dest, size, fmt, s.Arg);

    // =============================================================================================================
    // Command buffer
    // =============================================================================================================

    /// <summary>
    /// t6mp 004e78c0: Cbuf_ExecuteBuffer = 00888f70(lcn, controller, NULL, text), Cbuf_ExecuteBufferInternal: the
    /// client's command system (LuiCodCmd). The host's <see cref="LuiCodEngine.CbufExecuteBuffer"/> observes the text
    /// first. A NULL text faults in retail (strlen): a loud trap.
    /// </summary>
    public static void LUI_CoD_T0Seam_CbufExecuteBuffer(int localClientNum, int controllerIndex, LuiCStr text)
    {
        var e = E;
        e.CbufExecuteBuffer?.Invoke(localClientNum, controllerIndex, text.IsNull ? null : text.Bytes.ToArray());
        if (text.IsNull)
            throw new HksTrapException(0x00888f7a, "Cbuf_ExecuteBufferInternal: strlen(NULL)");
        e.Cmd.Cbuf_ExecuteBuffer(localClientNum, controllerIndex, text.Bytes);
    }

    // =============================================================================================================
    // Unlockable items (bg_unlockable_items_mp): s_unlockableItems as BG_UnlockableItemsInit (00481f60) builds it
    // (BgUnlockables.cs). The bindings that read it are reached from checkclasses.lua / the create-a-class menus.
    // =============================================================================================================

    static BgUnlockables Unlockables => E.Unlockables;

    /// <summary>t6mp 00530d30: isValid &amp;&amp; !isNullItem of the item (BgUnlockables.BG_UnlockablesItemIndexValid_desc).</summary>
    public static int LUI_CoD_T0Seam_ItemIndexValid(int itemIndex) => Unlockables.BG_UnlockablesItemIndexValid_desc(itemIndex) ? 1 : 0;

    /// <summary>t6mp 00467b90 -> 0094a9c0(column 4); NULL for no item.</summary>
    public static LuiCStr LUI_CoD_T0Seam_GetItemRef(int itemIndex) =>
        LuiCStr.CopyOrNull(Unlockables.BG_UnlockablesGetColStringForItemIndex(itemIndex, 4));

    /// <summary>t6mp 005b8970: s_itemGroupNames[group] of a valid item whose group is &lt;= 0x13, else NULL.</summary>
    public static LuiCStr LUI_CoD_T0Seam_GetItemGroupName(int itemIndex)
    {
        int item = Unlockables.BG_UnlockablesGetItemInfo(itemIndex, 0x005b8974);
        if (item < 0)
            return LuiCStr.Null;
        uint group = (uint)Unlockables.I32(item + BgUnlockables.item_group);
        return group <= 0x13 ? LuiCStr.Copy(BgUnlockables.s_itemGroupNames[group]) : LuiCStr.Null;
    }

    /// <summary>
    /// t6mp 005e3330: BG_UnlockablesGetDefaultClassSlotIndexFromName(className, slotName): the class (s_loadoutClassNames,
    /// I_stricmp; NULL -> -1) and the slot (BG_UnlockablesGetLoadoutSlotFromString 0043a930); either -1, a class &gt; 14 or
    /// a slot &gt; 0x2b -> 0. defaultClassLoadouts[class][slot]; -1 -> BG_UnlockablesGetDefaultItem (00461470:
    /// defaultItems[slot] for slot &lt;= 0x2b, else 0).
    /// </summary>
    public static int LUI_CoD_T0Seam_GetDefaultClassSlotIndexFromName(LuiCStr className, LuiCStr slotName)
    {
        int k = BgUnlockables.BG_UnlockablesGetClassIndexFromName(className.IsNull ? default : className.Bytes, className.IsNull);
        int slot = slotName.IsNull ? -1 : BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(slotName.Bytes);
        if (k == -1 || slot == -1 || (uint)k > 0xe || (uint)slot > 0x2b)
            return 0;
        int v = Unlockables.DefaultClassLoadout(k * BgUnlockables.LOADOUTSLOT_COUNT + slot);
        if (v != -1)
            return v;
        return Unlockables.I16(BgUnlockables.defaultItemsOffset + slot * 2);
    }

    /// <summary>t6mp 006d7810: numAttachments[0] of a valid item, else 0.</summary>
    public static int LUI_CoD_T0Seam_GetNumItemAttachments(int itemIndex) => Unlockables.BG_UnlockablesGetNumItemAttachments(itemIndex);

    /// <summary>t6mp 00651b70: loadoutSlot of a valid item, else -1.</summary>
    public static int LUI_CoD_T0Seam_GetItemLoadoutSlot(int itemIndex) => Unlockables.BG_UnlockablesGetItemLoadoutSlot(itemIndex);

    /// <summary>t6mp 006fda40: s_loadoutNames[slot] for slot &lt;= 0x2b, else NULL.</summary>
    public static LuiCStr LUI_CoD_T0Seam_GetLoadoutSlotName(int loadoutSlot) =>
        LuiCStr.CopyOrNull(BgUnlockables.BG_GetLoadoutSlotName_desc(loadoutSlot));

    // =============================================================================================================
    // Live / stats
    // =============================================================================================================

    public static int LUI_CoD_T0Seam_LocalClientGetControllerIndex(int localClientNum) =>
        Com_LocalClient_GetControllerIndex(localClientNum);

    /// <summary>
    /// t6mp 00672f20 &amp;&amp; 004b9f10 (lui_cod_t0_seam_client.cpp:333-356): the user record's signInState must be
    /// 2 (signed in to Demonware), its connectionState 10 (WIN_STATUS_CONNECTED), the Demonware lobby connected, and
    /// LiveStorage_DoWeHaveAllStats. As retail the controller is not range-checked (PC has one record).
    /// </summary>
    public static int LUI_CoD_T0Seam_AreStatsFetched(int controllerIndex)
    {
        var e = E;
        if (controllerIndex != 0)
            throw new HksTrapException(0x00672f20, $"s_winUserData[{controllerIndex}]: PC has one Live user record");
        if (e.liveSignInState < 1 || e.liveSignInState != 2)
            return 0;
        if (e.liveConnectionState != 10)
            return 0;
        if (!e.demonwareLobbyConnected)
            return 0;
        return e.liveStorageHaveAllStats ? 1 : 0;
    }
}
