using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // PHYS-GEOM (GPhysGeom.cs, GGjkEntityGeometry.cs) against GPhysGeomOracle.g.cs (Tests/WeaponOracle/phys_geom_oracle.py:
    // t6mp's create_gjk_geom 00401600, its DObj arm 008e9d50 and destroy_gjk_geom 005c6930 whole in unicorn with a
    // create_gjk_geom_collision_visitor): per case the list, the unique id counter and the pool counts; at the end every word
    // of the used physics buffer. The zone data is the oracle's scratch region (real mp_raid crates, collmaps and brush models
    // relocated by the capture below, plus synthetic models and brush models), mapped into the zone memory at the same
    // addresses; the gent is a spare entity slot, its DObj a bare T6ServerDObj, the clip map a test header.
    //
    // T6_PHYS_GEOM_CAPTURE=<path> instead writes the capture (Tests/WeaponOracle/Fixtures/phys_geom_capture.json) from the
    // loaded level: the oracle's input, regenerated only when the selection changes.
    [HudSuite("phys-geom-oracle")]
    static void PhysGeomOracle(T6HudRig rig)
    {
        var g = rig.Game;
        if (Environment.GetEnvironmentVariable("T6_PHYS_GEOM_CAPTURE") is { Length: > 0 } capturePath)
        {
            PhysGeomCapture(rig, capturePath);
            return;
        }
        static string Hex(uint v) => v.ToString("x8");
        XMemory z = g.Database.Memory;
        const uint Header = 0x8fff0000;
        uint scratchSize = (uint)PhysGeomOracleScratchWords.Length * 4;
        z.Map(PhysGeomOracleScratch, scratchSize, "phys-geom-oracle scratch");
        z.Map(Header, 0x1000, "phys-geom-oracle cm");
        for (int i = 0; i < PhysGeomOracleScratchWords.Length; ++i)
            z.W32(PhysGeomOracleScratch + (uint)i * 4, PhysGeomOracleScratchWords[i]);
        int number = PhysGeomOracleGent;
        uint gent = T6GameMemory.Ent(number), actor = T6GameMemory.Ent(number + 1);
        byte[] savedGent = g.mem.Bytes(gent, T6GameMemory.GENTITY_SIZE).ToArray();
        byte[] savedActor = g.mem.Bytes(actor, T6GameMemory.GENTITY_SIZE).ToArray();
        T6ServerDObj? savedDObj = g.serverDObjs_[number];
        uint? savedHeader = g.TestClipMapHeader;
        var world = new T6PhysWorld(null);
        world.Phys_Init();
        try
        {
            var lists = new List<T6PhysGeomList>();
            int cases = PhysGeomOracleCases.Length / 16, bad = 0;
            for (int c = 0; c < cases; ++c)
            {
                ReadOnlySpan<uint> k = PhysGeomOracleCases.AsSpan(c * 16, 16);
                T6PhysGeomList list;
                string? failure = null;
                try
                {
                    switch (k[0])
                    {
                        case 1:
                        {
                            g.mem.Clear(gent, T6GameMemory.GENTITY_SIZE);
                            g.mem.I32(gent + GE.s_number) = number;
                            g.mem.U16(gent + GE.s_eType) = (ushort)k[1];
                            g.mem.I32(gent + GE.r_contents) = (int)k[2];
                            g.mem.U16(gent + GE.classname) = k[3] switch { 1 => g.scr_const["script_brushmodel"], 2 => g.scr_const["glass"], _ => 0 };
                            g.mem.U16(gent + GL.gentity_t.s + GL.entityState_s.index) = (ushort)k[4];
                            g.mem.U32(actor + 0xc) = 1;
                            g.mem.U32(gent + GL.gentity_t.actor) = k[5] != 0 ? actor : 0;
                            g.serverDObjs_[number] = k[6] != 0 ? new T6ServerDObj { Entity = number, Models = [k[6]] } : null;
                            for (int i = 0; i < 3; ++i)
                            {
                                g.mem.U32(gent + GE.r_mins + (uint)i * 4) = k[9 + i];
                                g.mem.U32(gent + GE.r_maxs + (uint)i * 4) = k[12 + i];
                            }
                            if (k[3] != 0)
                            {
                                int row = (int)k[15] * 4;
                                z.W32(Header + (uint)L.clipMap_t.numSubModels, PhysGeomOracleHeaders[row]);
                                z.W32(Header + (uint)L.clipMap_t.cmodels, PhysGeomOracleHeaders[row + 1]);
                                z.W32(Header + (uint)L.clipMap_t.info + (uint)L.ClipInfo.leafbrushNodes, PhysGeomOracleHeaders[row + 2]);
                                z.W32(Header + (uint)L.clipMap_t.info + (uint)L.ClipInfo.brushes, PhysGeomOracleHeaders[row + 3]);
                                g.TestClipMapHeader = Header;
                            }
                            if (k[7] != PhysicsObjectBrushMask || k[8] != 1)
                                throw new InvalidOperationException("the gent cases are G_CreatePhysicsObject's call (0x280ec93, fallback)");
                            list = g.G_CreatePhysicsObjectGeoms(gent, world);
                            g.TestClipMapHeader = savedHeader;
                            break;
                        }
                        case 2:
                        {
                            var visitor = new GjkCollisionVisitor(world, z);
                            g.Gjk_CreateDObjGeom(k[1] != 0 ? [k[1]] : null, visitor, (int)k[2], k[3] != 0, (int)k[4]);
                            list = visitor.List;
                            break;
                        }
                        default:
                            list = lists[(int)k[1]];
                            world.destroy_gjk_geom(list);
                            break;
                    }
                }
                catch (T6GameTrap trap)
                {
                    failure = $"trap {Hex(trap.Address)} {trap.Message}";
                    list = new T6PhysGeomList();
                }
                lists.Add(list);
                uint[] actual =
                [
                    list.m_first_geom, (uint)list.m_geom_count, world.g_gjk_unique_id_database, (uint)world.aabb_pool_count,
                    (uint)world.brush_pool_count, (uint)world.partition_pool_count, (uint)world.double_sphere_pool_count,
                    (uint)world.cylinder_pool_count, (uint)world.obb_pool_count, (uint)world.polygon_cylinder_pool_count,
                ];
                ReadOnlySpan<uint> expected = PhysGeomOracleResults.AsSpan(c * 10, 10);
                if ((failure != null || !actual.AsSpan().SequenceEqual(expected)) && ++bad <= 8)
                    Console.WriteLine($"[phys-geom-oracle] case {c} ({PhysGeomOracleNames[c]}): {failure ?? string.Join(" ", actual.Select(Hex))} expected {string.Join(" ", expected.ToArray().Select(Hex))}");
            }
            rig.CheckEqual(bad, 0, $"{cases} cases: the list (head, count), g_gjk_unique_id_database and the seven pool counts as t6mp's");
            rig.CheckEqual(world.BufferCurrent, T6PhysWorld.BufferBase + (uint)PhysGeomOracleUsedFinal, "the linear buffer ends where t6mp's does");
            var words = new Dictionary<uint, uint>();
            for (int i = 0; i < PhysGeomOracleFinal.Length; i += 2)
                words[PhysGeomOracleFinal[i]] = PhysGeomOracleFinal[i + 1];
            bad = 0;
            for (uint o = 0; o < PhysGeomOracleUsedFinal; o += 4)
            {
                uint a = world.U32(T6PhysWorld.BufferBase + o), e = words.TryGetValue(o, out uint v) ? v : 0;
                if (a != e && ++bad <= 8)
                    Console.WriteLine($"[phys-geom-oracle] buffer +{o:x}: {Hex(a)} expected {Hex(e)}");
            }
            rig.CheckEqual(bad, 0, $"the whole used buffer (0x{PhysGeomOracleUsedFinal:x} bytes): every shape's words, the slot pools, the free lists");

            // Outside the oracle: unicorn's fld m32 keeps a signalling NaN, the hardware quiets it (the shapes' x87 copies).
            var probe = new GjkCollisionVisitor(world, z);
            uint box = probe.CreateAabb(new(BitConverter.UInt32BitsToSingle(0x7fa00000), 1f, -0f), new(2f, 3f, 4f), 7);
            rig.Check(world.U32(box + 0x50) == 0x7fe00000u && world.U32(box + 0x58) == 0x80000000u && world.U32(box + T6PhysWorld.GjkStype) == 7,
                "gjk_aabb_t::create's x87 copies quiet a signalling NaN and keep -0");
            z.W32(Header, 0x7fa00001u);                                                           // a zone word, as the PhysGeomInfo's
            uint cylinder = probe.CreateCylinder(0, z.F32(Header), 2f, T6PhysMat44.Identity, 3);
            rig.CheckEqual(world.U32(cylinder + 0x54), 0x7fa00001u, "gjk_cylinder_t::create's movss half height keeps a signalling NaN");
            world.destroy_gjk_geom(probe.List);
            // The box model (a brush model past the submodels) is a trap at the non-query arm's CM_ClipHandleToModel.
            z.W32(Header + (uint)L.clipMap_t.numSubModels, 1);
            g.TestClipMapHeader = Header;
            uint trapAt = 0;
            try { g.Gjk_CreateBrushModelGeom(5, PhysicsObjectBrushMask, new GjkCollisionVisitor(world, z)); }
            catch (T6GameTrap t) { trapAt = t.Address; }
            rig.CheckEqual(trapAt, 0x00550dbdu, "create_brush_model_gjk_geom: the thread's box model is a trap (00550dbd)");
        }
        finally
        {
            g.TestClipMapHeader = savedHeader;
            savedGent.CopyTo(g.mem.Bytes(gent, T6GameMemory.GENTITY_SIZE));
            savedActor.CopyTo(g.mem.Bytes(actor, T6GameMemory.GENTITY_SIZE));
            g.serverDObjs_[number] = savedDObj;
            z.Unmap(Header);
            z.Unmap(PhysGeomOracleScratch);
        }
    }

    // ===== DIAGNOSTIC (NOT RETAIL; the oracle's input): the capture of real collmaps and brush models =====
    // Real XModels with collmaps (the care package crates first, then a model with a cylinder, one with an OBB, one with an
    // axis-aligned box, one with brushes) and the two brush models of the level with the narrowest brush index span, copied
    // into a scratch region at PhysGeomCaptureBase with every pointer the creators follow rewritten (collSurfs, collmaps,
    // the geom list, its geoms' brushes, a leaf's brush list); brush models keep their indices through virtual array bases.
    const uint PhysGeomCaptureBase = 0x90000000;

    static void PhysGeomCapture(T6HudRig rig, string path)
    {
        var g = rig.Game;
        XMemory z = g.Database.Memory;
        var bytes = new List<byte>();
        var segments = new List<(uint Address, int Length)>();
        uint Put(ReadOnlySpan<byte> data, int align = 16)
        {
            while (bytes.Count % align != 0) bytes.Add(0);
            uint at = PhysGeomCaptureBase + (uint)bytes.Count;
            bytes.AddRange(data.ToArray());
            segments.Add((at, data.Length));
            return at;
        }
        void Patch(uint at, uint value)
        {
            for (int i = 0; i < 4; ++i)
                bytes[(int)(at - PhysGeomCaptureBase) + i] = (byte)(value >> (8 * i));
        }
        byte[] Copy(uint address, int length) => z.Span(address, length).ToArray();

        uint CopyModel(uint model)
        {
            uint copy = Put(Copy(model, L.XModel.Size));
            uint collSurfs = z.U32(model + (uint)L.XModel.collSurfs);
            Patch(copy + (uint)L.XModel.collSurfs, collSurfs != 0 ? Put(Copy(collSurfs, L.XModelCollSurf_s.Size)) : 0);
            int numCollmaps = z.U8(model + (uint)L.XModel.numCollmaps);
            uint collmaps = z.U32(model + (uint)L.XModel.collmaps);
            if (numCollmaps == 0 || collmaps == 0)
                return copy;
            uint list = z.U32(collmaps), listCopy = 0;
            if (list != 0)
            {
                uint count = z.U32(list + (uint)L.PhysGeomList.count), geoms = z.U32(list + (uint)L.PhysGeomList.geoms);
                uint geomsCopy = count != 0 ? Put(Copy(geoms, (int)count * L.PhysGeomInfo.Size)) : 0;
                for (uint i = 0; i < count; ++i)
                {
                    uint brush = z.U32(geoms + i * (uint)L.PhysGeomInfo.Size + (uint)L.PhysGeomInfo.brush);
                    if (brush != 0)
                        Patch(geomsCopy + i * (uint)L.PhysGeomInfo.Size, Put(Copy(brush, L.BrushWrapper.Size)));
                }
                listCopy = Put(Copy(list, L.PhysGeomList.Size));
                Patch(listCopy + (uint)L.PhysGeomList.geoms, geomsCopy);
            }
            uint collmapsCopy = Put(new byte[4 * numCollmaps]);
            Patch(collmapsCopy, listCopy);
            Patch(copy + (uint)L.XModel.collmaps, collmapsCopy);
            return copy;
        }

        // ---- the models
        uint ListOf(uint model) => z.U8(model + (uint)L.XModel.numCollmaps) != 0 && z.U32(model + (uint)L.XModel.collmaps) != 0
            ? z.U32(z.U32(model + (uint)L.XModel.collmaps)) : 0;
        bool Has(uint model, Func<uint, bool> geom)
        {
            uint list = ListOf(model);
            if (list == 0) return false;
            uint count = z.U32(list + (uint)L.PhysGeomList.count), geoms = z.U32(list + (uint)L.PhysGeomList.geoms);
            if (count > 48) return false;
            for (uint i = 0; i < count; ++i)
                if (geom(geoms + i * (uint)L.PhysGeomInfo.Size)) return true;
            return false;
        }
        bool Rotated(uint geom)
        {
            for (uint row = 0; row < 3; ++row)
            {
                uint o = geom + (uint)L.PhysGeomInfo.orientation + row * 12;
                float x = z.F32(o), y = z.F32(o + 4), w = z.F32(o + 8);
                if ((x * x + y * y) + w * w > 0.01f) return true;
            }
            return false;
        }
        var assets = g.Database.AssetsOfType(XAssetType.XModel).Where(a => !g.Database.IsDefault(XAssetType.XModel, a.Name)).ToList();
        var picked = new List<(string Name, uint Header)>();
        foreach (var a in assets.Where(a => a.Name.Contains("supply_drop") || a.Name.Contains("supplydrop")).Where(a => ListOf(a.Header) != 0).Take(3))
            picked.Add((a.Name, a.Header));
        Func<uint, bool>[] wanted =
        [
            geom => z.U32(geom) == 0 && z.I32(geom + (uint)L.PhysGeomInfo.type) != 1,
            geom => z.U32(geom) == 0 && z.I32(geom + (uint)L.PhysGeomInfo.type) == 1 && Rotated(geom),
            geom => z.U32(geom) == 0 && z.I32(geom + (uint)L.PhysGeomInfo.type) == 1 && !Rotated(geom),
            geom => z.U32(geom) != 0 && z.U32(z.U32(geom) + (uint)L.BrushWrapper.numsides) != 0,
        ];
        foreach (var want in wanted)
            if (assets.FirstOrDefault(a => !picked.Any(p => p.Header == a.Header) && Has(a.Header, want)) is { } hit)
                picked.Add((hit.Name, hit.Header));
        var models = picked.Select(p => (Address: CopyModel(p.Header), p.Name)).ToList();

        // ---- the brush models: the whole-tree walk's nodes and brushes of each submodel
        uint header = g.LevelClipMapHeader();
        uint numSub = z.U32(header + (uint)L.clipMap_t.numSubModels), cmodels = z.U32(header + (uint)L.clipMap_t.cmodels);
        uint nodesBase = z.U32(header + (uint)L.clipMap_t.info + (uint)L.ClipInfo.leafbrushNodes);
        uint brushesBase = z.U32(header + (uint)L.clipMap_t.info + (uint)L.ClipInfo.brushes);
        bool Reach(int node, SortedSet<int> nodes, SortedSet<int> brushes, int depth)
        {
            while (true)
            {
                if (depth > 64 || nodes.Count > 4096) return false;
                nodes.Add(node);
                uint at = nodesBase + (uint)node * L.cLeafBrushNode_s.Size;
                short count = z.I16(at + L.cLeafBrushNode_s.leafBrushCount);
                if (count > 0)
                {
                    uint list = z.U32(at + L.cLeafBrushNode_s.data);
                    for (int i = 0; i < count; ++i) brushes.Add(z.U16(list + (uint)i * 2));
                    return true;
                }
                if (count < 0 && !Reach(node + 1, nodes, brushes, depth + 1)) return false;
                ushort first = z.U16(at + L.cLeafBrushNode_s.data + 8), second = z.U16(at + L.cLeafBrushNode_s.data + 10);
                if (first == 0 && second == 0) return true;
                if (first == 0 || !Reach(node + first, nodes, brushes, depth + 1)) return false;
                node += second;
            }
        }
        var candidates = new List<(int Index, SortedSet<int> Nodes, SortedSet<int> Brushes)>();
        for (int idx = 1; idx < numSub; ++idx)
        {
            int leafNode = z.I32(cmodels + (uint)idx * L.cmodel_t.Size + L.cmodel_t.leaf + L.cLeaf_s.leafBrushNode);
            if (leafNode == 0) continue;
            SortedSet<int> nodes = [], brushes = [];
            if (!Reach(leafNode, nodes, brushes, 0) || brushes.Count < 3) continue;
            if (!brushes.Any(b => (z.I32(brushesBase + (uint)b * L.cbrush_t.Size + L.cbrush_t.contents) & PhysicsObjectBrushMask) != 0)) continue;
            candidates.Add((idx, nodes, brushes));
        }
        var brushModels = new List<object[]>();
        foreach (var (idx, nodes, brushes) in candidates.OrderBy(c => c.Brushes.Max - c.Brushes.Min).ThenBy(c => c.Index).Take(2))
        {
            uint cmodel = Put(Copy(cmodels + (uint)idx * L.cmodel_t.Size, L.cmodel_t.Size));
            uint nodeSpan = Put(Copy(nodesBase + (uint)nodes.Min * L.cLeafBrushNode_s.Size, (nodes.Max - nodes.Min + 1) * L.cLeafBrushNode_s.Size));
            foreach (int n in nodes)
            {
                uint at = nodesBase + (uint)n * L.cLeafBrushNode_s.Size;
                short count = z.I16(at + L.cLeafBrushNode_s.leafBrushCount);
                if (count > 0)
                    Patch(nodeSpan + (uint)(n - nodes.Min) * L.cLeafBrushNode_s.Size + L.cLeafBrushNode_s.data,
                        Put(Copy(z.U32(at + L.cLeafBrushNode_s.data), count * 2), 2));
            }
            uint brushSpan = Put(Copy(brushesBase + (uint)brushes.Min * L.cbrush_t.Size, (brushes.Max - brushes.Min + 1) * L.cbrush_t.Size));
            brushModels.Add([$"*{idx} ({brushes.Count} brushes)", idx, numSub, cmodel - (uint)idx * L.cmodel_t.Size,
                nodeSpan - (uint)nodes.Min * L.cLeafBrushNode_s.Size, brushSpan - (uint)brushes.Min * L.cbrush_t.Size]);
        }

        byte[] all = [.. bytes];
        var json = new
        {
            base_ = PhysGeomCaptureBase,
            segments = segments.Select(s => new object[] { s.Address, Convert.ToHexString(all, (int)(s.Address - PhysGeomCaptureBase), s.Length) }),
            models = models.Select(m => new object[] { m.Address, m.Name }),
            brushmodels = brushModels,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = false }));
        Console.WriteLine($"[phys-geom-oracle] capture: {models.Count} models ({string.Join(", ", models.Select(m => m.Name))}), " +
            $"{brushModels.Count} brush models ({string.Join(", ", brushModels.Select(b => b[0]))}), {all.Length} bytes -> {path}");
        rig.Check(models.Count > 0 && brushModels.Count > 0, "the capture found real collmaps and brush models");
    }
}
