namespace T6.Content.Loader;

// db_load.obj source_part02.cpp: Load_* functions (server addresses). Mark_* functions are not transcribed.
internal sealed partial class DbLoad
{
    // ===== 005273b0: Load_FontIconEntryArray =====
    void Load_FontIconEntryArray(int count)
    {
        if (!Load_Stream(true, varFontIconEntry, count * L.FontIconEntry.Size))
            return;
        uint entry = varFontIconEntry;
        for (; count > 0; --count, entry += L.FontIconEntry.Size)
        {
            varFontIconName = entry + L.FontIconEntry.fontIconName;
            varFontIconEntry = entry;
            varXString = entry;
            Load_XString();
            varMaterialHandle = varFontIconEntry + L.FontIconEntry.fontIconMaterialHandle;
            Load_MaterialHandle(false);
        }
    }

    // ===== 00527590: Load_FontIconHandle =====
    void Load_FontIconHandle()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFontIconHandle);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFontIconHandle, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFontIcon = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFontIcon;
            W32(varFontIconHandle, varFontIcon);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_FontIcon();
            uint handle = varFontIconHandle;
            W32(handle, DB_AddXAsset(XAssetType.FontIcon, U32(varFontIconHandle)));
            if (inserted != 0)
                W32(inserted, U32(varFontIconHandle));
        }
        DB_PopStreamPos();
    }

    // ===== 0051e390: Load_FootstepFXTableDef =====
    void Load_FootstepFXTableDef()
    {
        if (!Load_Stream(true, varFootstepFXTableDef, L.FootstepFXTableDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFootstepFXTableDef + L.FootstepFXTableDef.name;
        Load_XString();
        uint slot = varFootstepFXTableDef + L.FootstepFXTableDef.footstepFX;
        for (int i = 0x20; i != 0; --i, slot += 4)
        {
            varFxEffectDefHandle = slot;
            Load_FxEffectDefHandle();
        }
        DB_PopStreamPos();
    }

    // ===== 0051e480: Load_FootstepFXTableDefPtr =====
    void Load_FootstepFXTableDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFootstepFXTableDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFootstepFXTableDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFootstepFXTableDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFootstepFXTableDef;
            W32(varFootstepFXTableDefPtr, varFootstepFXTableDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_FootstepFXTableDef();
            uint ptr = varFootstepFXTableDefPtr;
            W32(ptr, DB_AddXAsset(XAssetType.FootstepFxTable, U32(varFootstepFXTableDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varFootstepFXTableDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051e1e0: Load_FootstepTableDef =====
    void Load_FootstepTableDef()
    {
        if (!Load_Stream(true, varFootstepTableDef, L.FootstepTableDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFootstepTableDef + L.FootstepTableDef.name;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 0051e2b0: Load_FootstepTableDefPtr =====
    void Load_FootstepTableDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFootstepTableDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFootstepTableDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFootstepTableDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFootstepTableDef;
            W32(varFootstepTableDefPtr, varFootstepTableDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_FootstepTableDef();
            uint ptr = varFootstepTableDefPtr;
            W32(ptr, DB_AddXAsset(XAssetType.FootstepTable, U32(varFootstepTableDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varFootstepTableDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005192e0: Load_FxEffectDef =====
    void Load_FxEffectDef()
    {
        if (!Load_Stream(true, varFxEffectDef, L.FxEffectDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFxEffectDef + L.FxEffectDef.name;
        Load_XString();
        uint def = varFxEffectDef;
        if (U32(varFxEffectDef + L.FxEffectDef.field9_0x1c + L.FxEffectDef_u_28.elemDefs) != 0)
        {
            varFxElemDef = (g_streamPos + 3) & 0xfffffffc;
            W32(varFxEffectDef + L.FxEffectDef.field9_0x1c + L.FxEffectDef_u_28.elemDefs, varFxElemDef);
            g_streamPos = varFxElemDef;
            Load_FxElemDefArray(I16(def + L.FxEffectDef.elemDefCountEmission)
                + I16(def + L.FxEffectDef.elemDefCountOneShot)
                + I16(def + L.FxEffectDef.elemDefCountLooping));
        }
        DB_PopStreamPos();
    }

    // ===== 00518c20: Load_FxEffectDefHandle =====
    void Load_FxEffectDefHandle()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFxEffectDefHandle);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFxEffectDefHandle, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFxEffectDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFxEffectDef;
            W32(varFxEffectDefHandle, varFxEffectDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_FxEffectDef();
            uint handle = varFxEffectDefHandle;
            W32(handle, DB_AddXAsset(XAssetType.Fx, U32(varFxEffectDefHandle)));
            if (inserted != 0)
                W32(inserted, U32(varFxEffectDefHandle));
        }
        DB_PopStreamPos();
    }

    // ===== 005190e0: Load_FxElemDef =====
    void Load_FxElemDef()
    {
        uint elem = varFxElemDef;
        if (U32(varFxElemDef + L.FxElemDef.velSamples) != 0)
        {
            varFxElemVelStateSample = (g_streamPos + 3) & 0xfffffffc;
            W32(varFxElemDef + L.FxElemDef.velSamples, varFxElemVelStateSample);
            g_streamPos = varFxElemVelStateSample;
            Load_Stream(true, varFxElemVelStateSample, (int)(((uint)U8(elem + L.FxElemDef.velIntervalCount) * 3 + 3) * 0x20));
        }
        elem = varFxElemDef;
        if (U32(varFxElemDef + L.FxElemDef.visSamples) != 0)
        {
            varFxElemVisStateSample = (g_streamPos + 3) & 0xfffffffc;
            W32(varFxElemDef + L.FxElemDef.visSamples, varFxElemVisStateSample);
            g_streamPos = varFxElemVisStateSample;
            Load_Stream(true, varFxElemVisStateSample, (int)(((uint)U8(elem + L.FxElemDef.visStateIntervalCount) * 3 + 3) * 0x10));
        }
        varFxElemDefVisuals = varFxElemDef + L.FxElemDef.visuals;
        Load_FxElemDefVisuals();

        varFxEffectDefRef = varFxElemDef + L.FxElemDef.effectOnImpact;
        varXString = varFxEffectDefRef;
        Load_XString();
        uint reference = varFxEffectDefRef;
        if (U32(varFxEffectDefRef + L.FxEffectDefRef.handle) != 0)
            W32(reference, DB_FindXAssetHeader(XAssetType.Fx, U32(varFxEffectDefRef + L.FxEffectDefRef.name)));

        varFxEffectDefRef = varFxElemDef + L.FxElemDef.effectOnDeath;
        varXString = varFxEffectDefRef;
        Load_XString();
        reference = varFxEffectDefRef;
        if (U32(varFxEffectDefRef + L.FxEffectDefRef.handle) != 0)
            W32(reference, DB_FindXAssetHeader(XAssetType.Fx, U32(varFxEffectDefRef + L.FxEffectDefRef.name)));

        varFxEffectDefRef = varFxElemDef + L.FxElemDef.effectEmitted;
        varXString = varFxEffectDefRef;
        Load_XString();
        reference = varFxEffectDefRef;
        if (U32(varFxEffectDefRef + L.FxEffectDefRef.handle) != 0)
            W32(reference, DB_FindXAssetHeader(XAssetType.Fx, U32(varFxEffectDefRef + L.FxEffectDefRef.name)));

        varFxEffectDefRef = varFxElemDef + L.FxElemDef.effectAttached;
        varXString = varFxEffectDefRef;
        Load_XString();
        reference = varFxEffectDefRef;
        if (U32(varFxEffectDefRef + L.FxEffectDefRef.handle) != 0)
            W32(reference, DB_FindXAssetHeader(XAssetType.Fx, U32(varFxEffectDefRef + L.FxEffectDefRef.name)));

        varFxElemExtendedDefPtr = varFxElemDef + L.FxElemDef.extended;
        Load_FxElemExtendedDefPtr();
        varXString = varFxElemDef + L.FxElemDef.spawnSound + L.FxElemSpawnSound.spawnSound;
        varFxElemSpawnSound = varXString;
        Load_XString();
    }

    // ===== 00519290: Load_FxElemDefArray =====
    void Load_FxElemDefArray(int count)
    {
        if (!Load_Stream(true, varFxElemDef, count * L.FxElemDef.Size))
            return;
        uint elem = varFxElemDef;
        for (; count > 0; --count, elem += L.FxElemDef.Size)
        {
            varFxElemDef = elem;
            Load_FxElemDef();
        }
    }

    // ===== 00518e20: Load_FxElemDefVisuals =====
    void Load_FxElemDefVisuals()
    {
        uint elem = varFxElemDef;
        if (U8(varFxElemDef + L.FxElemDef.elemType) == 0x0b)
        {
            if (U32(varFxElemDefVisuals + L.FxElemDefVisuals.markArray) != 0)
            {
                varFxElemMarkVisuals = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFxElemMarkVisuals;
                W32(varFxElemDefVisuals + L.FxElemDefVisuals.markArray, varFxElemMarkVisuals);
                Load_FxElemMarkVisualsArray(U8(elem + L.FxElemDef.visualCount));
            }
        }
        else
        {
            if (U8(varFxElemDef + L.FxElemDef.visualCount) < 2)
            {
                varFxElemVisuals = varFxElemDefVisuals + L.FxElemDefVisuals.instance;
                Load_FxElemVisuals();
                return;
            }
            // Retail tests the markArray union member and stores through array (same slot).
            if (U32(varFxElemDefVisuals + L.FxElemDefVisuals.markArray) != 0)
            {
                varFxElemVisuals = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFxElemVisuals;
                W32(varFxElemDefVisuals + L.FxElemDefVisuals.array, varFxElemVisuals);
                Load_FxElemVisualsArray(U8(elem + L.FxElemDef.visualCount));
            }
        }
    }

    // ===== 00519060: Load_FxElemExtendedDefPtr =====
    void Load_FxElemExtendedDefPtr()
    {
        uint streamPos = g_streamPos;
        byte elemType = U8(varFxElemDef + L.FxElemDef.elemType);
        if (elemType == 0x05)
        {
            if (U32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localTrailDef) != 0)
            {
                varFxTrailDef = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFxTrailDef;
                W32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localTrailDef, varFxTrailDef);
                Load_FxTrailDef();
            }
        }
        else if (elemType == 0x09)
        {
            // Retail tests the localTrailDef union member and stores through localSpotLightDef (same slot).
            if (U32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localTrailDef) != 0)
            {
                varFxSpotLightDef = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFxSpotLightDef;
                W32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localSpotLightDef, varFxSpotLightDef);
                Load_FxSpotLightDef();
            }
        }
        else if (U32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localTrailDef) != 0)
        {
            W32(varFxElemExtendedDefPtr + L.FxElemExtendedDefPtr.localTrailDef, g_streamPos);
            varvoid = streamPos;
            Load_void();
        }
    }

    // ===== 00518cd0: Load_FxElemMarkVisualsArray =====
    void Load_FxElemMarkVisualsArray(int count)
    {
        if (!Load_Stream(true, varFxElemMarkVisuals, count * L.FxElemMarkVisuals.Size))
            return;
        uint mark = varFxElemMarkVisuals + L.FxElemMarkVisuals.materials;
        for (; count > 0; --count, mark += L.FxElemMarkVisuals.Size)
        {
            varFxElemMarkVisuals = mark;
            uint slot = mark;
            for (int i = 2; i != 0; --i, slot += 4)
            {
                varMaterialHandle = slot;
                Load_MaterialHandle(false);
            }
        }
    }

    // ===== 00518d30: Load_FxElemVisuals =====
    void Load_FxElemVisuals()
    {
        byte elemType = U8(varFxElemDef + L.FxElemDef.elemType);
        if (elemType == 0x07)
        {
            varXModelPtr = varFxElemVisuals + L.FxElemVisuals.model;
            Load_XModelPtr();
            return;
        }
        if (elemType == 0x0c)
        {
            varFxEffectDefRef = varFxElemVisuals + L.FxElemVisuals.effectDef;
            varXString = varFxElemVisuals + L.FxElemVisuals.soundName;
            Load_XString();
            uint reference = varFxEffectDefRef;
            if (U32(varFxEffectDefRef + L.FxEffectDefRef.handle) != 0)
                W32(reference, DB_FindXAssetHeader(XAssetType.Fx, U32(varFxEffectDefRef + L.FxEffectDefRef.name)));
        }
        else
        {
            if (elemType == 0x0a)
            {
                varXString = varFxElemVisuals + L.FxElemVisuals.soundName;
                Load_XString();
                return;
            }
            if (elemType == 0x09)
            {
                varGfxLightDefPtr = varFxElemVisuals + L.FxElemVisuals.lightDef;
                Load_GfxLightDefPtr();
                return;
            }
            if (elemType != 0x08)
            {
                varMaterialHandle = varFxElemVisuals + L.FxElemVisuals.material;
                Load_MaterialHandle(false);
            }
        }
    }

    // ===== 00518dd0: Load_FxElemVisualsArray =====
    void Load_FxElemVisualsArray(int count)
    {
        if (!Load_Stream(true, varFxElemVisuals, count * L.FxElemVisuals.Size))
            return;
        uint visuals = varFxElemVisuals;
        for (; count > 0; --count, visuals += L.FxElemVisuals.Size)
        {
            varFxElemVisuals = visuals;
            Load_FxElemVisuals();
        }
    }

    // ===== 0051dee0: Load_FxImpactEntryArray =====
    void Load_FxImpactEntryArray()
    {
        if (!Load_Stream(true, varFxImpactEntry, 0x15 * L.FxImpactEntry.Size))
            return;
        uint entry = varFxImpactEntry;
        for (int i = 0x15; i != 0; --i, entry += L.FxImpactEntry.Size)
        {
            varFxImpactEntry = entry;
            uint slot = entry + L.FxImpactEntry.nonflesh;
            for (int j = 0x20; j != 0; --j, slot += 4)
            {
                varFxEffectDefHandle = slot;
                Load_FxEffectDefHandle();
            }
            slot = varFxImpactEntry + L.FxImpactEntry.flesh;
            for (int j = 4; j != 0; --j, slot += 4)
            {
                varFxEffectDefHandle = slot;
                Load_FxEffectDefHandle();
            }
        }
    }

    // ===== 0051df60: Load_FxImpactTable =====
    void Load_FxImpactTable()
    {
        if (!Load_Stream(true, varFxImpactTable, L.FxImpactTable.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFxImpactTable + L.FxImpactTable.name;
        Load_XString();
        if (U32(varFxImpactTable + L.FxImpactTable.table) != 0)
        {
            varFxImpactEntry = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFxImpactEntry;
            W32(varFxImpactTable + L.FxImpactTable.table, varFxImpactEntry);
            Load_FxImpactEntryArray();
        }
        DB_PopStreamPos();
    }

    // ===== 0051e050: Load_FxImpactTablePtr =====
    void Load_FxImpactTablePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFxImpactTablePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFxImpactTablePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFxImpactTable = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFxImpactTable;
            W32(varFxImpactTablePtr, varFxImpactTable);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_FxImpactTable();
            uint ptr = varFxImpactTablePtr;
            W32(ptr, DB_AddXAsset(XAssetType.ImpactFx, U32(varFxImpactTablePtr)));
            if (inserted != 0)
                W32(inserted, U32(varFxImpactTablePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00518fc0: Load_FxSpotLightDef =====
    void Load_FxSpotLightDef()
    {
        Load_Stream(true, varFxSpotLightDef, L.FxSpotLightDef.Size);
    }

    // ===== 00518eb0: Load_FxTrailDef =====
    void Load_FxTrailDef()
    {
        if (!Load_Stream(true, varFxTrailDef, L.FxTrailDef.Size))
            return;
        uint trail = varFxTrailDef;
        if (U32(trail + L.FxTrailDef.field4_0x10 + L.FxTrailDef_u_16.vertsEA) != 0)
        {
            // Retail: (streamPosBeforeTrail + 0x1f) & 0xfffffffc, i.e. (g_streamPos + 3) & 0xfffffffc after the advance.
            varFxTrailVertex = (g_streamPos + 3) & 0xfffffffc;
            W32(trail + L.FxTrailDef.field4_0x10 + L.FxTrailDef_u_16.vertsEA, varFxTrailVertex);
            g_streamPos = varFxTrailVertex;
            Load_Stream(true, varFxTrailVertex, I32(trail + L.FxTrailDef.vertCount) * 0x14);
            trail = varFxTrailDef;
        }
        if (U32(trail + L.FxTrailDef.field6_0x18 + L.FxTrailDef_u_24.indsEA) != 0)
        {
            varushort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varushort;
            W32(trail + L.FxTrailDef.field6_0x18 + L.FxTrailDef_u_24.indsEA, varushort);
            Load_Stream(true, varushort, I32(trail + L.FxTrailDef.indCount) * 2);
        }
    }

    // ===== 0051cd50: Load_gameMsgDef_ptr =====
    void Load_gameMsgDef_ptr()
    {
        if (U32(vargameMsgDef_ptr) != 0)
        {
            vargameMsgDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = vargameMsgDef_t;
            W32(vargameMsgDef_ptr, vargameMsgDef_t);
            Load_gameMsgDef_t();
        }
    }

    // ===== 0051cca0: Load_gameMsgDef_t =====
    void Load_gameMsgDef_t()
    {
        Load_Stream(true, vargameMsgDef_t, L.gameMsgDef_s.Size);
    }

    // ===== 00518920: Load_GameWorldMp =====
    void Load_GameWorldMp()
    {
        if (!Load_Stream(true, varGameWorldMp, L.GameWorldMp.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGameWorldMp + L.GameWorldMp.name;
        Load_XString();
        varPathData = varGameWorldMp + L.GameWorldMp.path;
        Load_PathData();
        DB_PopStreamPos();
    }

    // ===== 00518ab0: Load_GameWorldMpPtr =====
    void Load_GameWorldMpPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varGameWorldMpPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varGameWorldMpPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varGameWorldMp = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGameWorldMp;
            W32(varGameWorldMpPtr, varGameWorldMp);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GameWorldMp();
            uint ptr = varGameWorldMpPtr;
            W32(ptr, DB_AddXAsset(XAssetType.GameWorldMp, U32(varGameWorldMpPtr)));
            if (inserted != 0)
                W32(inserted, U32(varGameWorldMpPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00518840: Load_GameWorldSp =====
    void Load_GameWorldSp()
    {
        if (!Load_Stream(true, varGameWorldSp, L.GameWorldSp.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGameWorldSp + L.GameWorldSp.name;
        Load_XString();
        varPathData = varGameWorldSp + L.GameWorldSp.path;
        Load_PathData();
        DB_PopStreamPos();
    }

    // ===== 00518a00: Load_GameWorldSpPtr =====
    void Load_GameWorldSpPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varGameWorldSpPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varGameWorldSpPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varGameWorldSp = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGameWorldSp;
            W32(varGameWorldSpPtr, varGameWorldSp);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GameWorldSp();
            uint ptr = varGameWorldSpPtr;
            W32(ptr, DB_AddXAsset(XAssetType.GameWorldSp, U32(varGameWorldSpPtr)));
            if (inserted != 0)
                W32(inserted, U32(varGameWorldSpPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051bc40: Load_GenericEventHandler =====
    void Load_GenericEventHandler(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varGenericEventHandler, L.GenericEventHandler.Size))
            return;
        varXString = varGenericEventHandler + L.GenericEventHandler.name;
        Load_XString();
        if (U32(varGenericEventHandler + L.GenericEventHandler.eventScript) != 0)
        {
            varGenericEventScript = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventScript;
            W32(varGenericEventHandler + L.GenericEventHandler.eventScript, varGenericEventScript);
            Load_GenericEventScript(true);
        }
        if (U32(varGenericEventHandler + L.GenericEventHandler.next) != 0)
        {
            varGenericEventHandlerNext = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventHandlerNext;
            W32(varGenericEventHandler + L.GenericEventHandler.next, varGenericEventHandlerNext);
            Load_GenericEventHandlerNext();
        }
    }

    // ===== 0051bd50: Load_GenericEventHandlerNext =====
    void Load_GenericEventHandlerNext()
    {
        if (Load_Stream(true, varGenericEventHandlerNext, L.GenericEventHandler.Size))
        {
            varGenericEventHandler = varGenericEventHandlerNext;
            Load_GenericEventHandler(false);
        }
    }

    // ===== 0051ba50: Load_GenericEventScript =====
    void Load_GenericEventScript(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varGenericEventScript, L.GenericEventScript.Size))
            return;
        if (U32(varGenericEventScript + L.GenericEventScript.prerequisites) != 0)
        {
            varScriptCondition = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varScriptCondition;
            W32(varGenericEventScript + L.GenericEventScript.prerequisites, varScriptCondition);
            Load_ScriptCondition(true);
        }
        varExpressionStatement = varGenericEventScript + L.GenericEventScript.condition;
        Load_ExpressionStatement();
        varXString = varGenericEventScript + L.GenericEventScript.action;
        Load_XString();
        if (U32(varGenericEventScript + L.GenericEventScript.next) != 0)
        {
            varGenericEventScriptNext = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventScriptNext;
            W32(varGenericEventScript + L.GenericEventScript.next, varGenericEventScriptNext);
            Load_GenericEventScriptNext();
        }
    }

    // ===== 0051bb80: Load_GenericEventScriptNext =====
    void Load_GenericEventScriptNext()
    {
        if (Load_Stream(true, varGenericEventScriptNext, L.GenericEventScript.Size))
        {
            varGenericEventScript = varGenericEventScriptNext;
            Load_GenericEventScript(false);
        }
    }

    // ===== 00525310: Load_GfxAabbTreeArray =====
    void Load_GfxAabbTreeArray(int count)
    {
        if (!Load_Stream(true, varGfxAabbTree, count * L.GfxAabbTree.Size))
            return;
        uint tree = varGfxAabbTree;
        for (; count > 0; --count, tree += L.GfxAabbTree.Size)
        {
            uint indexes = U32(tree + L.GfxAabbTree.smodelIndexes);
            varGfxAabbTree = tree;
            if (indexes == 0)
                continue;
            if (indexes == 0xffffffff)
            {
                varStaticModelIndex = (g_streamPos + 1) & 0xfffffffe;
                g_streamPos = varStaticModelIndex;
                W32(tree + L.GfxAabbTree.smodelIndexes, varStaticModelIndex);
                Load_Stream(true, varStaticModelIndex, U16(tree + L.GfxAabbTree.smodelIndexCount) * 2);
            }
            else
            {
                W32(tree + L.GfxAabbTree.smodelIndexes, DB_ConvertOffsetToPointer(indexes));
            }
        }
    }

    // ===== 005253a0: Load_GfxCell =====
    void Load_GfxCell(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varGfxCell, L.GfxCell.Size))
            return;
        uint cell = varGfxCell;
        if (U32(cell + L.GfxCell.aabbTree) != 0)
        {
            varGfxAabbTree = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxAabbTree;
            W32(cell + L.GfxCell.aabbTree, varGfxAabbTree);
            Load_GfxAabbTreeArray(I32(cell + L.GfxCell.aabbTreeCount));
            cell = varGfxCell;
        }
        if (U32(cell + L.GfxCell.portals) != 0)
        {
            varGfxPortal = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxPortal;
            W32(cell + L.GfxCell.portals, varGfxPortal);
            Load_GfxPortalArray(I32(cell + L.GfxCell.portalCount));
            cell = varGfxCell;
        }
        if (U32(cell + L.GfxCell.reflectionProbes) != 0)
        {
            W32(cell + L.GfxCell.reflectionProbes, g_streamPos);
            varbyte = g_streamPos;
            Load_Stream(true, g_streamPos, U8(cell + L.GfxCell.reflectionProbeCount));
        }
    }

    // ===== 005254e0: Load_GfxCellArray =====
    void Load_GfxCellArray(int count)
    {
        if (!Load_Stream(true, varGfxCell, count * L.GfxCell.Size))
            return;
        uint cell = varGfxCell;
        for (; count > 0; --count, cell += L.GfxCell.Size)
        {
            varGfxCell = cell;
            Load_GfxCell(false);
        }
    }

    // ===== 00515d50: Load_GfxImage =====
    void Load_GfxImage()
    {
        if (!Load_Stream(true, varGfxImage, L.GfxImage.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGfxImage + L.GfxImage.name;
        Load_XString();
        varGfxTextureLoad = varGfxImage + L.GfxImage.texture;
        Load_GfxTextureLoad();
        DB_PopStreamPos();
    }

    // ===== 00515c90: Load_GfxImageLoadDef =====
    // Every switch case (including 7) falls through to the trailing data Load_Stream, so the header result is ignored.
    void Load_GfxImageLoadDef()
    {
        Load_Stream(true, varGfxImageLoadDef + L.GfxImageLoadDef.levelCount, 0xc);
        uint def = varGfxImageLoadDef;
        varbyte = def + L.GfxImageLoadDef.data;
        Load_Stream(true, varbyte, I32(def + L.GfxImageLoadDef.resourceSize));
    }

    // ===== 00515e30: Load_GfxImagePtr =====
    void Load_GfxImagePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varGfxImagePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varGfxImagePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varGfxImage = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxImage;
            W32(varGfxImagePtr, varGfxImage);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GfxImage();
            uint ptr = varGfxImagePtr;
            W32(ptr, DB_AddXAsset(XAssetType.Image, U32(varGfxImagePtr)));
            if (inserted != 0)
                W32(inserted, U32(varGfxImagePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00516df0: Load_GfxLight =====
    void Load_GfxLight()
    {
        if (!Load_Stream(true, varGfxLight + L.GfxLight.type, L.GfxLight.Size))
            return;
        varGfxLightDefPtr = varGfxLight + L.GfxLight.def;
        Load_GfxLightDefPtr();
    }

    // ===== 00516c70: Load_GfxLightDef =====
    void Load_GfxLightDef()
    {
        if (!Load_Stream(true, varGfxLightDef, L.GfxLightDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGfxLightDef + L.GfxLightDef.name;
        Load_XString();
        varGfxLightImage = varGfxLightDef + L.GfxLightDef.attenuation;
        varGfxImagePtr = varGfxLightImage + L.GfxLightImage.image;
        Load_GfxImagePtr();
        DB_PopStreamPos();
    }

    // ===== 00516d40: Load_GfxLightDefPtr =====
    void Load_GfxLightDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varGfxLightDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varGfxLightDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varGfxLightDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxLightDef;
            W32(varGfxLightDefPtr, varGfxLightDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GfxLightDef();
            uint ptr = varGfxLightDefPtr;
            W32(ptr, DB_AddXAsset(XAssetType.LightDef, U32(varGfxLightDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varGfxLightDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005257a0: Load_GfxLightGrid =====
    void Load_GfxLightGrid()
    {
        uint grid = varGfxLightGrid;
        if (U32(varGfxLightGrid + L.GfxLightGrid.rowDataStart) != 0)
        {
            uint rowAxis = U32(varGfxLightGrid + L.GfxLightGrid.rowAxis);
            varushort = (g_streamPos + 1) & 0xfffffffe;
            W32(varGfxLightGrid + L.GfxLightGrid.rowDataStart, varushort);
            g_streamPos = varushort;
            Load_Stream(true, varushort,
                (int)(((uint)U16(grid + L.GfxLightGrid.maxs + rowAxis * 2) - (uint)U16(grid + L.GfxLightGrid.mins + rowAxis * 2)) * 2 + 2));
        }
        if (U32(varGfxLightGrid + L.GfxLightGrid.rawRowData) != 0)
        {
            uint size = varGfxLightGrid + L.GfxLightGrid.rawRowDataSize;
            varaligned_byte_pointer = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varaligned_byte_pointer;
            W32(varGfxLightGrid + L.GfxLightGrid.rawRowData, varaligned_byte_pointer);
            Load_Stream(true, varaligned_byte_pointer, (int)U32(size));
        }
        if (U32(varGfxLightGrid + L.GfxLightGrid.entries) != 0)
        {
            uint count = varGfxLightGrid + L.GfxLightGrid.entryCount;
            varGfxLightGridEntry = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxLightGridEntry;
            W32(varGfxLightGrid + L.GfxLightGrid.entries, varGfxLightGridEntry);
            Load_Stream(true, varGfxLightGridEntry, (int)(U32(count) * 4));
        }
        if (U32(varGfxLightGrid + L.GfxLightGrid.colors) != 0)
        {
            uint count = varGfxLightGrid + L.GfxLightGrid.colorCount;
            varGfxCompressedLightGridColors = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxCompressedLightGridColors;
            W32(varGfxLightGrid + L.GfxLightGrid.colors, varGfxCompressedLightGridColors);
            Load_Stream(true, varGfxCompressedLightGridColors, (int)(U32(count) * 0xa8));
        }
        if (U32(varGfxLightGrid + L.GfxLightGrid.coeffs) != 0)
        {
            uint count = varGfxLightGrid + L.GfxLightGrid.coeffCount;
            varGfxCompressedLightGridCoeffs = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxCompressedLightGridCoeffs;
            W32(varGfxLightGrid + L.GfxLightGrid.coeffs, varGfxCompressedLightGridCoeffs);
            Load_Stream(true, varGfxCompressedLightGridCoeffs, (int)(U32(count) * 0x36));
        }
        grid = varGfxLightGrid;
        if (U32(varGfxLightGrid + L.GfxLightGrid.skyGridVolumes) != 0)
        {
            varGfxSkyGridVolume = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxLightGrid + L.GfxLightGrid.skyGridVolumes, varGfxSkyGridVolume);
            g_streamPos = varGfxSkyGridVolume;
            Load_Stream(true, varGfxSkyGridVolume, (int)(U32(grid + L.GfxLightGrid.skyGridVolumeCount) * 0x28));
        }
    }

    // ===== 00516f70: Load_GfxLightmapArrayArray =====
    void Load_GfxLightmapArrayArray(int count)
    {
        if (!Load_Stream(true, varGfxLightmapArray, count * L.GfxLightmapArray.Size))
            return;
        uint lightmap = varGfxLightmapArray;
        for (; count > 0; --count, lightmap += L.GfxLightmapArray.Size)
        {
            varGfxLightmapArray = lightmap;
            varGfxImagePtr = lightmap + L.GfxLightmapArray.primary;
            Load_GfxImagePtr();
            varGfxImagePtr = varGfxLightmapArray + L.GfxLightmapArray.secondary;
            Load_GfxImagePtr();
        }
    }

    // ===== 00525b10: Load_GfxLightRegionArray =====
    void Load_GfxLightRegionArray(int count)
    {
        if (!Load_Stream(true, varGfxLightRegion, count * L.GfxLightRegion.Size))
            return;
        uint region = varGfxLightRegion;
        for (; count > 0; --count, region += L.GfxLightRegion.Size)
        {
            varGfxLightRegion = region;
            if (U32(region + L.GfxLightRegion.hulls) != 0)
            {
                varGfxLightRegionHull = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varGfxLightRegionHull;
                W32(region + L.GfxLightRegion.hulls, varGfxLightRegionHull);
                Load_GfxLightRegionHullArray(I32(region + L.GfxLightRegion.hullCount));
            }
        }
    }

    // ===== 00525a90: Load_GfxLightRegionHullArray =====
    void Load_GfxLightRegionHullArray(int count)
    {
        if (!Load_Stream(true, varGfxLightRegionHull, count * L.GfxLightRegionHull.Size))
            return;
        uint hull = varGfxLightRegionHull;
        for (; count > 0; --count, hull += L.GfxLightRegionHull.Size)
        {
            varGfxLightRegionHull = hull;
            if (U32(hull + L.GfxLightRegionHull.axis) != 0)
            {
                varGfxLightRegionAxis = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varGfxLightRegionAxis;
                W32(hull + L.GfxLightRegionHull.axis, varGfxLightRegionAxis);
                Load_Stream(true, varGfxLightRegionAxis, (int)(U32(hull + L.GfxLightRegionHull.axisCount) * 0x14));
            }
        }
    }

    // ===== 005159b0: Load_GfxPackedVertex0Union =====
    void Load_GfxPackedVertex0Union()
    {
        uint value = U32(varGfxPackedVertex0Union);
        if (value == 0)
            return;
        if (value == 0xffffffff)
        {
            varGfxPackedVertex0 = (g_streamPos + 0xf) & 0xfffffff0;
            W32(varGfxPackedVertex0Union, varGfxPackedVertex0);
            g_streamPos = varGfxPackedVertex0;
            Load_Stream(true, varGfxPackedVertex0, U16(varXSurface + L.XSurface.vertCount) << 5);
            return;
        }
        W32(varGfxPackedVertex0Union, DB_ConvertOffsetToPointer(value));
    }

    // ===== 00525530: Load_GfxPortal =====
    void Load_GfxPortal()
    {
        uint portal = varGfxPortal;
        uint cell = U32(varGfxPortal + L.GfxPortal.cell);
        if (cell != 0)
        {
            if (cell == 0xffffffff)
            {
                varGfxCell = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varGfxCell;
                W32(varGfxPortal + L.GfxPortal.cell, varGfxCell);
                Load_GfxCell(true);
                portal = varGfxPortal;
            }
            else
            {
                W32(varGfxPortal + L.GfxPortal.cell, DB_ConvertOffsetToPointer(cell));
            }
        }
        if (U32(portal + L.GfxPortal.vertices) != 0)
        {
            varvec3_t = (g_streamPos + 3) & 0xfffffffc;
            W32(portal + L.GfxPortal.vertices, varvec3_t);
            g_streamPos = varvec3_t;
            Load_Stream(true, varvec3_t, U8(portal + L.GfxPortal.vertexCount) * 0xc);
        }
    }

    // ===== 005255c0: Load_GfxPortalArray =====
    void Load_GfxPortalArray(int count)
    {
        if (!Load_Stream(true, varGfxPortal, count * L.GfxPortal.Size))
            return;
        uint portal = varGfxPortal;
        for (; count > 0; --count, portal += L.GfxPortal.Size)
        {
            varGfxPortal = portal;
            Load_GfxPortal();
        }
    }

    // ===== 00524dc0: Load_GfxReflectionProbeArray =====
    void Load_GfxReflectionProbeArray(int count)
    {
        if (!Load_Stream(true, varGfxReflectionProbe, count * L.GfxReflectionProbe.Size))
            return;
        uint probe = varGfxReflectionProbe;
        for (; count > 0; --count, probe += L.GfxReflectionProbe.Size)
        {
            varGfxImagePtr = probe + L.GfxReflectionProbe.reflectionImage;
            varGfxReflectionProbe = probe;
            Load_GfxImagePtr();
            uint current = varGfxReflectionProbe;
            if (U32(varGfxReflectionProbe + L.GfxReflectionProbe.probeVolumes) != 0)
            {
                varGfxReflectionProbeVolumeData = (g_streamPos + 3) & 0xfffffffc;
                W32(varGfxReflectionProbe + L.GfxReflectionProbe.probeVolumes, varGfxReflectionProbeVolumeData);
                g_streamPos = varGfxReflectionProbeVolumeData;
                Load_Stream(true, varGfxReflectionProbeVolumeData,
                    (int)(U32(current + L.GfxReflectionProbe.probeVolumeCount) * 0x60));
            }
        }
    }

    // ===== 00525960: Load_GfxShadowGeometry =====
    void Load_GfxShadowGeometry()
    {
        if (U32(varGfxShadowGeometry + L.GfxShadowGeometry.sortedSurfIndex) != 0)
        {
            uint count = varGfxShadowGeometry + L.GfxShadowGeometry.surfaceCount;
            varushort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varushort;
            W32(varGfxShadowGeometry + L.GfxShadowGeometry.sortedSurfIndex, varushort);
            Load_Stream(true, varushort, U16(count) * 2);
        }
        if (U32(varGfxShadowGeometry + L.GfxShadowGeometry.smodelIndex) != 0)
        {
            uint count = varGfxShadowGeometry + L.GfxShadowGeometry.smodelCount;
            varushort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varushort;
            W32(varGfxShadowGeometry + L.GfxShadowGeometry.smodelIndex, varushort);
            Load_Stream(true, varushort, U16(count) * 2);
        }
    }

    // ===== 005259d0: Load_GfxShadowGeometryArray =====
    void Load_GfxShadowGeometryArray(int count)
    {
        if (!Load_Stream(true, varGfxShadowGeometry, count * L.GfxShadowGeometry.Size))
            return;
        uint geometry = varGfxShadowGeometry;
        for (; count > 0; --count, geometry += L.GfxShadowGeometry.Size)
        {
            varGfxShadowGeometry = geometry;
            Load_GfxShadowGeometry();
        }
    }

    // ===== 00516710: Load_GfxStateBitsTableArray =====
    void Load_GfxStateBitsTableArray(int count)
    {
        if (!Load_Stream(true, varGfxStateBitsTable, count * L.GfxStateBits.Size))
            return;
        uint bits = varGfxStateBitsTable;
        for (; count > 0; --count, bits += L.GfxStateBits.Size)
        {
            varuint = bits + L.GfxStateBits.loadBits;
            varGfxStateBitsTable = bits;
            varGfxStateBits = bits;
            // Load_CreateStateBits omitted: renderer-side state object creation, stream-neutral.
        }
    }

    // ===== 00524ca0: Load_GfxStaticModelDrawInstArray =====
    void Load_GfxStaticModelDrawInstArray(int count)
    {
        if (!Load_Stream(true, varGfxStaticModelDrawInst, count * L.GfxStaticModelDrawInst.Size))
            return;
        uint inst = varGfxStaticModelDrawInst;
        for (; count > 0; --count, inst += L.GfxStaticModelDrawInst.Size)
        {
            varXModelPtr = inst + L.GfxStaticModelDrawInst.model;
            varGfxStaticModelDrawInst = inst;
            Load_XModelPtr();
            varGfxStaticModelLmapVertexInfo = varGfxStaticModelDrawInst + L.GfxStaticModelDrawInst.lmapVertexInfo;
            Load_GfxStaticModelLmapVertexInfoArray();
        }
    }

    // ===== 00524bb0: Load_GfxStaticModelLmapVertexInfo =====
    void Load_GfxStaticModelLmapVertexInfo()
    {
        if (U32(varGfxStaticModelLmapVertexInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColors) != 0)
        {
            uint count = varGfxStaticModelLmapVertexInfo + L.GfxStaticModelLmapVertexInfo.numLmapVertexColors;
            varuint32_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varuint32_t;
            W32(varGfxStaticModelLmapVertexInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColors, varuint32_t);
            Load_Stream(true, varuint32_t, U16(count) * 4);
        }
        uint vb = varGfxStaticModelLmapVertexInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColorsVB;
        varGfxVertexBuffer = vb;
        // R_AllocStaticVertexBuffer omitted (r_loadForRenderer disabled path): the vertex buffer handle is null.
        W32(vb, 0);
    }

    // ===== 00524c50: Load_GfxStaticModelLmapVertexInfoArray =====
    void Load_GfxStaticModelLmapVertexInfoArray()
    {
        if (!Load_Stream(false, varGfxStaticModelLmapVertexInfo, 4 * L.GfxStaticModelLmapVertexInfo.Size))
            return;
        uint info = varGfxStaticModelLmapVertexInfo;
        for (int i = 4; i != 0; --i, info += L.GfxStaticModelLmapVertexInfo.Size)
        {
            varGfxStaticModelLmapVertexInfo = info;
            Load_GfxStaticModelLmapVertexInfo();
        }
    }

    // ===== 00516f10: Load_GfxSurfaceArray =====
    void Load_GfxSurfaceArray(int count)
    {
        if (!Load_Stream(true, varGfxSurface, count * L.GfxSurface.Size))
            return;
        uint surface = varGfxSurface;
        for (; count > 0; --count, surface += L.GfxSurface.Size)
        {
            varMaterialHandle = surface + L.GfxSurface.material;
            varGfxSurface = surface;
            Load_MaterialHandle(false);
        }
    }

    // ===== 00515c00: Load_GfxTextureLoad =====
    void Load_GfxTextureLoad()
    {
        DB_PushStreamPos(0);
        uint value = U32(varGfxTextureLoad + L.GfxTexture.basemap);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varGfxTextureLoad, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varGfxImageLoadDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxImageLoadDef;
            W32(varGfxTextureLoad + L.GfxTexture.loadDef, varGfxImageLoadDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_GfxImageLoadDef();
            Load_Texture();
            if (inserted != 0)
                W32(inserted, U32(varGfxTextureLoad));
        }
        DB_PopStreamPos();
    }

    // ===== 00525a20: Load_GfxWaterBufferArray =====
    void Load_GfxWaterBufferArray()
    {
        if (!Load_Stream(false, varGfxWaterBuffer, 2 * L.GfxWaterBuffer.Size))
            return;
        uint buffer = varGfxWaterBuffer;
        for (int i = 2; i != 0; --i, buffer += L.GfxWaterBuffer.Size)
        {
            varGfxWaterBuffer = buffer;
            if (U32(buffer + L.GfxWaterBuffer.buffer) != 0)
            {
                varvec4_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varvec4_t;
                W32(buffer + L.GfxWaterBuffer.buffer, varvec4_t);
                Load_Stream(true, varvec4_t, (int)(U32(buffer + L.GfxWaterBuffer.bufferSize) & 0xfffffff0));
            }
        }
    }

    // ===== 00526430: Load_GfxWorld =====
    void Load_GfxWorld()
    {
        if (!Load_Stream(true, varGfxWorld, L.GfxWorld.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varGfxWorld + L.GfxWorld.name;
        Load_XString();
        varXString = varGfxWorld + L.GfxWorld.baseName;
        Load_XString();
        varGfxWorldStreamInfo = varGfxWorld + L.GfxWorld.streamInfo;
        Load_GfxWorldStreamInfo();
        varXString = varGfxWorld + L.GfxWorld.skyBoxModel;
        Load_XString();
        uint world = varGfxWorld;
        uint sunLight = U32(varGfxWorld + L.GfxWorld.sunLight);
        if (sunLight != 0)
        {
            if (sunLight == 0xffffffff)
            {
                varGfxLight = (g_streamPos + 0xf) & 0xfffffff0;
                g_streamPos = varGfxLight;
                W32(varGfxWorld + L.GfxWorld.sunLight, varGfxLight);
                Load_GfxLight();
                world = varGfxWorld;
            }
            else
            {
                W32(varGfxWorld + L.GfxWorld.sunLight, DB_ConvertOffsetToPointer(sunLight));
            }
        }
        if (U32(world + L.GfxWorld.coronas) != 0)
        {
            varGfxLightCorona = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxLightCorona;
            W32(world + L.GfxWorld.coronas, varGfxLightCorona);
            Load_Stream(true, varGfxLightCorona, (int)(U32(world + L.GfxWorld.coronaCount) << 5));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.shadowMapVolumes) != 0)
        {
            varGfxShadowMapVolume = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxShadowMapVolume;
            W32(world + L.GfxWorld.shadowMapVolumes, varGfxShadowMapVolume);
            Load_Stream(true, varGfxShadowMapVolume, (int)(U32(world + L.GfxWorld.shadowMapVolumeCount) << 4));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.shadowMapVolumePlanes) != 0)
        {
            varGfxVolumePlane = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxVolumePlane;
            W32(world + L.GfxWorld.shadowMapVolumePlanes, varGfxVolumePlane);
            Load_Stream(true, varGfxVolumePlane, (int)(U32(world + L.GfxWorld.shadowMapVolumePlaneCount) << 4));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.exposureVolumes) != 0)
        {
            varGfxExposureVolume = (g_streamPos + 3) & 0xfffffffc;
            W32(world + L.GfxWorld.exposureVolumes, varGfxExposureVolume);
            g_streamPos = varGfxExposureVolume;
            Load_Stream(true, varGfxExposureVolume, (int)(U32(world + L.GfxWorld.exposureVolumeCount) * 0x18));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.exposureVolumePlanes) != 0)
        {
            varGfxVolumePlane = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxVolumePlane;
            W32(world + L.GfxWorld.exposureVolumePlanes, varGfxVolumePlane);
            Load_Stream(true, varGfxVolumePlane, (int)(U32(world + L.GfxWorld.exposureVolumePlaneCount) << 4));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.worldFogVolumes) != 0)
        {
            varGfxWorldFogVolume = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxWorldFogVolume;
            W32(world + L.GfxWorld.worldFogVolumes, varGfxWorldFogVolume);
            Load_Stream(true, varGfxWorldFogVolume, (int)(U32(world + L.GfxWorld.worldFogVolumeCount) * 100));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.worldFogVolumePlanes) != 0)
        {
            varGfxVolumePlane = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxVolumePlane;
            W32(world + L.GfxWorld.worldFogVolumePlanes, varGfxVolumePlane);
            Load_Stream(true, varGfxVolumePlane, (int)(U32(world + L.GfxWorld.worldFogVolumePlaneCount) << 4));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.worldFogModifierVolumes) != 0)
        {
            varGfxWorldFogModifierVolume = (g_streamPos + 3) & 0xfffffffc;
            W32(world + L.GfxWorld.worldFogModifierVolumes, varGfxWorldFogModifierVolume);
            g_streamPos = varGfxWorldFogModifierVolume;
            Load_Stream(true, varGfxWorldFogModifierVolume, (int)(U32(world + L.GfxWorld.worldFogModifierVolumeCount) * 0x30));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.worldFogModifierVolumePlanes) != 0)
        {
            varGfxVolumePlane = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxVolumePlane;
            W32(world + L.GfxWorld.worldFogModifierVolumePlanes, varGfxVolumePlane);
            Load_Stream(true, varGfxVolumePlane, (int)(U32(world + L.GfxWorld.worldFogModifierVolumePlaneCount) << 4));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.lutVolumes) != 0)
        {
            varGfxLutVolume = (g_streamPos + 3) & 0xfffffffc;
            W32(world + L.GfxWorld.lutVolumes, varGfxLutVolume);
            g_streamPos = varGfxLutVolume;
            Load_Stream(true, varGfxLutVolume, (int)(U32(world + L.GfxWorld.lutVolumeCount) * 0x24));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.lutVolumePlanes) != 0)
        {
            varGfxVolumePlane = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxVolumePlane;
            W32(world + L.GfxWorld.lutVolumePlanes, varGfxVolumePlane);
            Load_Stream(true, varGfxVolumePlane, (int)(U32(world + L.GfxWorld.lutVolumePlaneCount) << 4));
            world = varGfxWorld;
        }
        varGfxWorldDpvsPlanes = world + L.GfxWorld.dpvsPlanes;
        Load_GfxWorldDpvsPlanes();
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.cells) != 0)
        {
            varGfxCell = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxCell;
            W32(varGfxWorld + L.GfxWorld.cells, varGfxCell);
            Load_GfxCellArray(I32(world + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount));
        }
        varGfxWorldDraw = varGfxWorld + L.GfxWorld.draw;
        Load_GfxWorldDraw();
        varGfxLightGrid = varGfxWorld + L.GfxWorld.lightGrid;
        Load_GfxLightGrid();
        if (U32(varGfxWorld + L.GfxWorld.models) != 0)
        {
            uint modelCount = varGfxWorld + L.GfxWorld.modelCount;
            varGfxBrushModel = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varGfxBrushModel;
            W32(varGfxWorld + L.GfxWorld.models, varGfxBrushModel);
            Load_Stream(true, varGfxBrushModel, I32(modelCount) << 6);
        }
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.materialMemory) != 0)
        {
            varMaterialMemory = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varMaterialMemory;
            W32(varGfxWorld + L.GfxWorld.materialMemory, varMaterialMemory);
            Load_MaterialMemoryArray(I32(world + L.GfxWorld.materialMemoryCount));
        }
        varsunflare_t = varGfxWorld + L.GfxWorld.sun;
        varMaterialHandle = varGfxWorld + L.GfxWorld.sun + L.sunflare_t.spriteMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varsunflare_t + L.sunflare_t.flareMaterial;
        Load_MaterialHandle(false);
        varGfxImagePtr = varGfxWorld + L.GfxWorld.outdoorImage;
        Load_GfxImagePtr();

        DB_PushStreamPos(1);
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.cellCasterBits) != 0)
        {
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxWorld + L.GfxWorld.cellCasterBits, varraw_uint);
            int cellCount = I32(world + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
            g_streamPos = varraw_uint;
            Load_Stream(true, varraw_uint, ((cellCount + 0x1f) >> 5) * cellCount * 4);
        }
        world = varGfxWorld;
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(world + L.GfxWorld.sceneDynModel) != 0)
        {
            uint clientCount = U32(world + L.GfxWorld.dpvsDyn + L.GfxWorldDpvsDynamic.dynEntClientCount);
            varGfxSceneDynModel = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxSceneDynModel;
            W32(world + L.GfxWorld.sceneDynModel, varGfxSceneDynModel);
            Load_Stream(true, varGfxSceneDynModel, (int)(clientCount * 8));
            world = varGfxWorld;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(world + L.GfxWorld.sceneDynBrush) != 0)
        {
            uint clientCount = U32(world + L.GfxWorld.dpvsDyn + L.GfxWorldDpvsDynamic.dynEntClientCount + 4);
            varGfxSceneDynBrush = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxSceneDynBrush;
            W32(world + L.GfxWorld.sceneDynBrush, varGfxSceneDynBrush);
            Load_Stream(true, varGfxSceneDynBrush, (int)(clientCount * 4));
            world = varGfxWorld;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(world + L.GfxWorld.primaryLightEntityShadowVis) != 0)
        {
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varraw_uint;
            W32(world + L.GfxWorld.primaryLightEntityShadowVis, varraw_uint);
            Load_Stream(true, varraw_uint,
                (int)((U32(world + L.GfxWorld.primaryLightCount) - U32(world + L.GfxWorld.sunPrimaryLightIndex) - 1) * 0x8000));
            world = varGfxWorld;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(world + L.GfxWorld.primaryLightDynEntShadowVis) != 0)
        {
            uint clientCount = U32(world + L.GfxWorld.dpvsDyn + L.GfxWorldDpvsDynamic.dynEntClientCount);
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varraw_uint;
            W32(world + L.GfxWorld.primaryLightDynEntShadowVis, varraw_uint);
            Load_Stream(true, varraw_uint,
                (int)((U32(world + L.GfxWorld.primaryLightCount) - U32(world + L.GfxWorld.sunPrimaryLightIndex) - 1) * clientCount * 4));
            world = varGfxWorld;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(world + L.GfxWorld.primaryLightDynEntShadowVis + 4) != 0)
        {
            uint lightCount = U32(world + L.GfxWorld.primaryLightCount);
            uint sunIndex = U32(world + L.GfxWorld.sunPrimaryLightIndex);
            uint clientCount = U32(world + L.GfxWorld.dpvsDyn + L.GfxWorldDpvsDynamic.dynEntClientCount + 4);
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varraw_uint;
            W32(world + L.GfxWorld.primaryLightDynEntShadowVis + 4, varraw_uint);
            Load_Stream(true, varraw_uint, (int)((lightCount - sunIndex - 1) * clientCount * 4));
            world = varGfxWorld;
        }
        DB_PopStreamPos();

        if (U32(world + L.GfxWorld.siegeSkinInsts) != 0)
        {
            varSSkinInstance = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varSSkinInstance;
            W32(world + L.GfxWorld.siegeSkinInsts, varSSkinInstance);
            Load_SSkinInstanceArray(I32(world + L.GfxWorld.numSiegeSkinInsts));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.shadowGeom) != 0)
        {
            varGfxShadowGeometry = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxShadowGeometry;
            W32(world + L.GfxWorld.shadowGeom, varGfxShadowGeometry);
            Load_GfxShadowGeometryArray(I32(world + L.GfxWorld.primaryLightCount));
            world = varGfxWorld;
        }
        if (U32(world + L.GfxWorld.lightRegion) != 0)
        {
            varGfxLightRegion = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxLightRegion;
            W32(world + L.GfxWorld.lightRegion, varGfxLightRegion);
            Load_GfxLightRegionArray(I32(world + L.GfxWorld.primaryLightCount));
            world = varGfxWorld;
        }
        varGfxWorldDpvsStatic = world + L.GfxWorld.dpvs;
        Load_GfxWorldDpvsStatic();
        varGfxWorldDpvsDynamic = varGfxWorld + L.GfxWorld.dpvsDyn;
        Load_GfxWorldDpvsDynamic();
        varGfxWaterBuffer = varGfxWorld + L.GfxWorld.waterBuffers;
        Load_GfxWaterBufferArray();
        varMaterialHandle = varGfxWorld + L.GfxWorld.waterMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varGfxWorld + L.GfxWorld.coronaMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varGfxWorld + L.GfxWorld.ropeMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varGfxWorld + L.GfxWorld.lutMaterial;
        Load_MaterialHandle(false);
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.occluders) != 0)
        {
            varOccluder = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxWorld + L.GfxWorld.occluders, varOccluder);
            g_streamPos = varOccluder;
            Load_Stream(true, varOccluder, (int)(U32(world + L.GfxWorld.numOccluders) * 0x44));
        }
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.outdoorBounds) != 0)
        {
            varGfxOutdoorBounds = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxWorld + L.GfxWorld.outdoorBounds, varGfxOutdoorBounds);
            g_streamPos = varGfxOutdoorBounds;
            Load_Stream(true, varGfxOutdoorBounds, (int)(U32(world + L.GfxWorld.numOutdoorBounds) * 0x18));
        }
        world = varGfxWorld;
        if (U32(varGfxWorld + L.GfxWorld.heroLights) != 0)
        {
            varGfxHeroLight = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxWorld + L.GfxWorld.heroLights, varGfxHeroLight);
            g_streamPos = varGfxHeroLight;
            Load_Stream(true, varGfxHeroLight, (int)(U32(world + L.GfxWorld.heroLightCount) * 0x38));
        }
        if (U32(varGfxWorld + L.GfxWorld.heroLightTree) != 0)
        {
            uint treeCount = varGfxWorld + L.GfxWorld.heroLightTreeCount;
            varGfxHeroLightTree = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxHeroLightTree;
            W32(varGfxWorld + L.GfxWorld.heroLightTree, varGfxHeroLightTree);
            Load_Stream(true, varGfxHeroLightTree, (int)(U32(treeCount) << 5));
        }
        DB_PopStreamPos();
    }

    // ===== 00525b80: Load_GfxWorldDpvsDynamic =====
    void Load_GfxWorldDpvsDynamic()
    {
        const int wordCount = L.GfxWorldDpvsDynamic.dynEntClientWordCount;
        const int cellBits = L.GfxWorldDpvsDynamic.dynEntCellBits;
        const int visData = L.GfxWorldDpvsDynamic.dynEntVisData;

        DB_PushStreamPos(1);
        uint dyn = varGfxWorldDpvsDynamic;
        uint world = varGfxWorld;
        if (U32(varGfxWorldDpvsDynamic + cellBits) != 0)
        {
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            W32(varGfxWorldDpvsDynamic + cellBits, varraw_uint);
            g_streamPos = varraw_uint;
            Load_Stream(true, varraw_uint,
                (int)((uint)I32(world + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount) * U32(dyn + wordCount) * 4));
        }
        dyn = varGfxWorldDpvsDynamic;
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        world = varGfxWorld;
        if (U32(dyn + cellBits + 4) != 0)
        {
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            W32(dyn + cellBits + 4, varraw_uint);
            g_streamPos = varraw_uint;
            Load_Stream(true, varraw_uint,
                (int)((uint)I32(world + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount) * U32(dyn + wordCount + 4) * 4));
            dyn = varGfxWorldDpvsDynamic;
        }
        DB_PopStreamPos();

        // dynEntVisData[2][3]: retail order [0][0], [1][0], [0][1], [1][1], [0][2], [1][2].
        for (int j = 0; j < 3; ++j)
        {
            for (int i = 0; i < 2; ++i)
            {
                DB_PushStreamPos(1);
                uint slot = dyn + visData + (uint)((i * 3 + j) * 4);
                if (U32(slot) != 0)
                {
                    uint words = U32(dyn + wordCount + (uint)(i * 4));
                    varraw_byte16 = (g_streamPos + 0xf) & 0xfffffff0;
                    g_streamPos = varraw_byte16;
                    W32(slot, varraw_byte16);
                    Load_Stream(true, varraw_byte16, (int)(words << 5));
                    dyn = varGfxWorldDpvsDynamic;
                }
                DB_PopStreamPos();
            }
        }
    }

    // ===== 00526180: Load_GfxWorldDpvsPlanes =====
    void Load_GfxWorldDpvsPlanes()
    {
        uint planes = varGfxWorldDpvsPlanes;
        uint world = varGfxWorld;
        uint value = U32(varGfxWorldDpvsPlanes + L.GfxWorldDpvsPlanes.planes);
        if (value != 0)
        {
            if (value == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                W32(varGfxWorldDpvsPlanes + L.GfxWorldDpvsPlanes.planes, varcplane_t);
                g_streamPos = varcplane_t;
                Load_Stream(true, varcplane_t, I32(world + L.GfxWorld.planeCount) * 0x14);
                planes = varGfxWorldDpvsPlanes;
            }
            else
            {
                W32(varGfxWorldDpvsPlanes + L.GfxWorldDpvsPlanes.planes, DB_ConvertOffsetToPointer(value));
            }
        }
        world = varGfxWorld;
        if (U32(planes + L.GfxWorldDpvsPlanes.nodes) != 0)
        {
            varushort = (g_streamPos + 1) & 0xfffffffe;
            W32(planes + L.GfxWorldDpvsPlanes.nodes, varushort);
            g_streamPos = varushort;
            Load_Stream(true, varushort, I32(world + L.GfxWorld.nodeCount) * 2);
            planes = varGfxWorldDpvsPlanes;
        }
        DB_PushStreamPos(1);
        if (U32(planes + L.GfxWorldDpvsPlanes.sceneEntCellBits) != 0)
        {
            varraw_uint = (g_streamPos + 3) & 0xfffffffc;
            W32(planes + L.GfxWorldDpvsPlanes.sceneEntCellBits, varraw_uint);
            g_streamPos = varraw_uint;
            Load_Stream(true, varraw_uint, I32(planes + L.GfxWorldDpvsPlanes.cellCount) << 0xb);
        }
        DB_PopStreamPos();
    }

    // ===== 00525dc0: Load_GfxWorldDpvsStatic =====
    void Load_GfxWorldDpvsStatic()
    {
        const int smodelCountField = L.GfxWorldDpvsStatic.smodelVisDataCount;
        const int surfaceCountField = L.GfxWorldDpvsStatic.surfaceVisDataCount;

        DB_PushStreamPos(1);
        uint dpvs = GfxWorldDpvsStaticVisBlock(varGfxWorldDpvsStatic, L.GfxWorldDpvsStatic.smodelVisData, smodelCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.smodelVisData + 4, smodelCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.smodelVisData + 8, smodelCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceVisData, surfaceCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceVisData + 4, surfaceCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceVisData + 8, surfaceCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.smodelVisDataCameraSaved, smodelCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceVisDataCameraSaved, surfaceCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceCastsSunShadow, surfaceCountField);
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.surfaceCastsShadow, surfaceCountField);
        DB_PopStreamPos();
        dpvs = GfxWorldDpvsStaticVisBlock(dpvs, L.GfxWorldDpvsStatic.smodelCastsShadow, smodelCountField);

        if (U32(dpvs + L.GfxWorldDpvsStatic.sortedSurfIndex) != 0)
        {
            varushort = (g_streamPos + 1) & 0xfffffffe;
            W32(dpvs + L.GfxWorldDpvsStatic.sortedSurfIndex, varushort);
            g_streamPos = varushort;
            Load_Stream(true, varushort, (int)(U32(dpvs + L.GfxWorldDpvsStatic.staticSurfaceCount) * 2));
            dpvs = varGfxWorldDpvsStatic;
        }
        if (U32(dpvs + L.GfxWorldDpvsStatic.smodelInsts) != 0)
        {
            varGfxStaticModelInst = (g_streamPos + 3) & 0xfffffffc;
            W32(dpvs + L.GfxWorldDpvsStatic.smodelInsts, varGfxStaticModelInst);
            g_streamPos = varGfxStaticModelInst;
            Load_Stream(true, varGfxStaticModelInst, (int)(U32(dpvs + L.GfxWorldDpvsStatic.smodelCount) * 0x24));
            dpvs = varGfxWorldDpvsStatic;
        }
        if (U32(dpvs + L.GfxWorldDpvsStatic.surfaces) != 0)
        {
            varGfxSurface = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varGfxSurface;
            W32(dpvs + L.GfxWorldDpvsStatic.surfaces, varGfxSurface);
            Load_GfxSurfaceArray(I32(varGfxWorld + L.GfxWorld.surfaceCount));
            dpvs = varGfxWorldDpvsStatic;
        }
        if (U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts) != 0)
        {
            varGfxStaticModelDrawInst = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxStaticModelDrawInst;
            W32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts, varGfxStaticModelDrawInst);
            Load_GfxStaticModelDrawInstArray(I32(dpvs + L.GfxWorldDpvsStatic.smodelCount));
            dpvs = varGfxWorldDpvsStatic;
        }
        DB_PushStreamPos(1);
        if (U32(dpvs + L.GfxWorldDpvsStatic.surfaceMaterials) != 0)
        {
            varGfxDrawSurf = (g_streamPos + 3) & 0xfffffffc;
            W32(dpvs + L.GfxWorldDpvsStatic.surfaceMaterials, varGfxDrawSurf);
            g_streamPos = varGfxDrawSurf;
            Load_Stream(true, varGfxDrawSurf, (int)(U32(dpvs + L.GfxWorldDpvsStatic.staticSurfaceCount) * 8));
        }
        DB_PopStreamPos();
    }

    // One inlined retail block of Load_GfxWorldDpvsStatic: a 128-aligned byte array sized by a vis-data count.
    // Returns the (re-read) varGfxWorldDpvsStatic the retail code carries into the next block.
    uint GfxWorldDpvsStaticVisBlock(uint dpvs, int field, int countField)
    {
        if (U32(dpvs + (uint)field) == 0)
            return dpvs;
        varraw_byte128 = (g_streamPos + 0x7f) & 0xffffff80;
        W32(dpvs + (uint)field, varraw_byte128);
        g_streamPos = varraw_byte128;
        Load_Stream(true, varraw_byte128, (int)U32(dpvs + (uint)countField));
        return varGfxWorldDpvsStatic;
    }

    // ===== 00526260: Load_GfxWorldDraw =====
    void Load_GfxWorldDraw()
    {
        uint draw = varGfxWorldDraw;
        if (U32(varGfxWorldDraw + L.GfxWorldDraw.field1_0x4 + L.GfxWorldDraw_u_4.localReflectionProbes) != 0)
        {
            varGfxReflectionProbe = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxReflectionProbe;
            W32(varGfxWorldDraw + L.GfxWorldDraw.field1_0x4 + L.GfxWorldDraw_u_4.localReflectionProbes, varGfxReflectionProbe);
            Load_GfxReflectionProbeArray(I32(draw + L.GfxWorldDraw.reflectionProbeCount));
        }
        draw = varGfxWorldDraw;
        DB_PushStreamPos(1);
        if (U32(draw + L.GfxWorldDraw.field2_0x8 + L.GfxWorldDraw_u_8.localReflectionProbeTextures) != 0)
        {
            varGfxRawTexture = (g_streamPos + 3) & 0xfffffffc;
            W32(draw + L.GfxWorldDraw.field2_0x8 + L.GfxWorldDraw_u_8.localReflectionProbeTextures, varGfxRawTexture);
            g_streamPos = varGfxRawTexture;
            Load_Stream(true, varGfxRawTexture, I32(draw + L.GfxWorldDraw.reflectionProbeCount) * 4);
            draw = varGfxWorldDraw;
        }
        DB_PopStreamPos();
        if (U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.localLightmaps) != 0)
        {
            varGfxLightmapArray = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGfxLightmapArray;
            W32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.localLightmaps, varGfxLightmapArray);
            Load_GfxLightmapArrayArray(I32(draw + L.GfxWorldDraw.lightmapCount));
            draw = varGfxWorldDraw;
        }
        DB_PushStreamPos(1);
        if (U32(draw + L.GfxWorldDraw.field5_0x14 + L.GfxWorldDraw_u_20.localLightmapPrimaryTextures) != 0)
        {
            varGfxRawTexture = (g_streamPos + 3) & 0xfffffffc;
            W32(draw + L.GfxWorldDraw.field5_0x14 + L.GfxWorldDraw_u_20.localLightmapPrimaryTextures, varGfxRawTexture);
            g_streamPos = varGfxRawTexture;
            Load_Stream(true, varGfxRawTexture, I32(draw + L.GfxWorldDraw.lightmapCount) * 4);
            draw = varGfxWorldDraw;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(draw + L.GfxWorldDraw.field6_0x18 + L.GfxWorldDraw_u_24.localLightmapSecondaryTextures) != 0)
        {
            varGfxRawTexture = (g_streamPos + 3) & 0xfffffffc;
            W32(draw + L.GfxWorldDraw.field6_0x18 + L.GfxWorldDraw_u_24.localLightmapSecondaryTextures, varGfxRawTexture);
            g_streamPos = varGfxRawTexture;
            Load_Stream(true, varGfxRawTexture, I32(draw + L.GfxWorldDraw.lightmapCount) * 4);
            draw = varGfxWorldDraw;
        }
        DB_PopStreamPos();
        varGfxWorldVertexData0 = draw + L.GfxWorldDraw.vd0;
        Load_GfxWorldVertexData0();
        varGfxWorldVertexData1 = varGfxWorldDraw + L.GfxWorldDraw.vd1;
        Load_GfxWorldVertexData1();
        if (U32(varGfxWorldDraw + L.GfxWorldDraw.indices) != 0)
        {
            uint indexCount = varGfxWorldDraw + L.GfxWorldDraw.indexCount;
            varr_index_t = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varr_index_t;
            W32(varGfxWorldDraw + L.GfxWorldDraw.indices, varr_index_t);
            Load_Stream(true, varr_index_t, I32(indexCount) * 2);
        }
        varGfxIndexBuffer = varGfxWorldDraw + L.GfxWorldDraw.indexBuffer;
        // R_AllocStaticIndexBuffer omitted (r_loadForRenderer disabled path): retail leaves indexBuffer untouched.
    }
}
