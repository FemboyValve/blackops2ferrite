using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Read-only capture while the startup probe still owns Database and live entities.
    // Never call precache, DObj bone-name caches, pose evaluation or collision queries.
    internal object DiagnosticZBarrierCollisionInventory()
    {
        XMemory z = Database.Memory;
        object Owner(XAssetEntry? asset)
        {
            LoadedZone? zone = asset?.DefiningZone == null ? null : Database.Zone(asset.DefiningZone);
            return new { name = asset?.Name, header = asset?.Header, definingZone = asset?.DefiningZone, zoneIndex = asset?.ZoneIndex,
                isDefault = asset?.IsDefault, physicalOwner = zone == null ? null : (object)new
                { zone.Index, zone.MemoryStart, zone.Flags, zone.IsLoaded, zone.Complete },
                generationCounter = (ulong?)null,
                generationMeaning = "LoadedZone physical allocation identity; no monotonic database generation counter is exposed." };
        }
        object Floats(uint address, int count) => new
        {
            bits = Enumerable.Range(0, count).Select(i => z.U32(address + (uint)i * 4)).ToArray(),
            values = Enumerable.Range(0, count).Select(i => z.F32(address + (uint)i * 4)
                .ToString("R", System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
        };
        object Model(uint header)
        {
            if (header == 0) return new { header, missing = true };
            string name = z.CString(z.U32(header + L.XModel.name));
            var asset = Database.Find(XAssetType.XModel, name);
            int count = z.U8(header + L.XModel.numCollmaps);
            uint maps = z.U32(header + L.XModel.collmaps);
            var mapRows = new List<object>();
            if (maps != 0)
                for (int i = 0; i < count; ++i)
                {
                    // XModel.collmaps is a PhysGeomList pointer array, stride 4.
                    uint list = z.U32(maps + (uint)i * 4);
                    if (list == 0) { mapRows.Add(new { index = i, address = list, missing = true }); continue; }
                    uint geoms = z.U32(list + L.PhysGeomList.geoms);
                    int geomCount = z.I32(list + L.PhysGeomList.count);
                    var rows = new List<object>();
                    bool valid = geomCount is >= 0 and <= 4096;
                    if (valid && geoms != 0)
                        for (int g = 0; g < geomCount; ++g)
                        {
                            uint geom = geoms + (uint)g * L.PhysGeomInfo.Size;
                            uint brush = z.U32(geom + L.PhysGeomInfo.brush);
                            rows.Add(new { index = g, address = geom,
                                type = z.I32(geom + L.PhysGeomInfo.type), brush,
                                orientation = Floats(geom + L.PhysGeomInfo.orientation, 9),
                                offset = Floats(geom + L.PhysGeomInfo.offset, 3),
                                halfLengths = Floats(geom + L.PhysGeomInfo.halfLengths, 3),
                                brushHeader = brush == 0 ? null : (object)new {
                                    contents = z.U32(brush + L.BrushWrapper.contents),
                                    mins = Floats(brush + L.BrushWrapper.mins, 3),
                                    maxs = Floats(brush + L.BrushWrapper.maxs, 3),
                                    numSides = z.U32(brush + L.BrushWrapper.numsides),
                                    sides = z.U32(brush + L.BrushWrapper.sides),
                                    numVerts = z.U32(brush + L.BrushWrapper.numverts),
                                    verts = z.U32(brush + L.BrushWrapper.verts),
                                    planes = z.U32(brush + L.BrushWrapper.planes) } });
                        }
                    mapRows.Add(new { index = i, address = list, geomCount, geoms,
                        contents = z.U32(list + L.PhysGeomList.contents), validCount = valid,
                        missingGeomArray = geoms == 0, geometry = rows.ToArray() });
                }
            uint surfaces = z.U32(header + L.XModel.collSurfs);
            int surfaceCount = z.I32(header + L.XModel.numCollSurfs);
            bool validSurfaces = surfaceCount is >= 0 and <= 4096;
            var surfaceRows = new List<object>();
            if (validSurfaces && surfaces != 0)
                for (int i = 0; i < surfaceCount; ++i)
                {
                    uint surf = surfaces + (uint)i * L.XModelCollSurf_s.Size;
                    surfaceRows.Add(new { index = i, address = surf,
                        boneIndex = z.I32(surf + L.XModelCollSurf_s.boneIdx),
                        contents = z.U32(surf + L.XModelCollSurf_s.contents),
                        surfFlags = z.U32(surf + L.XModelCollSurf_s.surfFlags),
                        triangles = z.U32(surf + L.XModelCollSurf_s.collTris),
                        triangleCount = z.I32(surf + L.XModelCollSurf_s.numCollTris),
                        mins = Floats(surf + L.XModelCollSurf_s.mins, 3),
                        maxs = Floats(surf + L.XModelCollSurf_s.maxs, 3) });
                }
            int boneCount = z.U8(header + L.XModel.numBones);
            uint boneInfo = z.U32(header + L.XModel.field17_0xa4);
            uint names = z.U32(header + L.XModel.field5_0x8);
            var bones = Enumerable.Range(0, boneCount).Select(i => new {
                index = i, scriptString = names == 0 ? (ushort?)null : z.U16(names + (uint)i * 2),
                name = names == 0 || z.U16(names + (uint)i * 2) == 0 ? null : Database.ScriptString(z.U16(names + (uint)i * 2)),
                collmap = boneInfo == 0 ? (byte?)null : z.U8(boneInfo + (uint)i * L.XBoneInfo.Size + L.XBoneInfo.collmap),
            }).ToArray();
            return new { header, name, winningOwner = Owner(asset), isWinningHeader = asset?.Header == header,
                contents = z.U32(header + L.XModel.contents), collLod = z.I16(header + L.XModel.collLod),
                numCollmaps = count, collmaps = maps, missingCollmapArray = maps == 0, maps = mapRows.ToArray(),
                numCollSurfs = surfaceCount, collSurfs = surfaces, validSurfaceCount = validSurfaces,
                missingSurfaceArray = surfaces == 0, surfaces = surfaceRows.ToArray(),
                boneInfo, boneNames = names, boneCount, bones };
        }
        object IndexedModel(int index) => new { index,
            validIndex = (uint)index < cached_models.Length,
            model = (uint)index < cached_models.Length ? Model(cached_models[index]) : null };
        int Bone(T6ServerDObj? dobj, string tag)
        {
            int offset = 0;
            if (dobj == null) return -1;
            foreach (uint header in dobj.Models)
            {
                int count = z.U8(header + L.XModel.numBones);
                uint names = z.U32(header + L.XModel.field5_0x8);
                if (names != 0)
                    for (int i = 0; i < count; ++i)
                        if (z.U16(names + (uint)i * 2) != 0 && Database.ScriptString(z.U16(names + (uint)i * 2)) == tag) return offset + i;
                offset += count;
            }
            return -1;
        }
        var glasses = Database.AssetsOfType(XAssetType.Glasses).Select(asset => new {
            owner = Owner(asset), count = z.I32(asset.Header + L.Glasses.numGlasses),
            array = z.U32(asset.Header + L.Glasses.glasses),
        }).ToArray();
        // Native fs_gameDirVar is registered under the public dvar name fs_game.
        var fs = Dvars.Dvar_FindVar("fs_game");
        string? mod = fs == null ? null : S(T6.Content.LuiCod.Dvars.Dvar_GetString(fs).ToArray());
        return new {
            schemaVersion = 1, capture = "startup finally before ReleaseHostResources",
            readOnly = true, fsGameDirDvarName = "fs_game", fsGameDirRegistered = fs != null, fsGameDir = mod,
            glassSelection = mod == null ? "unavailable dvar owner" : mod.Length == 0 ? "fastfile" : "LoadObj",
            winningGlasses = glasses,
            selectedGlassOwner = (object?)null,
            glassServerInitialized = (bool?)null, glassServerCount = (int?)null,
            glassServerMeaning = "GlassesServer.Init and selection are omitted; mounted assets do not establish initialized server state or a selected asset.",
            boardPreloads = levelZBarrierTypes_.Select(type => new { type.Name, type.ServerIndex,
                boards = type.Boards.Select((board, index) => new { index,
                    standard = IndexedModel(board.BoardModel), alternate = IndexedModel(board.AlternateModel),
                    upgraded = IndexedModel(board.UpgradedModel) }).ToArray() }).ToArray(),
            barriers = zBarrierEntityClassnames_.Keys.OrderBy(T6GameMemory.EntNum).Select(ent => {
                int number = T6GameMemory.EntNum(ent);
                var dobj = Com_GetServerDObj(number);
                int typeIndex = mem.I32(ent + 0x54);
                int count = typeIndex >= 1 && typeIndex <= levelZBarrierTypes_.Count
                    ? levelZBarrierTypes_[typeIndex - 1].Boards.Length : 0;
                return new { number, entity = ent, inUse = mem.U8(ent + GE.r_inuse),
                    classname = S(sl.SL_ConvertToString(mem.U16(ent + GE.classname))), typeIndex,
                    contents = mem.U32(ent + GE.r_contents), svFlags = mem.U8(ent + GE.r_svFlags),
                    tagInfo = mem.U32(ent + GL.gentity_t.tagInfo),
                    entityPartBits = Enumerable.Range(0, 5).Select(i => mem.U32(ent + 0xa4 + (uint)i * 4)).ToArray(),
                    attachmentIgnoreCollision = mem.U32(ent + GL.gentity_t.attachIgnoreCollision),
                    attachments = Enumerable.Range(0, 19).Select(i => new { slot = i,
                        modelIndex = mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2)),
                        tag = mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2)) }).ToArray(),
                    dobj = dobj == null ? null : (object)new { dobj.Entity,
                        models = dobj.Models.Select(Model).ToArray(),
                        ignoreCollision = dobj.IgnoreCollision.ToArray(), hidePartBits = dobj.HidePartBits.ToArray(),
                        parentModels = dobj.ParentModels.ToArray(), parentTags = dobj.ParentTags.ToArray(),
                        boneNames = dobj.BoneNames.ToArray(), meld = dobj.Meld.ToArray() },
                    pieces = Enumerable.Range(0, count).Select(i => new { index = i,
                        tag = $"tag_board_{i + 1}", bone = Bone(dobj, $"tag_board_{i + 1}"),
                        state = mem.U8(ent + 0x22c + (uint)i * 8),
                        scalar = mem.U8(ent + 0x22d + (uint)i * 8),
                        nextState = mem.U8(ent + 0x22e + (uint)i * 8),
                        startTime = mem.I32(ent + 0x230 + (uint)i * 8),
                        packedFlags = mem.U8(ent + 0x58 + (uint)i * 2),
                        progress = mem.U8(ent + 0x59 + (uint)i * 2) }).ToArray() };
            }).ToArray(),
        };
    }
}
