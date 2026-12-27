namespace T6.Content.Loader;

// Retail zone loader, db_load.obj source_part01.cpp (CoDMPServer_s_PC.exe addresses): Load_* functions only.
internal sealed partial class DbLoad
{
    // ===== 0051a2d0: Load_AddonMapEnts =====
    void Load_AddonMapEnts()
    {
        if (!Load_Stream(true, varAddonMapEnts, L.AddonMapEnts.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varAddonMapEnts + L.AddonMapEnts.name;
        Load_XString();
        uint ptr = g_streamPos;
        if (U32(varAddonMapEnts + L.AddonMapEnts.entityString) != 0)
        {
            W32(varAddonMapEnts + L.AddonMapEnts.entityString, g_streamPos);
            varchar = ptr;
            Load_Stream(true, ptr, I32(varAddonMapEnts + L.AddonMapEnts.numEntityChars));
        }
        varMapTriggers = varAddonMapEnts + L.AddonMapEnts.trigger;
        Load_MapTriggers();
        uint ents = varAddonMapEnts;
        uint info = U32(varAddonMapEnts + L.AddonMapEnts.info);
        if (info != 0)
        {
            if (info == 0xffffffff)
            {
                varClipInfo = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varClipInfo;
                W32(varAddonMapEnts + L.AddonMapEnts.info, varClipInfo);
                Load_ClipInfo(true);
                ents = varAddonMapEnts;
            }
            else
                W32(varAddonMapEnts + L.AddonMapEnts.info, DB_ConvertOffsetToPointer(info));
        }
        if (U32(ents + L.AddonMapEnts.cmodels) != 0)
        {
            varcmodel2_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcmodel2_t;
            W32(ents + L.AddonMapEnts.cmodels, varcmodel2_t);
            Load_cmodel2_tArray(I32(ents + L.AddonMapEnts.numSubModels));
            ents = varAddonMapEnts;
        }
        if (U32(ents + L.AddonMapEnts.models) != 0)
        {
            varGfxBrushModel = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varGfxBrushModel;
            W32(ents + L.AddonMapEnts.models, varGfxBrushModel);
            Load_Stream(true, varGfxBrushModel, I32(ents + L.AddonMapEnts.numSubModels) << 6);
        }
        DB_PopStreamPos();
    }

    // ===== 0051a490: Load_AddonMapEntsPtr =====
    void Load_AddonMapEntsPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varAddonMapEntsPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varAddonMapEntsPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varAddonMapEnts = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varAddonMapEnts;
            W32(varAddonMapEntsPtr, varAddonMapEnts);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_AddonMapEnts();
            W32(varAddonMapEntsPtr, DB_AddXAsset(XAssetType.AddonMapEnts, U32(varAddonMapEntsPtr)));
            if (inserted != 0)
                W32(inserted, U32(varAddonMapEntsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c700: Load_animParamsDef_ptrArray =====
    void Load_animParamsDef_ptrArray(int count)
    {
        if (!Load_Stream(true, varanimParamsDef_ptr, count * 4))
            return;
        for (uint slot = varanimParamsDef_ptr; count > 0; --count, slot += 4)
        {
            varanimParamsDef_ptr = slot;
            if (U32(slot) != 0)
            {
                varanimParamsDef_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varanimParamsDef_t;
                W32(slot, varanimParamsDef_t);
                Load_animParamsDef_t();
            }
        }
    }

    // ===== 0051c5c0: Load_animParamsDef_t =====
    void Load_animParamsDef_t()
    {
        if (!Load_Stream(true, varanimParamsDef_t, L.animParamsDef_t.Size))
            return;
        varXString = varanimParamsDef_t + L.animParamsDef_t.name;
        Load_XString();
        if (U32(varanimParamsDef_t + L.animParamsDef_t.onEvent) != 0)
        {
            varGenericEventHandler = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varGenericEventHandler;
            W32(varanimParamsDef_t + L.animParamsDef_t.onEvent, varGenericEventHandler);
            Load_GenericEventHandler(true);
        }
    }

    // ===== 00517870: Load_BrushWrapper =====
    void Load_BrushWrapper()
    {
        if (!Load_Stream(true, varBrushWrapper, L.BrushWrapper.Size))
            return;
        uint brush = varBrushWrapper;
        if (U32(brush + L.BrushWrapper.sides) != 0)
        {
            varcbrushside_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcbrushside_t;
            W32(brush + L.BrushWrapper.sides, varcbrushside_t);
            Load_cbrushside_tArray(I32(brush + L.BrushWrapper.numsides));
            brush = varBrushWrapper;
        }
        uint verts = U32(brush + L.BrushWrapper.verts);
        if (verts != 0)
        {
            if (verts == 0xffffffff)
            {
                varshared_vec3_t = (g_streamPos + 3) & 0xfffffffc;
                W32(brush + L.BrushWrapper.verts, varshared_vec3_t);
                g_streamPos = varshared_vec3_t;
                Load_Stream(true, varshared_vec3_t, I32(brush + L.BrushWrapper.numverts) * 0xc);
                brush = varBrushWrapper;
            }
            else
                W32(brush + L.BrushWrapper.verts, DB_ConvertOffsetToPointer(verts));
        }
        uint planes = U32(brush + L.BrushWrapper.planes);
        if (planes != 0)
        {
            if (planes == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                W32(brush + L.BrushWrapper.planes, varcplane_t);
                g_streamPos = varcplane_t;
                Load_Stream(true, varcplane_t, I32(brush + L.BrushWrapper.numsides) * 0x14);
                return;
            }
            W32(brush + L.BrushWrapper.planes, DB_ConvertOffsetToPointer(planes));
        }
    }

    // ===== 00519a50: Load_cbrush_array_tArray =====
    void Load_cbrush_array_tArray(int count)
    {
        if (!Load_Stream(true, varcbrush_array_t, count * L.cbrush_t.Size))
            return;
        for (uint brush = varcbrush_array_t; count > 0; --count, brush += L.cbrush_t.Size)
        {
            varcbrush_array_t = brush;
            varcbrush_t = brush;
            Load_cbrush_t(false);
        }
    }

    // ===== 0051a540: Load_cbrush_t =====
    void Load_cbrush_t(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varcbrush_t, L.cbrush_t.Size))
            return;
        uint brush = varcbrush_t;
        uint sides = U32(brush + L.cbrush_t.sides);
        if (sides != 0)
        {
            if (sides == 0xffffffff)
            {
                varcbrushside_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcbrushside_t;
                W32(brush + L.cbrush_t.sides, varcbrushside_t);
                Load_cbrushside_t(true);
                brush = varcbrush_t;
            }
            else
                W32(brush + L.cbrush_t.sides, DB_ConvertOffsetToPointer(sides));
        }
        uint verts = U32(brush + L.cbrush_t.verts);
        if (verts != 0)
        {
            if (verts == 0xffffffff)
            {
                varshared_vec3_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varshared_vec3_t;
                W32(brush + L.cbrush_t.verts, varshared_vec3_t);
                Load_shared_vec3_t();
                return;
            }
            W32(brush + L.cbrush_t.verts, DB_ConvertOffsetToPointer(verts));
        }
    }

    // ===== 00517690: Load_cbrushside_t =====
    void Load_cbrushside_t(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varcbrushside_t, L.cbrushside_t.Size))
            return;
        uint side = varcbrushside_t;
        uint plane = U32(side + L.cbrushside_t.plane);
        if (plane != 0)
        {
            if (plane == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcplane_t;
                W32(side + L.cbrushside_t.plane, varcplane_t);
                Load_cplane_t();
                return;
            }
            W32(side + L.cbrushside_t.plane, DB_ConvertOffsetToPointer(plane));
        }
    }

    // ===== 00517780: Load_cbrushside_tArray =====
    void Load_cbrushside_tArray(int count)
    {
        if (!Load_Stream(true, varcbrushside_t, count * L.cbrushside_t.Size))
            return;
        for (uint side = varcbrushside_t; count > 0; --count, side += L.cbrushside_t.Size)
        {
            uint plane = U32(side + L.cbrushside_t.plane);
            varcbrushside_t = side;
            if (plane == 0)
                continue;
            if (plane == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcplane_t;
                W32(side + L.cbrushside_t.plane, varcplane_t);
                Load_cplane_t();
            }
            else
                W32(side + L.cbrushside_t.plane, DB_ConvertOffsetToPointer(plane));
        }
    }

    // ===== 005199f0: Load_cLeafBrushNode_tArray =====
    void Load_cLeafBrushNode_tArray(int count)
    {
        if (!Load_Stream(true, varcLeafBrushNode_t, count * L.cLeafBrushNode_s.Size))
            return;
        uint node = varcLeafBrushNode_t;
        for (; count > 0; --count, node += L.cLeafBrushNode_s.Size)
        {
            uint data = node + L.cLeafBrushNode_s.data;
            varcLeafBrushNodeData_t = data;
            varcLeafBrushNode_t = node;
            if (I16(node + L.cLeafBrushNode_s.leafBrushCount) > 0)
            {
                varcLeafBrushNodeLeaf_t = data;
                Load_cLeafBrushNodeLeaf_t();
            }
        }
    }

    // ===== 00519990: Load_cLeafBrushNodeLeaf_t =====
    void Load_cLeafBrushNodeLeaf_t()
    {
        uint brushes = U32(varcLeafBrushNodeLeaf_t + L.cLeafBrushNodeLeaf_t.brushes);
        if (brushes == 0)
            return;
        if (brushes == 0xffffffff)
        {
            varLeafBrush = (g_streamPos + 1) & 0xfffffffe;
            W32(varcLeafBrushNodeLeaf_t + L.cLeafBrushNodeLeaf_t.brushes, varLeafBrush);
            g_streamPos = varLeafBrush;
            Load_Stream(true, varLeafBrush, I16(varcLeafBrushNode_t + L.cLeafBrushNode_s.leafBrushCount) * 2);
            return;
        }
        W32(varcLeafBrushNodeLeaf_t + L.cLeafBrushNodeLeaf_t.brushes, DB_ConvertOffsetToPointer(brushes));
    }

    // ===== 00519af0: Load_ClipInfo =====
    void Load_ClipInfo(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varClipInfo, L.ClipInfo.Size))
            return;
        uint info = varClipInfo;
        uint planes = U32(info + L.ClipInfo.planes);
        if (planes != 0)
        {
            if (planes == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                W32(info + L.ClipInfo.planes, varcplane_t);
                g_streamPos = varcplane_t;
                Load_Stream(true, varcplane_t, I32(info + L.ClipInfo.planeCount) * 0x14);
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.planes, DB_ConvertOffsetToPointer(planes));
        }
        uint materials = U32(info + L.ClipInfo.materials);
        if (materials != 0)
        {
            if (materials == 0xffffffff)
            {
                varClipMaterial = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varClipMaterial;
                W32(info + L.ClipInfo.materials, varClipMaterial);
                Load_ClipMaterialArray(I32(info + L.ClipInfo.numMaterials));
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.materials, DB_ConvertOffsetToPointer(materials));
        }
        uint brushsides = U32(info + L.ClipInfo.brushsides);
        if (brushsides != 0)
        {
            if (brushsides == 0xffffffff)
            {
                varcbrushside_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcbrushside_t;
                W32(info + L.ClipInfo.brushsides, varcbrushside_t);
                Load_cbrushside_tArray(I32(info + L.ClipInfo.numBrushSides));
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.brushsides, DB_ConvertOffsetToPointer(brushsides));
        }
        uint nodes = U32(info + L.ClipInfo.leafbrushNodes);
        if (nodes != 0)
        {
            if (nodes == 0xffffffff)
            {
                varcLeafBrushNode_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcLeafBrushNode_t;
                W32(info + L.ClipInfo.leafbrushNodes, varcLeafBrushNode_t);
                Load_cLeafBrushNode_tArray(I32(info + L.ClipInfo.leafbrushNodesCount));
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.leafbrushNodes, DB_ConvertOffsetToPointer(nodes));
        }
        uint leafbrushes = U32(info + L.ClipInfo.leafbrushes);
        if (leafbrushes != 0)
        {
            if (leafbrushes == 0xffffffff)
            {
                varLeafBrush = (g_streamPos + 1) & 0xfffffffe;
                W32(info + L.ClipInfo.leafbrushes, varLeafBrush);
                g_streamPos = varLeafBrush;
                Load_Stream(true, varLeafBrush, I32(info + L.ClipInfo.numLeafBrushes) * 2);
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.leafbrushes, DB_ConvertOffsetToPointer(leafbrushes));
        }
        if (U32(info + L.ClipInfo.brushVerts) != 0)
        {
            varshared_vec3_t = (g_streamPos + 3) & 0xfffffffc;
            W32(info + L.ClipInfo.brushVerts, varshared_vec3_t);
            g_streamPos = varshared_vec3_t;
            Load_Stream(true, varshared_vec3_t, I32(info + L.ClipInfo.numBrushVerts) * 0xc);
            info = varClipInfo;
        }
        if (U32(info + L.ClipInfo.uinds) != 0)
        {
            varUnsignedShort = (g_streamPos + 1) & 0xfffffffe;
            W32(info + L.ClipInfo.uinds, varUnsignedShort);
            g_streamPos = varUnsignedShort;
            Load_Stream(true, varUnsignedShort, I32(info + L.ClipInfo.nuinds) * 2);
            info = varClipInfo;
        }
        uint brushes = U32(info + L.ClipInfo.brushes);
        if (brushes != 0)
        {
            if (brushes == 0xffffffff)
            {
                varcbrush_array_t = (g_streamPos + 0x7f) & 0xffffff80;
                g_streamPos = varcbrush_array_t;
                W32(info + L.ClipInfo.brushes, varcbrush_array_t);
                Load_cbrush_array_tArray(U16(info + L.ClipInfo.numBrushes));
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.brushes, DB_ConvertOffsetToPointer(brushes));
        }
        uint bounds = U32(info + L.ClipInfo.brushBounds);
        if (bounds != 0)
        {
            if (bounds == 0xffffffff)
            {
                varBoundsArray = (g_streamPos + 0x7f) & 0xffffff80;
                W32(info + L.ClipInfo.brushBounds, varBoundsArray);
                g_streamPos = varBoundsArray;
                Load_Stream(true, varBoundsArray, U16(info + L.ClipInfo.numBrushes) * 0x18);
                info = varClipInfo;
            }
            else
                W32(info + L.ClipInfo.brushBounds, DB_ConvertOffsetToPointer(bounds));
        }
        uint contents = U32(info + L.ClipInfo.brushContents);
        if (contents != 0)
        {
            if (contents == 0xffffffff)
            {
                varint = (g_streamPos + 3) & 0xfffffffc;
                W32(info + L.ClipInfo.brushContents, varint);
                g_streamPos = varint;
                Load_Stream(true, varint, U16(info + L.ClipInfo.numBrushes) * 4);
                return;
            }
            W32(info + L.ClipInfo.brushContents, DB_ConvertOffsetToPointer(contents));
        }
    }

    // ===== 0051ae90: Load_clipMap_ptr =====
    void Load_clipMap_ptr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varclipMap_ptr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varclipMap_ptr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varclipMap_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varclipMap_t;
            W32(varclipMap_ptr, varclipMap_t);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_clipMap_t();
            W32(varclipMap_ptr, DB_AddXAsset(XAssetType.ClipMapPvs, U32(varclipMap_ptr)));
            if (inserted != 0)
                W32(inserted, U32(varclipMap_ptr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051a680: Load_clipMap_t =====
    void Load_clipMap_t()
    {
        if (!Load_Stream(true, varclipMap_t, L.clipMap_t.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varclipMap_t + L.clipMap_t.name;
        Load_XString();
        varClipInfo = varclipMap_t + L.clipMap_t.info;
        Load_ClipInfo(false);
        DB_PushStreamPos(0);
        uint map = varclipMap_t;
        uint pInfo = U32(varclipMap_t + L.clipMap_t.pInfo);
        if (pInfo != 0)
        {
            if (pInfo == 0xffffffff || pInfo == 0xfffffffe)
            {
                varClipInfo = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varClipInfo;
                W32(varclipMap_t + L.clipMap_t.pInfo, varClipInfo);
                uint inserted = pInfo == 0xfffffffe ? DB_InsertPointer() : 0;
                Load_ClipInfo(true);
                map = varclipMap_t;
                // Retail stores &cm.info (the server's global clipMap_t, which the clip-map asset becomes). There is
                // no global cm in the flat zone memory; the clip map's own inline info is its in-zone counterpart.
                W32(varclipMap_t + L.clipMap_t.pInfo, varclipMap_t + L.clipMap_t.info);
                if (inserted != 0)
                    W32(inserted, U32(map + L.clipMap_t.pInfo));
            }
            else
                W32(varclipMap_t + L.clipMap_t.pInfo, U32(DB_ConvertOffsetToPointer(pInfo)));
        }
        DB_PopStreamPos();
        if (U32(map + L.clipMap_t.staticModelList) != 0)
        {
            varcStaticModel_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcStaticModel_t;
            W32(map + L.clipMap_t.staticModelList, varcStaticModel_t);
            Load_cStaticModel_tArray(I32(map + L.clipMap_t.numStaticModels));
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.nodes) != 0)
        {
            varcNode_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcNode_t;
            W32(map + L.clipMap_t.nodes, varcNode_t);
            Load_cNode_tArray(I32(map + L.clipMap_t.numNodes));
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.leafs) != 0)
        {
            varcLeaf_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcLeaf_t;
            W32(map + L.clipMap_t.leafs, varcLeaf_t);
            Load_Stream(true, varcLeaf_t, I32(map + L.clipMap_t.numLeafs) * 0x2c);
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.verts) != 0)
        {
            varvec3_t = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.verts, varvec3_t);
            g_streamPos = varvec3_t;
            Load_Stream(true, varvec3_t, I32(map + L.clipMap_t.vertCount) * 0xc);
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.triIndices) != 0)
        {
            varUnsignedShort = (g_streamPos + 1) & 0xfffffffe;
            W32(map + L.clipMap_t.triIndices, varUnsignedShort);
            g_streamPos = varUnsignedShort;
            Load_Stream(true, varUnsignedShort, I32(map + L.clipMap_t.triCount) * 6);
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.triEdgeIsWalkable) != 0)
        {
            W32(map + L.clipMap_t.triEdgeIsWalkable, g_streamPos);
            varbyte = g_streamPos;
            Load_Stream(true, g_streamPos, ((I32(map + L.clipMap_t.triCount) * 3 + 0x1f) >> 3) & unchecked((int)0xfffffffc));
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.partitions) != 0)
        {
            varCollisionPartition = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varCollisionPartition;
            W32(map + L.clipMap_t.partitions, varCollisionPartition);
            Load_Stream(true, varCollisionPartition, I32(map + L.clipMap_t.partitionCount) << 4);
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.aabbTrees) != 0)
        {
            varCollisionAabbTree = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varCollisionAabbTree;
            W32(map + L.clipMap_t.aabbTrees, varCollisionAabbTree);
            Load_Stream(true, varCollisionAabbTree, I32(map + L.clipMap_t.aabbTreeCount) << 5);
            map = varclipMap_t;
        }
        if (U32(map + L.clipMap_t.cmodels) != 0)
        {
            varcmodel_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varcmodel_t;
            W32(map + L.clipMap_t.cmodels, varcmodel_t);
            Load_cmodel_tArray(I32(map + L.clipMap_t.numSubModels));
            map = varclipMap_t;
        }
        uint ptr = g_streamPos;
        if (U32(map + L.clipMap_t.visibility) != 0)
        {
            W32(map + L.clipMap_t.visibility, g_streamPos);
            varbyte = ptr;
            Load_Stream(true, ptr, I32(map + L.clipMap_t.clusterBytes) * I32(map + L.clipMap_t.numClusters));
            map = varclipMap_t;
        }
        varMapEntsPtr = map + L.clipMap_t.mapEnts;
        Load_MapEntsPtr();
        map = varclipMap_t;
        uint boxBrush = U32(varclipMap_t + L.clipMap_t.box_brush);
        if (boxBrush != 0)
        {
            if (boxBrush == 0xffffffff)
            {
                varcbrush_t = (g_streamPos + 0xf) & 0xfffffff0;
                g_streamPos = varcbrush_t;
                W32(varclipMap_t + L.clipMap_t.box_brush, varcbrush_t);
                Load_cbrush_t(true);
                map = varclipMap_t;
            }
            else
                W32(varclipMap_t + L.clipMap_t.box_brush, DB_ConvertOffsetToPointer(boxBrush));
        }
        varcmodel_t = map + L.clipMap_t.box_model;
        Load_cmodel_t();
        map = varclipMap_t;
        if (U32(varclipMap_t + L.clipMap_t.dynEntDefList) != 0)
        {
            varDynEntityDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varDynEntityDef;
            W32(varclipMap_t + L.clipMap_t.dynEntDefList, varDynEntityDef);
            Load_DynEntityDefArray(U16(map + L.clipMap_t.dynEntCount));
        }
        map = varclipMap_t;
        if (U32(varclipMap_t + L.clipMap_t.dynEntDefList + 4) != 0)
        {
            varDynEntityDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varDynEntityDef;
            W32(varclipMap_t + L.clipMap_t.dynEntDefList + 4, varDynEntityDef);
            Load_DynEntityDefArray(U16(map + L.clipMap_t.dynEntCount + 2));
        }
        map = varclipMap_t;
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntPoseList) != 0)
        {
            varDynEntityPose = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntPoseList, varDynEntityPose);
            g_streamPos = varDynEntityPose;
            Load_Stream(true, varDynEntityPose, U16(map + L.clipMap_t.dynEntCount) << 5);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntPoseList + 4) != 0)
        {
            varDynEntityPose = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntPoseList + 4, varDynEntityPose);
            g_streamPos = varDynEntityPose;
            Load_Stream(true, varDynEntityPose, U16(map + L.clipMap_t.dynEntCount + 2) << 5);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntClientList) != 0)
        {
            varDynEntityClient = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntClientList, varDynEntityClient);
            g_streamPos = varDynEntityClient;
            Load_Stream(true, varDynEntityClient, U16(map + L.clipMap_t.dynEntCount) * 0x14);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntClientList + 4) != 0)
        {
            ushort clientCount = U16(map + L.clipMap_t.dynEntCount + 2);
            varDynEntityClient = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntClientList + 4, varDynEntityClient);
            g_streamPos = varDynEntityClient;
            Load_Stream(true, varDynEntityClient, clientCount * 0x14);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntServerList) != 0)
        {
            varDynEntityServer = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntServerList, varDynEntityServer);
            g_streamPos = varDynEntityServer;
            Load_Stream(true, varDynEntityServer, U16(map + L.clipMap_t.dynEntCount + 4) * 8);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.dynEntServerList + 4) != 0)
        {
            varDynEntityServer = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.dynEntServerList + 4, varDynEntityServer);
            g_streamPos = varDynEntityServer;
            Load_Stream(true, varDynEntityServer, U16(map + L.clipMap_t.dynEntCount + 6) * 8);
            map = varclipMap_t;
        }
        DB_PopStreamPos();
        for (uint i = 0; i < 4; ++i)
        {
            DB_PushStreamPos(1);
            if (U32(map + L.clipMap_t.dynEntCollList + i * 4) != 0)
            {
                varDynEntityColl = (g_streamPos + 3) & 0xfffffffc;
                W32(map + L.clipMap_t.dynEntCollList + i * 4, varDynEntityColl);
                g_streamPos = varDynEntityColl;
                Load_Stream(true, varDynEntityColl, U16(map + L.clipMap_t.dynEntCount + i * 2) << 5);
                map = varclipMap_t;
            }
            DB_PopStreamPos();
        }
        if (U32(map + L.clipMap_t.constraints) != 0)
        {
            varPhysConstraint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varPhysConstraint;
            W32(map + L.clipMap_t.constraints, varPhysConstraint);
            Load_PhysConstraintArray(true, I32(map + L.clipMap_t.num_constraints));
            map = varclipMap_t;
        }
        DB_PushStreamPos(1);
        if (U32(map + L.clipMap_t.ropes) != 0)
        {
            varrope_t = (g_streamPos + 3) & 0xfffffffc;
            W32(map + L.clipMap_t.ropes, varrope_t);
            g_streamPos = varrope_t;
            Load_Stream(true, varrope_t, I32(map + L.clipMap_t.max_ropes) * 0xc74);
        }
        DB_PopStreamPos();
        DB_PopStreamPos();
    }

    // ===== 00519aa0: Load_ClipMaterialArray =====
    void Load_ClipMaterialArray(int count)
    {
        if (!Load_Stream(true, varClipMaterial, count * L.ClipMaterial.Size))
            return;
        for (uint material = varClipMaterial; count > 0; --count, material += L.ClipMaterial.Size)
        {
            varClipMaterial = material;
            varXString = material + L.ClipMaterial.name;
            Load_XString();
        }
    }

    // ===== 00519f70: Load_cmodel2_tArray =====
    void Load_cmodel2_tArray(int count)
    {
        if (!Load_Stream(true, varcmodel2_t, count * L.cmodel_t.Size))
            return;
        for (uint model = varcmodel2_t; count > 0; --count, model += L.cmodel_t.Size)
        {
            uint info = U32(model + L.cmodel_t.info);
            varcmodel2_t = model;
            if (info == 0)
                continue;
            if (info == 0xffffffff)
            {
                varClipInfo = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varClipInfo;
                W32(model + L.cmodel_t.info, varClipInfo);
                Load_ClipInfo(true);
            }
            else
                W32(model + L.cmodel_t.info, DB_ConvertOffsetToPointer(info));
        }
    }

    // ===== 00519e90: Load_cmodel_t =====
    void Load_cmodel_t()
    {
        DB_PushStreamPos(0);
        uint info = U32(varcmodel_t + L.cmodel_t.info);
        if (info != 0)
        {
            if (info != 0xffffffff && info != 0xfffffffe)
            {
                W32(varcmodel_t + L.cmodel_t.info, U32(DB_ConvertOffsetToPointer(info)));
                DB_PopStreamPos();
                return;
            }
            varClipInfo = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varClipInfo;
            W32(varcmodel_t + L.cmodel_t.info, varClipInfo);
            uint inserted = info == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_ClipInfo(true);
            uint loaded = U32(varcmodel_t + L.cmodel_t.info);
            W32(varcmodel_t + L.cmodel_t.info, loaded);
            if (inserted != 0)
                W32(inserted, loaded);
        }
        DB_PopStreamPos();
    }

    // ===== 00519f20: Load_cmodel_tArray =====
    void Load_cmodel_tArray(int count)
    {
        if (!Load_Stream(true, varcmodel_t, count * L.cmodel_t.Size))
            return;
        for (uint model = varcmodel_t; count > 0; --count, model += L.cmodel_t.Size)
        {
            varcmodel_t = model;
            Load_cmodel_t();
        }
    }

    // ===== 00519910: Load_cNode_tArray =====
    void Load_cNode_tArray(int count)
    {
        if (!Load_Stream(true, varcNode_t, count * L.cNode_t.Size))
            return;
        for (uint node = varcNode_t; count > 0; --count, node += L.cNode_t.Size)
        {
            uint plane = U32(node + L.cNode_t.plane);
            varcNode_t = node;
            if (plane == 0)
                continue;
            if (plane == 0xffffffff)
            {
                varcplane_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varcplane_t;
                W32(node + L.cNode_t.plane, varcplane_t);
                Load_cplane_t();
            }
            else
                W32(node + L.cNode_t.plane, DB_ConvertOffsetToPointer(plane));
        }
    }

    // ===== 00517b30: Load_CollmapArray =====
    void Load_CollmapArray(int count)
    {
        if (!Load_Stream(true, varCollmap, count * L.Collmap.Size))
            return;
        for (uint collmap = varCollmap; count > 0; --count, collmap += L.Collmap.Size)
        {
            varCollmap = collmap;
            if (U32(collmap + L.Collmap.geomList) != 0)
            {
                varPhysGeomList = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varPhysGeomList;
                W32(collmap + L.Collmap.geomList, varPhysGeomList);
                Load_PhysGeomList();
            }
        }
    }

    // ===== 0051b0d0: Load_ComPrimaryLightArray =====
    void Load_ComPrimaryLightArray(int count)
    {
        if (!Load_Stream(true, varComPrimaryLight, count * L.ComPrimaryLight.Size))
            return;
        for (uint light = varComPrimaryLight; count > 0; --count, light += L.ComPrimaryLight.Size)
        {
            varXString = light + L.ComPrimaryLight.defName;
            varComPrimaryLight = light;
            Load_XString();
        }
    }

    // ===== 0051b130: Load_ComWorld =====
    void Load_ComWorld()
    {
        if (!Load_Stream(true, varComWorld, L.ComWorld.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varComWorld + L.ComWorld.name;
        Load_XString();
        uint world = varComWorld;
        if (U32(varComWorld + L.ComWorld.primaryLights) != 0)
        {
            varComPrimaryLight = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varComPrimaryLight;
            W32(varComWorld + L.ComWorld.primaryLights, varComPrimaryLight);
            Load_ComPrimaryLightArray(I32(world + L.ComWorld.primaryLightCount));
        }
        DB_PopStreamPos();
    }

    // ===== 0051b210: Load_ComWorldPtr =====
    void Load_ComWorldPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varComWorldPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varComWorldPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varComWorld = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varComWorld;
            W32(varComWorldPtr, varComWorld);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_ComWorld();
            W32(varComWorldPtr, DB_AddXAsset(XAssetType.ComWorld, U32(varComWorldPtr)));
            if (inserted != 0)
                W32(inserted, U32(varComWorldPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 005175f0: Load_cplane_t =====
    void Load_cplane_t()
    {
        Load_Stream(true, varcplane_t, L.cplane_s.Size);
    }

    // ===== 005198c0: Load_cStaticModel_tArray =====
    void Load_cStaticModel_tArray(int count)
    {
        if (!Load_Stream(true, varcStaticModel_t, count * L.cStaticModel_s.Size))
            return;
        for (uint model = varcStaticModel_t; count > 0; --count, model += L.cStaticModel_s.Size)
        {
            varXModelPtr = model + L.cStaticModel_s.xmodel;
            varcStaticModel_t = model;
            Load_XModelPtr();
        }
    }

    // ===== 005245a0: Load_ddlDef_t =====
    void Load_ddlDef_t(bool atStreamStart)
    {
        if (!Load_Stream(atStreamStart, varddlDef_t, L.ddlDef_t.Size))
            return;
        uint def = varddlDef_t;
        if (U32(def + L.ddlDef_t.structList) != 0)
        {
            varddlStructDef_t = (g_streamPos + 3) & 0xfffffffc;
            W32(def + L.ddlDef_t.structList, varddlStructDef_t);
            g_streamPos = varddlStructDef_t;
            Load_ddlStructDef_tArray(I32(def + L.ddlDef_t.structCount));
            def = varddlDef_t;
        }
        if (U32(def + L.ddlDef_t.enumList) != 0)
        {
            varddlEnumDef_t = (g_streamPos + 3) & 0xfffffffc;
            W32(def + L.ddlDef_t.enumList, varddlEnumDef_t);
            g_streamPos = varddlEnumDef_t;
            Load_ddlEnumDef_tArray(I32(def + L.ddlDef_t.enumCount));
            def = varddlDef_t;
        }
        if (U32(def + L.ddlDef_t.next) != 0)
        {
            varddlDefNext = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlDefNext;
            W32(def + L.ddlDef_t.next, varddlDefNext);
            Load_ddlDefNext();
        }
    }

    // ===== 005246e0: Load_ddlDefNext =====
    void Load_ddlDefNext()
    {
        uint def = varddlDefNext;
        if (!Load_Stream(true, varddlDefNext, L.ddlDef_t.Size))
            return;
        varddlDef_t = def;
        Load_ddlDef_t(false);
    }

    // ===== 005244d0: Load_ddlEnumDef_t =====
    void Load_ddlEnumDef_t()
    {
        varXString = varddlEnumDef_t + L.ddlEnumDef_t.name;
        Load_XString();
        uint def = varddlEnumDef_t;
        if (U32(varddlEnumDef_t + L.ddlEnumDef_t.members) != 0)
        {
            varXString = (g_streamPos + 3) & 0xfffffffc;
            W32(varddlEnumDef_t + L.ddlEnumDef_t.members, varXString);
            g_streamPos = varXString;
            Load_XStringArray(true, I32(def + L.ddlEnumDef_t.memberCount));
        }
        if (U32(varddlEnumDef_t + L.ddlEnumDef_t.hashTable) != 0)
        {
            uint memberCount = varddlEnumDef_t + L.ddlEnumDef_t.memberCount;
            varddlHash_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlHash_t;
            W32(varddlEnumDef_t + L.ddlEnumDef_t.hashTable, varddlHash_t);
            Load_Stream(true, varddlHash_t, I32(memberCount) * 8);
        }
    }

    // ===== 00524550: Load_ddlEnumDef_tArray =====
    void Load_ddlEnumDef_tArray(int count)
    {
        if (!Load_Stream(true, varddlEnumDef_t, count << 4))
            return;
        for (uint def = varddlEnumDef_t; count > 0; --count, def += L.ddlEnumDef_t.Size)
        {
            varddlEnumDef_t = def;
            Load_ddlEnumDef_t();
        }
    }

    // ===== 005243b0: Load_ddlMemberDef_tArray =====
    void Load_ddlMemberDef_tArray(int count)
    {
        if (!Load_Stream(true, varddlMemberDef_t, count * L.ddlMemberDef_t.Size))
            return;
        for (uint member = varddlMemberDef_t; count > 0; --count, member += L.ddlMemberDef_t.Size)
        {
            varddlMemberDef_t = member;
            varXString = member + L.ddlMemberDef_t.name;
            Load_XString();
        }
    }

    // ===== 00524880: Load_ddlRoot_ptr =====
    void Load_ddlRoot_ptr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varddlRoot_ptr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varddlRoot_ptr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varddlRoot_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlRoot_t;
            W32(varddlRoot_ptr, varddlRoot_t);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_ddlRoot_t();
            W32(varddlRoot_ptr, DB_AddXAsset(XAssetType.Ddl, U32(varddlRoot_ptr)));
            if (inserted != 0)
                W32(inserted, U32(varddlRoot_ptr));
        }
        DB_PopStreamPos();
    }

    // ===== 00524790: Load_ddlRoot_t =====
    void Load_ddlRoot_t()
    {
        if (!Load_Stream(true, varddlRoot_t, L.ddlRoot_t.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varddlRoot_t + L.ddlRoot_t.name;
        Load_XString();
        if (U32(varddlRoot_t + L.ddlRoot_t.ddlDef) != 0)
        {
            varddlDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlDef_t;
            W32(varddlRoot_t + L.ddlRoot_t.ddlDef, varddlDef_t);
            Load_ddlDef_t(true);
        }
        DB_PopStreamPos();
    }

    // ===== 00524400: Load_ddlStructDef_t =====
    void Load_ddlStructDef_t()
    {
        varXString = varddlStructDef_t + L.ddlStructDef_t.name;
        Load_XString();
        uint def = varddlStructDef_t;
        if (U32(varddlStructDef_t + L.ddlStructDef_t.members) != 0)
        {
            varddlMemberDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlMemberDef_t;
            W32(varddlStructDef_t + L.ddlStructDef_t.members, varddlMemberDef_t);
            Load_ddlMemberDef_tArray(I32(def + L.ddlStructDef_t.memberCount));
        }
        if (U32(varddlStructDef_t + L.ddlStructDef_t.hashTable) != 0)
        {
            uint memberCount = varddlStructDef_t + L.ddlStructDef_t.memberCount;
            varddlHash_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varddlHash_t;
            W32(varddlStructDef_t + L.ddlStructDef_t.hashTable, varddlHash_t);
            Load_Stream(true, varddlHash_t, I32(memberCount) * 8);
        }
    }

    // ===== 00524480: Load_ddlStructDef_tArray =====
    void Load_ddlStructDef_tArray(int count)
    {
        if (!Load_Stream(true, varddlStructDef_t, count * L.ddlStructDef_t.Size))
            return;
        for (uint def = varddlStructDef_t; count > 0; --count, def += L.ddlStructDef_t.Size)
        {
            varddlStructDef_t = def;
            Load_ddlStructDef_t();
        }
    }

    // ===== 0051e780: Load_DestructibleDef =====
    void Load_DestructibleDef()
    {
        if (!Load_Stream(true, varDestructibleDef, L.DestructibleDef.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varDestructibleDef + L.DestructibleDef.name;
        Load_XString();
        varXModelPtr = varDestructibleDef + L.DestructibleDef.model;
        Load_XModelPtr();
        varXModelPtr = varDestructibleDef + L.DestructibleDef.pristineModel;
        Load_XModelPtr();
        uint def = varDestructibleDef;
        if (U32(varDestructibleDef + L.DestructibleDef.pieces) != 0)
        {
            varDestructiblePiece = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varDestructiblePiece;
            W32(varDestructibleDef + L.DestructibleDef.pieces, varDestructiblePiece);
            Load_DestructiblePieceArray(I32(def + L.DestructibleDef.numPieces));
        }
        DB_PopStreamPos();
    }

    // ===== 0051e890: Load_DestructibleDefPtr =====
    void Load_DestructibleDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varDestructibleDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varDestructibleDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varDestructibleDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varDestructibleDef;
            W32(varDestructibleDefPtr, varDestructibleDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_DestructibleDef();
            W32(varDestructibleDefPtr, DB_AddXAsset(XAssetType.DestructibleDef, U32(varDestructibleDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varDestructibleDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051e690: Load_DestructiblePiece =====
    void Load_DestructiblePiece()
    {
        varDestructibleStage = varDestructiblePiece + L.DestructiblePiece.stages;
        Load_DestructibleStageArray();
        varPhysConstraintsPtr = varDestructiblePiece + L.DestructiblePiece.physConstraints;
        Load_PhysConstraintsPtr();
        varXString = varDestructiblePiece + L.DestructiblePiece.damageSound;
        Load_XString();
        varFxEffectDefHandle = varDestructiblePiece + L.DestructiblePiece.burnEffect;
        Load_FxEffectDefHandle();
        varXString = varDestructiblePiece + L.DestructiblePiece.burnSound;
        Load_XString();
        varScriptString = varDestructiblePiece + L.DestructiblePiece.enableLabel;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varScriptString, U16(strings + U16(varDestructiblePiece + L.DestructiblePiece.enableLabel) * 4u));
    }

    // ===== 0051e730: Load_DestructiblePieceArray =====
    void Load_DestructiblePieceArray(int count)
    {
        if (!Load_Stream(true, varDestructiblePiece, count * L.DestructiblePiece.Size))
            return;
        for (uint piece = varDestructiblePiece; count > 0; --count, piece += L.DestructiblePiece.Size)
        {
            varDestructiblePiece = piece;
            Load_DestructiblePiece();
        }
    }

    // ===== 0051e5a0: Load_DestructibleStage =====
    void Load_DestructibleStage()
    {
        uint stage = varDestructibleStage;
        varScriptString = varDestructibleStage + L.DestructibleStage.showBone;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(varDestructibleStage + L.DestructibleStage.showBone,
            U16(strings + U16(varDestructibleStage + L.DestructibleStage.showBone) * 4u));
        varFxEffectDefHandle = stage + L.DestructibleStage.breakEffect;
        Load_FxEffectDefHandle();
        varXString = varDestructibleStage + L.DestructibleStage.breakSound;
        Load_XString();
        varXString = varDestructibleStage + L.DestructibleStage.breakNotify;
        Load_XString();
        varXString = varDestructibleStage + L.DestructibleStage.loopSound;
        Load_XString();
        uint model = varDestructibleStage + L.DestructibleStage.spawnModel;
        for (int i = 3; i != 0; --i, model += 4)
        {
            varXModelPtr = model;
            Load_XModelPtr();
        }
        varPhysPresetPtr = varDestructibleStage + L.DestructibleStage.physPreset;
        Load_PhysPresetPtr();
    }

    // ===== 0051e640: Load_DestructibleStageArray =====
    void Load_DestructibleStageArray()
    {
        if (!Load_Stream(false, varDestructibleStage, 5 * L.DestructibleStage.Size))
            return;
        uint stage = varDestructibleStage;
        for (int i = 5; i != 0; --i, stage += L.DestructibleStage.Size)
        {
            varDestructibleStage = stage;
            Load_DestructibleStage();
        }
    }

    // ===== 00519630: Load_DynEntityDef =====
    void Load_DynEntityDef()
    {
        varXModelPtr = varDynEntityDef + L.DynEntityDef.xModel;
        Load_XModelPtr();
        varXModelPtr = varDynEntityDef + L.DynEntityDef.destroyedxModel;
        Load_XModelPtr();
        varFxEffectDefHandle = varDynEntityDef + L.DynEntityDef.destroyFx;
        Load_FxEffectDefHandle();
        uint pieces = U32(varDynEntityDef + L.DynEntityDef.destroyPieces);
        varXModelPiecesPtr = varDynEntityDef + L.DynEntityDef.destroyPieces;
        if (pieces != 0)
        {
            if (pieces == 0xffffffff)
            {
                varXModelPieces = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXModelPieces;
                W32(varXModelPiecesPtr, varXModelPieces);
                Load_XModelPieces();
            }
            else
                W32(varXModelPiecesPtr, DB_ConvertOffsetToPointer(pieces));
        }
        varPhysPresetPtr = varDynEntityDef + L.DynEntityDef.physPreset;
        Load_PhysPresetPtr();
        uint def = varDynEntityDef;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        W16(def + L.DynEntityDef.targetname, U16(strings + U16(def + L.DynEntityDef.targetname) * 4u));
        varScriptString = def + L.DynEntityDef.target;
        W16(varScriptString, U16(strings + U16(def + L.DynEntityDef.target) * 4u));
    }

    // ===== 00519700: Load_DynEntityDefArray =====
    void Load_DynEntityDefArray(int count)
    {
        if (!Load_Stream(true, varDynEntityDef, count * L.DynEntityDef.Size))
            return;
        for (uint def = varDynEntityDef; count > 0; --count, def += L.DynEntityDef.Size)
        {
            varDynEntityDef = def;
            Load_DynEntityDef();
        }
    }

    // ===== 0051c070: Load_editFieldDef_ptr =====
    void Load_editFieldDef_ptr()
    {
        if (U32(vareditFieldDef_ptr) != 0)
        {
            vareditFieldDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = vareditFieldDef_t;
            W32(vareditFieldDef_ptr, vareditFieldDef_t);
            Load_editFieldDef_t();
        }
    }

    // ===== 0051bfc0: Load_editFieldDef_t =====
    void Load_editFieldDef_t()
    {
        Load_Stream(true, vareditFieldDef_t, L.editFieldDef_s.Size);
    }

    // ===== 005222b0: Load_EmblemBackgroundArray =====
    // The loader's EmblemBackground is 0x20 bytes (count << 5, stride to &mtxIndex); Layout.g.cs's PDB type is 0x24.
    void Load_EmblemBackgroundArray(int count)
    {
        if (!Load_Stream(true, varEmblemBackground, count << 5))
            return;
        for (uint background = varEmblemBackground; count > 0; --count, background += L.EmblemBackground.mtxIndex)
        {
            varMaterialHandle = background + L.EmblemBackground.material;
            varEmblemBackground = background;
            Load_MaterialHandle(false);
            varXString = varEmblemBackground + L.EmblemBackground.description;
            Load_XString();
        }
    }

    // ===== 005223e0: Load_EmblemBGCategoryArray =====
    void Load_EmblemBGCategoryArray(int count)
    {
        if (!Load_Stream(true, varEmblemBGCategory, count * L.EmblemBGCategory.Size))
            return;
        for (uint category = varEmblemBGCategory; count > 0; --count, category += L.EmblemBGCategory.Size)
        {
            varEmblemBGCategory = category;
            varXString = category + L.EmblemBGCategory.name;
            Load_XString();
            varXString = varEmblemBGCategory + L.EmblemBGCategory.description;
            Load_XString();
        }
    }

    // ===== 00522320: Load_EmblemCategoryArray =====
    void Load_EmblemCategoryArray(int count)
    {
        if (!Load_Stream(true, varEmblemCategory, count * L.EmblemCategory.Size))
            return;
        for (uint category = varEmblemCategory; count > 0; --count, category += L.EmblemCategory.Size)
        {
            varEmblemCategory = category;
            varXString = category + L.EmblemCategory.name;
            Load_XString();
            varXString = varEmblemCategory + L.EmblemCategory.description;
            Load_XString();
        }
    }

    // ===== 00522250: Load_EmblemIconArray =====
    void Load_EmblemIconArray(int count)
    {
        if (!Load_Stream(true, varEmblemIcon, count * L.EmblemIcon.Size))
            return;
        for (uint icon = varEmblemIcon; count > 0; --count, icon += L.EmblemIcon.Size)
        {
            varEmblemIcon = icon;
            varGfxImagePtr = icon + L.EmblemIcon.image;
            Load_GfxImagePtr();
            varXString = varEmblemIcon + L.EmblemIcon.description;
            Load_XString();
        }
    }

    // ===== 00522380: Load_EmblemIconTypeArray =====
    void Load_EmblemIconTypeArray(int count)
    {
        if (!Load_Stream(true, varEmblemIconType, count * L.EmblemIconType.Size))
            return;
        for (uint type = varEmblemIconType; count > 0; --count, type += L.EmblemIconType.Size)
        {
            varEmblemIconType = type;
            varXString = type + L.EmblemIconType.name;
            Load_XString();
            varXString = varEmblemIconType + L.EmblemIconType.description;
            Load_XString();
        }
    }

    // ===== 00522440: Load_EmblemSet =====
    // The loader's EmblemSet is the 0x3c-byte pointer form (count/pointer pairs); Layout.g.cs only has the PDB's
    // inline-array EmblemSet, so the fields are addressed exactly as retail does, through layers[i].<member>:
    // layers[0].cost = layers, [0].unlockLevel = categoryCount, [0].unlockPLevel = categories,
    // [1].cost = iconTypeCount, [1].unlockLevel = iconTypes, [2].cost = bgCategories, [2].unlockLevel = iconCount,
    // [2].unlockPLevel = icons, [3].cost = backgroundCount, [3].unlockLevel = backgrounds,
    // [3].unlockPLevel = backgroundLookupCount, [4].cost = backgroundLookup.
    void Load_EmblemSet()
    {
        static uint Layer(int index, int member) => (uint)(L.EmblemSet.layers + index * L.EmblemLayer.Size + member);

        if (!Load_Stream(true, varEmblemSet, 0x3c))
            return;
        uint set = varEmblemSet;
        DB_PushStreamPos(5);
        if (U32(set + Layer(0, L.EmblemLayer.cost)) != 0)
        {
            varEmblemLayer = (g_streamPos + 3) & 0xfffffffc;
            W32(set + Layer(0, L.EmblemLayer.cost), varEmblemLayer);
            g_streamPos = varEmblemLayer;
            Load_Stream(true, varEmblemLayer, I32(set + L.EmblemSet.layerCount) * 0xc);
            set = varEmblemSet;
        }
        if (U32(set + Layer(0, L.EmblemLayer.unlockPLevel)) != 0)
        {
            varEmblemCategory = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemCategory;
            W32(set + Layer(0, L.EmblemLayer.unlockPLevel), varEmblemCategory);
            Load_EmblemCategoryArray(I32(set + Layer(0, L.EmblemLayer.unlockLevel)));
            set = varEmblemSet;
        }
        if (U32(set + Layer(1, L.EmblemLayer.unlockLevel)) != 0)
        {
            varEmblemIconType = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemIconType;
            W32(set + Layer(1, L.EmblemLayer.unlockLevel), varEmblemIconType);
            Load_EmblemIconTypeArray(I32(set + Layer(1, L.EmblemLayer.cost)));
            set = varEmblemSet;
        }
        if (U32(set + Layer(2, L.EmblemLayer.cost)) != 0)
        {
            varEmblemBGCategory = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemBGCategory;
            W32(set + Layer(2, L.EmblemLayer.cost), varEmblemBGCategory);
            // Retail passes layers[1].cost (offset 0x14, the icon-type count) as the background-category count.
            Load_EmblemBGCategoryArray(I32(set + Layer(1, L.EmblemLayer.cost)));
            set = varEmblemSet;
        }
        if (U32(set + Layer(2, L.EmblemLayer.unlockPLevel)) != 0)
        {
            varEmblemIcon = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemIcon;
            W32(set + Layer(2, L.EmblemLayer.unlockPLevel), varEmblemIcon);
            Load_EmblemIconArray(I32(set + Layer(2, L.EmblemLayer.unlockLevel)));
            set = varEmblemSet;
        }
        if (U32(set + Layer(3, L.EmblemLayer.unlockLevel)) != 0)
        {
            varEmblemBackground = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemBackground;
            W32(set + Layer(3, L.EmblemLayer.unlockLevel), varEmblemBackground);
            Load_EmblemBackgroundArray(I32(set + Layer(3, L.EmblemLayer.cost)));
            set = varEmblemSet;
        }
        if (U32(set + Layer(4, L.EmblemLayer.cost)) != 0)
        {
            varshort = (g_streamPos + 1) & 0xfffffffe;
            W32(set + Layer(4, L.EmblemLayer.cost), varshort);
            g_streamPos = varshort;
            Load_Stream(true, varshort, I32(set + Layer(3, L.EmblemLayer.unlockPLevel)) * 2);
        }
        DB_PopStreamPos();
    }

    // ===== 00522630: Load_EmblemSetPtr =====
    void Load_EmblemSetPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varEmblemSetPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varEmblemSetPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varEmblemSet = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varEmblemSet;
            W32(varEmblemSetPtr, varEmblemSet);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_EmblemSet();
            W32(varEmblemSetPtr, DB_AddXAsset(XAssetType.EmblemSet, U32(varEmblemSetPtr)));
            if (inserted != 0)
                W32(inserted, U32(varEmblemSetPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c340: Load_enumDvarDef_ptr =====
    void Load_enumDvarDef_ptr()
    {
        if (U32(varenumDvarDef_ptr) != 0)
        {
            varenumDvarDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varenumDvarDef_t;
            W32(varenumDvarDef_ptr, varenumDvarDef_t);
            Load_enumDvarDef_t();
        }
    }

    // ===== 0051c290: Load_enumDvarDef_t =====
    void Load_enumDvarDef_t()
    {
        if (!Load_Stream(true, varenumDvarDef_t, L.enumDvarDef_s.Size))
            return;
        varXString = varenumDvarDef_t + L.enumDvarDef_s.enumDvarName;
        Load_XString();
    }

    // ===== 0051b7e0: Load_expressionRpnArray =====
    void Load_expressionRpnArray(int count)
    {
        if (!Load_Stream(true, varexpressionRpn, count * L.expressionRpn.Size) || count <= 0)
            return;
        uint data = varexpressionRpn + L.expressionRpn.data;
        uint rpn = varexpressionRpn;
        for (; count > 0; --count, rpn += L.expressionRpn.Size, data += L.expressionRpn.Size)
        {
            varexpressionRpnDataUnion = data;
            varexpressionRpn = rpn;
            if (I32(rpn + L.expressionRpn.type) != 0)
                continue;
            uint operand = data + L.expressionRpnDataUnion.constant;
            int dataType = I32(operand + L.Operand.dataType);
            varoperandInternalDataUnion = operand + L.Operand.internals;
            varOperand = data;
            // VAL_INT = 0, VAL_FLOAT = 1, VAL_STRING = 2.
            if (dataType != 0 && dataType != 1 && dataType == 2)
            {
                varXString = varoperandInternalDataUnion;
                Load_XString();
            }
        }
    }

    // ===== 0051b860: Load_ExpressionStatement =====
    void Load_ExpressionStatement()
    {
        varXString = varExpressionStatement + L.ExpressionStatement.filename;
        Load_XString();
        uint statement = varExpressionStatement;
        uint rpn = U32(varExpressionStatement + L.ExpressionStatement.rpn);
        if (rpn == 0)
            return;
        if (rpn == 0xffffffff)
        {
            varexpressionRpn = (g_streamPos + 3) & 0xfffffffc;
            W32(varExpressionStatement + L.ExpressionStatement.rpn, varexpressionRpn);
            g_streamPos = varexpressionRpn;
            Load_expressionRpnArray(I32(statement + L.ExpressionStatement.numRpn));
            return;
        }
        W32(varExpressionStatement + L.ExpressionStatement.rpn, DB_ConvertOffsetToPointer(rpn));
    }

    // ===== 0051fee0: Load_flameTable =====
    void Load_flameTable()
    {
        if (!Load_Stream(true, varflameTable, L.flameTable.Size))
            return;
        varXString = varflameTable + L.flameTable.name;
        Load_XString();
        varMaterialHandle = varflameTable + L.flameTable.fire;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.smoke;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.heat;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.drips;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.streamFuel;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.streamFuel2;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.streamFlame;
        Load_MaterialHandle(false);
        varMaterialHandle = varflameTable + L.flameTable.streamFlame2;
        Load_MaterialHandle(false);
        varXString = varflameTable + L.flameTable.flameOffLoopSound;
        Load_XString();
        varXString = varflameTable + L.flameTable.flameIgniteSound;
        Load_XString();
        varXString = varflameTable + L.flameTable.flameOnLoopSound;
        Load_XString();
        varXString = varflameTable + L.flameTable.flameCooldownSound;
        Load_XString();
    }

    // ===== 0051ca50: Load_focusDefData_t =====
    void Load_focusDefData_t()
    {
        int type = I32(varitemDef_t + L.itemDef_s.type);
        if (type == 4)
        {
            varlistBoxDef_ptr = varfocusDefData_t + L.focusDefData_t.listBox;
            if (U32(varfocusDefData_t + L.focusDefData_t.listBox) != 0)
            {
                varlistBoxDef_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varlistBoxDef_t;
                W32(varfocusDefData_t + L.focusDefData_t.listBox, varlistBoxDef_t);
                Load_listBoxDef_t();
            }
        }
        else if (type == 10)
        {
            varmultiDef_ptr = varfocusDefData_t + L.focusDefData_t.multi;
            if (U32(varfocusDefData_t + L.focusDefData_t.listBox) != 0)
            {
                varmultiDef_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varmultiDef_t;
                W32(varfocusDefData_t + L.focusDefData_t.multi, varmultiDef_t);
                Load_multiDef_t();
            }
        }
        else if (type == 0x16)
        {
            varprofileMultiDef_ptr = varfocusDefData_t + L.focusDefData_t.profileMulti;
            Load_profileMultiDef_ptr();
        }
        else if (type == 5 || type == 0xd || type == 7 || type == 0xe || type == 0x1e || type == 9 || type == 0xc
            || type == 0x10 || type == 8)
        {
            vareditFieldDef_ptr = varfocusDefData_t + L.focusDefData_t.editField;
            Load_editFieldDef_ptr();
        }
        else if (type == 0xb)
        {
            varenumDvarDef_ptr = varfocusDefData_t + L.focusDefData_t.enumDvar;
            Load_enumDvarDef_ptr();
        }
    }

    // ===== 0051cc70: Load_focusItemDef_ptr =====
    void Load_focusItemDef_ptr()
    {
        if (U32(varfocusItemDef_ptr) != 0)
        {
            varfocusItemDef_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varfocusItemDef_t;
            W32(varfocusItemDef_ptr, varfocusItemDef_t);
            Load_focusItemDef_t();
        }
    }

    // ===== 0051cb40: Load_focusItemDef_t =====
    void Load_focusItemDef_t()
    {
        if (!Load_Stream(true, varfocusItemDef_t, L.focusItemDef_s.Size))
            return;
        varXString = varfocusItemDef_t + L.focusItemDef_s.mouseEnterText;
        Load_XString();
        varXString = varfocusItemDef_t + L.focusItemDef_s.mouseExitText;
        Load_XString();
        varXString = varfocusItemDef_t + L.focusItemDef_s.mouseEnter;
        Load_XString();
        varXString = varfocusItemDef_t + L.focusItemDef_s.mouseExit;
        Load_XString();
        if (U32(varfocusItemDef_t + L.focusItemDef_s.onKey) != 0)
        {
            varItemKeyHandler = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varItemKeyHandler;
            W32(varfocusItemDef_t + L.focusItemDef_s.onKey, varItemKeyHandler);
            Load_ItemKeyHandler(true);
        }
        varfocusDefData_t = varfocusItemDef_t + L.focusItemDef_s.focusTypeData;
        Load_focusDefData_t();
    }

    // ===== 005270c0: Load_Font =====
    void Load_Font()
    {
        if (!Load_Stream(true, varFont, L.Font_s.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFont + L.Font_s.fontName;
        Load_XString();
        varMaterialHandle = varFont + L.Font_s.material;
        Load_MaterialHandle(false);
        varMaterialHandle = varFont + L.Font_s.glowMaterial;
        Load_MaterialHandle(false);
        uint font = varFont;
        uint glyphs = U32(varFont + L.Font_s.glyphs);
        if (glyphs != 0)
        {
            if (glyphs == 0xffffffff)
            {
                varGlyph = (g_streamPos + 3) & 0xfffffffc;
                W32(varFont + L.Font_s.glyphs, varGlyph);
                g_streamPos = varGlyph;
                Load_Stream(true, varGlyph, I32(font + L.Font_s.glyphCount) * 0x18);
                font = varFont;
            }
            else
                W32(varFont + L.Font_s.glyphs, DB_ConvertOffsetToPointer(glyphs));
        }
        uint kerning = U32(font + L.Font_s.kerningPairs);
        if (kerning != 0)
        {
            if (kerning == 0xffffffff)
            {
                varKerningPairs = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varKerningPairs;
                W32(font + L.Font_s.kerningPairs, varKerningPairs);
                Load_Stream(true, varKerningPairs, I32(font + L.Font_s.kerningPairsCount) * 8);
                DB_PopStreamPos();
                return;
            }
            W32(font + L.Font_s.kerningPairs, DB_ConvertOffsetToPointer(kerning));
        }
        DB_PopStreamPos();
    }

    // ===== 00527270: Load_FontHandle =====
    void Load_FontHandle()
    {
        DB_PushStreamPos(0);
        uint value = U32(varFontHandle);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varFontHandle, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varFont = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varFont;
            W32(varFontHandle, varFont);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_Font();
            W32(varFontHandle, DB_AddXAsset(XAssetType.Font, U32(varFontHandle)));
            if (inserted != 0)
                W32(inserted, U32(varFontHandle));
        }
        DB_PopStreamPos();
    }

    // ===== 00527420: Load_FontIcon =====
    void Load_FontIcon()
    {
        if (!Load_Stream(true, varFontIcon, L.FontIcon.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varFontIcon + L.FontIcon.name;
        Load_XString();
        uint icon = varFontIcon;
        uint entries = U32(varFontIcon + L.FontIcon.fontIconEntry);
        if (entries != 0)
        {
            if (entries == 0xffffffff)
            {
                varFontIconEntry = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFontIconEntry;
                W32(varFontIcon + L.FontIcon.fontIconEntry, varFontIconEntry);
                Load_FontIconEntryArray(I32(icon + L.FontIcon.numEntries));
                icon = varFontIcon;
            }
            else
                W32(varFontIcon + L.FontIcon.fontIconEntry, DB_ConvertOffsetToPointer(entries));
        }
        uint aliases = U32(icon + L.FontIcon.fontIconAlias);
        if (aliases != 0)
        {
            if (aliases == 0xffffffff)
            {
                varFontIconAlias = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varFontIconAlias;
                W32(icon + L.FontIcon.fontIconAlias, varFontIconAlias);
                Load_Stream(true, varFontIconAlias, I32(icon + L.FontIcon.numAliasEntries) * 8);
                DB_PopStreamPos();
                return;
            }
            W32(icon + L.FontIcon.fontIconAlias, DB_ConvertOffsetToPointer(aliases));
        }
        DB_PopStreamPos();
    }
}
