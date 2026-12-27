namespace T6.Content.Loader;

// db_load.obj source_part06.cpp: Load_* functions (server addresses). Mark_* functions are not transcribed.
internal sealed partial class DbLoad
{
    // ===== 00515730: Load_XSurfaceCollisionTree =====
    void Load_XSurfaceCollisionTree()
    {
        if (!Load_Stream(true, varXSurfaceCollisionTree, L.XSurfaceCollisionTree.Size))
            return;
        uint tree = varXSurfaceCollisionTree;
        if (U32(tree + L.XSurfaceCollisionTree.nodes) != 0)
        {
            // Retail: (streamPosBeforeTree + 0x37) & 0xfffffff0, i.e. (g_streamPos + 0xf) & 0xfffffff0 after the advance.
            varXSurfaceCollisionNode = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varXSurfaceCollisionNode;
            W32(tree + L.XSurfaceCollisionTree.nodes, varXSurfaceCollisionNode);
            Load_Stream(true, varXSurfaceCollisionNode, I32(tree + L.XSurfaceCollisionTree.nodeCount) << 4);
            tree = varXSurfaceCollisionTree;
        }
        if (U32(tree + L.XSurfaceCollisionTree.leafs) != 0)
        {
            varXSurfaceCollisionLeaf = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varXSurfaceCollisionLeaf;
            W32(tree + L.XSurfaceCollisionTree.leafs, varXSurfaceCollisionLeaf);
            Load_Stream(true, varXSurfaceCollisionLeaf, I32(tree + L.XSurfaceCollisionTree.leafCount) * 2);
        }
    }

    // ===== 005158d0: Load_XSurfaceVertexInfo =====
    void Load_XSurfaceVertexInfo()
    {
        uint info = varXSurfaceVertexInfo;
        uint vertCount = info + L.XSurfaceVertexInfo.vertCount;
        uint blend = U32(info + L.XSurfaceVertexInfo.vertsBlend);
        if (blend != 0)
        {
            if (blend == 0xffffffff)
            {
                int c3 = I16(vertCount + 6);
                int c2 = I16(vertCount + 4);
                int c1 = I16(vertCount + 2);
                varXBlendInfo = (g_streamPos + 1) & 0xfffffffe;
                W32(info + L.XSurfaceVertexInfo.vertsBlend, varXBlendInfo);
                g_streamPos = varXBlendInfo;
                Load_Stream(true, varXBlendInfo, (c3 * 7 + c2 * 5 + c1 * 3 + I16(vertCount)) * 2);
                info = varXSurfaceVertexInfo;
                vertCount = info + L.XSurfaceVertexInfo.vertCount;
            }
            else
            {
                W32(info + L.XSurfaceVertexInfo.vertsBlend, DB_ConvertOffsetToPointer(blend));
            }
        }
        uint tension = U32(info + L.XSurfaceVertexInfo.tensionData);
        if (tension != 0)
        {
            if (tension == 0xffffffff)
            {
                int c2 = I16(vertCount + 4);
                int c3 = I16(vertCount + 6);
                int c1 = I16(vertCount + 2);
                varfloat = (g_streamPos + 3) & 0xfffffffc;
                W32(info + L.XSurfaceVertexInfo.tensionData, varfloat);
                g_streamPos = varfloat;
                Load_Stream(true, varfloat, (c3 + c2 + c1 + I16(vertCount)) * 4);
                return;
            }
            W32(info + L.XSurfaceVertexInfo.tensionData, DB_ConvertOffsetToPointer(tension));
        }
    }

    // ===== 0051b2f0: Load_ZBarrierBoard =====
    void Load_ZBarrierBoard()
    {
        varXModelPtr = varZBarrierBoard + L.ZBarrierBoard.pBoardModel;
        Load_XModelPtr();
        varXModelPtr = varZBarrierBoard + L.ZBarrierBoard.pAlternateBoardModel;
        Load_XModelPtr();
        varXModelPtr = varZBarrierBoard + L.ZBarrierBoard.pUpgradedBoardModel;
        Load_XModelPtr();
        varXString = varZBarrierBoard + L.ZBarrierBoard.pTearAnim;
        Load_XString();
        varXString = varZBarrierBoard + L.ZBarrierBoard.pBoardAnim;
        Load_XString();
        varFxEffectDefHandle = varZBarrierBoard + L.ZBarrierBoard.repairEffect1;
        Load_FxEffectDefHandle();
        varFxEffectDefHandle = varZBarrierBoard + L.ZBarrierBoard.repairEffect2;
        Load_FxEffectDefHandle();
        uint board = varZBarrierBoard;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        uint tear = board + L.ZBarrierBoard.zombieBoardTearStateName;
        W16(tear, U16(strings + U16(tear) * 4u));
        varScriptString = board + L.ZBarrierBoard.zombieBoardTearSubStateName;
        W16(varScriptString, U16(strings + U16(varScriptString) * 4u));
    }

    // ===== 0051b3b0: Load_ZBarrierBoardArray =====
    void Load_ZBarrierBoardArray()
    {
        if (!Load_Stream(false, varZBarrierBoard, 0x1e0))
            return;
        uint board = varZBarrierBoard;
        for (int i = 6; i != 0; --i)
        {
            varZBarrierBoard = board;
            Load_ZBarrierBoard();
            board += L.ZBarrierBoard.Size;
        }
    }

    // ===== 0051b400: Load_ZBarrierDef =====
    void Load_ZBarrierDef()
    {
        if (!Load_Stream(true, varZBarrierDef, L.ZBarrierDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varZBarrierDef + L.ZBarrierDef.name;
        Load_XString();
        uint def = varZBarrierDef;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        uint taunt = def + L.ZBarrierDef.zombieTauntAnimState;
        W16(taunt, U16(strings + U16(taunt) * 4u));
        varScriptString = def + L.ZBarrierDef.zombieReachThroughAnimState;
        varZBarrierBoard = def + L.ZBarrierDef.boards;
        W16(varScriptString, U16(strings + U16(varScriptString) * 4u));
        Load_ZBarrierBoardArray();
        DB_PopStreamPos();
    }

    // ===== 0051b500: Load_ZBarrierDefPtr =====
    void Load_ZBarrierDefPtr()
    {
        DB_PushStreamPos(0);
        uint def = U32(varZBarrierDefPtr);
        if (def != 0)
        {
            if (def != 0xffffffff && def != 0xfffffffe)
            {
                W32(varZBarrierDefPtr, U32(DB_ConvertOffsetToPointer(def)));
                DB_PopStreamPos();
                return;
            }
            varZBarrierDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varZBarrierDef;
            W32(varZBarrierDefPtr, varZBarrierDef);
            uint inserted = def == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_ZBarrierDef();
            uint slot = varZBarrierDefPtr;
            W32(slot, DB_AddXAsset(XAssetType.ZBarrier, U32(varZBarrierDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varZBarrierDefPtr));
        }
        DB_PopStreamPos();
    }
}
