using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The class sets (ddl_mp/class_sets.ddl, publicMatchClassSets / customMatchClassSets / leagueMatchClassSets): the console commands
// zero*MatchClassSet, copyTo*MatchClassSet and set*MatchClassSetNameFromLocString (t6mp 00949ea0..0094a350, run by mp/stats_init.cfg).
// The bodies are the recomp's client-side sources (BG_UnlockablesZeroClassSet 0085bd90, CopyToClassSet 0085c110,
// SetClassSetNameFromLocStringCmdInternal 0085c540 and their wrappers, [recomp-unproven]); each does nothing unless the dvar
// tu8_useClassSets is set (default true). NOT RETAIL: the class sets buffer is a local file next to the stats file
// ("classsets_<mp|zm>_<xuid>.bin"), the retail one is downloaded with the stats (classSets.classSetsBuffer).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the local class sets buffer (null until the connection came up, or without the class sets DDL).</summary>
    public byte[]? liveClassSetsBuffer_notRetail;
}

internal static partial class LuiCodParty
{
    static byte[]? s_classSetsSaved;

    static string Live_ClassSetsFileName() => $"classsets_{(E.ModeProfile.IsZombies ? "zm" : "mp")}_{E.liveXuid:x16}.bin";

    internal static void Live_PrepareClassSets_NotRetail()
    {
        var e = E;
        if (e.s_classSetsDDL == 0)
        {
            e.liveClassSetsBuffer_notRetail = null;
            return;
        }
        int size = DDL_GetBufferSize(e.s_classSetsDDL);
        var fresh = new byte[size];
        DDL_ResetBuffer(fresh, size, e.s_classSetsDDL);
        if (T6RetailWire.Enabled)
        {
            // retail wire: the class sets are the platform's mpClassSets (T6RetailStats), never a local file; missing / invalid = the defaults
            e.liveClassSetsBuffer_notRetail = T6RetailWire.CurrentClassSetsMemory is { } read && read.Length == size ? (byte[])read.Clone() : fresh;
            s_classSetsSaved = null;
            return;
        }
        byte[]? saved = e.PlayersFiles.Read(Live_ClassSetsFileName());
        if (saved is { } s && s.Length == size && s.AsSpan(4, 4).SequenceEqual(fresh.AsSpan(4, 4)))
        {
            e.liveClassSetsBuffer_notRetail = s;
            s_classSetsSaved = (byte[])s.Clone();
        }
        else
        {
            e.liveClassSetsBuffer_notRetail = fresh;
            s_classSetsSaved = null;
        }
    }

    internal static void Live_SaveClassSets_NotRetail()
    {
        if (T6RetailWire.Enabled)
            return;   // retail wire: read only, nothing is written
        var buffer = E.liveClassSetsBuffer_notRetail;
        if (buffer == null || (s_classSetsSaved != null && s_classSetsSaved.AsSpan().SequenceEqual(buffer)))
            return;
        E.PlayersFiles.Write(Live_ClassSetsFileName(), buffer);
        s_classSetsSaved = (byte[])buffer.Clone();
    }

    /// <param name="action">0 zero, 1 copyTo, 2 setNameFromLocString.</param>
    /// <param name="setName">"publicMatchClassSets", "customMatchClassSets" or "leagueMatchClassSets".</param>
    internal static void LiveClassSets_Command_NotRetail(LuiCodCmd cmd, int action, string setName)
    {
        var e = E;
        if (!Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8)))
            return;
        var buffer = e.liveClassSetsBuffer_notRetail;
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, e.s_classSetsDDL);
        var sets = new LuiCodDdlState();
        if (buffer == null || e.s_classSetsDDL == 0 || !DDL_MoveToName(root, System.Text.Encoding.ASCII.GetBytes(setName), ref sets))
            return;
        string usage = action switch
        {
            0 => "zeroClassSet usage: zeroClassSet <classSetIndex>\n",
            1 => "copyToClassSet usage: copyToClassSet <classSetIndex>\n",
            _ => "setClassSetNameFromLocString usage: setClassSetNameFromLocString <classSetIndex> <stringReference>\n",
        };
        if (action == 2 ? cmd.Cmd_Argc() != 3 : cmd.Cmd_Argc() < 2)
        {
            LuiCodSeam.Print(usage);
            return;
        }
        string index = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1))).ToString();
        var indexBytes = System.Text.Encoding.ASCII.GetBytes(index);
        var st = new LuiCodDdlState();
        if (action == 2)
        {
            LuiCStr name = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(cmd.Cmd_Argv(2)), "class set name string"u8, 1);
            if (!name.IsNull && name.Bytes.Length > 0 && DDL_MoveTo(sets, ref st, indexBytes, "classSetName"u8.ToArray()))
            {
                DDL_SetString(ref st, name.Bytes, buffer);
                Live_SaveClassSets_NotRetail();
            }
            return;
        }
        var customClass = new LuiCodDdlState();
        var customName = new LuiCodDdlState();
        if (!DDL_MoveTo(sets, ref customClass, indexBytes, "customclass"u8.ToArray()) || !DDL_MoveTo(sets, ref customName, indexBytes, "customClassName"u8.ToArray()))
            return;
        if (action == 0)
        {
            // BG_UnlockablesZeroClassSet: every class of the set zeroed and named CLASS_SLOT<n>.
            int count = MemberArraySize(customClass.member);
            for (int i = 0; i < count; ++i)
            {
                var c = new LuiCodDdlState();
                var n = new LuiCodDdlState();
                if (!DDL_MoveToIndex(customClass, i, ref c, true) || !DDL_MoveToIndex(customName, i, ref n, true))
                    break;
                int bits = MemberSizeBits(c.member) / Math.Max(1, MemberArraySize(c.member));
                for (int done = 0; done < bits; done += 32)
                    DDL_Buffer_WriteBits(buffer, c.absoluteOffset + done, Math.Min(32, bits - done), 0);
                LuiCStr slot = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(System.Text.Encoding.ASCII.GetBytes($"CLASS_SLOT{i + 1}")), "class set name string"u8, 1);
                if (!slot.IsNull && slot.Bytes.Length > 0)
                    DDL_SetString(ref n, slot.Bytes, buffer);
            }
            Live_SaveClassSets_NotRetail();
            return;
        }
        // BG_UnlockablesCopyToClassSet: the stats' CAC classes (customclass / customClassName of the CAC root) copied into the set, class by class.
        var cac = LiveStats_GetCACRoot_NotRetail(0);
        if (cac.buffer == null || cac.rootState is not { } cacState)
            return;
        var srcClass = new LuiCodDdlState();
        var srcName = new LuiCodDdlState();
        if (!DDL_MoveToName(cacState, "customclass"u8, ref srcClass) || !DDL_MoveToName(cacState, "customClassName"u8, ref srcName))
            return;
        int copied = 0, skipped = 0;
        int classes = Math.Min(MemberArraySize(srcClass.member), MemberArraySize(customClass.member));
        for (int i = 0; i < classes; ++i)
        {
            var sc = new LuiCodDdlState(); var dc = new LuiCodDdlState();
            var sn = new LuiCodDdlState(); var dn = new LuiCodDdlState();
            if (DDL_MoveToIndex(srcClass, i, ref sc, true) && DDL_MoveToIndex(customClass, i, ref dc, true))
                Live_CopyDdlTree_NotRetail(sc, cac.buffer, dc, buffer, 0, ref copied, ref skipped, "customclass");
            if (DDL_MoveToIndex(srcName, i, ref sn, true) && DDL_MoveToIndex(customName, i, ref dn, true))
                Live_CopyDdlTree_NotRetail(sn, cac.buffer, dn, buffer, 0, ref copied, ref skipped, "customClassName");
        }
        Live_SaveClassSets_NotRetail();
    }
}

internal static partial class LuiCodParty
{
    static bool ClassSetsOn() => Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8));

    // t6mp 005dd4d0 (BG_UnlockablesGetClassSetsState [recomp lui_cod_mp_seam_client.cpp]): the class-sets root moved to publicMatchClassSets (game mode 0), customMatchClassSets (1) or
    // leagueMatchClassSets (6); false with the dvar off or in any other mode.
    internal static bool LiveClassSets_State_NotRetail(out LuiCodDdlState sets)
    {
        sets = new LuiCodDdlState();
        var e = E;
        if (!ClassSetsOn() || e.s_classSetsDDL == 0)
            return false;
        string? name = GameModeIsMode(0) ? "publicMatchClassSets" : GameModeIsMode(1) ? "customMatchClassSets" : GameModeIsMode(6) ? "leagueMatchClassSets" : null;
        if (name == null)
            return false;
        var root = new LuiCodDdlState();
        DDL_GetRootState(ref root, e.s_classSetsDDL);
        return DDL_MoveToName(root, System.Text.Encoding.ASCII.GetBytes(name), ref sets);
    }

    // t6mp 0094a3b0: the current-class-set-index stat under g_statsRootState: publicMatchClassSetIndex / customMatchClassSetIndex / leagueMatchClassSetIndex.
    internal static bool LiveClassSets_IndexState_NotRetail(out LuiCodDdlState state)
    {
        state = new LuiCodDdlState();
        if (!ClassSetsOn())
            return false;
        string? name = GameModeIsMode(0) ? "publicMatchClassSetIndex" : GameModeIsMode(1) ? "customMatchClassSetIndex" : GameModeIsMode(6) ? "leagueMatchClassSetIndex" : null;
        return name != null && E.liveStatsBuffer_notRetail != null && DDL_MoveToName(E.g_statsRootState, System.Text.Encoding.ASCII.GetBytes(name), ref state);
    }

    /// <summary>Engine.GetCurrentClassSetIndex (t6mp 0097e120): the stat, or -1 when it cannot be read.</summary>
    internal static int LiveClassSets_GetCurrentIndex_NotRetail() =>
        LiveClassSets_IndexState_NotRetail(out var state) ? (int)DDL_GetUInt(ref state, E.liveStatsBuffer_notRetail) : -1;

    /// <summary>Engine.SetCurrentClassSetIndex (t6mp 0097e180).</summary>
    internal static void LiveClassSets_SetCurrentIndex_NotRetail(int index)
    {
        if (LiveClassSets_IndexState_NotRetail(out var state) && DDL_SetInt(ref state, index, E.liveStatsBuffer_notRetail))
            Live_SaveLocalStats_NotRetail(false);
    }

    // t6mp 0097e330 [recomp lui_cod_seam_client.cpp]: 0 with the class sets off; the purchased count with the "mtx_storage" entitlement, else the default count when the MTX offer exists and
    // tu8_mtx_enabled >= 2. NOT RETAIL: the MTX store / entitlement service is Demonware's (Content_DoWeHaveMTX 0 in the port); the offer test is tu8_mtx_enabled >= 2 alone.
    internal static int LiveClassSets_Owned_NotRetail()
    {
        if (!ClassSetsOn())
            return 0;
        return DvarInt("tu8_mtx_enabled"u8) >= 2 ? DvarInt("tu8_defaultClassSetCount"u8) : 0;
    }

    /// <summary>Engine.CopyFromClassSet (t6mp 0097e1f0, set -> the CAC) / Engine.CopyToClassSet (0097e290, CAC -> set, and the class sets are marked for writing).</summary>
    internal static void LiveClassSets_Copy_NotRetail(int index, bool toSet)
    {
        var buffer = E.liveClassSetsBuffer_notRetail;
        if (buffer == null || !LiveClassSets_State_NotRetail(out var sets))
            return;
        var cac = LiveStats_GetCACRoot_NotRetail(0);
        if (cac.buffer == null || cac.rootState is not { } cacState)
            return;
        var indexBytes = System.Text.Encoding.ASCII.GetBytes(index.ToString());
        var setClass = new LuiCodDdlState(); var setName = new LuiCodDdlState();
        var cacClass = new LuiCodDdlState(); var cacName = new LuiCodDdlState();
        if (!DDL_MoveTo(sets, ref setClass, indexBytes, "customclass"u8.ToArray()) || !DDL_MoveTo(sets, ref setName, indexBytes, "customClassName"u8.ToArray()) ||
            !DDL_MoveToName(cacState, "customclass"u8, ref cacClass) || !DDL_MoveToName(cacState, "customClassName"u8, ref cacName))
            return;
        int copied = 0, skipped = 0;
        int classes = Math.Min(MemberArraySize(cacClass.member), MemberArraySize(setClass.member));
        for (int i = 0; i < classes; ++i)
        {
            var a = new LuiCodDdlState(); var b = new LuiCodDdlState(); var c = new LuiCodDdlState(); var d = new LuiCodDdlState();
            if (DDL_MoveToIndex(cacClass, i, ref a, true) && DDL_MoveToIndex(setClass, i, ref b, true))
            {
                if (toSet) Live_CopyDdlTree_NotRetail(a, cac.buffer, b, buffer, 0, ref copied, ref skipped, "customclass");
                else Live_CopyDdlTree_NotRetail(b, buffer, a, cac.buffer, 0, ref copied, ref skipped, "customclass");
            }
            if (DDL_MoveToIndex(cacName, i, ref c, true) && DDL_MoveToIndex(setName, i, ref d, true))
            {
                if (toSet) Live_CopyDdlTree_NotRetail(c, cac.buffer, d, buffer, 0, ref copied, ref skipped, "customClassName");
                else Live_CopyDdlTree_NotRetail(d, buffer, c, cac.buffer, 0, ref copied, ref skipped, "customClassName");
            }
        }
        if (toSet)
            Live_SaveClassSets_NotRetail();
        else
            Live_SaveLocalStats_NotRetail(false);
    }

    /// <summary>Engine.GetClassSetName (t6mp 009819e0): the set's classSetName, null when it cannot be moved to.</summary>
    internal static LuiCStr? LiveClassSets_GetName_NotRetail(int index)
    {
        var buffer = E.liveClassSetsBuffer_notRetail;
        var st = new LuiCodDdlState();
        if (buffer == null || !LiveClassSets_State_NotRetail(out var sets) || !DDL_MoveTo(sets, ref st, System.Text.Encoding.ASCII.GetBytes(index.ToString()), "classSetName"u8.ToArray()))
            return null;
        return DDL_GetString(ref st, buffer);
    }

    /// <summary>Engine.SetClassSetName (t6mp 0097e3f0).</summary>
    internal static void LiveClassSets_SetName_NotRetail(int index, ReadOnlySpan<byte> name)
    {
        var buffer = E.liveClassSetsBuffer_notRetail;
        var st = new LuiCodDdlState();
        if (buffer == null || !LiveClassSets_State_NotRetail(out var sets) || !DDL_MoveTo(sets, ref st, System.Text.Encoding.ASCII.GetBytes(index.ToString()), "classSetName"u8.ToArray()))
            return;
        DDL_SetString(ref st, name, buffer);
        Live_SaveClassSets_NotRetail();
    }
}

internal static partial class LuiCodFunctions
{
    // t6mp 0097e120 / 0097e180 / 0097e1f0 / 0097e290 / 0097e330 / 0097e3f0 / 009819e0 (the recomp's lui_cod_mp_seam_client.cpp / lui_cod_seam_client.cpp bodies [recomp-unproven]):
    // each does nothing (no result) with tu8_useClassSets off, except GetNumberOfClassSetsOwned (0).
    [LuiCodFunction(0x0097e120)]
    public static int LUI_CoD_LuaCall_GetCurrentClassSetIndex(uint L)
    {
        if (!Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8)))
            return 0;
        lui_t0_pushnumber(L, LuiCodParty.LiveClassSets_GetCurrentIndex_NotRetail());
        return 1;
    }

    [LuiCodFunction(0x0097e180)]
    public static int LUI_CoD_LuaCall_SetCurrentClassSetIndex(uint L)
    {
        if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8)))
            LuiCodParty.LiveClassSets_SetCurrentIndex_NotRetail(lui_t0_tointeger(L, 2));
        return 0;
    }

    [LuiCodFunction(0x0097e1f0)]
    public static int LUI_CoD_LuaCall_CopyFromClassSet(uint L)
    {
        LuiCodParty.LiveClassSets_Copy_NotRetail(lui_t0_tointeger(L, 2), toSet: false);
        return 0;
    }

    [LuiCodFunction(0x0097e290)]
    public static int LUI_CoD_LuaCall_CopyToClassSet(uint L)
    {
        LuiCodParty.LiveClassSets_Copy_NotRetail(lui_t0_tointeger(L, 2), toSet: true);
        return 0;
    }

    [LuiCodFunction(0x0097e330)]
    public static int LUI_CoD_LuaCall_GetNumberOfClassSetsOwned(uint L)
    {
        lui_t0_pushnumber(L, LuiCodParty.LiveClassSets_Owned_NotRetail());
        return 1;
    }

    [LuiCodFunction(0x0097e3f0)]
    public static int LUI_CoD_LuaCall_SetClassSetName(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 3);
        if (!name.IsNull)
            LuiCodParty.LiveClassSets_SetName_NotRetail(lui_t0_tointeger(L, 2), name.Bytes);
        return 0;
    }

    [LuiCodFunction(0x009819e0)]
    public static int LUI_CoD_LuaCall_GetClassSetName(uint L)
    {
        if (!Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8)))
            return 0;
        if (LuiCodParty.LiveClassSets_GetName_NotRetail(lui_t0_tointeger(L, 2)) is not { } name)
            return 0;
        lui_t0_pushstring(L, name);
        return 1;
    }
}
