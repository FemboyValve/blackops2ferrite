using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The UI's map and gametype lists (sharedUiInfo: the maps 02965590.., the gametypes 02959878..) that
// UI_InitOnceForAllClients (t6mp 005010c0) builds at every CL_InitUI, and the name lookups the connect screen
// (UI_DrawConnectScreen 006dc610) and other UI code read from them. Transcribed from the decrypted t6mp image.
//
// The lists are process state (LuiCodEngine). Fixed-size fields keep their retail sizes: the I_strncpyz truncation
// of each copy is the retail one.
// ============================================================================

/// <summary>One mapInfo of sharedUiInfo's map list (t6mp stride 0x130, entry 0 at 02965590).</summary>
internal sealed class UiMapInfo
{
    public readonly byte[] mapName = new byte[0x20];        // +0x00: mapsTable column 3 (the name reference)
    public readonly byte[] mapLoadName = new byte[0x18];    // +0x20: column 0 (the zone name)
    public readonly byte[] mapNameCaps = new byte[0x20];    // +0x38: "%s%s" mapName "_CAPS"
    public int mapRestricted;                               // +0x58: column 10 == "YES" (I_strcmp)
    public readonly byte[] imageName = new byte[0x10];      // +0x5c: column 1
    public int mapPack;                                     // +0x6c: atoi(column 11)
}

/// <summary>One gameTypeInfo of sharedUiInfo's gametype list (t6mp stride 0x70, entry 0 at 02959878).</summary>
internal sealed class UiGameTypeInfo
{
    public readonly byte[] gameType = new byte[0xc];        // +0x00
    public readonly byte[] gameTypeName = new byte[0x20];   // +0x0c
    public readonly byte[] gameTypeFlags = new byte[0x20];  // +0x2c
    public readonly byte[] gameTypeCaps = new byte[0x20];   // +0x4c
}

/// <summary>One entry of the gametypesTable.csv list (t6mp stride 0x70, entry 0 at 0295c480).</summary>
internal sealed class UiGametypeTableEntry
{
    public readonly byte[] gametype = new byte[0xc];        // +0x00: column 1
    public readonly byte[] name = new byte[0x20];           // +0x0c: column 2
    public int column4Yes;                                  // +0x6c: column 5 of the row whose column 4 is the index == "YES"
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The gametypesTable.csv list (0295c480, 0x70 each) and its count (0295c47c).</summary>
    public readonly UiGametypeTableEntry[] uiGametypeTable = [.. Enumerable.Range(0, 0x20).Select(_ => new UiGametypeTableEntry())];
    public int uiGametypeTableCount;

    /// <summary>sharedUiInfo.mapList (02965590, 0x9800 bytes = 0x80 entries) and mapCount (02965588).</summary>
    public readonly UiMapInfo[] uiMapList = [.. Enumerable.Range(0, 0x80).Select(_ => new UiMapInfo())];
    public int uiMapCount;

    /// <summary>The map pack names (0296ed90, 0x10 bytes each; written by UI_LoadMaps, read by no t6mp code).</summary>
    public readonly byte[][] uiMapPackNames = [.. Enumerable.Range(0, 0x20).Select(_ => new byte[0x10])];

    /// <summary>sharedUiInfo.gameTypes (02959878, stride 0x70, 0x20 entries) and numGameTypes (02959874).</summary>
    public readonly UiGameTypeInfo[] uiGameTypes = [.. Enumerable.Range(0, 0x20).Select(_ => new UiGameTypeInfo())];
    public int uiNumGameTypes;

    /// <summary>The second gametype list (02964788, stride 0x70, count 02964784): "All" first, then each gametype's
    /// name (+0x00), name (+0x0c) and caps (+0x4c) copies.</summary>
    public readonly UiGameTypeInfo[] uiJoinGameTypes = [.. Enumerable.Range(0, 0x20).Select(_ => new UiGameTypeInfo())];
    public int uiNumJoinGameTypes;
}

internal static partial class UiLists
{
    static LuiCodEngine E => LuiCodEngine.Current;

    static byte[] Latin1(string s) => System.Text.Encoding.Latin1.GetBytes(s);

    static string Text(ReadOnlySpan<byte> s)
    {
        int n = s.IndexOf((byte)0);
        return System.Text.Encoding.Latin1.GetString(n < 0 ? s : s[..n]);
    }

    static ReadOnlySpan<byte> CStr(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s : s.AsSpan(0, n);
    }

    static void Strncpyz(byte[] dest, ReadOnlySpan<byte> src, int size) => LuiCodSeam.I_strncpyz(dest, LuiCStr.Copy(src), size);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a1e10: UI_LoadMaps (disassembly 006a1e10..006a2036):
    //   table = StringTable_GetAsset(006b0bf0() = "mp/mapsTable.csv") (0049b6a0 copy into 0x15 bytes, 004976f0);
    //   memset(mapList, 0, 0x9800); 0296558c = 0;
    //   mapCount = atoi(StringTable_Lookup(table, 0, "maxnum_map", 1)) (0052ed80, 00a7300a);
    //   packs = atoi(Lookup(table, 0, "mappack_count", 1)); packName[i] (0x10) = Lookup(table, 1, va("%i", i), 0);
    //   for i < mapCount, key = "%i" (Com_sprintf, 4 bytes): mapPack = atoi(Lookup(table, 5, key, 0xb));
    //     mapLoadName (0x18) = Lookup(key, 0); mapName (0x20) = Lookup(key, 3); imageName (0x10) = Lookup(key, 1);
    //     mapNameCaps = Com_sprintf(0x20, "%s%s", mapName, "_CAPS"); mapRestricted = I_strcmp(Lookup(key, 10), "YES")
    //     == 0; and 006545a0(mapPack) (the pack is owned) counts into 0296558c, a counter no t6mp code reads.
    //   mapCount = the entries walked; Dvar_SetInt(ui_mapCount (025e2bf0), mapCount) (004100c0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void UI_LoadMaps(Dvars dvars)
    {
        var e = E;
        var assets = e.Assets ?? throw new InvalidOperationException("UI_LoadMaps: the UI assets are not attached");
        byte[] tableName = new byte[0x15];
        Strncpyz(tableName, Latin1(e.ModeProfile.MapsTable), 0x15);
        var table = assets.GetStringTable(Text(tableName));
        foreach (var map in e.uiMapList)
        {
            Array.Clear(map.mapName);
            Array.Clear(map.mapLoadName);
            Array.Clear(map.mapNameCaps);
            map.mapRestricted = 0;
            Array.Clear(map.imageName);
            map.mapPack = 0;
        }
        e.uiMapCount = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "maxnum_map", 1)));
        int packs = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "mappack_count", 1)));
        for (int i = 0; i < packs; ++i)
            Strncpyz(e.uiMapPackNames[i], table.Lookup(1, Key(i), 0), 0x10);
        int count = 0;
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            var map = e.uiMapList[i];
            string key = Key(i);
            map.mapPack = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(5, key, 0xb)));
            Strncpyz(map.mapLoadName, table.Lookup(5, key, 0), 0x18);
            Strncpyz(map.mapName, table.Lookup(5, key, 3), 0x20);
            Strncpyz(map.imageName, table.Lookup(5, key, 1), 0x10);
            LuiCodSeam.Com_sprintf(map.mapNameCaps, 0x20, "%s%s"u8, HksPrintfArg.Str(CStr(map.mapName)), HksPrintfArg.Str("_CAPS"u8));
            map.mapRestricted = table.Lookup(5, key, 10).AsSpan().SequenceEqual("YES"u8) ? 1 : 0;
            ++count;
        }
        e.uiMapCount = count;
        dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("ui_mapCount"u8) ??
            throw new HksTrapException(0x025e2bf0, "UI_LoadMaps: ui_mapCount is not registered"), count, DvarSetSource.Internal);
    }

    // Com_sprintf(buf, 4, "%i", i): at most three digits.
    static string Key(int i)
    {
        byte[] buffer = new byte[4];
        LuiCodSeam.Com_sprintf(buffer, 4, "%i"u8, i);
        return Text(buffer);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005b44f0 (descriptive UI_LoadGametypesTable_desc): table = StringTable_GetAsset("mp/gametypesTable.csv")
    // (004976f0); count (0295c47c) = atoi(StringTable_Lookup(table, 0, "maxnum_gametype", 1)) (0052ed80, 00a7300a).
    // For i < count, key = Com_sprintf(4, "%i", i): gametype (+0, 0xc) = the two-key lookup (004ebd80) of the row whose
    // column 0 is va("%d", 0) and column 5 is key, value column 1; name (+0xc, 0x20) the same row's column 2; +0x6c =
    // (StringTable_Lookup(table, 4, key, 5) == "YES") (I_strcmp 00555a80). The count is not bounded by retail (0x20
    // entries fit before the next global): a larger count is a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public static void UI_LoadGametypesTable_desc()
    {
        var e = E;
        var assets = e.Assets ?? throw new InvalidOperationException("UI_LoadGametypesTable: the UI assets are not attached");
        var table = assets.GetStringTable(e.ModeProfile.GametypesTable);
        if (e.ModeProfile.IsZombies) LoadZombieStartLocations();
        e.uiGametypeTableCount = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "maxnum_gametype", 1)));
        for (int i = 0; i < e.uiGametypeTableCount; ++i)
        {
            if (i >= e.uiGametypeTable.Length)
                throw new HksTrapException(0x005b4535, $"mp/gametypesTable.csv maxnum_gametype {e.uiGametypeTableCount} overruns the 0x20-entry list");
            var entry = e.uiGametypeTable[i];
            string key = Key(i);
            Strncpyz(entry.gametype, table.Lookup(0, "0", 5, key, 1), 0xc);
            Strncpyz(entry.name, table.Lookup(0, "0", 5, key, 2), 0x20);
            entry.column4Yes = table.Lookup(4, key, 5).AsSpan().SequenceEqual("YES"u8) ? 1 : 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00450900 (descriptive UI_LoadGameTypes_desc): numGameTypes = 0; the second list's count = 0, its entry 0
    // name (0xc) = "All" (00bde6b4) and +0xc = "", count 1; 008b2a30; no gametype: Com_Error(ERR_FATAL, 00befd30 with
    // "maps/mp/").
    // ---------------------------------------------------------------------------------------------------------------
    public static void UI_LoadGameTypes_desc()
    {
        var e = E;
        e.uiNumGameTypes = 0;
        e.uiNumJoinGameTypes = 0;
        Strncpyz(e.uiJoinGameTypes[0].gameType, "All"u8, 0xc);
        e.uiJoinGameTypes[0].gameTypeName[0] = 0;
        e.uiNumJoinGameTypes = 1;
        UI_ParseGameTypes_desc();
        if (e.uiNumGameTypes == 0)
            throw new HksTrapException(0x0045094b, $"UI_LoadGameTypes: no gametype in {GameTypesDirectory}_gametypes.txt (Com_Error ERR_FATAL)");
    }

    // Paired client evidence: t6mp 008b2a30 uses gametypes; t6zm 008b0f00
    // (008b0f11 list / 008b0fb7 descriptions) uses gametypes_zm, under maps/mp/.
    // The recovered shared body UI_GetGameTypesList_FastFile (server 006d92a0,
    // source_part129.cpp) selects the same two paths with session product bit 4.
    static string GameTypesDirectory => E.ModeProfile.IsZombies ? "maps/mp/gametypes_zm/" : "maps/mp/gametypes/";

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008b2a30 (descriptive): the RawFile "maps/mp/gametypes/_gametypes.txt" (va 00539660 of
    // "%sgametypes/_gametypes.txt"; DB_FindXAssetHeader(0x29, name, 1, -1) 0060b610; NULL: nothing), its buffer
    // (+8) walked with Com_Parse (006797a0) while the token is not empty and neither list is full (0x20): the token
    // is the gametype (0xc) in both lists; the RawFile "maps/mp/gametypes/<name>.txt" (00407e00 -> 0088a370: its
    // buffer or NULL) gives, token by token (Com_Parse), gameTypeName, gameTypeCaps and gameTypeFlags (0x20 each,
    // name and caps copied to the second list); without it gameTypeName = the gametype (both lists) and
    // gameTypeFlags = gameTypeName. Both counts advance.
    // ---------------------------------------------------------------------------------------------------------------
    static void UI_ParseGameTypes_desc()
    {
        var e = E;
        var assets = e.Assets ?? throw new InvalidOperationException("UI_LoadGameTypes: the UI assets are not attached");
        string directory = GameTypesDirectory;
        var list = assets.FindRawFile(directory + "_gametypes.txt");
        if (list is null)
            return;
        var data = BgCharPtr.Of(list.Bytes);
        byte[] token = BgParse.Com_Parse(ref data).Token.ToArray();
        while (token.Length != 0)
        {
            if (e.uiNumGameTypes == 0x20 || e.uiNumJoinGameTypes == 0x20)
                return;
            var gt = e.uiGameTypes[e.uiNumGameTypes];
            var join = e.uiJoinGameTypes[e.uiNumJoinGameTypes];
            Strncpyz(gt.gameType, token, 0xc);
            Strncpyz(join.gameType, CStr(gt.gameType), 0xc);
            var info = assets.FindRawFile(directory + Text(token) + ".txt");
            if (info is null)
            {
                Strncpyz(gt.gameTypeName, CStr(gt.gameType), 0x20);
                Strncpyz(join.gameTypeName, CStr(gt.gameTypeName), 0x20);
                Strncpyz(gt.gameTypeFlags, CStr(gt.gameTypeName), 0x20);
            }
            else
            {
                var infoData = BgCharPtr.Of(info.Bytes);
                Strncpyz(gt.gameTypeName, BgParse.Com_Parse(ref infoData).Token, 0x20);
                Strncpyz(join.gameTypeName, CStr(gt.gameTypeName), 0x20);
                Strncpyz(gt.gameTypeCaps, BgParse.Com_Parse(ref infoData).Token, 0x20);
                Strncpyz(join.gameTypeCaps, CStr(gt.gameTypeCaps), 0x20);
                Strncpyz(gt.gameTypeFlags, BgParse.Com_Parse(ref infoData).Token, 0x20);
            }
            ++e.uiNumGameTypes;
            ++e.uiNumJoinGameTypes;
            token = BgParse.Com_Parse(ref data).Token.ToArray();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007043e0: UI_GetMapDisplayNameCaps(mapName): the first map whose mapLoadName equals it (I_stricmp): its
    // mapNameCaps through UI_SafeTranslateString (005e8830); none: mapName itself.
    // ---------------------------------------------------------------------------------------------------------------
    public static LuiCStr UI_GetMapDisplayNameCaps(LuiCStr mapName)
    {
        var e = E;
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            if (CRuntime.StrnICmp(mapName.Bytes, CStr(e.uiMapList[i].mapLoadName), 0x7fffffff) == 0)
                return LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStr(e.uiMapList[i].mapNameCaps)));
        }
        return mapName;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00519020: UI_GetMapLocationName(mapName): the first map whose mapLoadName equals it (I_stricmp):
    // va("%s_LOC", mapName field) (00539660); none: mapName itself.
    // ---------------------------------------------------------------------------------------------------------------
    public static LuiCStr UI_GetMapLocationName(LuiCStr mapName)
    {
        var e = E;
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            if (CRuntime.StrnICmp(mapName.Bytes, CStr(e.uiMapList[i].mapLoadName), 0x7fffffff) == 0)
                return LuiCodSeam.va("%s_LOC"u8, HksPrintfArg.Str(CStr(e.uiMapList[i].mapName)));
        }
        return mapName;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00678cb0: UI_GetGameTypeDisplayNameCaps(gameType, suffix): the first gametype whose name equals gameType
    // (I_stricmp); none: gameType itself. A NULL suffix: UI_SafeTranslateString(gameTypeCaps). Otherwise
    // Com_sprintf(0x40, "%s_%s_CAPS", gameTypeName, suffix) is translated, and a reference that did not translate
    // (I_stricmp of the result and the reference is 0) falls back to the translated gameTypeCaps.
    // ---------------------------------------------------------------------------------------------------------------
    public static LuiCStr UI_GetGameTypeDisplayNameCaps(LuiCStr gameType, LuiCStr suffix)
    {
        var e = E;
        for (int i = 0; i < e.uiNumGameTypes; ++i)
        {
            var gt = e.uiGameTypes[i];
            if (CRuntime.StrnICmp(gameType.Bytes, CStr(gt.gameType), 0x7fffffff) != 0)
                continue;
            if (suffix.IsNull)
                return LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStr(gt.gameTypeCaps)));
            byte[] reference = new byte[0x40];
            LuiCodSeam.Com_sprintf(reference, 0x40, "%s_%s_CAPS"u8, HksPrintfArg.Str(CStr(gt.gameTypeName)), HksPrintfArg.Str(suffix.Bytes));
            LuiCStr translated = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStr(reference)));
            if (CRuntime.StrnICmp(translated.Bytes, CStr(reference), 0x7fffffff) == 0)
                return LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(CStr(gt.gameTypeCaps)));
            return translated;
        }
        return gameType;
    }
}
