using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal void PrecachePointSightFixtureModels()
    {
        // The HUD rig loads actual zones but intentionally omits the map/script
        // spawn sequence. Establish its normally script-produced model precaches
        // through G_ModelIndex, including the source model configstring sentinel.
        // scr_const._ names the interned EMPTY string (GScr_LoadConsts), not
        // the text "_". A literal underscore occupies every slot and makes
        // G_ModelIndex report overflow before it can precache the first model.
        if (cached_models.All(header => header == 0))
            for (int i = 1; i < cached_models.Length; ++i) SV_SetConfigstring(i + 0x436, "");
        XMemory z = Database.Memory;
        var models = Database.AssetsOfType(XAssetType.XModel).Where(asset => !Database.IsDefault(XAssetType.XModel, asset.Name)).ToArray();
        var candidates = models.Where(asset => asset.Name.StartsWith("c_", StringComparison.Ordinal)).Take(128)
            .Concat(models.Where(asset => z.U8(asset.Header + L.XModel.numCollmaps) != 0).Take(128))
            .Concat(models.Where(asset => z.U32(asset.Header + L.XModel.numCollSurfs) != 0).Take(128))
            .DistinctBy(asset => asset.Header);
        int count = 0;
        foreach (var asset in candidates) { G_ModelIndex(asset.Name); ++count; }
        Console.WriteLine($"Point sight authentic zone model precaches: {count}");
    }

    internal bool PointSightLocationalGuardHolds()
    {
        bool hitboxProven = false, geometryProven = false;
        XMemory z = Database.Memory;
        foreach (uint header in cached_models)
        {
            if (header == 0) continue;
            uint ent = G_Spawn();
            int number = mem.I32(ent + GE.s_number);
            try
            {
                G_SetModel(ent, ZoneString(z.U32(header)));
                G_DObjUpdate(ent);
                T6ServerDObj obj = Com_GetServerDObj(number)!;
                var model = PoseSampler.Model(header);
                // Actual authored bind pose retained as a corpse pose. No
                // invented bone bounds, geometry, classification or collision.
                obj.Playback = [new T6PlayerPoseSampler.Playback { LocalPose = PoseSampler.BaseLocals(header) }];
                mem.I16(ent + GE.s_eType) = 2;
                mem.U32(ent + GE.r_contents) = uint.MaxValue;
                if (!hitboxProven)
                {
                    mem.U8(ent + GE.r_svFlags) = 2;
                    foreach (var bone in model.Bones)
                    {
                        if (bone.HitRadiusSquared < 4f) continue;
                        Vector3 center = Vector3.Transform((bone.HitMins + bone.HitMaxs) * .5f, bone.ModelRotation) + bone.ModelTranslation;
                        Vector3 a = center + new Vector3(100, 0, 0), b = center - new Vector3(100, 0, 0);
                        var expected = T6Trace.Clear;
                        TracePlayerDObj(ent, obj, a, b, ref expected);
                        if (!(expected.Fraction < 1f)) continue;
                        byte[] customPriorities = BulletPartPriority.Select(value => value == 3 ? (byte)7 : value).ToArray();
                        hitboxProven = SV_SightTracePointToEntity(new SightContext(uint.MaxValue, PriorityMap: customPriorities), number,
                            [a.X, a.Y, a.Z], [b.X, b.Y, b.Z]) == -1;
                        hitboxProven &= SV_SightTracePointToEntity(new SightContext(uint.MaxValue, PriorityMap: new byte[HitLocCount]), number,
                            [a.X, a.Y, a.Z], [b.X, b.Y, b.Z]) == 0;
                        if (hitboxProven) break;
                    }
                }
                if (!geometryProven && z.I16(header + L.XModel.collLod) >= 0 && DObjGetContents(obj) != 0)
                {
                    mem.U8(ent + GE.r_svFlags) = 4;
                    uint surfaces = z.U32(header + L.XModel.collSurfs);
                    for (uint i = 0; i < z.U32(header + L.XModel.numCollSurfs) && !geometryProven; ++i)
                    {
                        uint surface = surfaces + i * (uint)L.XModelCollSurf_s.Size;
                        uint tris = z.U32(surface + L.XModelCollSurf_s.collTris);
                        for (int j = 0; j < z.I32(surface + L.XModelCollSurf_s.numCollTris); ++j)
                        {
                            uint tri = tris + (uint)j * L.XModelCollTri_s.Size;
                            Vector3 V(uint p) => new(z.F32(p), z.F32(p + 4), z.F32(p + 8));
                            Vector3 n = V(tri), s = V(tri + 16), t = V(tri + 32);
                            float determinant = Vector3.Dot(n, Vector3.Cross(s, t));
                            if (MathF.Abs(determinant) < 1e-8f) continue;
                            Vector3 center = (z.F32(tri + 12) * Vector3.Cross(s, t) +
                                (z.F32(tri + 28) + 1f / 3f) * Vector3.Cross(t, n) +
                                (z.F32(tri + 44) + 1f / 3f) * Vector3.Cross(n, s)) / determinant;
                            Vector3 a = center + n * 10f, b = center - n * 10f;
                            var expected = T6Trace.Clear;
                            TraceDObjGeometry(ent, obj, a, b, uint.MaxValue, ref expected);
                            if (!(expected.Fraction < 1f)) continue;
                            geometryProven = SV_SightTracePointToEntity(new SightContext(uint.MaxValue), number,
                                [a.X, a.Y, a.Z], [b.X, b.Y, b.Z]) == -1;
                            if (geometryProven)
                            {
                                geometryProven = PointStaticSectorFullSegmentGuard(header, center, a, b);
                                break;
                            }
                        }
                    }
                }
                if (hitboxProven && geometryProven) return true;
            }
            finally { G_FreeEntity(ent); }
        }
        Console.WriteLine($"Authored zone point sight: hitbox={hitboxProven}, geometry={geometryProven}");
        return false;
    }

    bool PointStaticSectorFullSegmentGuard(uint header, Vector3 center, Vector3 a, Vector3 b)
    {
        XMemory z = Database.Memory;
        const uint model = 0x7b100000;
        z.Map(model, L.cStaticModel_s.Size, "point sight static sector fixture");
        void WF(uint address, float value) => BitConverter.TryWriteBytes(z.Span(address, 4), value);
        z.W32(model + L.cStaticModel_s.xmodel, header);
        z.W32(model + L.cStaticModel_s.contents, uint.MaxValue);
        for (uint i = 0; i < 3; ++i)
        {
            WF(model + L.cStaticModel_s.invScaledAxis + i * 16, 1f);
            WF(model + L.cStaticModel_s.absmin + i * 4, center[(int)i] - 100f);
            WF(model + L.cStaticModel_s.absmax + i * 4, center[(int)i] + 100f);
        }
        uint map = LevelClipMapHeader();
        uint savedList = z.U32(map + L.clipMap_t.staticModelList);
        ushort[] savedNext = staticModelNext_;
        byte[] savedTree = mem.Bytes(CmWorldAddress, (int)CmWorldSize).ToArray();
        try
        {
            z.W32(map + L.clipMap_t.staticModelList, model);
            staticModelNext_ = [0];
            mem.Clear(CmWorldAddress, (int)CmWorldSize);
            int axis = 0;
            for (int i = 1; i < 3; ++i) if (MathF.Abs(a[i] - b[i]) > MathF.Abs(a[axis] - b[axis])) axis = i;
            float split = (a[axis] + center[axis]) * .5f;
            uint root = WSector(1), first = WSector(a[axis] > split ? 2 : 3);
            mem.U32(root + WS_contentsStaticModels) = uint.MaxValue;
            mem.F32(root + WS_dist) = split;
            mem.U16(root + WS_axis) = (ushort)axis;
            mem.U16(root + WS_child0) = 2;
            mem.U16(root + WS_child1) = 3;
            mem.U32(first + WS_contentsStaticModels) = uint.MaxValue;
            mem.U16(first + WS_staticModels) = 1;
            return !CM_PointTraceStaticModelsComplete([a.X, a.Y, a.Z], [b.X, b.Y, b.Z], uint.MaxValue);
        }
        finally
        {
            z.W32(map + L.clipMap_t.staticModelList, savedList);
            staticModelNext_ = savedNext;
            savedTree.CopyTo(mem.Bytes(CmWorldAddress, (int)CmWorldSize));
            z.Unmap(model);
        }
    }

    internal bool PointSightAdmissionGuardHolds()
    {
        uint ent = G_Spawn();
        int number = mem.I32(ent + GE.s_number);
        try
        {
            mem.U32(ent + GE.r_contents) = 1;
            // Captured from the actual client 004223a0 with no server DObj.
            // Its complete locational gate admits neither flag2 without a
            // priority map nor flag4/6 without an object; all remain clear.
            foreach (byte flags in new byte[] { 0, 2, 4, 6 })
            {
                mem.U8(ent + GE.r_svFlags) = flags;
                if (SV_SightTracePointToEntity(new SightContext(1), number, [-100f, 15f, 40f], [100f, 15f, 40f]) != 0)
                    return false;
            }
            foreach (var context in new[] { new SightContext(0), new SightContext(1, number), new SightContext(1, EntityNone, number) })
                if (SV_SightTracePointToEntity(context, number, [-100f, 15f, 40f], [100f, 15f, 40f]) != 0) return false;
            mem.U16(ent + GE.r_ownerNum) = 1;
            foreach (var context in new[] { new SightContext(1, 0), new SightContext(1, EntityNone, 0) })
                if (SV_SightTracePointToEntity(context, number, [-100f, 15f, 40f], [100f, 15f, 40f]) != 0) return false;
            return true;
        }
        finally { G_FreeEntity(ent); }
    }

    // TEST DOUBLE: link a temporary entity backed by a real precached zone model, then compare the entity driver
    // with its separately native-validated kernel. Neither model geometry nor the collision result is fabricated.
    internal bool PhysCollmapDispatchGuardHolds(int slot)
    {
        var z = Database.Memory;
        Vector3 player = PlayerOrigin(slot);
        foreach (uint model in cached_models)
        {
            if (model == 0 || z.U8(model + (uint)L.XModel.numCollmaps) == 0) continue;
            uint map = z.U32(z.U32(model + (uint)L.XModel.collmaps));
            uint contents = z.U32(map + (uint)L.PhysGeomList.contents);
            if (contents == 0) continue;
            uint geoms = z.U32(map + (uint)L.PhysGeomList.geoms);
            for (uint g = 0; g < z.U32(map + (uint)L.PhysGeomList.count); ++g)
            {
                uint brush = z.U32(geoms + g * (uint)L.PhysGeomInfo.Size + (uint)L.PhysGeomInfo.brush);
                if (brush == 0 || (z.U32(brush + (uint)L.BrushWrapper.contents) & contents) == 0) continue;
                Vector3 lo = new(z.F32(brush + (uint)L.BrushWrapper.mins), z.F32(brush + (uint)L.BrushWrapper.mins + 4), z.F32(brush + (uint)L.BrushWrapper.mins + 8));
                Vector3 hi = new(z.F32(brush + (uint)L.BrushWrapper.maxs), z.F32(brush + (uint)L.BrushWrapper.maxs + 4), z.F32(brush + (uint)L.BrushWrapper.maxs + 8));
                Vector3 center = (lo + hi) * 0.5f;
                Vector3 origin = player + new Vector3(200, 0, 0) - center;
                Vector3 end = origin + center, start = origin + new Vector3(lo.X - 4, center.Y, center.Z);
                Vector3 localStart = start - origin, localEnd = end - origin;
                float[] a = [localStart.X, localStart.Y, localStart.Z], b = [localEnd.X, localEnd.Y, localEnd.Z];
                var expected = new T6EntityCapsuleTrace.State();
                T6PhysCollmapTrace.Trace(z, new(a, b, 0, 0, contents), map, expected);
                var inside = new T6EntityCapsuleTrace.State();
                T6PhysCollmapTrace.Test(z, new(b, b, 0, 0, contents), map, inside);
                if (!(expected.Fraction > 0 && expected.Fraction < 1) || !inside.AllSolid) continue;
                uint ent = G_Spawn();
                int number = mem.I32(ent + GE.s_number);
                try
                {
                    G_SetModel(ent, ZoneString(z.U32(model)));
                    G_DObjUpdate(ent);
                    DObjCalcBounds(Com_GetServerDObj(number)!, out Vector3 modelLo, out Vector3 modelHi);
                    WriteVec(ent + GE.r_currentOrigin, [origin.X, origin.Y, origin.Z]);
                    WriteVec(ent + GE.r_mins, [modelLo.X, modelLo.Y, modelLo.Z]);
                    WriteVec(ent + GE.r_maxs, [modelHi.X, modelHi.Y, modelHi.Z]);
                    mem.U32(ent + GE.r_contents) = contents;
                    SV_LinkEntity(ent);
                    bool ok = SV_ClipHandleForEntity(ent) == PhysCollmapModelHandle && tempPhysCollmap_ == map;
                    T6Trace trace = T6Trace.Clear;
                    SV_TraceCapsuleEntities(start, Vector3.Zero, Vector3.Zero, end, slot, contents, ref trace);
                    ok &= BitConverter.SingleToInt32Bits(trace.Fraction) == BitConverter.SingleToInt32Bits(expected.Fraction)
                        && BitConverter.SingleToInt32Bits(trace.Normal.X) == BitConverter.SingleToInt32Bits(expected.Normal.X)
                        && BitConverter.SingleToInt32Bits(trace.Normal.Y) == BitConverter.SingleToInt32Bits(expected.Normal.Y)
                        && BitConverter.SingleToInt32Bits(trace.Normal.Z) == BitConverter.SingleToInt32Bits(expected.Normal.Z)
                        && trace.HitId == number && trace.HitType == T6TraceHitType.Entity && trace.Cflags == contents;
                    T6Trace stationary = T6Trace.Clear;
                    SV_TraceCapsuleEntities(end, Vector3.Zero, Vector3.Zero, end, slot, contents, ref stationary);
                    ok &= stationary.AllSolid && stationary.StartSolid && stationary.Fraction == 0 && stationary.HitId == number;
                    // SV_SightTracePointToEntity's svFlags2/null-priority route
                    // must reach authored physics geometry, never an invented hull.
                    mem.U8(ent + GE.r_svFlags) = 2;
                    var sightContext = new SightContext(contents, slot);
                    int sight = SV_SightTracePointToEntity(sightContext, number,
                        [start.X, start.Y, start.Z], [end.X, end.Y, end.Z]);
                    ok &= sight == -1;
                    ok &= SV_SightTracePointToEntity(new SightContext(contents, number), number,
                        [start.X, start.Y, start.Z], [end.X, end.Y, end.Z]) == 0;
                    ok &= SV_SightTracePointToEntity(new SightContext(0), number,
                        [start.X, start.Y, start.Z], [end.X, end.Y, end.Z]) == 0;
                    mem.U16(ent + GE.r_ownerNum) = (ushort)(slot + 1);
                    ok &= SV_SightTracePointToEntity(sightContext, number,
                        [start.X, start.Y, start.Z], [end.X, end.Y, end.Z]) == 0;
                    mem.U16(ent + GE.r_ownerNum) = 0;
                    // Controlled sector ownership: put the candidate in the
                    // first child, whose traversal segment ends BEFORE the real
                    // brush. Entity tracing must still consume the full segment.
                    byte[] savedTree = mem.Bytes(CmWorldAddress, (int)CmWorldSize).ToArray();
                    ushort savedNext = mem.U16(SvEnt(number) + SE_next);
                    try
                    {
                        mem.Clear(CmWorldAddress, (int)CmWorldSize);
                        mem.U32(WSector(1) + WS_contentsEntities) = contents;
                        mem.F32(WSector(1) + WS_dist) = start.X + 1f;
                        mem.U16(WSector(1) + WS_axis) = 0;
                        mem.U16(WSector(1) + WS_child0) = 2;
                        mem.U16(WSector(1) + WS_child1) = 3;
                        mem.U32(WSector(3) + WS_contentsEntities) = contents;
                        mem.U16(WSector(3) + WS_entities) = (ushort)(number + 1);
                        mem.U16(SvEnt(number) + SE_next) = 0;
                        ok &= SV_SightTracePointToEntities([start.X, start.Y, start.Z], [end.X, end.Y, end.Z], sightContext) == -1;
                    }
                    finally
                    {
                        savedTree.CopyTo(mem.Bytes(CmWorldAddress, (int)CmWorldSize));
                        mem.U16(SvEnt(number) + SE_next) = savedNext;
                    }
                    T6Trace ignored = T6Trace.Clear;
                    SV_TraceCapsuleEntities(start, Vector3.Zero, Vector3.Zero, end, number, contents, ref ignored);
                    ok &= ignored.HitId != number && ignored.Fraction > expected.Fraction;
                    Console.WriteLine($"Real zone DObj physics dispatch: model {model:x8}, map {map:x8}, entity {number}, moving {trace.Fraction:R}, stationary {stationary.AllSolid}, point sight {sight}, pass filter {ignored.Fraction:R}: {(ok ? "PASS" : "FAIL")}");
                    return ok;
                }
                finally { G_FreeEntity(ent); }
            }
        }
        Console.WriteLine("FAIL: no precached real zone model offered a non-degenerate physics collision dispatch case");
        return false;
    }
}
