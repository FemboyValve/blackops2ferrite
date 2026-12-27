namespace T6.Content.Loader;

// DB_FreeUnusedResources (server 0x0052e220, CIL40:1890) and the Mark_* walk it runs (db_load.obj, server
// 0x00514b70..0x00527bf0, Engine/Modules/db_load.obj_31295a81/source_part06.cpp and source_part07.cpp): every asset of a
// loaded zone marks the assets it points at in use (DB_GetXAsset); every default stub (zone 0) left unmarked is then
// freed, and every marked one gets its name re-homed in script-string storage. DB_LoadXAssets runs it after it has
// unloaded zones and before it frees their memory, so the stubs DB_UnloadXZoneInternal made from the unloaded zone's
// assets survive exactly while a loaded asset still references them.
// PORT-OMITTED: the script-string reference marking the walk also does (the gScrMemTreePub refcount; this port keeps
// script strings for the database's lifetime), and with it the Mark_* bodies that only mark script strings
// (Mark_PathData / Mark_pathnode_constant_t, the XAnimParts names and notifies, Mark_ScriptStringArray).
public sealed partial class XAssetDatabase
{
    readonly HashSet<uint> inuseCache_ = [];
    bool inuseCacheEnabled_;

    /// <summary>DB_FreeUnusedResources(param_1); g_gump_flush (the argument) is 1 only inside DB_FlushGump(s).</summary>
    void FreeUnusedResources(bool gumpFlush)
    {
        if (!gumpFlush)
        {
            // SL_TransferSystem: PORT-OMITTED (script strings).
            inuseCache_.Clear();
            inuseCacheEnabled_ = true;
            for (int b = 0; b < HashTableSize; ++b)
            {
                for (int i = hashTable_[b]; i != 0; i = entries_[i]!.NextHash)
                {
                    var e = entries_[i]!;
                    if (e.ZoneIndex != 0)
                        MarkEntry(e);
                }
            }
            inuseCache_.Clear();
            inuseCacheEnabled_ = false;
        }
        for (int b = 0; b < HashTableSize; ++b)
        {
            int prev = 0;
            int current = hashTable_[b];
            while (current != 0)
            {
                var e = entries_[current]!;
                if (e.ZoneIndex == 0 && !e.InUse)
                {
                    --DefaultAssetCount;
                    int next = e.NextHash;
                    if (prev == 0)
                        hashTable_[b] = next;
                    else
                        entries_[prev]!.NextHash = next;
                    // With param_1 set, unused material and technique-set stubs are unlinked but not freed.
                    if (!gumpFlush || (e.Type != XAssetType.Material && e.Type != XAssetType.TechniqueSet))
                        FreeXAssetEntry(current);
                    current = next;
                    continue;
                }
                if (e.ZoneIndex == 0)
                {
                    // SL_GetStringOfSize(name) + DB_XAssetSetNameHandler: the stub's name moves to script-string
                    // storage (it pointed into the unloaded zone's memory).
                    SetName(e.Type, e.Header, ScriptStringStorage(AssetName(e.Type, e.Header)));
                }
                prev = current;
                current = e.NextHash;
            }
        }
        // SL_ShutdownSystem(8): PORT-OMITTED (script strings).
    }

    // The per-type dispatch of DB_FreeUnusedResources' first loop (CIL40:1929-2104): varXAssetHeader = &entry.header.
    void MarkEntry(Entry e)
    {
        uint header = e.Header;
        switch (e.Type)
        {
            case XAssetType.PhysPreset:
                if (header != 0)
                    GetXAsset(XAssetType.PhysPreset, header);
                break;
            case XAssetType.PhysConstraints:
                if (header != 0)
                {
                    GetXAsset(XAssetType.PhysConstraints, header);
                    MarkPhysConstraintArray(header + L.PhysConstraints.data, 0x10);
                }
                break;
            case XAssetType.DestructibleDef:
                if (header != 0)
                {
                    GetXAsset(XAssetType.DestructibleDef, header);
                    MarkDestructibleDef(header);
                }
                break;
            case XAssetType.XAnimParts:
                MarkXAnimPartsPtr(header);
                break;
            case XAssetType.XModel:
                if (header != 0)
                {
                    GetXAsset(XAssetType.XModel, header);
                    MarkXModel(header);
                }
                break;
            case XAssetType.Material: MarkMaterialHandle(header); break;
            case XAssetType.TechniqueSet: MarkSimple(XAssetType.TechniqueSet, header); break;
            case XAssetType.Image: MarkSimple(XAssetType.Image, header); break;
            case XAssetType.Sound: MarkSimple(XAssetType.Sound, header); break;
            case XAssetType.SoundPatch: MarkSimple(XAssetType.SoundPatch, header); break;
            case XAssetType.ClipMap or XAssetType.ClipMapPvs: MarkClipMapPtr(header); break;
            case XAssetType.ComWorld: MarkSimple(XAssetType.ComWorld, header); break;
            // Mark_GameWorldSpPtr / Mark_GameWorldMpPtr: DB_GetXAsset, then Mark_PathData (script strings only).
            case XAssetType.GameWorldSp: MarkSimple(XAssetType.GameWorldSp, header); break;
            case XAssetType.GameWorldMp: MarkSimple(XAssetType.GameWorldMp, header); break;
            case XAssetType.MapEnts: MarkSimple(XAssetType.MapEnts, header); break;
            case XAssetType.GfxWorld: MarkGfxWorldPtr(header); break;
            case XAssetType.LightDef: MarkGfxLightDefPtr(header); break;
            case XAssetType.Font: MarkFontHandle(header); break;
            case XAssetType.FontIcon: MarkFontIconHandle(header); break;
            case XAssetType.MenuList: MarkMenuListPtr(header); break;
            case XAssetType.Menu: MarkMenuDefPtr(header); break;
            case XAssetType.LocalizeEntry: MarkSimple(XAssetType.LocalizeEntry, header); break;
            case XAssetType.Weapon: MarkWeaponVariantDefPtr(header); break;
            case XAssetType.Attachment: MarkSimple(XAssetType.Attachment, header); break;
            case XAssetType.AttachmentUnique: MarkWeaponAttachmentUniquePtr(header); break;
            case XAssetType.WeaponCamo: MarkWeaponCamoPtr(header); break;
            case XAssetType.SndDriverGlobals: MarkSimple(XAssetType.SndDriverGlobals, header); break;
            case XAssetType.Fx: MarkFxEffectDefHandle(header); break;
            case XAssetType.ImpactFx: MarkFxImpactTablePtr(header); break;
            case XAssetType.RawFile: MarkSimple(XAssetType.RawFile, header); break;
            case XAssetType.StringTable: MarkSimple(XAssetType.StringTable, header); break;
            case XAssetType.Leaderboard: MarkSimple(XAssetType.Leaderboard, header); break;
            case XAssetType.XGlobals: MarkSimple(XAssetType.XGlobals, header); break;
            case XAssetType.Ddl: MarkSimple(XAssetType.Ddl, header); break;
            case XAssetType.Glasses: MarkGlassesPtr(header); break;
            case XAssetType.EmblemSet: MarkEmblemSetPtr(header); break;
            case XAssetType.ScriptParseTree: MarkSimple(XAssetType.ScriptParseTree, header); break;
            case XAssetType.KeyValuePairs: MarkSimple(XAssetType.KeyValuePairs, header); break;
            case XAssetType.VehicleDef: MarkVehicleDefPtr(header); break;
            case XAssetType.MemoryBlock: MarkSimple(XAssetType.MemoryBlock, header); break;
            case XAssetType.AddonMapEnts: MarkSimple(XAssetType.AddonMapEnts, header); break;
            case XAssetType.Tracer: MarkTracerDefPtr(header); break;
            case XAssetType.SkinnedVerts: MarkSimple(XAssetType.SkinnedVerts, header); break;
            case XAssetType.Qdb: MarkSimple(XAssetType.Qdb, header); break;
            case XAssetType.Slug: MarkSimple(XAssetType.Slug, header); break;
            case XAssetType.FootstepTable: MarkSimple(XAssetType.FootstepTable, header); break;
            case XAssetType.FootstepFxTable: MarkFootstepFxTableDefPtr(header); break;
            case XAssetType.ZBarrier: MarkZBarrierDefPtr(header); break;
        }
    }

    /// <summary>
    /// DB_GetXAsset (server 0x0052aa30, CIL40): the hash entry of that type whose header is <paramref name="header"/>
    /// (looked up by the name read through the header) is marked in use. s_inuseCache skips headers already marked.
    /// </summary>
    void GetXAsset(XAssetType type, uint header)
    {
        if (inuseCacheEnabled_ && inuseCache_.Contains(header))
            return;
        if (!TryReadName(type, header, out string name))
            return;
        int bucket = (int)(HashForName(name, type) % HashTableSize);
        for (int i = hashTable_[bucket]; i != 0; i = entries_[i]!.NextHash)
        {
            var e = entries_[i]!;
            if (e.Type != type || e.Header != header)
                continue;
            e.InUse = true;
            if (inuseCacheEnabled_)
                inuseCache_.Add(header);
            return;
        }
    }

    uint P(uint address) => Memory.U32(address);

    // Every Mark_*Ptr / Mark_*Handle whose only body is DB_GetXAsset of the pointed asset.
    void MarkSimple(XAssetType type, uint header)
    {
        if (header != 0)
            GetXAsset(type, header);
    }

    // ===== 0051b0a0: Mark_clipMap_ptr / 0051aff0: Mark_clipMap_t =====
    void MarkClipMapPtr(uint clipMap)
    {
        if (clipMap == 0)
            return;
        GetXAsset(XAssetType.ClipMapPvs, clipMap);
        if (P(clipMap + L.clipMap_t.staticModelList) != 0)
        {
            // Mark_cStaticModel_tArray (0051af40).
            uint model = P(clipMap + L.clipMap_t.staticModelList);
            for (int n = Memory.I32(clipMap + L.clipMap_t.numStaticModels); n > 0; --n, model += L.cStaticModel_s.Size)
                MarkXModelPtr(P(model + L.cStaticModel_s.xmodel));
        }
        MarkSimple(XAssetType.MapEnts, P(clipMap + L.clipMap_t.mapEnts));
        for (int list = 0; list < 2; ++list)
        {
            uint defs = P(clipMap + L.clipMap_t.dynEntDefList + (uint)list * 4);
            if (defs != 0)
                MarkDynEntityDefArray(defs, Memory.U16(clipMap + L.clipMap_t.dynEntCount + (uint)list * 2));
        }
        if (P(clipMap + L.clipMap_t.constraints) != 0)
            MarkPhysConstraintArray(P(clipMap + L.clipMap_t.constraints), Memory.I32(clipMap + L.clipMap_t.num_constraints));
    }

    // ===== 00519750: Mark_DynEntityDefArray =====
    void MarkDynEntityDefArray(uint def, int count)
    {
        for (; count > 0; --count, def += L.DynEntityDef.Size)
        {
            MarkXModelPtr(P(def + L.DynEntityDef.xModel));
            MarkXModelPtr(P(def + L.DynEntityDef.destroyedxModel));
            MarkFxEffectDefHandle(P(def + L.DynEntityDef.destroyFx));
            uint pieces = P(def + L.DynEntityDef.destroyPieces);
            if (pieces != 0 && P(pieces + L.XModelPieces.pieces) != 0)
            {
                // Mark_XModelPieceArray (005182c0).
                uint piece = P(pieces + L.XModelPieces.pieces);
                for (int n = Memory.I32(pieces + L.XModelPieces.numpieces); n > 0; --n, piece += L.XModelPiece.Size)
                    MarkXModelPtr(P(piece + L.XModelPiece.model));
            }
            MarkSimple(XAssetType.PhysPreset, P(def + L.DynEntityDef.physPreset));
        }
    }

    // ===== 0051eb20: Mark_DestructibleDef =====
    void MarkDestructibleDef(uint def)
    {
        MarkXModelPtr(P(def + L.DestructibleDef.model));
        MarkXModelPtr(P(def + L.DestructibleDef.pristineModel));
        uint piece = P(def + L.DestructibleDef.pieces);
        if (piece == 0)
            return;
        // Mark_DestructiblePieceArray (0051ea40).
        for (int n = Memory.I32(def + L.DestructibleDef.numPieces); n > 0; --n, piece += L.DestructiblePiece.Size)
        {
            // Mark_DestructibleStageArray (0051e940): five stages; spawnModel[3]; physPreset.
            uint stage = piece + L.DestructiblePiece.stages;
            for (int s = 0; s < 5; ++s, stage += L.DestructibleStage.Size)
            {
                MarkFxEffectDefHandle(P(stage + L.DestructibleStage.breakEffect));
                for (int m = 0; m < 3; ++m)
                    MarkXModelPtr(P(stage + L.DestructibleStage.spawnModel + (uint)m * 4));
                MarkSimple(XAssetType.PhysPreset, P(stage + L.DestructibleStage.physPreset));
            }
            uint constraints = P(piece + L.DestructiblePiece.physConstraints);
            if (constraints != 0)
            {
                GetXAsset(XAssetType.PhysConstraints, constraints);
                MarkPhysConstraintArray(constraints + L.PhysConstraints.data, 0x10);
            }
            MarkFxEffectDefHandle(P(piece + L.DestructiblePiece.burnEffect));
        }
    }

    // ===== 005174a0: Mark_PhysConstraintArray =====
    void MarkPhysConstraintArray(uint constraint, int count)
    {
        for (; count > 0; --count, constraint += L.PhysConstraint.Size)
            MarkMaterialHandle(P(constraint + L.PhysConstraint.material));
    }

    // ===== 00514bd0: Mark_XAnimPartsPtr (the names and notifies it walks are script strings) =====
    void MarkXAnimPartsPtr(uint parts) => MarkSimple(XAssetType.XAnimParts, parts);

    // ===== 00518250: Mark_XModelPtr / 005181a0: Mark_XModel =====
    void MarkXModelPtr(uint model)
    {
        if (model == 0)
            return;
        GetXAsset(XAssetType.XModel, model);
        MarkXModel(model);
    }

    void MarkXModel(uint model)
    {
        if (P(model + L.XModel.materialHandles) != 0)
            MarkMaterialHandleArray(P(model + L.XModel.materialHandles), Memory.U8(model + L.XModel.numsurfs));
        MarkSimple(XAssetType.PhysPreset, P(model + L.XModel.physPreset));
        uint constraints = P(model + L.XModel.physConstraints);
        if (constraints != 0)
        {
            GetXAsset(XAssetType.PhysConstraints, constraints);
            MarkPhysConstraintArray(constraints + L.PhysConstraints.data, 0x10);
        }
    }

    // ===== 00518280: Mark_XModelPtrArray =====
    void MarkXModelPtrArray(uint slots, int count)
    {
        for (; count > 0; --count, slots += 4)
            MarkXModelPtr(P(slots));
    }

    // ===== 00516c00: Mark_MaterialHandle / 00516b80: Mark_Material =====
    void MarkMaterialHandle(uint material)
    {
        if (material == 0)
            return;
        GetXAsset(XAssetType.Material, material);
        MarkMaterial(material);
    }

    void MarkMaterial(uint material)
    {
        MarkSimple(XAssetType.TechniqueSet, P(material + L.Material.field8_0x5c));
        uint def = P(material + L.Material.textureTable);
        if (def != 0)
        {
            // Mark_MaterialTextureDefArray (00516b00).
            for (int n = Memory.U8(material + L.Material.textureCount); n > 0; --n, def += L.MaterialTextureDef.Size)
                MarkSimple(XAssetType.Image, P(def + L.MaterialTextureDef.image));
        }
        MarkMaterialHandle(P(material + L.Material.thermalMaterial));
    }

    // ===== 00516c30: Mark_MaterialHandleArray =====
    void MarkMaterialHandleArray(uint slots, int count)
    {
        for (; count > 0; --count, slots += 4)
            MarkMaterialHandle(P(slots));
    }

    // ===== 005193e0: Mark_FxEffectDefHandle / 005195d0: Mark_FxEffectDef =====
    void MarkFxEffectDefHandle(uint fx)
    {
        if (fx == 0)
            return;
        GetXAsset(XAssetType.Fx, fx);
        uint elem = P(fx + L.FxEffectDef.field9_0x1c);
        if (elem == 0)
            return;
        int count = Memory.I16(fx + L.FxEffectDef.elemDefCountEmission) + Memory.I16(fx + L.FxEffectDef.elemDefCountOneShot) +
            Memory.I16(fx + L.FxEffectDef.elemDefCountLooping);
        for (; count > 0; --count, elem += L.FxElemDef.Size)
            MarkFxElemDefVisuals(elem);
    }

    // ===== 00519560: Mark_FxElemDefVisuals (+ 00519410 / 00519470 / 005194e0) =====
    void MarkFxElemDefVisuals(uint elem)
    {
        byte elemType = Memory.U8(elem + L.FxElemDef.elemType);
        int visualCount = Memory.U8(elem + L.FxElemDef.visualCount);
        uint visuals = elem + L.FxElemDef.visuals;
        if (elemType == 11)
        {
            uint marks = P(visuals + L.FxElemDefVisuals.markArray);
            // Mark_FxElemMarkVisualsArray: materials[2] per entry.
            for (int n = marks == 0 ? 0 : visualCount; n > 0; --n, marks += L.FxElemMarkVisuals.Size)
            {
                MarkMaterialHandle(P(marks + L.FxElemMarkVisuals.materials));
                MarkMaterialHandle(P(marks + L.FxElemMarkVisuals.materials + 4));
            }
            return;
        }
        if (visualCount < 2)
        {
            MarkFxElemVisuals(elemType, visuals + L.FxElemDefVisuals.instance);
            return;
        }
        uint array = P(visuals + L.FxElemDefVisuals.array);
        for (int n = array == 0 ? 0 : visualCount; n > 0; --n, array += L.FxElemVisuals.Size)
            MarkFxElemVisuals(elemType, array);
    }

    // Mark_FxElemVisuals: 7 model, 9 light def, 8/10/12 nothing, every other type a material.
    void MarkFxElemVisuals(byte elemType, uint visual)
    {
        switch (elemType)
        {
            case 7:
                MarkXModelPtr(P(visual + L.FxElemVisuals.model));
                break;
            case 8 or 10 or 12:
                break;
            case 9:
                MarkGfxLightDefPtr(P(visual + L.FxElemVisuals.lightDef));
                break;
            default:
                MarkMaterialHandle(P(visual + L.FxElemVisuals.material));
                break;
        }
    }

    // ===== 0051e1a0: Mark_FxImpactTablePtr / 0051e100: Mark_FxImpactEntryArray =====
    void MarkFxImpactTablePtr(uint table)
    {
        if (table == 0)
            return;
        GetXAsset(XAssetType.ImpactFx, table);
        uint entry = P(table + L.FxImpactTable.table);
        if (entry == 0)
            return;
        for (int n = 0; n < 0x15; ++n, entry += L.FxImpactEntry.Size)
        {
            for (int k = 0; k < 0x20; ++k)
                MarkFxEffectDefHandle(P(entry + L.FxImpactEntry.nonflesh + (uint)k * 4));
            for (int k = 0; k < 4; ++k)
                MarkFxEffectDefHandle(P(entry + L.FxImpactEntry.flesh + (uint)k * 4));
        }
    }

    // ===== 00516ec0: Mark_GfxLightDefPtr =====
    void MarkGfxLightDefPtr(uint lightDef)
    {
        if (lightDef == 0)
            return;
        GetXAsset(XAssetType.LightDef, lightDef);
        MarkSimple(XAssetType.Image, P(lightDef + L.GfxLightDef.attenuation + L.GfxLightImage.image));
    }

    // ===== 00527090: Mark_GfxWorldPtr / 00526ed0: Mark_GfxWorld =====
    void MarkGfxWorldPtr(uint world)
    {
        if (world == 0)
            return;
        GetXAsset(XAssetType.GfxWorld, world);
        uint sunLight = P(world + L.GfxWorld.sunLight);
        if (sunLight != 0)
            MarkGfxLightDefPtr(P(sunLight + L.GfxLight.def));
        uint draw = world + L.GfxWorld.draw;
        uint probe = P(draw + L.GfxWorldDraw.field1_0x4);
        if (probe != 0)
        {
            // Mark_GfxReflectionProbeArray (00524e50).
            for (int n = Memory.I32(draw + L.GfxWorldDraw.reflectionProbeCount); n > 0; --n, probe += L.GfxReflectionProbe.Size)
                MarkSimple(XAssetType.Image, P(probe + L.GfxReflectionProbe.reflectionImage));
        }
        uint lightmap = P(draw + L.GfxWorldDraw.field4_0x10);
        if (lightmap != 0)
        {
            // Mark_GfxLightmapArrayArray (00517020).
            for (int n = Memory.I32(draw + L.GfxWorldDraw.lightmapCount); n > 0; --n, lightmap += L.GfxLightmapArray.Size)
            {
                MarkSimple(XAssetType.Image, P(lightmap + L.GfxLightmapArray.primary));
                MarkSimple(XAssetType.Image, P(lightmap + L.GfxLightmapArray.secondary));
            }
        }
        uint memory = P(world + L.GfxWorld.materialMemory);
        if (memory != 0)
        {
            // Mark_MaterialMemoryArray (00526e80).
            for (int n = Memory.I32(world + L.GfxWorld.materialMemoryCount); n > 0; --n, memory += L.MaterialMemory.Size)
                MarkMaterialHandle(P(memory + L.MaterialMemory.material));
        }
        // Mark_sunflare_t (00524d60).
        MarkMaterialHandle(P(world + L.GfxWorld.sun + L.sunflare_t.spriteMaterial));
        MarkMaterialHandle(P(world + L.GfxWorld.sun + L.sunflare_t.flareMaterial));
        MarkSimple(XAssetType.Image, P(world + L.GfxWorld.outdoorImage));
        uint dpvs = world + L.GfxWorld.dpvs;
        uint surface = P(dpvs + L.GfxWorldDpvsStatic.surfaces);
        if (surface != 0)
        {
            // Mark_GfxSurfaceArray (00516fd0) over GfxWorld.surfaceCount.
            for (int n = Memory.I32(world + L.GfxWorld.surfaceCount); n > 0; --n, surface += L.GfxSurface.Size)
                MarkMaterialHandle(P(surface + L.GfxSurface.material));
        }
        uint inst = P(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        if (inst != 0)
        {
            // Mark_GfxStaticModelDrawInstArray (00524d10).
            for (int n = Memory.I32(dpvs + L.GfxWorldDpvsStatic.smodelCount); n > 0; --n, inst += L.GfxStaticModelDrawInst.Size)
                MarkXModelPtr(P(inst + L.GfxStaticModelDrawInst.model));
        }
        MarkMaterialHandle(P(world + L.GfxWorld.waterMaterial));
        MarkMaterialHandle(P(world + L.GfxWorld.coronaMaterial));
        MarkMaterialHandle(P(world + L.GfxWorld.ropeMaterial));
        MarkMaterialHandle(P(world + L.GfxWorld.lutMaterial));
    }

    // ===== 00527380: Mark_FontHandle / 00527320: Mark_Font =====
    void MarkFontHandle(uint font)
    {
        if (font == 0)
            return;
        GetXAsset(XAssetType.Font, font);
        MarkMaterialHandle(P(font + L.Font_s.material));
        MarkMaterialHandle(P(font + L.Font_s.glowMaterial));
    }

    // ===== 00527690: Mark_FontIconHandle / 00527640: Mark_FontIconEntryArray =====
    void MarkFontIconHandle(uint icon)
    {
        if (icon == 0)
            return;
        GetXAsset(XAssetType.FontIcon, icon);
        uint entry = P(icon + L.FontIcon.fontIconEntry);
        if (entry == 0)
            return;
        for (int n = Memory.I32(icon + L.FontIcon.numEntries); n > 0; --n, entry += L.FontIconEntry.Size)
            MarkMaterialHandle(P(entry + L.FontIconEntry.fontIconMaterialHandle));
    }

    // ===== 0051dcf0: Mark_MenuListPtr / 0051dcb0: Mark_menuDef_ptrArray =====
    void MarkMenuListPtr(uint list)
    {
        if (list == 0)
            return;
        GetXAsset(XAssetType.MenuList, list);
        uint menus = P(list + L.MenuList.menus);
        if (menus == 0)
            return;
        for (int n = Memory.I32(list + L.MenuList.menuCount); n > 0; --n, menus += 4)
            MarkMenuDefPtr(P(menus));
    }

    // ===== 0051dc80: Mark_menuDef_ptr / 0051dc20: Mark_menuDef_t =====
    void MarkMenuDefPtr(uint menu)
    {
        if (menu == 0)
            return;
        GetXAsset(XAssetType.Menu, menu);
        MarkMaterialHandle(P(menu + L.menuDef_t.window + L.windowDef_t.background));
        uint items = P(menu + L.menuDef_t.items);
        if (items == 0)
            return;
        // Mark_itemDef_ptrArray (0051dba0).
        for (int n = Memory.I32(menu + L.menuDef_t.itemCount); n > 0; --n, items += 4)
        {
            uint item = P(items);
            if (item == 0)
                continue;
            MarkMaterialHandle(P(item + L.itemDef_s.window + L.windowDef_t.background));
            MarkItemDefData(item);
        }
    }

    // ===== 0051daf0: Mark_itemDefData_t =====
    void MarkItemDefData(uint item)
    {
        int type = Memory.I32(item + L.itemDef_s.type);
        uint data = item + L.itemDef_s.typeData;
        if (type is 1 or 3 or 0xf or 0x12 or 0x14 or 4 or 10 or 0x16 or 5 or 0xe or 7 or 0xd or 9 or 0xc or 0x10 or 8 or 0xb)
        {
            uint text = P(data + L.itemDefData_t.textDef);
            if (text != 0)
                MarkTextDefData(type, text + L.textDef_s.textTypeData);
        }
        else if (type is 0x15 or 0x13)
        {
            MarkFocusItemDefPtr(type, P(data + L.itemDefData_t.blankButtonDef));
        }
    }

    // ===== 0051da50: Mark_textDefData_t =====
    void MarkTextDefData(int type, uint textTypeData)
    {
        if (type is 3 or 4 or 0x15 or 0x14 or 10 or 0x16 or 5 or 0xd or 7 or 0xe or 0x1e or 9 or 0xc or 0x10 or 8 or 0xb)
            MarkFocusItemDefPtr(type, P(textTypeData));
    }

    // ===== 0051da10: Mark_focusItemDef_ptr (item type 4: its list box, Mark_listBoxDef_t 0051d980) =====
    void MarkFocusItemDefPtr(int type, uint focus)
    {
        if (focus == 0 || type != 4)
            return;
        uint listBox = P(focus + L.focusItemDef_s.focusTypeData);
        if (listBox == 0)
            return;
        MarkMaterialHandle(P(listBox + L.listBoxDef_s.selectIcon));
        MarkMaterialHandle(P(listBox + L.listBoxDef_s.backgroundItemListbox));
        MarkMaterialHandle(P(listBox + L.listBoxDef_s.highlightTexture));
    }

    // ===== 00522220: Mark_WeaponVariantDefPtr / 005220f0: Mark_WeaponVariantDef =====
    void MarkWeaponVariantDefPtr(uint variant)
    {
        if (variant == 0)
            return;
        GetXAsset(XAssetType.Weapon, variant);
        if (P(variant + L.WeaponVariantDef.weapDef) != 0)
            MarkWeaponDef(P(variant + L.WeaponVariantDef.weapDef));
        uint attachments = P(variant + L.WeaponVariantDef.attachments);
        if (attachments != 0)
        {
            // Mark_WeaponAttachmentPtrArray (0051f6d0): 0x3f slots.
            for (int n = 0; n < 0x3f; ++n)
                MarkSimple(XAssetType.Attachment, P(attachments + (uint)n * 4));
        }
        uint uniques = P(variant + L.WeaponVariantDef.attachmentUniques);
        if (uniques != 0)
        {
            // Mark_WeaponAttachmentUniquePtrArray (0051fea0): 0x5f slots.
            for (int n = 0; n < 0x5f; ++n)
                MarkWeaponAttachmentUniquePtr(P(uniques + (uint)n * 4));
        }
        if (P(variant + L.WeaponVariantDef.attachViewModel) != 0)
            MarkXModelPtrArray(P(variant + L.WeaponVariantDef.attachViewModel), 8);
        if (P(variant + L.WeaponVariantDef.attachWorldModel) != 0)
            MarkXModelPtrArray(P(variant + L.WeaponVariantDef.attachWorldModel), 8);
        MarkMaterialHandle(P(variant + L.WeaponVariantDef.overlayMaterial));
        MarkMaterialHandle(P(variant + L.WeaponVariantDef.overlayMaterialLowRes));
        MarkMaterialHandle(P(variant + L.WeaponVariantDef.dpadIcon));
    }

    // ===== 005219e0: Mark_WeaponDef =====
    void MarkWeaponDef(uint def)
    {
        if (P(def + L.WeaponDef.gunXModel) != 0)
            MarkXModelPtrArray(P(def + L.WeaponDef.gunXModel), 0x10);
        MarkXModelPtr(P(def + L.WeaponDef.handXModel));
        foreach (int effect in (ReadOnlySpan<int>)[L.WeaponDef.viewFlashEffect, L.WeaponDef.worldFlashEffect,
                     L.WeaponDef.barrelCooldownEffect, L.WeaponDef.viewShellEjectEffect, L.WeaponDef.worldShellEjectEffect,
                     L.WeaponDef.viewLastShotEjectEffect, L.WeaponDef.worldLastShotEjectEffect])
            MarkFxEffectDefHandle(P(def + (uint)effect));
        MarkMaterialHandle(P(def + L.WeaponDef.reticleCenter));
        MarkMaterialHandle(P(def + L.WeaponDef.reticleSide));
        if (P(def + L.WeaponDef.worldModel) != 0)
            MarkXModelPtrArray(P(def + L.WeaponDef.worldModel), 0x10);
        MarkXModelPtr(P(def + L.WeaponDef.worldClipModel));
        MarkXModelPtr(P(def + L.WeaponDef.rocketModel));
        MarkXModelPtr(P(def + L.WeaponDef.mountedModel));
        MarkXModelPtr(P(def + L.WeaponDef.additionalMeleeModel));
        MarkMaterialHandle(P(def + L.WeaponDef.fireTypeIcon));
        MarkMaterialHandle(P(def + L.WeaponDef.hudIcon));
        MarkMaterialHandle(P(def + L.WeaponDef.ammoCounterIcon));
        MarkMaterialHandle(P(def + L.WeaponDef.killIcon));
        MarkMaterialHandle(P(def + L.WeaponDef.indicatorIcon));
        MarkXModelPtr(P(def + L.WeaponDef.projectileModel));
        foreach (int effect in (ReadOnlySpan<int>)[L.WeaponDef.projExplosionEffect, L.WeaponDef.projExplosionEffect2,
                     L.WeaponDef.projExplosionEffect3, L.WeaponDef.projExplosionEffect4, L.WeaponDef.projExplosionEffect5,
                     L.WeaponDef.projDudEffect, L.WeaponDef.projTrailEffect, L.WeaponDef.projIgnitionEffect])
            MarkFxEffectDefHandle(P(def + (uint)effect));
        MarkTracerDefPtr(P(def + L.WeaponDef.tracerType));
        MarkTracerDefPtr(P(def + L.WeaponDef.enemyTracerType));
        if (P(def + L.WeaponDef.flameTableFirstPersonPtr) != 0)
            MarkFlameTable(P(def + L.WeaponDef.flameTableFirstPersonPtr));
        if (P(def + L.WeaponDef.flameTableThirdPersonPtr) != 0)
            MarkFlameTable(P(def + L.WeaponDef.flameTableThirdPersonPtr));
        foreach (int effect in (ReadOnlySpan<int>)[L.WeaponDef.tagFx_preparationEffect, L.WeaponDef.tagFlash_preparationEffect,
                     L.WeaponDef.meleeSwipeEffect, L.WeaponDef.meleeImpactEffect, L.WeaponDef.meleeImpactNoBloodEffect])
            MarkFxEffectDefHandle(P(def + (uint)effect));
        MarkWeaponCamoPtr(P(def + L.WeaponDef.weaponCamo));
    }

    // ===== 00521870: Mark_flameTable =====
    void MarkFlameTable(uint table)
    {
        foreach (int material in (ReadOnlySpan<int>)[L.flameTable.fire, L.flameTable.smoke, L.flameTable.heat, L.flameTable.drips,
                     L.flameTable.streamFuel, L.flameTable.streamFuel2, L.flameTable.streamFlame, L.flameTable.streamFlame2])
            MarkMaterialHandle(P(table + (uint)material));
    }

    // ===== 0051fe70: Mark_WeaponAttachmentUniquePtr / 0051fc60: Mark_WeaponAttachmentUnique =====
    void MarkWeaponAttachmentUniquePtr(uint unique)
    {
        if (unique == 0)
            return;
        GetXAsset(XAssetType.AttachmentUnique, unique);
        MarkXModelPtr(P(unique + L.WeaponAttachmentUnique.viewModel));
        MarkXModelPtr(P(unique + L.WeaponAttachmentUnique.viewModelAdditional));
        MarkXModelPtr(P(unique + L.WeaponAttachmentUnique.viewModelADS));
        MarkXModelPtr(P(unique + L.WeaponAttachmentUnique.worldModel));
        MarkXModelPtr(P(unique + L.WeaponAttachmentUnique.worldModelAdditional));
        MarkWeaponCamoPtr(P(unique + L.WeaponAttachmentUnique.weaponCamo));
        MarkMaterialHandle(P(unique + L.WeaponAttachmentUnique.overlayMaterial));
        MarkMaterialHandle(P(unique + L.WeaponAttachmentUnique.overlayMaterialLowRes));
        MarkFxEffectDefHandle(P(unique + L.WeaponAttachmentUnique.viewFlashEffect));
        MarkFxEffectDefHandle(P(unique + L.WeaponAttachmentUnique.worldFlashEffect));
        MarkTracerDefPtr(P(unique + L.WeaponAttachmentUnique.tracerType));
        MarkTracerDefPtr(P(unique + L.WeaponAttachmentUnique.enemyTracerType));
    }

    // ===== 0051f490: Mark_WeaponCamoPtr / 0051f400: Mark_WeaponCamo =====
    void MarkWeaponCamoPtr(uint camo)
    {
        if (camo == 0)
            return;
        GetXAsset(XAssetType.WeaponCamo, camo);
        MarkSimple(XAssetType.Image, P(camo + L.WeaponCamo.solidBaseImage));
        MarkSimple(XAssetType.Image, P(camo + L.WeaponCamo.patternBaseImage));
        uint set = P(camo + L.WeaponCamo.camoSets);
        if (set != 0)
        {
            // Mark_WeaponCamoSetArray (0051f2f0).
            for (int n = Memory.I32(camo + L.WeaponCamo.numCamoSets); n > 0; --n, set += L.WeaponCamoSet.Size)
            {
                MarkSimple(XAssetType.Image, P(set + L.WeaponCamoSet.solidCamoImage));
                MarkSimple(XAssetType.Image, P(set + L.WeaponCamoSet.patternCamoImage));
            }
        }
        uint materialSet = P(camo + L.WeaponCamo.camoMaterials);
        if (materialSet == 0)
            return;
        // Mark_WeaponCamoMaterialSetArray (0051f3c0) / Mark_WeaponCamoMaterialArray (0051f360): both handle arrays
        // are walked with numBaseMaterials.
        for (int n = Memory.I32(camo + L.WeaponCamo.numCamoMaterials); n > 0; --n, materialSet += L.WeaponCamoMaterialSet.Size)
        {
            uint material = P(materialSet + L.WeaponCamoMaterialSet.materials);
            if (material == 0)
                continue;
            for (int m = Memory.I32(materialSet + L.WeaponCamoMaterialSet.numMaterials); m > 0; --m, material += L.WeaponCamoMaterial.Size)
            {
                int bases = Memory.U16(material + L.WeaponCamoMaterial.numBaseMaterials);
                if (P(material + L.WeaponCamoMaterial.baseMaterials) != 0)
                    MarkMaterialHandleArray(P(material + L.WeaponCamoMaterial.baseMaterials), bases);
                if (P(material + L.WeaponCamoMaterial.camoMaterials) != 0)
                    MarkMaterialHandleArray(P(material + L.WeaponCamoMaterial.camoMaterials), bases);
            }
        }
    }

    // ===== 0051ed70: Mark_TracerDefPtr =====
    void MarkTracerDefPtr(uint tracer)
    {
        if (tracer == 0)
            return;
        GetXAsset(XAssetType.Tracer, tracer);
        MarkMaterialHandle(P(tracer + L.TracerDef.material));
    }

    // ===== 005232d0: Mark_VehicleDefPtr / 00522ef0: Mark_VehicleDef =====
    void MarkVehicleDefPtr(uint vehicle)
    {
        if (vehicle == 0)
            return;
        GetXAsset(XAssetType.VehicleDef, vehicle);
        MarkXModelPtrArray(vehicle + L.VehicleDef.attachmentModels, 4);
        MarkXModelPtrArray(vehicle + L.VehicleDef.deathAttachmentModels, 4);
        MarkXModelPtr(P(vehicle + L.VehicleDef.model));
        MarkXModelPtr(P(vehicle + L.VehicleDef.viewModel));
        MarkXModelPtr(P(vehicle + L.VehicleDef.deathModel));
        MarkXModelPtr(P(vehicle + L.VehicleDef.enemyModel));
        MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.exhaustFx));
        for (int n = 0; n < 0x20; ++n)
            MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.treadFx + (uint)n * 4));
        MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.deathFx));
        for (int n = 0; n < 4; ++n)
            MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.lightFx + (uint)n * 4));
        MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.friendlyLightFx));
        MarkFxEffectDefHandle(P(vehicle + L.VehicleDef.enemyLightFx));
        MarkMaterialHandle(P(vehicle + L.VehicleDef.compassIconMaterial));
    }

    // ===== 00527bf0: Mark_GlassesPtr / 00527ba0: Mark_Glasses / 00527ac0: Mark_GlassDef =====
    void MarkGlassesPtr(uint glasses)
    {
        if (glasses == 0)
            return;
        GetXAsset(XAssetType.Glasses, glasses);
        uint glass = P(glasses + L.Glasses.glasses);
        if (glass == 0)
            return;
        for (int n = Memory.I32(glasses + L.Glasses.numGlasses); n > 0; --n, glass += L.Glass.Size)
        {
            uint def = P(glass + L.Glass.glassDef);
            if (def == 0)
                continue;
            MarkMaterialHandle(P(def + L.GlassDef.pristineMaterial));
            MarkMaterialHandle(P(def + L.GlassDef.crackedMaterial));
            MarkMaterialHandle(P(def + L.GlassDef.shardMaterial));
            MarkFxEffectDefHandle(P(def + L.GlassDef.crackEffect));
            MarkFxEffectDefHandle(P(def + L.GlassDef.shatterEffect));
        }
    }

    // ===== 00522770: Mark_EmblemSetPtr (the 0x3c zone form Load_EmblemSet streams) =====
    void MarkEmblemSetPtr(uint set)
    {
        if (set == 0)
            return;
        GetXAsset(XAssetType.EmblemSet, set);
        static uint Layer(int index, int member) => (uint)(L.EmblemSet.layers + index * L.EmblemLayer.Size + member);
        uint icon = P(set + Layer(2, L.EmblemLayer.unlockPLevel));
        if (icon != 0)
        {
            // Mark_EmblemIconArray (005226e0).
            for (int n = Memory.I32(set + Layer(2, L.EmblemLayer.unlockLevel)); n > 0; --n, icon += L.EmblemIcon.Size)
                MarkSimple(XAssetType.Image, P(icon + L.EmblemIcon.image));
        }
        uint background = P(set + Layer(3, L.EmblemLayer.unlockLevel));
        if (background != 0)
        {
            // Mark_EmblemBackgroundArray (00522720): the zone element is offsetof(mtxIndex) bytes.
            for (int n = Memory.I32(set + Layer(3, L.EmblemLayer.cost)); n > 0; --n, background += L.EmblemBackground.mtxIndex)
                MarkMaterialHandle(P(background + L.EmblemBackground.material));
        }
    }

    // ===== 0051e570: Mark_FootstepFXTableDefPtr / 0051e530: Mark_FootstepFXTableDef =====
    void MarkFootstepFxTableDefPtr(uint table)
    {
        if (table == 0)
            return;
        GetXAsset(XAssetType.FootstepFxTable, table);
        for (int n = 0; n < 0x20; ++n)
            MarkFxEffectDefHandle(P(table + L.FootstepFXTableDef.footstepFX + (uint)n * 4));
    }

    // ===== 0051b7b0: Mark_ZBarrierDefPtr / 0051b720: Mark_ZBarrierDef / 0051b5b0: Mark_ZBarrierBoardArray =====
    void MarkZBarrierDefPtr(uint barrier)
    {
        if (barrier == 0)
            return;
        GetXAsset(XAssetType.ZBarrier, barrier);
        uint board = barrier + L.ZBarrierDef.boards;
        for (int n = 0; n < 6; ++n, board += L.ZBarrierBoard.Size)
        {
            MarkXModelPtr(P(board + L.ZBarrierBoard.pBoardModel));
            MarkXModelPtr(P(board + L.ZBarrierBoard.pAlternateBoardModel));
            MarkXModelPtr(P(board + L.ZBarrierBoard.pUpgradedBoardModel));
            MarkFxEffectDefHandle(P(board + L.ZBarrierBoard.repairEffect1));
            MarkFxEffectDefHandle(P(board + L.ZBarrierBoard.repairEffect2));
        }
    }
}
