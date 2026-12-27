namespace T6.Content.Loader;

// Retail db_load.obj Load_* functions, source_part04.cpp (server CoDMPServer_s_PC.exe addresses).
// Load_ScriptStringArray (00513df0) and Load_TempStringArray (00513e40) of this part live in DbLoad.Client.cs.
internal sealed partial class DbLoad
{
    // ===== 00518570: Load_pathnode_tree_tArray =====
    void Load_pathnode_tree_tArray(int count)
    {
        if (!Load_Stream(true, varpathnode_tree_t, count << 4) || count <= 0)
            return;
        uint tree = varpathnode_tree_t;
        uint info = tree + L.pathnode_tree_t.u;
        for (int i = count; i != 0; --i)
        {
            varpathnode_tree_t = tree;
            varpathnode_tree_info_t = info;
            if (I32(tree + L.pathnode_tree_t.axis) < 0)
            {
                varpathnode_tree_nodes_t = info;
                if (U32(info + L.pathnode_tree_info_t.child + 4) != 0)
                {
                    varushort = (g_streamPos + 1) & 0xfffffffe;
                    g_streamPos = varushort;
                    W32(info + L.pathnode_tree_info_t.s + L.pathnode_tree_nodes_t.nodes, varushort);
                    Load_Stream(true, varushort, I32(info + L.pathnode_tree_info_t.s + L.pathnode_tree_nodes_t.nodeCount) * 2);
                }
            }
            else
            {
                varpathnode_tree_ptr = info;
                Load_pathnode_tree_ptrArray(false);
            }
            tree += L.pathnode_tree_t.Size;
            info += (uint)(2 * L.pathnode_tree_info_t.Size);
        }
    }

    // ===== 00517220: Load_PhysConstraint =====
    void Load_PhysConstraint()
    {
        uint c = varPhysConstraint;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(c + L.PhysConstraint.targetname, (ushort)U32(strings + U16(c + L.PhysConstraint.targetname) * 4u));
        varScriptString = c + L.PhysConstraint.target_ent1;
        varXString = c + L.PhysConstraint.target_bone1;
        W16(varScriptString, (ushort)U32(strings + U16(c + L.PhysConstraint.target_ent1) * 4u));
        Load_XString();
        varScriptString = varPhysConstraint + L.PhysConstraint.target_ent2;
        varXString = varPhysConstraint + L.PhysConstraint.target_bone2;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varScriptString, (ushort)U32(strings + U16(varPhysConstraint + L.PhysConstraint.target_ent2) * 4u));
        Load_XString();
        varMaterialHandle = varPhysConstraint + L.PhysConstraint.material;
        Load_MaterialHandle(false);
    }

    // ===== 005172b0: Load_PhysConstraintArray =====
    void Load_PhysConstraintArray(bool atStreamStart, int count)
    {
        if (!Load_Stream(atStreamStart, varPhysConstraint, count * L.PhysConstraint.Size) || count <= 0)
            return;
        uint c = varPhysConstraint;
        for (; count != 0; --count, c += L.PhysConstraint.Size)
        {
            varPhysConstraint = c;
            Load_PhysConstraint();
        }
    }

    // ===== 00517300: Load_PhysConstraints =====
    void Load_PhysConstraints()
    {
        if (!Load_Stream(true, varPhysConstraints, L.PhysConstraints.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varPhysConstraints + L.PhysConstraints.name;
        Load_XString();
        uint c = varPhysConstraints + L.PhysConstraints.data;
        for (int i = 0x10; i != 0; --i, c += L.PhysConstraint.Size)
        {
            varPhysConstraint = c;
            Load_PhysConstraint();
        }
        DB_PopStreamPos();
    }

    // ===== 005173f0: Load_PhysConstraintsPtr =====
    void Load_PhysConstraintsPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varPhysConstraintsPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varPhysConstraintsPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varPhysConstraints = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varPhysConstraints;
            W32(varPhysConstraintsPtr, varPhysConstraints);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_PhysConstraints();
            W32(varPhysConstraintsPtr, DB_AddXAsset(XAssetType.PhysConstraints, U32(varPhysConstraintsPtr)));
            if (inserted != 0)
                W32(inserted, U32(varPhysConstraintsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005179f0: Load_PhysGeomInfoArray =====
    void Load_PhysGeomInfoArray(int count)
    {
        if (!Load_Stream(true, varPhysGeomInfo, count * L.PhysGeomInfo.Size) || count <= 0)
            return;
        uint info = varPhysGeomInfo;
        for (; count != 0; --count, info += L.PhysGeomInfo.Size)
        {
            uint brush = U32(info + L.PhysGeomInfo.brush);
            varPhysGeomInfo = info;
            if (brush == 0)
                continue;
            if (brush == 0xffffffff)
            {
                varBrushWrapper = (g_streamPos + 0xf) & 0xfffffff0;
                g_streamPos = varBrushWrapper;
                W32(info + L.PhysGeomInfo.brush, varBrushWrapper);
                Load_BrushWrapper();
            }
            else
                W32(info + L.PhysGeomInfo.brush, DB_ConvertOffsetToPointer(brush));
        }
    }

    // ===== 00517a70: Load_PhysGeomList =====
    void Load_PhysGeomList()
    {
        uint list = varPhysGeomList;
        uint start = g_streamPos;
        if (Load_Stream(true, varPhysGeomList, L.PhysGeomList.Size) && U32(list + L.PhysGeomList.geoms) != 0)
        {
            // retail aligns from the pre-read position: (start + 0xc + 0xf) & ~0xf.
            varPhysGeomInfo = (start + 0x1b) & 0xfffffff0;
            W32(list + L.PhysGeomList.geoms, varPhysGeomInfo);
            g_streamPos = varPhysGeomInfo;
            Load_PhysGeomInfoArray(I32(list + L.PhysGeomList.count));
        }
    }

    // ===== 00517090: Load_PhysPreset =====
    void Load_PhysPreset()
    {
        if (!Load_Stream(true, varPhysPreset, L.PhysPreset.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varPhysPreset + L.PhysPreset.name;
        Load_XString();
        varXString = varPhysPreset + L.PhysPreset.sndAliasPrefix;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 00517170: Load_PhysPresetPtr =====
    void Load_PhysPresetPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varPhysPresetPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varPhysPresetPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varPhysPreset = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varPhysPreset;
            W32(varPhysPresetPtr, varPhysPreset);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_PhysPreset();
            W32(varPhysPresetPtr, DB_AddXAsset(XAssetType.PhysPreset, U32(varPhysPresetPtr)));
            if (inserted != 0)
                W32(inserted, U32(varPhysPresetPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c260: Load_profileMultiDef_ptr =====
    void Load_profileMultiDef_ptr()
    {
        if (U32(varprofileMultiDef_ptr) != 0)
        {
            varprofileMultiDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varprofileMultiDef_t;
            W32(varprofileMultiDef_ptr, varprofileMultiDef_t);
            Load_profileMultiDef_t();
        }
    }

    // ===== 0051c180: Load_profileMultiDef_t =====
    void Load_profileMultiDef_t()
    {
        if (!Load_Stream(true, varprofileMultiDef_t, L.profileMultiDef_s.Size))
            return;
        varXString = varprofileMultiDef_t + L.profileMultiDef_s.profileVarList;
        Load_XStringArray(false, 0x20);
        varXString = varprofileMultiDef_t + L.profileMultiDef_s.profileVarStr;
        Load_XStringArray(false, 0x20);
    }

    // ===== 00523de0: Load_Qdb =====
    void Load_Qdb()
    {
        uint qdb = varQdb;
        if (!Load_Stream(true, varQdb, L.Qdb.Size))
            return;
        DB_PushStreamPos(5);
        varXString = qdb + L.Qdb.name;
        Load_XString();
        if (U32(varQdb + L.Qdb.buffer) != 0)
        {
            uint len = varQdb + L.Qdb.len;
            varbyte32 = (g_streamPos + 0x1f) & 0xffffffe0;
            g_streamPos = varbyte32;
            W32(varQdb + L.Qdb.buffer, varbyte32);
            Load_Stream(true, varbyte32, I32(len) + 1);
        }
        DB_PopStreamPos();
    }

    // ===== 00523ed0: Load_QdbPtr =====
    void Load_QdbPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varQdbPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varQdbPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varQdb = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varQdb;
            W32(varQdbPtr, varQdb);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_Qdb();
            W32(varQdbPtr, DB_AddXAsset(XAssetType.Qdb, U32(varQdbPtr)));
            if (inserted != 0)
                W32(inserted, U32(varQdbPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005237c0: Load_RawFile =====
    void Load_RawFile()
    {
        uint raw = varRawFile;
        if (!Load_Stream(true, varRawFile, L.RawFile.Size))
            return;
        DB_PushStreamPos(5);
        varXString = raw + L.RawFile.name;
        Load_XString();
        if (U32(varRawFile + L.RawFile.buffer) != 0)
        {
            uint len = varRawFile + L.RawFile.len;
            varConstChar16 = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varConstChar16;
            W32(varRawFile + L.RawFile.buffer, varConstChar16);
            Load_Stream(true, varConstChar16, I32(len) + 1);
        }
        DB_PopStreamPos();
    }

    // ===== 005238b0: Load_RawFilePtr =====
    void Load_RawFilePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varRawFilePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varRawFilePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varRawFile = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varRawFile;
            W32(varRawFilePtr, varRawFile);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_RawFile();
            W32(varRawFilePtr, DB_AddXAsset(XAssetType.RawFile, U32(varRawFilePtr)));
            if (inserted != 0)
                W32(inserted, U32(varRawFilePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051cfe0: Load_rectData_t =====
    void Load_rectData_t()
    {
        if (!Load_Stream(true, varrectData_t, L.rectData_s.Size))
            return;
        varExpressionStatement = varrectData_t + L.rectData_s.rectXExp;
        Load_ExpressionStatement();
        varExpressionStatement = varrectData_t + L.rectData_s.rectYExp;
        Load_ExpressionStatement();
        varExpressionStatement = varrectData_t + L.rectData_s.rectWExp;
        Load_ExpressionStatement();
        varExpressionStatement = varrectData_t + L.rectData_s.rectHExp;
        Load_ExpressionStatement();
    }

    // ===== 0051b8d0: Load_ScriptCondition =====
    void Load_ScriptCondition(bool atStreamStart)
    {
        uint condition = varScriptCondition;
        if (!Load_Stream(atStreamStart, varScriptCondition + L.ScriptCondition.fireOnTrue, L.ScriptCondition.Size))
            return;
        if (U32(condition + L.ScriptCondition.next) != 0)
        {
            varScriptConditionNext = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varScriptConditionNext;
            W32(condition + L.ScriptCondition.next, varScriptConditionNext);
            Load_ScriptConditionNext();
        }
    }

    // ===== 0051b9a0: Load_ScriptConditionNext =====
    void Load_ScriptConditionNext()
    {
        uint condition = varScriptConditionNext;
        if (Load_Stream(true, varScriptConditionNext + L.ScriptCondition.fireOnTrue, L.ScriptCondition.Size))
        {
            varScriptCondition = condition;
            Load_ScriptCondition(false);
        }
    }

    // ===== 00523c10: Load_ScriptParseTree =====
    void Load_ScriptParseTree()
    {
        uint tree = varScriptParseTree;
        if (!Load_Stream(true, varScriptParseTree, L.ScriptParseTree.Size))
            return;
        DB_PushStreamPos(5);
        varXString = tree + L.ScriptParseTree.name;
        Load_XString();
        if (U32(varScriptParseTree + L.ScriptParseTree.buffer) != 0)
        {
            uint len = varScriptParseTree + L.ScriptParseTree.len;
            varbyte32 = (g_streamPos + 0x1f) & 0xffffffe0;
            g_streamPos = varbyte32;
            W32(varScriptParseTree + L.ScriptParseTree.buffer, varbyte32);
            Load_Stream(true, varbyte32, I32(len) + 1);
        }
        DB_PopStreamPos();
    }

    // ===== 00523d00: Load_ScriptParseTreePtr =====
    void Load_ScriptParseTreePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varScriptParseTreePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varScriptParseTreePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varScriptParseTree = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varScriptParseTree;
            W32(varScriptParseTreePtr, varScriptParseTree);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_ScriptParseTree();
            W32(varScriptParseTreePtr, DB_AddXAsset(XAssetType.ScriptParseTree, U32(varScriptParseTreePtr)));
            if (inserted != 0)
                W32(inserted, U32(varScriptParseTreePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00513df0: Load_ScriptStringArray ===== (transcribed in DbLoad.Client.cs)

    // ===== 00513c00: Load_shared_vec3_t =====
    void Load_shared_vec3_t()
    {
        Load_Stream(true, varshared_vec3_t, L.vec3_t.Size);
    }

    // ===== 0051edc0: Load_SkinnedVertsDef =====
    void Load_SkinnedVertsDef()
    {
        if (!Load_Stream(true, varSkinnedVertsDef, L.SkinnedVertsDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varSkinnedVertsDef + L.SkinnedVertsDef.name;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 0051ee80: Load_SkinnedVertsDefPtr =====
    void Load_SkinnedVertsDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varSkinnedVertsDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varSkinnedVertsDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varSkinnedVertsDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSkinnedVertsDef;
            W32(varSkinnedVertsDefPtr, varSkinnedVertsDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_SkinnedVertsDef();
            W32(varSkinnedVertsDefPtr, DB_AddXAsset(XAssetType.SkinnedVerts, U32(varSkinnedVertsDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varSkinnedVertsDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00523fb0: Load_Slug =====
    void Load_Slug()
    {
        uint slug = varSlug;
        if (!Load_Stream(true, varSlug, L.Slug.Size))
            return;
        DB_PushStreamPos(5);
        varXString = slug + L.Slug.name;
        Load_XString();
        if (U32(varSlug + L.Slug.buffer) != 0)
        {
            uint len = varSlug + L.Slug.len;
            varbyte32 = (g_streamPos + 0x1f) & 0xffffffe0;
            g_streamPos = varbyte32;
            W32(varSlug + L.Slug.buffer, varbyte32);
            Load_Stream(true, varbyte32, I32(len) + 1);
        }
        DB_PopStreamPos();
    }

    // ===== 005240a0: Load_SlugPtr =====
    void Load_SlugPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varSlugPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varSlugPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varSlug = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSlug;
            W32(varSlugPtr, varSlug);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_Slug();
            W32(varSlugPtr, DB_AddXAsset(XAssetType.Slug, U32(varSlugPtr)));
            if (inserted != 0)
                W32(inserted, U32(varSlugPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00515060: Load_SndAliasArray =====
    void Load_SndAliasArray(int count)
    {
        if (!Load_Stream(true, varSndAlias, count * L.SndAlias.Size) || count <= 0)
            return;
        uint alias = varSndAlias;
        for (; count != 0; --count, alias += L.SndAlias.Size)
        {
            varSndAlias = alias;
            varXString = alias + L.SndAlias.name;
            Load_XString();
            varXString = varSndAlias + L.SndAlias.subtitle;
            Load_XString();
            varXString = varSndAlias + L.SndAlias.secondaryname;
            Load_XString();
            varXString = varSndAlias + L.SndAlias.assetFileName;
            Load_XString();
        }
    }

    // ===== 005150f0: Load_SndAliasListArray =====
    void Load_SndAliasListArray(int count)
    {
        if (!Load_Stream(true, varSndAliasList, count * L.SndAliasList.Size) || count <= 0)
            return;
        uint list = varSndAliasList;
        for (; count != 0; --count, list += L.SndAliasList.Size)
        {
            varSndAliasList = list;
            varXString = list + L.SndAliasList.name;
            Load_XString();
            uint current = varSndAliasList;
            uint head = U32(varSndAliasList + L.SndAliasList.head);
            if (head == 0)
                continue;
            if (head == 0xffffffff)
            {
                varSndAlias = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varSndAlias;
                W32(varSndAliasList + L.SndAliasList.head, varSndAlias);
                Load_SndAliasArray(I32(current + L.SndAliasList.count));
            }
            else
                W32(varSndAliasList + L.SndAliasList.head, DB_ConvertOffsetToPointer(head));
        }
    }

    // ===== 00515240: Load_SndBank =====
    void Load_SndBank()
    {
        if (!Load_Stream(true, varSndBank, L.SndBank.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varSndBank + L.SndBank.name;
        Load_XString();
        uint bank = varSndBank;
        if (U32(varSndBank + L.SndBank.alias) != 0)
        {
            varSndAliasList = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndAliasList;
            W32(varSndBank + L.SndBank.alias, varSndAliasList);
            Load_SndAliasListArray(I32(bank + L.SndBank.aliasCount));
        }
        if (U32(varSndBank + L.SndBank.aliasIndex) != 0)
        {
            uint aliasCount = varSndBank + L.SndBank.aliasCount;
            varSndIndexEntry = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndIndexEntry;
            W32(varSndBank + L.SndBank.aliasIndex, varSndIndexEntry);
            Load_Stream(true, varSndIndexEntry, (int)(U32(aliasCount) * 4));
        }
        if (U32(varSndBank + L.SndBank.radverbs) != 0)
        {
            uint radverbCount = varSndBank + L.SndBank.radverbCount;
            varSndRadverb = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndRadverb;
            W32(varSndBank + L.SndBank.radverbs, varSndRadverb);
            Load_Stream(true, varSndRadverb, (int)(U32(radverbCount) * 100));
        }
        bank = varSndBank;
        if (U32(varSndBank + L.SndBank.ducks) != 0)
        {
            varSndDuck = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndDuck;
            W32(varSndBank + L.SndBank.ducks, varSndDuck);
            Load_SndDuckArray(I32(bank + L.SndBank.duckCount));
        }
        varSndRuntimeAssetBank = varSndBank + L.SndBank.streamAssetBank;
        varXString = varSndRuntimeAssetBank + L.SndRuntimeAssetBank.zone;
        Load_XString();
        varXString = varSndRuntimeAssetBank + L.SndRuntimeAssetBank.language;
        Load_XString();
        varSndRuntimeAssetBank = varSndBank + L.SndBank.loadAssetBank;
        varXString = varSndRuntimeAssetBank + L.SndRuntimeAssetBank.zone;
        Load_XString();
        varXString = varSndRuntimeAssetBank + L.SndRuntimeAssetBank.language;
        Load_XString();
        varSndLoadedAssets = varSndBank + L.SndBank.loadedAssets;
        Load_SndLoadedAssets();
        if (U32(varSndBank + L.SndBank.scriptIdLookups) != 0)
        {
            uint lookupCount = varSndBank + L.SndBank.scriptIdLookupCount;
            varSndDialogScriptIdLookup = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndDialogScriptIdLookup;
            W32(varSndBank + L.SndBank.scriptIdLookups, varSndDialogScriptIdLookup);
            Load_Stream(true, varSndDialogScriptIdLookup, (int)(U32(lookupCount) * 8));
        }
        DB_PopStreamPos();
    }

    // ===== 00515480: Load_SndBankPtr =====
    void Load_SndBankPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varSndBankPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varSndBankPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varSndBank = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndBank;
            W32(varSndBankPtr, varSndBank);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_SndBank();
            W32(varSndBankPtr, DB_AddXAsset(XAssetType.Sound, U32(varSndBankPtr)));
            db_.ClientAssetLoaded(XAssetType.Sound,U32(varSndBankPtr));
            if (inserted != 0)
                W32(inserted, U32(varSndBankPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00514cf0: Load_SndDriverGlobals =====
    void Load_SndDriverGlobals()
    {
        if (!Load_Stream(true, varSndDriverGlobals, L.SndDriverGlobals.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varSndDriverGlobals + L.SndDriverGlobals.name;
        Load_XString();
        uint globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.groups) != 0)
        {
            varSndVolumeGroup = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.groups, varSndVolumeGroup);
            g_streamPos = varSndVolumeGroup;
            Load_Stream(true, varSndVolumeGroup, I32(globals + L.SndDriverGlobals.groupCount) * 0x50);
        }
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.curves) != 0)
        {
            uint curveCount = varSndDriverGlobals + L.SndDriverGlobals.curveCount;
            varSndCurve = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndCurve;
            W32(varSndDriverGlobals + L.SndDriverGlobals.curves, varSndCurve);
            Load_Stream(true, varSndCurve, (int)(U32(curveCount) * 100));
        }
        globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.pans) != 0)
        {
            varSndPan = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.pans, varSndPan);
            g_streamPos = varSndPan;
            Load_Stream(true, varSndPan, I32(globals + L.SndDriverGlobals.panCount) * 0x3c);
        }
        globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.duckGroups) != 0)
        {
            varSndDuckGroup = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.duckGroups, varSndDuckGroup);
            g_streamPos = varSndDuckGroup;
            Load_Stream(true, varSndDuckGroup, I32(globals + L.SndDriverGlobals.duckGroupCount) * 0x24);
        }
        globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.contexts) != 0)
        {
            varSndContext = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.contexts, varSndContext);
            g_streamPos = varSndContext;
            Load_Stream(true, varSndContext, I32(globals + L.SndDriverGlobals.contextCount) * 0x24);
        }
        globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.masters) != 0)
        {
            varSndMaster = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.masters, varSndMaster);
            g_streamPos = varSndMaster;
            Load_Stream(true, varSndMaster, I32(globals + L.SndDriverGlobals.masterCount) * 0xf0);
        }
        globals = varSndDriverGlobals;
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.voiceDucks) != 0)
        {
            varSndSidechainDuck = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndDriverGlobals + L.SndDriverGlobals.voiceDucks, varSndSidechainDuck);
            g_streamPos = varSndSidechainDuck;
            Load_Stream(true, varSndSidechainDuck, I32(globals + L.SndDriverGlobals.voiceDuckCount) * 0x3c);
        }
        if (U32(varSndDriverGlobals + L.SndDriverGlobals.futzes) != 0)
        {
            uint futzCount = varSndDriverGlobals + L.SndDriverGlobals.futzCount;
            varSndFutz = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndFutz;
            W32(varSndDriverGlobals + L.SndDriverGlobals.futzes, varSndFutz);
            Load_Stream(true, varSndFutz, (int)(U32(futzCount) * 100));
        }
        DB_PopStreamPos();
    }

    // ===== 00514f80: Load_SndDriverGlobalsPtr =====
    void Load_SndDriverGlobalsPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varSndDriverGlobalsPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varSndDriverGlobalsPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varSndDriverGlobals = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndDriverGlobals;
            W32(varSndDriverGlobalsPtr, varSndDriverGlobals);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_SndDriverGlobals();
            W32(varSndDriverGlobalsPtr, DB_AddXAsset(XAssetType.SndDriverGlobals, U32(varSndDriverGlobalsPtr)));
            db_.ClientAssetLoaded(XAssetType.SndDriverGlobals,U32(varSndDriverGlobalsPtr));
            if (inserted != 0)
                W32(inserted, U32(varSndDriverGlobalsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00514c30: Load_SndDuck =====
    void Load_SndDuck()
    {
        if (U32(varSndDuck + L.SndDuck.attenuation) != 0)
        {
            varSndFloatAlign16 = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varSndFloatAlign16;
            W32(varSndDuck + L.SndDuck.attenuation, varSndFloatAlign16);
            Load_Stream(true, varSndFloatAlign16, 0x80);
        }
        if (U32(varSndDuck + L.SndDuck.filter) != 0)
        {
            varSndFloatAlign16 = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varSndFloatAlign16;
            W32(varSndDuck + L.SndDuck.filter, varSndFloatAlign16);
            Load_Stream(true, varSndFloatAlign16, 0x80);
        }
    }

    // ===== 00514ca0: Load_SndDuckArray =====
    void Load_SndDuckArray(int count)
    {
        if (!Load_Stream(true, varSndDuck, count * L.SndDuck.Size) || count <= 0)
            return;
        uint duck = varSndDuck;
        for (; count != 0; --count, duck += L.SndDuck.Size)
        {
            varSndDuck = duck;
            Load_SndDuck();
        }
    }

    // ===== 00515190: Load_SndLoadedAssets =====
    void Load_SndLoadedAssets()
    {
        varXString = varSndLoadedAssets + L.SndLoadedAssets.zone;
        Load_XString();
        varXString = varSndLoadedAssets + L.SndLoadedAssets.language;
        Load_XString();
        uint assets = varSndLoadedAssets;
        if (U32(varSndLoadedAssets + L.SndLoadedAssets.entries) != 0)
        {
            varSndAssetBankEntry = (g_streamPos + 3) & 0xfffffffc;
            W32(varSndLoadedAssets + L.SndLoadedAssets.entries, varSndAssetBankEntry);
            g_streamPos = varSndAssetBankEntry;
            Load_Stream(true, varSndAssetBankEntry, I32(assets + L.SndLoadedAssets.entryCount) * 0x14);
        }
        assets = varSndLoadedAssets;
        DB_PushStreamPos(5);
        if (U32(assets + L.SndLoadedAssets.data) != 0)
        {
            varSndChar2048 = (g_streamPos + 0x7ff) & 0xfffff800;
            W32(assets + L.SndLoadedAssets.data, varSndChar2048);
            g_streamPos = varSndChar2048;
            Load_Stream(true, varSndChar2048, I32(assets + L.SndLoadedAssets.dataSize));
        }
        DB_PopStreamPos();
    }

    // ===== 00515530: Load_SndPatch =====
    void Load_SndPatch()
    {
        uint patch = varSndPatch;
        if (!Load_Stream(true, varSndPatch, L.SndPatch.Size))
            return;
        DB_PushStreamPos(5);
        varXString = patch + L.SndPatch.name;
        Load_XString();
        if (U32(varSndPatch + L.SndPatch.elements) != 0)
        {
            uint elementCount = varSndPatch + L.SndPatch.elementCount;
            varuint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varuint;
            W32(varSndPatch + L.SndPatch.elements, varuint);
            Load_Stream(true, varuint, (int)(U32(elementCount) * 4));
        }
        DB_PopStreamPos();
    }

    // ===== 00515620: Load_SndPatchPtr =====
    void Load_SndPatchPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varSndPatchPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varSndPatchPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varSndPatch = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varSndPatch;
            W32(varSndPatchPtr, varSndPatch);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_SndPatch();
            W32(varSndPatchPtr, DB_AddXAsset(XAssetType.SoundPatch, U32(varSndPatchPtr)));
            db_.ClientAssetLoaded(XAssetType.SoundPatch,U32(varSndPatchPtr));
            if (inserted != 0)
                W32(inserted, U32(varSndPatchPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00524fa0: Load_SSkinAnim =====
    void Load_SSkinAnim()
    {
        uint anim = varSSkinAnim;
        uint start = g_streamPos;
        if (Load_Stream(true, varSSkinAnim, L.SSkinAnim.Size) && U32(anim + L.SSkinAnim.data) != 0)
        {
            // retail aligns from the pre-read position: (start + 0x10 + 0x7f) & ~0x7f.
            varfloat_align128 = (start + 0x8f) & 0xffffff80;
            g_streamPos = varfloat_align128;
            W32(anim + L.SSkinAnim.data, varfloat_align128);
            Load_Stream(true, varfloat_align128, I32(anim + L.SSkinAnim.frames) * I32(anim + L.SSkinAnim.width) * 0x10);
        }
    }

    // ===== 005251a0: Load_SSkinInstance =====
    void Load_SSkinInstance()
    {
        uint instance = varSSkinInstance;
        uint shaders = U32(varSSkinInstance + L.SSkinInstance.shaders);
        if (shaders != 0)
        {
            if (shaders == 0xffffffff)
            {
                varSSkinShaders = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varSSkinShaders;
                W32(varSSkinInstance + L.SSkinInstance.shaders, varSSkinShaders);
                Load_SSkinShaders();
                instance = varSSkinInstance;
            }
            else
                W32(varSSkinInstance + L.SSkinInstance.shaders, DB_ConvertOffsetToPointer(shaders));
        }
        uint model = U32(instance + L.SSkinInstance.model);
        if (model != 0)
        {
            if (model == 0xffffffff)
            {
                varSSkinModel = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varSSkinModel;
                W32(instance + L.SSkinInstance.model, varSSkinModel);
                Load_SSkinModel();
                instance = varSSkinInstance;
            }
            else
                W32(instance + L.SSkinInstance.model, DB_ConvertOffsetToPointer(model));
        }
        uint anim = U32(instance + L.SSkinInstance.anim);
        if (anim != 0)
        {
            if (anim == 0xffffffff)
            {
                varSSkinAnim = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varSSkinAnim;
                W32(instance + L.SSkinInstance.anim, varSSkinAnim);
                Load_SSkinAnim();
                instance = varSSkinInstance;
            }
            else
                W32(instance + L.SSkinInstance.anim, DB_ConvertOffsetToPointer(anim));
        }
        if (U32(instance + L.SSkinInstance.instVerts) != 0)
        {
            varSSkinVert = (g_streamPos + 3) & 0xfffffffc;
            W32(instance + L.SSkinInstance.instVerts, varSSkinVert);
            g_streamPos = varSSkinVert;
            Load_Stream(true, varSSkinVert, I32(U32(instance + L.SSkinInstance.model) + L.SSkinModel.numVerts) << 4);
        }
    }

    // ===== 005252c0: Load_SSkinInstanceArray =====
    void Load_SSkinInstanceArray(int count)
    {
        if (!Load_Stream(true, varSSkinInstance, count * L.SSkinInstance.Size) || count <= 0)
            return;
        uint instance = varSSkinInstance;
        for (; count != 0; --count, instance += L.SSkinInstance.Size)
        {
            varSSkinInstance = instance;
            Load_SSkinInstance();
        }
    }

    // ===== 00524ea0: Load_SSkinModel =====
    void Load_SSkinModel()
    {
        uint model = varSSkinModel;
        uint start = g_streamPos;
        if (!Load_Stream(true, varSSkinModel, L.SSkinModel.Size))
            return;
        if (U32(model + L.SSkinModel.verts) != 0)
        {
            // retail aligns from the pre-read position: (start + 0x10 + 3) & ~3.
            varSSkinVert = (start + 0x13) & 0xfffffffc;
            g_streamPos = varSSkinVert;
            W32(model + L.SSkinModel.verts, varSSkinVert);
            Load_Stream(true, varSSkinVert, I32(model + L.SSkinModel.numVerts) << 4);
            model = varSSkinModel;
        }
        if (U32(model + L.SSkinModel.tris) != 0)
        {
            varuint16_t = (g_streamPos + 1) & 0xfffffffe;
            W32(model + L.SSkinModel.tris, varuint16_t);
            g_streamPos = varuint16_t;
            Load_Stream(true, varuint16_t, I32(model + L.SSkinModel.numTris) * 6);
        }
    }

    // ===== 00525070: Load_SSkinShaders =====
    void Load_SSkinShaders()
    {
        uint shaders = varSSkinShaders;
        uint start = g_streamPos;
        if (!Load_Stream(true, varSSkinShaders, L.SSkinShaders.Size))
            return;
        if (U32(shaders + L.SSkinShaders.pixelShaderAlign) != 0)
        {
            // retail aligns from the pre-read position: (start + 0x14 + 0x7f) & ~0x7f.
            varchar_align128 = (start + 0x93) & 0xffffff80;
            g_streamPos = varchar_align128;
            W32(shaders + L.SSkinShaders.pixelShaderAlign, varchar_align128);
            Load_Stream(true, varchar_align128, I32(shaders + L.SSkinShaders.pixelShaderSize));
            shaders = varSSkinShaders;
        }
        if (U32(shaders + L.SSkinShaders.pixelShader) != 0)
        {
            varchar_align4 = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varchar_align4;
            W32(shaders + L.SSkinShaders.pixelShader, varchar_align4);
            Load_Stream(true, varchar_align4, I32(shaders + L.SSkinShaders.pixelShaderSize));
            shaders = varSSkinShaders;
        }
        if (U32(shaders + L.SSkinShaders.vertexShader) != 0)
        {
            varchar_align4 = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varchar_align4;
            W32(shaders + L.SSkinShaders.vertexShader, varchar_align4);
            Load_Stream(true, varchar_align4, I32(shaders + L.SSkinShaders.vertexShaderSize));
        }
    }

    // ===== 005241d0: Load_StringTable =====
    void Load_StringTable()
    {
        uint table = varStringTable;
        if (!Load_Stream(true, varStringTable, L.StringTable.Size))
            return;
        DB_PushStreamPos(5);
        varXString = table + L.StringTable.name;
        Load_XString();
        table = varStringTable;
        if (U32(varStringTable + L.StringTable.values) != 0)
        {
            varStringTableCell = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varStringTableCell;
            W32(varStringTable + L.StringTable.values, varStringTableCell);
            Load_StringTableCellArray(I32(table + L.StringTable.rowCount) * I32(table + L.StringTable.columnCount));
        }
        if (U32(varStringTable + L.StringTable.cellIndex) != 0)
        {
            uint rowCount = varStringTable + L.StringTable.rowCount;
            uint columnCount = varStringTable + L.StringTable.columnCount;
            varshort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varshort;
            W32(varStringTable + L.StringTable.cellIndex, varshort);
            Load_Stream(true, varshort, I32(rowCount) * I32(columnCount) * 2);
        }
        DB_PopStreamPos();
    }

    // ===== 00524180: Load_StringTableCellArray =====
    void Load_StringTableCellArray(int count)
    {
        if (!Load_Stream(true, varStringTableCell, count * L.StringTableCell.Size) || count <= 0)
            return;
        uint cell = varStringTableCell;
        for (; count != 0; --count, cell += L.StringTableCell.Size)
        {
            varStringTableCell = cell;
            varXString = cell + L.StringTableCell.@string;
            Load_XString();
        }
    }

    // ===== 005242f0: Load_StringTablePtr =====
    void Load_StringTablePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varStringTablePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varStringTablePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varStringTable = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varStringTable;
            W32(varStringTablePtr, varStringTable);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_StringTable();
            Load_StringTableAsset();
            if (inserted != 0)
                W32(inserted, U32(varStringTablePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00528750: Load_StringTableAsset (db_registry.obj) =====
    void Load_StringTableAsset()
    {
        uint slot = varStringTablePtr;
        uint table = DB_AddXAsset(XAssetType.StringTable, U32(varStringTablePtr));
        W32(slot, table);
        s_sortTable = table;
        qsort(U32(table + L.StringTable.cellIndex),
            unchecked((uint)(I32(table + L.StringTable.rowCount) * I32(table + L.StringTable.columnCount))), 2, CellCompare);
        s_sortTable = 0;
    }

    // db_registry.obj s_sortTable (02670c0c): the table CellCompare sorts against.
    uint s_sortTable;

    // ===== 006fb6d0: CellCompare =====
    int CellCompare(uint a, uint b)
    {
        uint values = U32(s_sortTable + L.StringTable.values);
        short ia = I16(a), ib = I16(b);
        int ha = I32(unchecked(values + (uint)(ia * L.StringTableCell.Size)) + L.StringTableCell.hash);
        int hb = I32(unchecked(values + (uint)(ib * L.StringTableCell.Size)) + L.StringTableCell.hash);
        if (ha == hb)
        {
            int columnCount = I32(s_sortTable + L.StringTable.columnCount);
            return ia % columnCount - ib % columnCount;
        }
        return (hb <= ha ? 1 : 0) * 2 - 1;
    }

    // ===== LIBCMT 0096c450: qsort (addresses are zone memory; the retail CRT quicksort, cutoff 8) =====
    void qsort(uint @base, uint num, uint width, Func<uint, uint, int> comp)
    {
        if (@base == 0 && num != 0)
            throw new ZoneMemoryException("qsort: null base with a non-zero count (retail _invalid_parameter)");
        if (width == 0)
            throw new ZoneMemoryException("qsort: zero width (retail _invalid_parameter)");
        if (num < 2)
            return;
        uint[] lostk = new uint[30], histk = new uint[30];
        int stkptr = 0;
        uint lo = @base;
        uint hi = @base + width * (num - 1);
        for (;;)
        {
            uint size = (hi - lo) / width + 1;
            if (size <= 8)
            {
                shortsort(lo, hi, width, comp);
            }
            else
            {
                uint mid = lo + (size / 2) * width;
                if (comp(lo, mid) > 0)
                    QsortSwap(lo, mid, width);
                if (comp(lo, hi) > 0)
                    QsortSwap(lo, hi, width);
                if (comp(mid, hi) > 0)
                    QsortSwap(mid, hi, width);
                uint loguy = lo, higuy = hi;
                for (;;)
                {
                    if (mid > loguy)
                    {
                        do
                            loguy += width;
                        while (loguy < mid && comp(loguy, mid) <= 0);
                    }
                    if (mid <= loguy)
                    {
                        do
                            loguy += width;
                        while (loguy <= hi && comp(loguy, mid) <= 0);
                    }
                    do
                        higuy -= width;
                    while (higuy > mid && comp(higuy, mid) > 0);
                    if (higuy < loguy)
                        break;
                    QsortSwap(loguy, higuy, width);
                    if (mid == higuy)
                        mid = loguy;
                }
                higuy += width;
                if (mid < higuy)
                {
                    do
                        higuy -= width;
                    while (higuy > mid && comp(higuy, mid) == 0);
                }
                if (mid >= higuy)
                {
                    do
                        higuy -= width;
                    while (higuy > lo && comp(higuy, mid) == 0);
                }
                if ((int)(higuy - lo) >= (int)(hi - loguy))
                {
                    if (lo < higuy)
                    {
                        lostk[stkptr] = lo;
                        histk[stkptr] = higuy;
                        ++stkptr;
                    }
                    if (loguy < hi)
                    {
                        lo = loguy;
                        continue;
                    }
                }
                else
                {
                    if (loguy < hi)
                    {
                        lostk[stkptr] = loguy;
                        histk[stkptr] = hi;
                        ++stkptr;
                    }
                    if (lo < higuy)
                    {
                        hi = higuy;
                        continue;
                    }
                }
            }
            --stkptr;
            if (stkptr < 0)
                return;
            lo = lostk[stkptr];
            hi = histk[stkptr];
        }
    }

    // ===== LIBCMT 0096c3c0: shortsort =====
    void shortsort(uint lo, uint hi, uint width, Func<uint, uint, int> comp)
    {
        while (hi > lo)
        {
            uint max = lo;
            for (uint p = lo + width; p <= hi; p += width)
                if (comp(p, max) > 0)
                    max = p;
            QsortSwap(max, hi, width);
            hi -= width;
        }
    }

    // LIBCMT qsort.obj swap: byte-wise exchange, skipped when both elements are the same.
    void QsortSwap(uint a, uint b, uint width)
    {
        if (a == b)
            return;
        for (uint i = 0; i < width; ++i)
        {
            byte t = U8(a + i);
            W8(a + i, U8(b + i));
            W8(b + i, t);
        }
    }

    // ===== 00513e40: Load_TempStringArray ===== (transcribed in DbLoad.Client.cs)

    // ===== 0051ced0: Load_textDef_t =====
    void Load_textDef_t()
    {
        if (!Load_Stream(true, vartextDef_t, L.textDef_s.Size))
            return;
        varXString = vartextDef_t + L.textDef_s.text;
        Load_XString();
        if (U32(vartextDef_t + L.textDef_s.textExpData) != 0)
        {
            vartextExp_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = vartextExp_t;
            W32(vartextDef_t + L.textDef_s.textExpData, vartextExp_t);
            Load_textExp_t();
        }
        vartextDefData_t = vartextDef_t + L.textDef_s.textTypeData;
        Load_textDefData_t();
    }

    // ===== 0051cd80: Load_textDefData_t =====
    void Load_textDefData_t()
    {
        int type = I32(varitemDef_t + L.itemDef_s.type);
        if (type == 3 || type == 4 || type == 0x15 || type == 0x14 || type == 10 || type == 0x16 || type == 5
            || type == 0xd || type == 7 || type == 0xe || type == 0x1e || type == 9 || type == 0xc || type == 0x10
            || type == 8 || type == 0xb)
        {
            varfocusItemDef_ptr = vartextDefData_t + L.textDefData_t.focusItemDef;
            if (U32(vartextDefData_t + L.textDefData_t.focusItemDef) != 0)
            {
                varfocusItemDef_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varfocusItemDef_t;
                W32(vartextDefData_t + L.textDefData_t.focusItemDef, varfocusItemDef_t);
                Load_focusItemDef_t();
            }
        }
        else if (type == 0xf)
        {
            vargameMsgDef_ptr = vartextDefData_t + L.textDefData_t.gameMsgDef;
            Load_gameMsgDef_ptr();
        }
    }

    // ===== 0051ce30: Load_textExp_t =====
    void Load_textExp_t()
    {
        uint expression = vartextExp_t + L.textExp_s.textExp;
        if (Load_Stream(true, vartextExp_t, L.textExp_s.Size))
        {
            varExpressionStatement = expression;
            Load_ExpressionStatement();
        }
    }

    // ===== 0051ebd0: Load_TracerDef =====
    void Load_TracerDef()
    {
        if (!Load_Stream(true, varTracerDef, L.TracerDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varTracerDef + L.TracerDef.name;
        Load_XString();
        varMaterialHandle = varTracerDef + L.TracerDef.material;
        Load_MaterialHandle(false);
        DB_PopStreamPos();
    }

    // ===== 0051ecc0: Load_TracerDefPtr =====
    void Load_TracerDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varTracerDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varTracerDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varTracerDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varTracerDef;
            W32(varTracerDefPtr, varTracerDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_TracerDef();
            W32(varTracerDefPtr, DB_AddXAsset(XAssetType.Tracer, U32(varTracerDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varTracerDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051d1d0: Load_UIAnimInfo =====
    void Load_UIAnimInfo()
    {
        uint info = varUIAnimInfo;
        uint start = g_streamPos;
        if (Load_Stream(true, varUIAnimInfo, L.UIAnimInfo.Size) && U32(info + L.UIAnimInfo.animStates) != 0)
        {
            // retail aligns from the pre-read position: (start + 0xec + 3) & ~3.
            varanimParamsDef_ptr = (start + 0xef) & 0xfffffffc;
            g_streamPos = varanimParamsDef_ptr;
            W32(info + L.UIAnimInfo.animStates, varanimParamsDef_ptr);
            Load_animParamsDef_ptrArray(I32(info + L.UIAnimInfo.animStateCount));
        }
    }

    // ===== 00513b60: Load_vec3_t =====
    void Load_vec3_t()
    {
        Load_Stream(true, varvec3_t, L.vec3_t.Size);
    }

    // ===== 00522870: Load_VehicleDef =====
    void Load_VehicleDef()
    {
        if (!Load_Stream(true, varVehicleDef, L.VehicleDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varVehicleDef + L.VehicleDef.name;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.turretWeapon;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.gunnerWeapon;
        Load_XStringArray(false, 4);
        varXString = varVehicleDef + L.VehicleDef.sndNames;
        Load_XStringArray(false, 2);
        varXString = varVehicleDef + L.VehicleDef.sndMaterialNames;
        Load_XStringArray(false, 3);
        varXString = varVehicleDef + L.VehicleDef.futzName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.animSet;
        Load_XString();

        uint def = varVehicleDef;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        // extraWheelTags: retail converts these without publishing varScriptString.
        uint tag = def + L.VehicleDef.extraWheelTags;
        for (int i = 4; i != 0; --i, tag += 2)
            W16(tag, (ushort)U32(strings + U16(tag) * 4u));
        varScriptString = def + L.VehicleDef.driverHideTag;
        W16(varScriptString, (ushort)U32(strings + U16(def + L.VehicleDef.driverHideTag) * 4u));
        uint model = def + L.VehicleDef.attachmentModels;
        for (int i = 4; i != 0; --i, model += 4)
        {
            varXModelPtr = model;
            Load_XModelPtr();
        }
        def = varVehicleDef;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        tag = varVehicleDef + L.VehicleDef.attachmentTags;
        for (int i = 4; i != 0; --i, tag += 2)
        {
            varScriptString = tag;
            W16(tag, (ushort)U32(strings + U16(tag) * 4u));
        }
        model = def + L.VehicleDef.deathAttachmentModels;
        for (int i = 4; i != 0; --i, model += 4)
        {
            varXModelPtr = model;
            Load_XModelPtr();
        }
        def = varVehicleDef;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        tag = varVehicleDef + L.VehicleDef.deathAttachmentTags;
        for (int i = 4; i != 0; --i, tag += 2)
        {
            varScriptString = tag;
            W16(tag, (ushort)U32(strings + U16(tag) * 4u));
        }
        varXModelPtr = def + L.VehicleDef.model;
        Load_XModelPtr();
        varXModelPtr = varVehicleDef + L.VehicleDef.viewModel;
        Load_XModelPtr();
        varXModelPtr = varVehicleDef + L.VehicleDef.deathModel;
        Load_XModelPtr();
        varXModelPtr = varVehicleDef + L.VehicleDef.enemyModel;
        Load_XModelPtr();
        varFxEffectDefHandle = varVehicleDef + L.VehicleDef.exhaustFx;
        Load_FxEffectDefHandle();
        uint fx = varVehicleDef + L.VehicleDef.treadFx;
        for (int i = 0x20; i != 0; --i, fx += 4)
        {
            varFxEffectDefHandle = fx;
            Load_FxEffectDefHandle();
        }
        varFxEffectDefHandle = varVehicleDef + L.VehicleDef.deathFx;
        Load_FxEffectDefHandle();
        varScriptString = varVehicleDef + L.VehicleDef.deathFxTag;
        varXString = varVehicleDef + L.VehicleDef.deathFxSound;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varScriptString, (ushort)U32(strings + U16(varVehicleDef + L.VehicleDef.deathFxTag) * 4u));
        Load_XString();
        fx = varVehicleDef + L.VehicleDef.lightFx;
        for (int i = 4; i != 0; --i, fx += 4)
        {
            varFxEffectDefHandle = fx;
            Load_FxEffectDefHandle();
        }
        def = varVehicleDef;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        tag = varVehicleDef + L.VehicleDef.lightFxTag;
        for (int i = 4; i != 0; --i, tag += 2)
        {
            varScriptString = tag;
            W16(tag, (ushort)U32(strings + U16(tag) * 4u));
        }
        varFxEffectDefHandle = def + L.VehicleDef.friendlyLightFx;
        Load_FxEffectDefHandle();
        varScriptString = varVehicleDef + L.VehicleDef.friendlyLightFxTag;
        varFxEffectDefHandle = varVehicleDef + L.VehicleDef.enemyLightFx;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varScriptString, (ushort)U32(strings + U16(varVehicleDef + L.VehicleDef.friendlyLightFxTag) * 4u));
        Load_FxEffectDefHandle();
        varScriptString = varVehicleDef + L.VehicleDef.enemyLightFxTag;
        varXString = varVehicleDef + L.VehicleDef.shootShock;
        strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varScriptString, (ushort)U32(strings + U16(varVehicleDef + L.VehicleDef.enemyLightFxTag) * 4u));
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.shootRumble;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.rumbleType;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.compassIcon;
        Load_XString();
        varMaterialHandle = varVehicleDef + L.VehicleDef.compassIconMaterial;
        Load_MaterialHandle(false);
        varXString = varVehicleDef + L.VehicleDef.gasButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.reverseBrakeButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.handBrakeButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.attackButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.attackSecondaryButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.boostButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.moveUpButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.moveDownButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.switchSeatButtonName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.steerGraphName;
        Load_XString();
        varXString = varVehicleDef + L.VehicleDef.accelGraphName;
        Load_XString();
        varVehicleParameter = varVehicleDef + L.VehicleDef.nitrousVehParams;
        varXString = varVehicleDef + L.VehicleDef.nitrousVehParams + L.VehicleParameter.m_name;
        Load_XString();
        varVehicleDriveBySound = varVehicleDef + L.VehicleDef.driveBySounds;
        Load_VehicleDriveBySoundArray();
        varVehicleEngine = varVehicleDef + L.VehicleDef.engine;
        varVehicleEngineSound = varVehicleDef + L.VehicleDef.engine + L.VehicleEngine.onload;
        Load_VehicleEngineSoundArray();
        varVehicleEngineSound = varVehicleEngine + L.VehicleEngine.offload;
        Load_VehicleEngineSoundArray();
        varXString = varVehicleDef + L.VehicleDef.csvInclude;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 00522e40: Load_VehicleDefPtr =====
    void Load_VehicleDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varVehicleDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varVehicleDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varVehicleDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varVehicleDef;
            W32(varVehicleDefPtr, varVehicleDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_VehicleDef();
            W32(varVehicleDefPtr, DB_AddXAsset(XAssetType.VehicleDef, U32(varVehicleDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varVehicleDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005227d0: Load_VehicleDriveBySoundArray =====
    void Load_VehicleDriveBySoundArray()
    {
        if (!Load_Stream(false, varVehicleDriveBySound, 0x28 * L.VehicleDriveBySound.Size))
            return;
        uint sound = varVehicleDriveBySound;
        for (int i = 0x28; i != 0; --i, sound += L.VehicleDriveBySound.Size)
        {
            varXString = sound + L.VehicleDriveBySound.name;
            varVehicleDriveBySound = sound;
            Load_XString();
        }
    }

    // ===== 00522820: Load_VehicleEngineSoundArray =====
    void Load_VehicleEngineSoundArray()
    {
        if (!Load_Stream(false, varVehicleEngineSound, 5 * L.VehicleEngineSound.Size))
            return;
        uint sound = varVehicleEngineSound;
        for (int i = 5; i != 0; --i, sound += L.VehicleEngineSound.Size)
        {
            varVehicleEngineSound = sound;
            varXString = sound + L.VehicleEngineSound.name;
            Load_XString();
        }
    }

    // ===== 00513ac0: Load_void =====
    void Load_void()
    {
        Load_Stream(true, varvoid, 1);
    }

    // ===== 0051f4c0: Load_WeaponAttachment =====
    void Load_WeaponAttachment()
    {
        if (!Load_Stream(true, varWeaponAttachment, L.WeaponAttachment.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varWeaponAttachment + L.WeaponAttachment.szInternalName;
        Load_XString();
        varXString = varWeaponAttachment + L.WeaponAttachment.szDisplayName;
        Load_XString();
        DB_PopStreamPos();
    }

    // ===== 0051f5a0: Load_WeaponAttachmentPtr =====
    void Load_WeaponAttachmentPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varWeaponAttachmentPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varWeaponAttachmentPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varWeaponAttachment = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varWeaponAttachment;
            W32(varWeaponAttachmentPtr, varWeaponAttachment);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_WeaponAttachment();
            W32(varWeaponAttachmentPtr, DB_AddXAsset(XAssetType.Attachment, U32(varWeaponAttachmentPtr)));
            if (inserted != 0)
                W32(inserted, U32(varWeaponAttachmentPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051f650: Load_WeaponAttachmentPtrArray =====
    void Load_WeaponAttachmentPtrArray()
    {
        if (!Load_Stream(true, varWeaponAttachmentPtr, 0x3f * 4))
            return;
        uint slot = varWeaponAttachmentPtr;
        for (int i = 0x3f; i != 0; --i, slot += 4)
        {
            varWeaponAttachmentPtr = slot;
            Load_WeaponAttachmentPtr();
        }
    }
}
