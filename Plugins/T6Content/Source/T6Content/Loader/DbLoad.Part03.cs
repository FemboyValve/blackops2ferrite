namespace T6.Content.Loader;

// db_load.obj source_part03.cpp: Load_* functions (server addresses). Mark_* functions are not transcribed.
internal sealed partial class DbLoad
{
    // ===== 00526dd0: Load_GfxWorldPtr =====
    void Load_GfxWorldPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varGfxWorldPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varGfxWorldPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varGfxWorld = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxWorld;
            W32(varGfxWorldPtr, varGfxWorld);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GfxWorld();
            uint slot = varGfxWorldPtr;
            W32(slot, DB_AddXAsset(XAssetType.GfxWorld, U32(varGfxWorldPtr)));
            if (inserted != 0)
                W32(inserted, U32(varGfxWorldPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005258f0: Load_GfxWorldStreamInfo =====
    void Load_GfxWorldStreamInfo()
    {
        uint info = varGfxWorldStreamInfo;
        if (U32(varGfxWorldStreamInfo + L.GfxWorldStreamInfo.aabbTrees) != 0)
        {
            varGfxStreamingAabbTree = (g_streamPos + 0xf) & 0xfffffff0;
            W32(varGfxWorldStreamInfo + L.GfxWorldStreamInfo.aabbTrees, varGfxStreamingAabbTree);
            g_streamPos = varGfxStreamingAabbTree;
            Load_Stream(true, varGfxStreamingAabbTree, I32(info + L.GfxWorldStreamInfo.aabbTreeCount) * 0x30);
        }
        if (U32(varGfxWorldStreamInfo + L.GfxWorldStreamInfo.leafRefs) != 0)
        {
            uint count = varGfxWorldStreamInfo + L.GfxWorldStreamInfo.leafRefCount;
            varint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varint;
            W32(varGfxWorldStreamInfo + L.GfxWorldStreamInfo.leafRefs, varint);
            Load_Stream(true, varint, I32(count) * 4);
        }
    }

    // ===== 00525660: Load_GfxWorldVertexData0 =====
    void Load_GfxWorldVertexData0()
    {
        if (U32(varGfxWorldVertexData0 + L.GfxWorldVertexData0.data) != 0)
        {
            varbyte128 = (g_streamPos + 0x7f) & 0xffffff80;
            W32(varGfxWorldVertexData0 + L.GfxWorldVertexData0.data, varbyte128);
            g_streamPos = varbyte128;
            Load_Stream(true, varbyte128, I32(varGfxWorldDraw + L.GfxWorldDraw.vertexDataSize0));
        }
        uint vb = varGfxWorldVertexData0 + L.GfxWorldVertexData0.vb;
        varGfxVertexBuffer = vb;
        // R_AllocStaticVertexBuffer omitted (r_loadForRenderer): renderer-disabled path stores a null buffer.
        W32(vb, 0);
    }

    // ===== 00525700: Load_GfxWorldVertexData1 =====
    void Load_GfxWorldVertexData1()
    {
        if (U32(varGfxWorldVertexData1 + L.GfxWorldVertexData1.data) != 0)
        {
            varbyte128 = (g_streamPos + 0x7f) & 0xffffff80;
            W32(varGfxWorldVertexData1 + L.GfxWorldVertexData1.data, varbyte128);
            g_streamPos = varbyte128;
            Load_Stream(true, varbyte128, I32(varGfxWorldDraw + L.GfxWorldDraw.vertexDataSize1));
        }
        uint vb = varGfxWorldVertexData1 + L.GfxWorldVertexData1.vb;
        varGfxVertexBuffer = vb;
        // R_AllocStaticVertexBuffer omitted (r_loadForRenderer): renderer-disabled path stores a null buffer.
        W32(vb, 0);
    }

    // ===== 00527840: Load_Glass =====
    void Load_Glass()
    {
        uint glass = varGlass;
        uint def = U32(varGlass + L.Glass.glassDef);
        if (def != 0)
        {
            if (def == 0xffffffff)
            {
                varGlassDef = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varGlassDef;
                W32(varGlass + L.Glass.glassDef, varGlassDef);
                Load_GlassDef();
                glass = varGlass;
            }
            else
            {
                W32(varGlass + L.Glass.glassDef, DB_ConvertOffsetToPointer(def));
            }
        }
        if (U32(glass + L.Glass.outline) != 0)
        {
            varvec2_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varvec2_t;
            W32(glass + L.Glass.outline, varvec2_t);
            Load_Stream(true, varvec2_t, U8(glass + L.Glass.numOutlineVerts) * 8);
        }
    }

    // ===== 005278d0: Load_GlassArray =====
    void Load_GlassArray(int count)
    {
        if (!Load_Stream(true, varGlass, count * L.Glass.Size))
            return;
        uint glass = varGlass;
        for (; count > 0; --count, glass += L.Glass.Size)
        {
            varGlass = glass;
            Load_Glass();
        }
    }

    // ===== 005276d0: Load_GlassDef =====
    void Load_GlassDef()
    {
        if (!Load_Stream(true, varGlassDef, L.GlassDef.Size))
            return;
        varXString = varGlassDef + L.GlassDef.name;
        Load_XString();
        varMaterialHandle = varGlassDef + L.GlassDef.pristineMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varGlassDef + L.GlassDef.crackedMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varGlassDef + L.GlassDef.shardMaterial;
        Load_MaterialHandle(false);
        varXString = varGlassDef + L.GlassDef.crackSound;
        Load_XString();
        varXString = varGlassDef + L.GlassDef.shatterShound;
        Load_XString();
        varXString = varGlassDef + L.GlassDef.autoShatterShound;
        Load_XString();
        varFxEffectDefHandle = varGlassDef + L.GlassDef.crackEffect;
        Load_FxEffectDefHandle();
        varFxEffectDefHandle = varGlassDef + L.GlassDef.shatterEffect;
        Load_FxEffectDefHandle();
    }

    // ===== 00527920: Load_Glasses =====
    void Load_Glasses()
    {
        if (!Load_Stream(true, varGlasses, L.Glasses.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGlasses + L.Glasses.name;
        Load_XString();
        uint glasses = varGlasses;
        if (U32(varGlasses + L.Glasses.glasses) != 0)
        {
            varGlass = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGlass;
            W32(varGlasses + L.Glasses.glasses, varGlass);
            Load_GlassArray(I32(glasses + L.Glasses.numGlasses));
        }
        DB_PopStreamPos();
    }

    // ===== 00527a10: Load_GlassesPtr =====
    void Load_GlassesPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varGlassesPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varGlassesPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varGlasses = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGlasses;
            W32(varGlassesPtr, varGlasses);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_Glasses();
            uint slot = varGlassesPtr;
            W32(slot, DB_AddXAsset(XAssetType.Glasses, U32(varGlassesPtr)));
            if (inserted != 0)
                W32(inserted, U32(varGlassesPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00523990: Load_gump_info_tArray =====
    void Load_gump_info_tArray(int count)
    {
        if (!Load_Stream(false, vargump_info_t, count * L.gump_info_t.Size))
            return;
        uint info = vargump_info_t;
        for (; count > 0; --count, info += L.gump_info_t.Size)
        {
            vargump_info_t = info;
            varXString = info + L.gump_info_t.name;
            Load_XString();
        }
    }

    // ===== 0051c810: Load_imageDef_ptr =====
    void Load_imageDef_ptr()
    {
        if (U32(varimageDef_ptr) != 0)
        {
            varimageDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varimageDef_t;
            W32(varimageDef_ptr, varimageDef_t);
            Load_imageDef_t();
        }
    }

    // ===== 0051c770: Load_imageDef_t =====
    void Load_imageDef_t()
    {
        // Retail cases 1/2 zero the four ExpressionStatement fields, which span the whole 0x10-byte struct.
        if (!Load_Stream(true, varimageDef_t, L.imageDef_s.Size))
            return;
        varExpressionStatement = varimageDef_t + L.imageDef_s.materialExp;
        Load_ExpressionStatement();
    }

    // ===== 0051d4a0: Load_itemDef_ptrArray =====
    void Load_itemDef_ptrArray(int count)
    {
        if (!Load_Stream(true, varitemDef_ptr, count * 4))
            return;
        uint slot = varitemDef_ptr;
        for (; count > 0; --count, slot += 4)
        {
            varitemDef_ptr = slot;
            if (U32(slot) != 0)
            {
                varitemDef_t = (g_streamPos + 7) & 0xfffffff8;
                g_streamPos = varitemDef_t;
                W32(slot, varitemDef_t);
                Load_itemDef_t();
            }
        }
    }

    // ===== 0051d2a0: Load_itemDef_t =====
    void Load_itemDef_t()
    {
        if (!Load_Stream(true, varitemDef_t, L.itemDef_s.Size))
            return;
        varWindow = varitemDef_t + L.itemDef_s.window;
        varwindowDef_t = varitemDef_t + L.itemDef_s.window;
        Load_windowDef_t();
        varXString = varitemDef_t + L.itemDef_s.dvar;
        Load_XString();
        varXString = varitemDef_t + L.itemDef_s.profileVar;
        Load_XString();
        varXString = varitemDef_t + L.itemDef_s.dvarTest;
        Load_XString();
        varXString = varitemDef_t + L.itemDef_s.enableDvar;
        Load_XString();
        varitemDefData_t = varitemDef_t + L.itemDef_s.typeData;
        Load_itemDefData_t();
        if (U32(varitemDef_t + L.itemDef_s.rectExpData) != 0)
        {
            varrectData_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varrectData_t;
            W32(varitemDef_t + L.itemDef_s.rectExpData, varrectData_t);
            Load_rectData_t();
        }
        varExpressionStatement = varitemDef_t + L.itemDef_s.visibleExp;
        Load_ExpressionStatement();
        varExpressionStatement = varitemDef_t + L.itemDef_s.forecolorAExp;
        Load_ExpressionStatement();
        if (U32(varitemDef_t + L.itemDef_s.onEvent) != 0)
        {
            varGenericEventHandler = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventHandler;
            W32(varitemDef_t + L.itemDef_s.onEvent, varGenericEventHandler);
            Load_GenericEventHandler(true);
        }
        if (U32(varitemDef_t + L.itemDef_s.animInfo) != 0)
        {
            varUIAnimInfo = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varUIAnimInfo;
            W32(varitemDef_t + L.itemDef_s.animInfo, varUIAnimInfo);
            Load_UIAnimInfo();
        }
    }

    // ===== 0051d0d0: Load_itemDefData_t =====
    void Load_itemDefData_t()
    {
        int type = I32(varitemDef_t + L.itemDef_s.type);
        if (type == 1 || type == 3 || type == 0xf || type == 0x12 || type == 0x14 || type == 4 || type == 10
            || type == 0x16 || type == 5 || type == 0xe || type == 7 || type == 0xd || type == 9 || type == 0xc
            || type == 0x10 || type == 8 || type == 0xb)
        {
            vartextDef_ptr = varitemDefData_t + L.itemDefData_t.textDef;
            if (U32(varitemDefData_t + L.itemDefData_t.textDef) != 0)
            {
                vartextDef_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = vartextDef_t;
                W32(varitemDefData_t + L.itemDefData_t.textDef, vartextDef_t);
                Load_textDef_t();
            }
        }
        else
        {
            if (type == 2)
            {
                varimageDef_ptr = varitemDefData_t + L.itemDefData_t.imageDef;
                Load_imageDef_ptr();
                return;
            }
            if (type == 0x15 || type == 0x13)
            {
                varfocusItemDef_ptr = varitemDefData_t + L.itemDefData_t.blankButtonDef;
                Load_focusItemDef_ptr();
                return;
            }
            if (type == 6)
            {
                varownerDrawDef_ptr = varitemDefData_t + L.itemDefData_t.ownerDrawDef;
                Load_ownerDrawDef_ptr();
            }
        }
    }

    // ===== 0051be00: Load_ItemKeyHandler =====
    void Load_ItemKeyHandler(bool atStreamStart)
    {
        // Retail cases 1/2 zero key/keyScript/next, which span the whole 0xc-byte struct.
        uint handler = varItemKeyHandler;
        if (!Load_Stream(atStreamStart, varItemKeyHandler, L.ItemKeyHandler.Size))
            return;
        if (U32(handler + L.ItemKeyHandler.keyScript) != 0)
        {
            varGenericEventScript = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventScript;
            W32(handler + L.ItemKeyHandler.keyScript, varGenericEventScript);
            Load_GenericEventScript(true);
            handler = varItemKeyHandler;
        }
        if (U32(handler + L.ItemKeyHandler.next) != 0)
        {
            varItemKeyHandlerNext = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varItemKeyHandlerNext;
            W32(handler + L.ItemKeyHandler.next, varItemKeyHandlerNext);
            Load_ItemKeyHandlerNext();
        }
    }

    // ===== 0051bf10: Load_ItemKeyHandlerNext =====
    void Load_ItemKeyHandlerNext()
    {
        uint handler = varItemKeyHandlerNext;
        if (!Load_Stream(true, varItemKeyHandlerNext, L.ItemKeyHandler.Size))
            return;
        varItemKeyHandler = handler;
        Load_ItemKeyHandler(false);
    }

    // ===== 005235a0: Load_KeyValuePairArray =====
    void Load_KeyValuePairArray(int count)
    {
        if (!Load_Stream(true, varKeyValuePair, count * L.KeyValuePair.Size))
            return;
        uint pair = varKeyValuePair;
        for (; count > 0; --count, pair += L.KeyValuePair.Size)
        {
            varXString = pair + L.KeyValuePair.value;
            varKeyValuePair = pair;
            Load_XString();
        }
    }

    // ===== 005235f0: Load_KeyValuePairs =====
    void Load_KeyValuePairs()
    {
        // Retail cases 1/2 zero name/numVariables/keyValuePairs, which span the whole 0xc-byte struct.
        uint pairs = varKeyValuePairs;
        if (!Load_Stream(true, varKeyValuePairs, L.KeyValuePairs.Size))
            return;
        DB_PushStreamPos(5);
        varXString = pairs + L.KeyValuePairs.name;
        Load_XString();
        pairs = varKeyValuePairs;
        if (U32(varKeyValuePairs + L.KeyValuePairs.keyValuePairs) != 0)
        {
            varKeyValuePair = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varKeyValuePair;
            W32(varKeyValuePairs + L.KeyValuePairs.keyValuePairs, varKeyValuePair);
            Load_KeyValuePairArray(I32(pairs + L.KeyValuePairs.numVariables));
        }
        DB_PopStreamPos();
    }

    // ===== 005236d0: Load_KeyValuePairsPtr =====
    void Load_KeyValuePairsPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varKeyValuePairsPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varKeyValuePairsPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varKeyValuePairs = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varKeyValuePairs;
            W32(varKeyValuePairsPtr, varKeyValuePairs);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_KeyValuePairs();
            uint slot = varKeyValuePairsPtr;
            uint header = DB_AddXAsset(XAssetType.KeyValuePairs, U32(varKeyValuePairsPtr));
            W32(slot, header);
            // s_keyValuePairs[g_zoneIndex] = header (the registry KeyValuePairs_GetNextValue walks);
            // s_lastLoadedZoneIndex = g_zoneIndex is PORT-OMITTED (read by no ported code).
            db_.RegisterKeyValuePairs(header);
            if (inserted != 0)
                W32(inserted, U32(varKeyValuePairsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00524960: Load_LbColumnDefArray =====
    void Load_LbColumnDefArray(int count)
    {
        if (!Load_Stream(true, varLbColumnDef, count * L.LbColumnDef.Size))
            return;
        uint column = varLbColumnDef;
        for (; count > 0; --count, column += L.LbColumnDef.Size)
        {
            varLbColumnDef = column;
            varXString = column + L.LbColumnDef.name;
            Load_XString();
            varXString = varLbColumnDef + L.LbColumnDef.statName;
            Load_XString();
            varXString = varLbColumnDef + L.LbColumnDef.localization;
            Load_XString();
        }
    }

    // ===== 005249e0: Load_LeaderboardDef =====
    void Load_LeaderboardDef()
    {
        // Retail cases 1/2 zero all nine fields, which span the whole 0x24-byte struct.
        uint def = varLeaderboardDef;
        if (!Load_Stream(true, varLeaderboardDef, L.LeaderboardDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = def + L.LeaderboardDef.name;
        Load_XString();
        def = varLeaderboardDef;
        if (U32(varLeaderboardDef + L.LeaderboardDef.columns) != 0)
        {
            varLbColumnDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varLbColumnDef;
            W32(varLeaderboardDef + L.LeaderboardDef.columns, varLbColumnDef);
            Load_LbColumnDefArray(I32(def + L.LeaderboardDef.columnCount));
        }
        DB_PopStreamPos();
    }

    // ===== 00524ad0: Load_LeaderboardDefPtr =====
    void Load_LeaderboardDefPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varLeaderboardDefPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varLeaderboardDefPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varLeaderboardDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varLeaderboardDef;
            W32(varLeaderboardDefPtr, varLeaderboardDef);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_LeaderboardDef();
            uint slot = varLeaderboardDefPtr;
            W32(slot, DB_AddXAsset(XAssetType.Leaderboard, U32(varLeaderboardDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varLeaderboardDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c910: Load_listBoxDef_t =====
    void Load_listBoxDef_t()
    {
        if (!Load_Stream(true, varlistBoxDef_t, L.listBoxDef_s.Size))
            return;
        varMaterialHandle = varlistBoxDef_t + L.listBoxDef_s.selectIcon;
        Load_MaterialHandle(false);
        varMaterialHandle = varlistBoxDef_t + L.listBoxDef_s.backgroundItemListbox;
        Load_MaterialHandle(false);
        varMaterialHandle = varlistBoxDef_t + L.listBoxDef_s.highlightTexture;
        Load_MaterialHandle(false);
        uint listBox = varlistBoxDef_t;
        if (U32(varlistBoxDef_t + L.listBoxDef_s.rows) != 0)
        {
            varMenuRow = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMenuRow;
            W32(varlistBoxDef_t + L.listBoxDef_s.rows, varMenuRow);
            Load_MenuRowArray(I32(listBox + L.listBoxDef_s.maxRows));
        }
    }

    // ===== 0051dd30: Load_LocalizeEntry =====
    void Load_LocalizeEntry()
    {
        // Retail cases 1/2 zero value/name, which span the whole 8-byte struct.
        if (!Load_Stream(true, varLocalizeEntry, L.LocalizeEntry.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varLocalizeEntry + L.LocalizeEntry.value;
        Load_XString();
        varXString = varLocalizeEntry + L.LocalizeEntry.name;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 0051de00: Load_LocalizeEntryPtr =====
    void Load_LocalizeEntryPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varLocalizeEntryPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varLocalizeEntryPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varLocalizeEntry = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varLocalizeEntry;
            W32(varLocalizeEntryPtr, varLocalizeEntry);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_LocalizeEntry();
            uint slot = varLocalizeEntryPtr;
            W32(slot, DB_AddXAsset(XAssetType.LocalizeEntry, U32(varLocalizeEntryPtr)));
            if (inserted != 0)
                W32(inserted, U32(varLocalizeEntryPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051a110: Load_MapEnts =====
    void Load_MapEnts()
    {
        // Retail cases 1/2 zero name/entityString/numEntityChars and the six MapTriggers fields, which span the
        // whole 0x24-byte struct.
        uint ents = varMapEnts;
        if (!Load_Stream(true, varMapEnts, L.MapEnts.Size))
            return;
        DB_PushStreamPos(5);
        varXString = ents + L.MapEnts.name;
        Load_XString();
        uint ptr = g_streamPos;
        if (U32(varMapEnts + L.MapEnts.entityString) != 0)
        {
            uint count = varMapEnts + L.MapEnts.numEntityChars;
            W32(varMapEnts + L.MapEnts.entityString, g_streamPos);
            varchar = ptr;
            Load_Stream(true, ptr, I32(count));
        }
        varMapTriggers = varMapEnts + L.MapEnts.trigger;
        Load_MapTriggers();
        DB_PopStreamPos();
    }

    // ===== 0051a220: Load_MapEntsPtr =====
    void Load_MapEntsPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varMapEntsPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varMapEntsPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varMapEnts = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMapEnts;
            W32(varMapEntsPtr, varMapEnts);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_MapEnts();
            uint slot = varMapEntsPtr;
            W32(slot, DB_AddXAsset(XAssetType.MapEnts, U32(varMapEntsPtr)));
            if (inserted != 0)
                W32(inserted, U32(varMapEntsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051a000: Load_MapTriggers =====
    void Load_MapTriggers()
    {
        uint triggers = varMapTriggers;
        uint models = U32(varMapTriggers + L.MapTriggers.models);
        if (models != 0)
        {
            if (models == 0xffffffff)
            {
                uint count = varMapTriggers + L.MapTriggers.count;
                varTriggerModel = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varTriggerModel;
                W32(varMapTriggers + L.MapTriggers.models, varTriggerModel);
                Load_Stream(true, varTriggerModel, (int)(U32(count) * 8));
                triggers = varMapTriggers;
            }
            else
            {
                W32(varMapTriggers + L.MapTriggers.models, DB_ConvertOffsetToPointer(models));
            }
        }
        uint hulls = U32(triggers + L.MapTriggers.hulls);
        if (hulls != 0)
        {
            if (hulls == 0xffffffff)
            {
                varTriggerHull = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varTriggerHull;
                W32(triggers + L.MapTriggers.hulls, varTriggerHull);
                Load_Stream(true, varTriggerHull, (int)(U32(triggers + L.MapTriggers.hullCount) << 5));
                triggers = varMapTriggers;
            }
            else
            {
                W32(triggers + L.MapTriggers.hulls, DB_ConvertOffsetToPointer(hulls));
            }
        }
        uint slabs = U32(triggers + L.MapTriggers.slabs);
        if (slabs != 0)
        {
            if (slabs == 0xffffffff)
            {
                varTriggerSlab = (g_streamPos + 3) & 0xfffffffc;
                W32(triggers + L.MapTriggers.slabs, varTriggerSlab);
                g_streamPos = varTriggerSlab;
                Load_Stream(true, varTriggerSlab, (int)(U32(triggers + L.MapTriggers.slabCount) * 0x14));
                return;
            }
            W32(triggers + L.MapTriggers.slabs, DB_ConvertOffsetToPointer(slabs));
        }
    }

    // ===== 00516770: Load_Material =====
    void Load_Material()
    {
        if (!Load_Stream(true, varMaterial, L.Material.Size))
            return;
        DB_PushStreamPos(5);
        varMaterialInfo = varMaterial + L.Material.info;
        varXString = varMaterial;
        Load_XString();
        varMaterialTechniqueSetPtr = varMaterial + L.Material.field8_0x5c;
        Load_MaterialTechniqueSetPtr();
        uint material = varMaterial;
        uint textures = U32(varMaterial + L.Material.textureTable);
        if (textures != 0)
        {
            if (textures == 0xffffffff)
            {
                varMaterialTextureDef = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varMaterialTextureDef;
                W32(varMaterial + L.Material.textureTable, varMaterialTextureDef);
                Load_MaterialTextureDefArray(U8(material + L.Material.textureCount));
                material = varMaterial;
            }
            else
            {
                W32(varMaterial + L.Material.textureTable, DB_ConvertOffsetToPointer(textures));
            }
        }
        uint constantsSlot = material + L.Material.field10_0x64 + L.Material_u_100.localConstantTable;
        uint constants = U32(constantsSlot);
        if (constants != 0)
        {
            if (constants == 0xffffffff)
            {
                varMaterialConstantDef = (g_streamPos + 0xf) & 0xfffffff0;
                g_streamPos = varMaterialConstantDef;
                W32(constantsSlot, varMaterialConstantDef);
                Load_Stream(true, varMaterialConstantDef, U8(material + L.Material.constantCount) << 5);
                material = varMaterial;
            }
            else
            {
                W32(constantsSlot, DB_ConvertOffsetToPointer(constants));
            }
        }
        uint stateBits = U32(material + L.Material.stateBitsTable);
        if (stateBits != 0)
        {
            if (stateBits == 0xffffffff)
            {
                varGfxStateBitsTable = (g_streamPos + 7) & 0xfffffff8;
                g_streamPos = varGfxStateBitsTable;
                W32(material + L.Material.stateBitsTable, varGfxStateBitsTable);
                Load_GfxStateBitsTableArray(U8(material + L.Material.stateBitsCount));
                material = varMaterial;
            }
            else
            {
                W32(material + L.Material.stateBitsTable, DB_ConvertOffsetToPointer(stateBits));
            }
        }
        uint savedHandle = varMaterialHandle;
        varMaterialHandle = material + L.Material.thermalMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = savedHandle;
        DB_PopStreamPos();
    }

    // ===== 005161a0: Load_MaterialArgumentDef =====
    void Load_MaterialArgumentDef()
    {
        ushort type = U16(varMaterialShaderArgument + L.MaterialShaderArgument.type);
        if (type == 1 || type == 7)
        {
            uint value = U32(varMaterialArgumentDef);
            if (value != 0)
            {
                if (value == 0xffffffff)
                {
                    varfloat = (g_streamPos + 3) & 0xfffffffc;
                    g_streamPos = varfloat;
                    W32(varMaterialArgumentDef, varfloat);
                    Load_Stream(true, varfloat, 0x10);
                    return;
                }
                W32(varMaterialArgumentDef, DB_ConvertOffsetToPointer(value));
            }
        }
    }

    // ===== 00516960: Load_MaterialHandle =====
    void Load_MaterialHandle(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varMaterialHandle, 4))
            return;
        DB_PushStreamPos(0);
        uint ptr = U32(varMaterialHandle);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varMaterialHandle, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varMaterial = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMaterial;
            W32(varMaterialHandle, varMaterial);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_Material();
            uint slot = varMaterialHandle;
            W32(slot, DB_AddXAsset(XAssetType.Material, U32(varMaterialHandle)));
            if (inserted != 0)
                W32(inserted, U32(varMaterialHandle));
        }
        DB_PopStreamPos();
    }

    // ===== 00516ab0: Load_MaterialHandleArray =====
    void Load_MaterialHandleArray(bool atStreamStart, int count)
    {
        if (!Load_Stream(atStreamStart, varMaterialHandle, count * 4))
            return;
        uint slot = varMaterialHandle;
        for (; count > 0; --count, slot += 4)
        {
            varMaterialHandle = slot;
            Load_MaterialHandle(false);
        }
    }

    // ===== 00525610: Load_MaterialMemoryArray =====
    void Load_MaterialMemoryArray(int count)
    {
        if (!Load_Stream(true, varMaterialMemory, count * L.MaterialMemory.Size))
            return;
        uint memory = varMaterialMemory;
        for (; count > 0; --count, memory += L.MaterialMemory.Size)
        {
            varMaterialHandle = memory + L.MaterialMemory.material;
            varMaterialMemory = memory;
            Load_MaterialHandle(false);
        }
    }

    // ===== 00516260: Load_MaterialPass =====
    void Load_MaterialPass()
    {
        uint pass = varMaterialPass;
        uint vertexShader = U32(varMaterialPass + L.MaterialPass.vertexShader);
        varMaterialVertexShaderPtr = varMaterialPass + L.MaterialPass.vertexShader;
        if (vertexShader != 0)
        {
            if (vertexShader == 0xffffffff)
            {
                varMaterialVertexShader = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varMaterialVertexShader;
                W32(varMaterialVertexShaderPtr, varMaterialVertexShader);
                Load_MaterialVertexShader();
                pass = varMaterialPass;
            }
            else
            {
                W32(varMaterialVertexShaderPtr, DB_ConvertOffsetToPointer(vertexShader));
            }
        }
        uint vertexDecl = U32(pass + L.MaterialPass.vertexDecl);
        if (vertexDecl != 0)
        {
            if (vertexDecl == 0xffffffff)
            {
                varMaterialVertexDeclaration = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varMaterialVertexDeclaration;
                W32(pass + L.MaterialPass.vertexDecl, varMaterialVertexDeclaration);
                Load_MaterialVertexDeclaration();
                Load_BuildVertexDecl(varMaterialPass + L.MaterialPass.vertexDecl);
                pass = varMaterialPass;
            }
            else
            {
                W32(pass + L.MaterialPass.vertexDecl, DB_ConvertOffsetToPointer(vertexDecl));
            }
        }
        uint pixelShader = U32(pass + L.MaterialPass.field2_0x8 + L.MaterialPass_u_8.pixelShader);
        varMaterialPixelShaderPtr = pass + L.MaterialPass.field2_0x8;
        if (pixelShader != 0)
        {
            if (pixelShader == 0xffffffff)
            {
                varMaterialPixelShader = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varMaterialPixelShader;
                W32(varMaterialPixelShaderPtr, varMaterialPixelShader);
                Load_MaterialPixelShader();
                pass = varMaterialPass;
            }
            else
            {
                W32(varMaterialPixelShaderPtr, DB_ConvertOffsetToPointer(pixelShader));
            }
        }
        uint argsSlot = pass + L.MaterialPass.field9_0x14 + L.MaterialPass_u_20.localArgs;
        if (U32(argsSlot) != 0)
        {
            varMaterialShaderArgument = (g_streamPos + 3) & 0xfffffffc;
            W32(argsSlot, varMaterialShaderArgument);
            g_streamPos = varMaterialShaderArgument;
            Load_MaterialShaderArgumentArray(U8(pass + L.MaterialPass.stableArgCount)
                + U8(pass + L.MaterialPass.perObjArgCount) + U8(pass + L.MaterialPass.perPrimArgCount));
        }
    }

    // Load_BuildVertexDecl (gfx_d3d r_material.obj 008a0c50), renderer-disabled path: Material_BuildVertexDecl
    // (r_loadForRenderer) is omitted, so every routing.decl[] input-layout slot is stored as null and the
    // declaration is flagged loaded.
    void Load_BuildVertexDecl(uint mtlVertDecl)
    {
        for (int offset = 0x24; offset <= 0x70; offset += 4)
            W32(U32(mtlVertDecl) + L.MaterialVertexDeclaration.routing + (uint)offset - 4, 0);
        W8(U32(mtlVertDecl) + L.MaterialVertexDeclaration.isLoaded, 1);
    }

    // ===== 005163a0: Load_MaterialPassArray =====
    void Load_MaterialPassArray(int count)
    {
        if (!Load_Stream(true, varMaterialPass, count * L.MaterialPass.Size))
            return;
        uint pass = varMaterialPass;
        for (; count > 0; --count, pass += L.MaterialPass.Size)
        {
            varMaterialPass = pass;
            Load_MaterialPass();
        }
    }

    // ===== 00516000: Load_MaterialPixelShader =====
    void Load_MaterialPixelShader()
    {
        // Retail cases 1/2 zero name/ps/program/programSize, which span the whole 0x10-byte struct.
        uint shader = varMaterialPixelShader;
        if (!Load_Stream(true, varMaterialPixelShader, L.MaterialPixelShader.Size))
            return;
        varXString = shader + L.MaterialPixelShader.name;
        Load_XString();
        uint ptr = g_streamPos;
        varMaterialPixelShaderProgram = varMaterialPixelShader + L.MaterialPixelShader.prog;
        varGfxPixelShaderLoadDef = varMaterialPixelShader + L.MaterialPixelShader.prog + L.MaterialPixelShaderProgram.loadDef;
        if (U32(varGfxPixelShaderLoadDef + L.GfxPixelShaderLoadDef.program) != 0)
        {
            uint size = U32(varGfxPixelShaderLoadDef + L.GfxPixelShaderLoadDef.programSize);
            W32(varGfxPixelShaderLoadDef + L.GfxPixelShaderLoadDef.program, g_streamPos);
            varbyte = ptr;
            Load_Stream(true, ptr, (int)size);
        }
        // Load_CreateMaterialPixelShader omitted (r_loadForRenderer): renderer-disabled path stores prog.ps = null.
        W32(varMaterialPixelShader + L.MaterialPixelShader.prog + L.MaterialPixelShaderProgram.ps, 0);
    }

    // ===== 00516210: Load_MaterialShaderArgumentArray =====
    void Load_MaterialShaderArgumentArray(int count)
    {
        if (!Load_Stream(true, varMaterialShaderArgument, count * L.MaterialShaderArgument.Size))
            return;
        uint argument = varMaterialShaderArgument;
        for (; count > 0; --count, argument += L.MaterialShaderArgument.Size)
        {
            varMaterialArgumentDef = argument + L.MaterialShaderArgument.u;
            varMaterialShaderArgument = argument;
            Load_MaterialArgumentDef();
        }
    }

    // ===== 005163f0: Load_MaterialTechnique =====
    void Load_MaterialTechnique()
    {
        // Retail reads only the 8-byte header (name/flags/passCount; cases 1/2 zero exactly those) and runs the
        // pass array and name loads unconditionally, even when the header was delayed, zeroed or skipped.
        Load_Stream(true, varMaterialTechnique, 8);
        varMaterialPass = varMaterialTechnique + L.MaterialTechnique.passArray;
        Load_MaterialPassArray(U16(varMaterialTechnique + L.MaterialTechnique.passCount));
        varXString = varMaterialTechnique + L.MaterialTechnique.name;
        Load_XString();
    }

    // ===== 00516500: Load_MaterialTechniquePtrArray =====
    void Load_MaterialTechniquePtrArray()
    {
        if (!Load_Stream(false, varMaterialTechniquePtr, 0x90))
            return;
        uint slot = varMaterialTechniquePtr;
        for (int i = 0x24; i != 0; --i, slot += 4)
        {
            uint technique = U32(slot);
            varMaterialTechniquePtr = slot;
            if (technique == 0)
                continue;
            if (technique == 0xffffffff)
            {
                varMaterialTechnique = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varMaterialTechnique;
                W32(slot, varMaterialTechnique);
                Load_MaterialTechnique();
            }
            else
            {
                W32(slot, DB_ConvertOffsetToPointer(technique));
            }
        }
    }

    // ===== 00516580: Load_MaterialTechniqueSet =====
    void Load_MaterialTechniqueSet()
    {
        if (!Load_Stream(true, varMaterialTechniqueSet, L.MaterialTechniqueSet.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varMaterialTechniqueSet + L.MaterialTechniqueSet.name;
        Load_XString();
        varMaterialTechniquePtr = varMaterialTechniqueSet + L.MaterialTechniqueSet.techniques;
        Load_MaterialTechniquePtrArray();
        DB_PopStreamPos();
    }

    // ===== 00516660: Load_MaterialTechniqueSetPtr =====
    void Load_MaterialTechniqueSetPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varMaterialTechniqueSetPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varMaterialTechniqueSetPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varMaterialTechniqueSet = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMaterialTechniqueSet;
            W32(varMaterialTechniqueSetPtr, varMaterialTechniqueSet);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_MaterialTechniqueSet();
            uint slot = varMaterialTechniqueSetPtr;
            W32(slot, DB_AddXAsset(XAssetType.TechniqueSet, U32(varMaterialTechniqueSetPtr)));
            if (inserted != 0)
                W32(inserted, U32(varMaterialTechniqueSetPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005164b0: Load_MaterialTextureDefArray =====
    void Load_MaterialTextureDefArray(int count)
    {
        if (!Load_Stream(true, varMaterialTextureDef, count << 4))
            return;
        uint texture = varMaterialTextureDef;
        for (; count > 0; --count, texture += L.MaterialTextureDef.Size)
        {
            varGfxImagePtr = texture + L.MaterialTextureDef.image;
            varMaterialTextureDef = texture;
            Load_GfxImagePtr();
        }
    }

    // ===== 005160f0: Load_MaterialVertexDeclaration =====
    void Load_MaterialVertexDeclaration()
    {
        Load_Stream(true, varMaterialVertexDeclaration + L.MaterialVertexDeclaration.streamCount, 0x74);
    }

    // ===== 00515f10: Load_MaterialVertexShader =====
    void Load_MaterialVertexShader()
    {
        // Retail cases 1/2 zero name/vs/program/programSize, which span the whole 0x10-byte struct.
        uint shader = varMaterialVertexShader;
        if (!Load_Stream(true, varMaterialVertexShader, L.MaterialVertexShader.Size))
            return;
        varXString = shader + L.MaterialVertexShader.name;
        Load_XString();
        uint ptr = g_streamPos;
        varMaterialVertexShaderProgram = varMaterialVertexShader + L.MaterialVertexShader.prog;
        varGfxVertexShaderLoadDef = varMaterialVertexShader + L.MaterialVertexShader.prog + L.MaterialVertexShaderProgram.loadDef;
        if (U32(varGfxVertexShaderLoadDef + L.GfxVertexShaderLoadDef.program) != 0)
        {
            uint size = U32(varGfxVertexShaderLoadDef + L.GfxVertexShaderLoadDef.programSize);
            W32(varGfxVertexShaderLoadDef + L.GfxVertexShaderLoadDef.program, g_streamPos);
            varbyte = ptr;
            Load_Stream(true, ptr, (int)size);
        }
        // Load_CreateMaterialVertexShader omitted (r_loadForRenderer): renderer-disabled path stores prog.vs = null.
        W32(varMaterialVertexShader + L.MaterialVertexShader.prog + L.MaterialVertexShaderProgram.vs, 0);
    }

    // ===== 005233f0: Load_MemoryBlock =====
    void Load_MemoryBlock()
    {
        // Retail cases 1/2 zero every field plus the pad byte at +7, i.e. the whole 0x14-byte struct.
        uint block = varMemoryBlock;
        if (!Load_Stream(true, varMemoryBlock, L.MemoryBlock.Size))
            return;
        DB_PushStreamPos(5);
        varXString = block + L.MemoryBlock.name;
        Load_XString();
        varMemoryBlockData = varMemoryBlock + L.MemoryBlock.data;
        Load_MemoryBlockData();
        DB_PopStreamPos();
    }

    // ===== 00523300: Load_MemoryBlockData =====
    void Load_MemoryBlockData()
    {
        uint block = varMemoryBlock;
        int index;
        if (U8(varMemoryBlock + L.MemoryBlock.mainMem) != 0)
            index = 1;
        else if (U8(varMemoryBlock + L.MemoryBlock.videoMem) != 0)
            index = 2;
        else if (U8(varMemoryBlock + L.MemoryBlock.streamMem) != 0)
            index = 7;
        else
            return;
        DB_PushStreamPos(index);
        if (U32(varMemoryBlockData) != 0)
        {
            uint mask = U32(block + L.MemoryBlock.alignment) - 1;
            varMemoryBlockByte = (g_streamPos + mask) & ~mask;
            W32(varMemoryBlockData, varMemoryBlockByte);
            g_streamPos = varMemoryBlockByte;
            Load_Stream(true, varMemoryBlockByte, (int)U32(block + L.MemoryBlock.size));
        }
        DB_PopStreamPos();
    }

    // ===== 005234c0: Load_MemoryBlockPtr =====
    void Load_MemoryBlockPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varMemoryBlockPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varMemoryBlockPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varMemoryBlock = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMemoryBlock;
            W32(varMemoryBlockPtr, varMemoryBlock);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_MemoryBlock();
            uint slot = varMemoryBlockPtr;
            W32(slot, DB_AddXAsset(XAssetType.MemoryBlock, U32(varMemoryBlockPtr)));
            if (inserted != 0)
                W32(inserted, U32(varMemoryBlockPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c370: Load_MenuCellArray =====
    void Load_MenuCellArray(int count)
    {
        if (!Load_Stream(true, varMenuCell, count * L.MenuCell.Size))
            return;
        uint cell = varMenuCell;
        for (; count > 0; --count, cell += L.MenuCell.Size)
        {
            uint ptr = g_streamPos;
            varMenuCell = cell;
            if (U32(cell + L.MenuCell.stringValue) != 0)
            {
                W32(cell + L.MenuCell.stringValue, g_streamPos);
                varchar = ptr;
                Load_Stream(true, ptr, I32(cell + L.MenuCell.maxChars));
            }
        }
    }

    // ===== 0051d710: Load_menuDef_ptr =====
    void Load_menuDef_ptr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varmenuDef_ptr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varmenuDef_ptr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varmenuDef_t = (g_streamPos + 7) & 0xfffffff8;
            g_streamPos = varmenuDef_t;
            W32(varmenuDef_ptr, varmenuDef_t);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_menuDef_t();
            Load_MenuAsset();
            if (inserted != 0)
                W32(inserted, U32(varmenuDef_ptr));
        }
        DB_PopStreamPos();
    }

    // ===== 00528610: Load_MenuAsset (db_registry.obj) =====
    // Registers the menu and points every item's parent at the registered asset. The loop reads itemCount/items
    // from the zone copy (header), as retail does.
    void Load_MenuAsset()
    {
        uint slot = varmenuDef_ptr;
        uint header = U32(varmenuDef_ptr);
        W32(slot, DB_AddXAsset(XAssetType.Menu, header));
        for (int i = 0; i < I32(header + L.menuDef_t.itemCount); ++i)
            W32(U32(U32(header + L.menuDef_t.items) + (uint)i * 4) + L.itemDef_s.parent, U32(slot));
    }

    // ===== 0051d7a0: Load_menuDef_ptrArray =====
    void Load_menuDef_ptrArray(int count)
    {
        if (!Load_Stream(true, varmenuDef_ptr, count * 4))
            return;
        uint slot = varmenuDef_ptr;
        for (; count > 0; --count, slot += 4)
        {
            varmenuDef_ptr = slot;
            Load_menuDef_ptr();
        }
    }

    // ===== 0051d510: Load_menuDef_t =====
    void Load_menuDef_t()
    {
        if (!Load_Stream(true, varmenuDef_t, L.menuDef_t.Size))
            return;
        DB_PushStreamPos(5);
        varWindow = varmenuDef_t + L.menuDef_t.window;
        varwindowDef_t = varmenuDef_t + L.menuDef_t.window;
        Load_windowDef_t();
        varXString = varmenuDef_t + L.menuDef_t.font;
        Load_XString();
        if (U32(varmenuDef_t + L.menuDef_t.onEvent) != 0)
        {
            varGenericEventHandler = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventHandler;
            W32(varmenuDef_t + L.menuDef_t.onEvent, varGenericEventHandler);
            Load_GenericEventHandler(true);
        }
        if (U32(varmenuDef_t + L.menuDef_t.onKey) != 0)
        {
            varItemKeyHandler = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varItemKeyHandler;
            W32(varmenuDef_t + L.menuDef_t.onKey, varItemKeyHandler);
            Load_ItemKeyHandler(true);
        }
        varExpressionStatement = varmenuDef_t + L.menuDef_t.visibleExp;
        Load_ExpressionStatement();
        varXString = varmenuDef_t + L.menuDef_t.allowedBinding;
        Load_XString();
        varXString = varmenuDef_t + L.menuDef_t.soundName;
        Load_XString();
        varExpressionStatement = varmenuDef_t + L.menuDef_t.rectXExp;
        Load_ExpressionStatement();
        varExpressionStatement = varmenuDef_t + L.menuDef_t.rectYExp;
        Load_ExpressionStatement();
        uint menu = varmenuDef_t;
        if (U32(varmenuDef_t + L.menuDef_t.items) != 0)
        {
            varitemDef_ptr = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varitemDef_ptr;
            W32(varmenuDef_t + L.menuDef_t.items, varitemDef_ptr);
            Load_itemDef_ptrArray(I32(menu + L.menuDef_t.itemCount));
        }
        DB_PopStreamPos();
    }

    // ===== 0051d7f0: Load_MenuList =====
    void Load_MenuList()
    {
        // Retail cases 1/2 zero name/menuCount/menus, which span the whole 0xc-byte struct.
        uint list = varMenuList;
        if (!Load_Stream(true, varMenuList, L.MenuList.Size))
            return;
        DB_PushStreamPos(5);
        varXString = list + L.MenuList.name;
        Load_XString();
        list = varMenuList;
        if (U32(varMenuList + L.MenuList.menus) != 0)
        {
            varmenuDef_ptr = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varmenuDef_ptr;
            W32(varMenuList + L.MenuList.menus, varmenuDef_ptr);
            Load_menuDef_ptrArray(I32(list + L.MenuList.menuCount));
        }
        DB_PopStreamPos();
    }

    // ===== 0051d8d0: Load_MenuListPtr =====
    void Load_MenuListPtr()
    {
        DB_PushStreamPos(0);
        uint ptr = U32(varMenuListPtr);
        if (ptr != 0)
        {
            if (ptr != 0xffffffff && ptr != 0xfffffffe)
            {
                W32(varMenuListPtr, U32(DB_ConvertOffsetToPointer(ptr)));
                DB_PopStreamPos();
                return;
            }
            varMenuList = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMenuList;
            W32(varMenuListPtr, varMenuList);
            uint inserted = ptr == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_MenuList();
            uint slot = varMenuListPtr;
            W32(slot, DB_AddXAsset(XAssetType.MenuList, U32(varMenuListPtr)));
            if (inserted != 0)
                W32(inserted, U32(varMenuListPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c3e0: Load_MenuRow =====
    void Load_MenuRow()
    {
        if (U32(varMenuRow + L.MenuRow.cells) != 0)
        {
            varMenuCell = (g_streamPos + 3) & 0xfffffffc;
            W32(varMenuRow + L.MenuRow.cells, varMenuCell);
            g_streamPos = varMenuCell;
            Load_MenuCellArray(I32(varlistBoxDef_t + L.listBoxDef_s.numColumns));
        }
        // Both names are fixed 0x20-byte inline strings. Retail inlines Load_Stream for each (cases 1/2 zero the
        // 0x20 bytes, case 7 leaves g_streamPos) and always goes on to onFocusEventName.
        uint row = varMenuRow;
        if (U32(row + L.MenuRow.eventName) != 0)
        {
            uint pos = g_streamPos;
            W32(row + L.MenuRow.eventName, pos);
            varchar = pos;
            Load_Stream(true, pos, 0x20);
        }
        if (U32(row + L.MenuRow.onFocusEventName) != 0)
        {
            uint pos = g_streamPos;
            W32(row + L.MenuRow.onFocusEventName, pos);
            varchar = pos;
            Load_Stream(true, pos, 0x20);
        }
    }

    // ===== 0051c570: Load_MenuRowArray =====
    void Load_MenuRowArray(int count)
    {
        if (!Load_Stream(true, varMenuRow, count * L.MenuRow.Size))
            return;
        uint row = varMenuRow;
        for (; count > 0; --count, row += L.MenuRow.Size)
        {
            varMenuRow = row;
            Load_MenuRow();
        }
    }

    // ===== 0051c0a0: Load_multiDef_t =====
    void Load_multiDef_t()
    {
        if (!Load_Stream(true, varmultiDef_t, L.multiDef_s.Size))
            return;
        varXString = varmultiDef_t + L.multiDef_s.dvarList;
        Load_XStringArray(false, 0x20);
        varXString = varmultiDef_t + L.multiDef_s.dvarStr;
        Load_XStringArray(false, 0x20);
    }

    // ===== 005239e0: Load_overlay_info_tArray =====
    void Load_overlay_info_tArray(int count)
    {
        if (!Load_Stream(false, varoverlay_info_t, count * L.overlay_info_t.Size))
            return;
        uint info = varoverlay_info_t;
        for (; count > 0; --count, info += L.overlay_info_t.Size)
        {
            varXString = info + L.overlay_info_t.name;
            varoverlay_info_t = info;
            Load_XString();
        }
    }

    // ===== 0051c8e0: Load_ownerDrawDef_ptr =====
    void Load_ownerDrawDef_ptr()
    {
        if (U32(varownerDrawDef_ptr) != 0)
        {
            varownerDrawDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varownerDrawDef_t;
            W32(varownerDrawDef_ptr, varownerDrawDef_t);
            Load_ownerDrawDef_t();
        }
    }

    // ===== 0051c840: Load_ownerDrawDef_t =====
    void Load_ownerDrawDef_t()
    {
        // Retail cases 1/2 zero the four ExpressionStatement fields, which span the whole 0x10-byte struct.
        if (!Load_Stream(true, varownerDrawDef_t, L.ownerDrawDef_s.Size))
            return;
        varExpressionStatement = varownerDrawDef_t + L.ownerDrawDef_s.dataExp;
        Load_ExpressionStatement();
    }

    // ===== 00518740: Load_PathData =====
    void Load_PathData()
    {
        uint data = varPathData;
        if (U32(varPathData + L.PathData.nodes) != 0)
        {
            varpathnode_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varpathnode_t;
            W32(varPathData + L.PathData.nodes, varpathnode_t);
            Load_pathnode_tArray((int)(U32(data + L.PathData.nodeCount) + 0x80));
        }
        data = varPathData;
        DB_PushStreamPos(1);
        if (U32(data + L.PathData.basenodes) != 0)
        {
            varpathbasenode_t = (g_streamPos + 0xf) & 0xfffffff0;
            W32(data + L.PathData.basenodes, varpathbasenode_t);
            g_streamPos = varpathbasenode_t;
            Load_Stream(true, varpathbasenode_t, (int)((U32(data + L.PathData.nodeCount) + 0x80) * 0x10));
            data = varPathData;
        }
        DB_PopStreamPos();
        if (U32(data + L.PathData.pathVis) != 0)
        {
            W32(data + L.PathData.pathVis, g_streamPos);
            varbyte = g_streamPos;
            Load_Stream(true, g_streamPos, I32(data + L.PathData.visBytes));
            data = varPathData;
        }
        if (U32(data + L.PathData.smoothCache) != 0)
        {
            W32(data + L.PathData.smoothCache, g_streamPos);
            varbyte = g_streamPos;
            Load_Stream(true, g_streamPos, I32(data + L.PathData.smoothBytes));
            data = varPathData;
        }
        if (U32(data + L.PathData.nodeTree) != 0)
        {
            varpathnode_tree_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varpathnode_tree_t;
            W32(data + L.PathData.nodeTree, varpathnode_tree_t);
            Load_pathnode_tree_tArray(I32(data + L.PathData.nodeTreeCount));
        }
    }

    // ===== 00518310: Load_pathnode_constant_t =====
    // Each ScriptString field is an index into the zone's script-string list; it becomes that entry's SL handle
    // (retail reads the low ushort of the 4-byte strings[index] slot).
    void Load_pathnode_constant_t()
    {
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        uint node = varpathnode_constant_t;
        W16(node + L.pathnode_constant_t.targetname, U16(strings + U16(node + L.pathnode_constant_t.targetname) * 4u));
        W16(node + L.pathnode_constant_t.script_linkName, U16(strings + U16(node + L.pathnode_constant_t.script_linkName) * 4u));
        W16(node + L.pathnode_constant_t.script_noteworthy, U16(strings + U16(node + L.pathnode_constant_t.script_noteworthy) * 4u));
        W16(node + L.pathnode_constant_t.target, U16(strings + U16(node + L.pathnode_constant_t.target) * 4u));
        varScriptString = node + L.pathnode_constant_t.animscript;
        W16(varScriptString, U16(strings + U16(node + L.pathnode_constant_t.animscript) * 4u));
        if (U32(node + L.pathnode_constant_t.Links) != 0)
        {
            varpathlink_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varpathlink_t;
            W32(node + L.pathnode_constant_t.Links, varpathlink_t);
            Load_Stream(true, varpathlink_t, U16(node + L.pathnode_constant_t.totalLinkCount) << 4);
        }
    }

    // ===== 005183a0: Load_pathnode_tArray =====
    void Load_pathnode_tArray(int count)
    {
        if (!Load_Stream(true, varpathnode_t, count * L.pathnode_t.Size))
            return;
        uint node = varpathnode_t;
        for (; count > 0; --count, node += L.pathnode_t.Size)
        {
            varpathnode_t = node;
            varpathnode_constant_t = node + L.pathnode_t.constant;
            Load_pathnode_constant_t();
        }
    }

    // ===== 005183f0: Load_pathnode_tree_ptrArray =====
    void Load_pathnode_tree_ptrArray(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varpathnode_tree_ptr, 8))
            return;
        uint slot = varpathnode_tree_ptr;
        for (int i = 2; i != 0; --i, slot += 4)
        {
            uint tree = U32(slot);
            varpathnode_tree_ptr = slot;
            if (tree == 0)
                continue;
            if (tree == 0xffffffff)
            {
                varpathnode_tree_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varpathnode_tree_t;
                W32(slot, varpathnode_tree_t);
                Load_pathnode_tree_t(true);
            }
            else
            {
                W32(slot, DB_ConvertOffsetToPointer(tree));
            }
        }
    }

    // ===== 00518470: Load_pathnode_tree_t =====
    void Load_pathnode_tree_t(bool atStreamStart)
    {
        // Retail cases 1/2 zero axis/dist/u, which span the whole 0x10-byte struct.
        uint tree = varpathnode_tree_t;
        if (!Load_Stream(atStreamStart, varpathnode_tree_t, L.pathnode_tree_t.Size))
            return;
        varpathnode_tree_info_t = tree + L.pathnode_tree_t.u;
        if (I32(tree + L.pathnode_tree_t.axis) < 0)
        {
            varpathnode_tree_nodes_t = varpathnode_tree_info_t;
            // Retail tests u.child[1], which aliases u.s.nodes.
            if (U32(tree + L.pathnode_tree_t.u + L.pathnode_tree_info_t.child + 4) != 0)
            {
                uint count = varpathnode_tree_info_t + L.pathnode_tree_info_t.s + L.pathnode_tree_nodes_t.nodeCount;
                varushort = (g_streamPos + 1) & 0xfffffffe;
                g_streamPos = varushort;
                W32(tree + L.pathnode_tree_t.u + L.pathnode_tree_info_t.s + L.pathnode_tree_nodes_t.nodes, varushort);
                Load_Stream(true, varushort, I32(count) * 2);
            }
            return;
        }
        varpathnode_tree_ptr = varpathnode_tree_info_t;
        Load_pathnode_tree_ptrArray(false);
    }
}
