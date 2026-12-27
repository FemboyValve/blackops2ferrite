using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-gjk-live-entities")]
    static void ZombiesGjkLiveEntitiesRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        uint entity = game.G_Spawn();
        int number = game.mem.I32(entity + GE.s_number);
        var source = game.ServerCollisionSource;
        static Vector3 Vec(uint[] bits) => new(BitConverter.UInt32BitsToSingle(bits[0]),
            BitConverter.UInt32BitsToSingle(bits[1]), BitConverter.UInt32BitsToSingle(bits[2]));
        static bool Bits(Vector3 v, uint[] bits) => BitConverter.SingleToUInt32Bits(v.X) == bits[0] &&
            BitConverter.SingleToUInt32Bits(v.Y) == bits[1] && BitConverter.SingleToUInt32Bits(v.Z) == bits[2];
        uint[] clients = Enumerable.Range(0, 18).Select(n => game.mem.U32(T6GameMemory.Ent(n) + GL.gentity_t.client)).ToArray();
        var extraSlots = new List<uint>();
        uint ownerEntity = 0;
        try
        {
            int i = 0;
            foreach (int[] row in T6GjkGentOracle.Filters)
            {
                game.mem.I32(entity + GE.s_number) = row[2]; game.mem.U16(entity + GE.r_ownerNum) = (ushort)row[3];
                game.mem.I32(entity + 8) = row[4]; game.mem.I32(entity + 4) = row[5];
                game.mem.I32(entity + 0xbc) = row[6]; game.mem.I32(entity + 0xc0) = 2;
                if (row[0] is >= 0 and < 18)
                {
                    uint client = T6GameMemory.Client(row[0]);
                    game.mem.U32(T6GameMemory.Ent(row[0]) + GL.gentity_t.client) = row[8] != 0 ? client : 0;
                    game.mem.I32(client + 0x1a0) = row[7];
                }
                var input = new T6GjkQueryInput { PassEntityNum = row[0], PassOwnerNum = row[1] };
                rig.Check(source.ShouldPass(input, entity) == (row[9] != 0), $"whole paired0050c6f0 filter case{i++}");
            }
            for (int n = 0; n < 18; ++n) game.mem.U32(T6GameMemory.Ent(n) + GL.gentity_t.client) = clients[n];
            game.mem.I32(entity + GE.s_number) = number; game.mem.U16(entity + GE.r_ownerNum) = 0;
            game.mem.I32(entity + 8) = 0; game.mem.I32(entity + 4) = 0;
            game.mem.I32(entity + 0xbc) = game.mem.I32(entity + 0xc0) = 0;
            ownerEntity = game.G_Spawn();
            game.EntHandle_SetEnt(entity + GE.r_ownerNum, ownerEntity);
            int ownerNumber = game.mem.I32(ownerEntity + GE.s_number);
            rig.Check(source.PassOwner(number) == ownerNumber && source.ShouldPass(new T6GjkQueryInput
                { PassEntityNum = ownerNumber, PassOwnerNum = 1023 }, entity),
                "real reciprocal EntHandle supplies pass owner and candidate exclusion");
            game.EntHandle_SetEnt(entity + GE.r_ownerNum, 0);
            i = 0;
            foreach (var row in T6GjkGentOracle.Bounds)
            {
                Vector3 lo = Vec(row.Min), hi = Vec(row.Max);
                T6GjkQueryOutput.ExpandRegularHullBounds(ref lo, ref hi);
                rig.Check(Bits(lo, row.ExpectedMin) && Bits(hi, row.ExpectedMax), $"whole paired005cd7f0 bounds case{i++}");
            }
            for (int lane = 0; lane < 6; ++lane)
            {
                uint id = 0;
                var q = new T6GjkQueryOutput(new T6CollisionMap(new T6ClipMap()), () => ++id)
                {
                    CachedQueryInfo = new() { Min = new(-1000), Max = new(1000), Contents = 0x800000, Flags = 0 }
                };
                float nan = BitConverter.UInt32BitsToSingle(0x7fc12345);
                if (lane < 3) q.QueryAabbMin = lane == 0 ? new(nan,0,0) : lane == 1 ? new(0,nan,0) : new(0,0,nan);
                else q.QueryAabbMax = lane == 3 ? new(nan,0,0) : lane == 4 ? new(0,nan,0) : new(0,0,nan);
                q.QueryCached(new T6GjkQueryInput { Contents = 0x800000, QueryFlags = 0,
                    IsServerThread = true, PassEntityNum = 1023, PassOwnerNum = 1023 });
                rig.CheckEqual(q.TotalQueryCount, T6GjkGentOracle.NanCacheResizeQueryCounts[lane],
                    "paired cache COMISS/JB unordered boundary performs genuine resize query");
            }
            i = 0;
            foreach (var row in T6GjkGentOracle.Fills)
            {
                var gi = new T6GjkGeomInfo { Cg = new T6GjkPolygonCylinder(),
                    EntityInfo = row.Entity ? new T6GjkEntityInfo { Number = row.Number } : null };
                var hit = new T6GjkTraceOutput { Gi = gi, HitTime = BitConverter.UInt32BitsToSingle(row.Values[0]),
                    HitDist = BitConverter.UInt32BitsToSingle(row.Values[1]),
                    HitNormal = new(BitConverter.UInt32BitsToSingle(row.Values[2]),
                        BitConverter.UInt32BitsToSingle(row.Values[3]), BitConverter.UInt32BitsToSingle(row.Values[4])) };
                var result = new T6GjkTraceResult();
                T6GjkTrace.FillResults(hit, row.Entity, result);
                var ex = row.Expected;
                rig.Check(Bits(result.Normal, ex) && BitConverter.SingleToUInt32Bits(result.Fraction) == ex[3] &&
                    (uint)result.Sflags == ex[4] && (uint)result.Cflags == ex[5] && (uint)result.HitType == ex[6] &&
                    (uint)result.HitId == ex[7] && result.AllSolid == (ex[8] != 0) &&
                    result.StartSolid == (ex[9] != 0) && result.Walkable == (ex[10] != 0),
                    $"whole paired005976e0 primitive result case{i++} with original virtual callees");
            }

            // Genuine game memory, actual sector tree/link owner and shared
            // shape/query/solver. No injected candidate, trace or geometry seam.
            game.CM_ClearWorldSectors([-1000f,-1000f,-1000f], [1000f,1000f,1000f]);
            game.mem.U16(entity + GE.s_eType) = 1;
            game.mem.I32(entity + GE.r_contents) = 0x800000;
            game.WriteVec(entity + GE.r_mins, [-15,-15,0]); game.WriteVec(entity + GE.r_maxs, [15,15,70]);
            game.WriteVec(entity + GE.r_currentOrigin, [40,0,0]);
            game.WriteVec(entity + GE.r_currentAngles, [0,137,0]);
            void Link(float x)
            {
                game.WriteVec(entity + GE.r_currentOrigin, [x,0,0]);
                game.CM_LinkEntity(number, [x-16,-16,-1], [x+16,16,71], 0x800000);
            }
            Link(40);
            // A loaded clipMap always has a BSP root (CM_BoxLeafnums_r 006564b0 walks node 0): one
            // plane node whose both children are a single empty leaf, so only live entities collide.
            var map = new T6CollisionMap(new T6ClipMap
            {
                Planes = [new(Vector3.UnitZ, 0f, 2, 0)], Nodes = [new(0, -1, -1)],
                Leafs = [new(0, 0, 0, 0, new(-1000f), new(1000f), 0, 0)], LeafBrushNodes = [default]
            });
            var context = T6GjkContext.CreateZombiesActor(map, Vector3.Zero, new(map), 0x800000);
            context.QueryOutput.EntitySource = source;
            var trace = new T6GjkTraceResult();
            T6GjkTrace.PlayerTrace(context, trace, new(0,0,0), new(-15,-15,0), new(15,15,70), new(80,0,0), 1023, 0x800000);
            rig.Check(trace.HitType == T6TraceHitType.Entity && trace.HitId == number && trace.Fraction < 1f && trace.Normal.X < 0f,
                "real linked player hull produces entity hit through shared GJK solver");
            var info = context.QueryOutput.ListGeomInfo.Single();
            uint firstId = info.Cg.GeomId;
            rig.Check(info.EntityInfo!.Mat.X == Vector3.UnitX && info.EntityInfo.Mat.Y == Vector3.UnitY &&
                info.EntityInfo.Mat.Z == Vector3.UnitZ && info.EntityInfo.Mat.W == new Vector3(40,0,0),
                "regular player yaw preserves original identity-axis cached transform");
            rig.Check(Bits(info.AabbMin, T6GjkGentOracle.HullMin) && Bits(info.AabbMax, T6GjkGentOracle.HullMax),
                "real hull world AABB matches unchanged paired setup and calc_aabb");

            // Whole original cached-query owner over this actual retained shape.
            game.mem.I32(entity + GE.s_number) = 111;
            i = 0;
            foreach (var row in T6GjkGentOracle.Cache)
            {
                var q = context.QueryOutput;
                q.QueryAabbMin = q.QueryAabbMax = Vector3.Zero;
                q.CachedQueryInfo = new() { Min = new(-1000), Max = new(1000), Contents = 0x800001, Flags = 3 };
                q.QueryVisitorCount = 7; q.ListGeomInfo.Clear(); info.QueryVisitorCount = 6; info.HitTime = 0f;
                q.QueryCached(new T6GjkQueryInput { CgAabbMin = new(-15,-15,0), CgAabbMax = new(15,15,70),
                    CgPosition = Vec(row.Start), CgTranslation = Vec(row.Delta), IsServerThread = true,
                    Contents = row.Mask, QueryFlags = row.Flags, PassEntityNum = row.Pass, PassOwnerNum = 1023 });
                rig.Check(q.ListGeomInfo.Count == row.Count && info.QueryVisitorCount == row.Visitor &&
                    BitConverter.SingleToUInt32Bits(info.HitTime) == row.HitTime,
                    $"whole paired0056f890 cache case{i++} including actual filter and trace_aabb callees");
            }
            game.mem.I32(entity + GE.s_number) = number;
            context.Epilog(Vector3.Zero);
            Link(90);
            context.Prolog(Vector3.Zero);
            T6GjkTrace.PlayerTrace(context, trace, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000);
            info = context.QueryOutput.ListGeomInfo.Single();
            rig.Check(info.EntityInfo!.Mat.W.X == 90f && info.Cg.GeomId == firstId,
                "epilog drops old transform while live bpei identity survives one aging pass");
            var gti = T6GjkTrace.Setup(context, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000);
            gti.SkipSentients = 1f;
            var hits = new T6GjkTraceOutputList(); T6GjkTrace.Trace(gti, hits);
            rig.Check(hits.FirstHit is not null, "skipSentients keeps a gent without a sentient (t6zm 0058e5cd)");
            game.TestInitializeSentientPool();
            uint skipSentient = game.Sentient_Alloc(entity);
            gti = T6GjkTrace.Setup(context, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000);
            gti.SkipSentients = 1f;
            hits = new T6GjkTraceOutputList(); T6GjkTrace.Trace(gti, hits);
            rig.Check(hits.FirstHit is null, "skipSentients leaves out a gent with a sentient (t6zm 0058e5c3..0058e5d5)");
            game.Sentient_Free(skipSentient);
            T6GjkTrace.PlayerTrace(context, trace, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), number, 0x800000);
            rig.Check(trace.Fraction == 1f, "cached gent re-applies genuine pass-entity exclusion");
            game.G_FreeEntity(entity);
            bool rejected = false;
            try { T6GjkTrace.PlayerTrace(context, trace, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000); }
            catch (T6GameTrap trap) { rejected = trap.Address == 0x006c7700; }
            rig.Check(rejected, "actual entity free cannot leave a usable collision before epilog");
            game.level_time += 500;
            uint reused;
            do
            {
                reused = game.G_Spawn();
                if (reused != entity) extraSlots.Add(reused);
            } while (reused != entity && extraSlots.Count < 1024);
            rig.Check(reused == entity, "actual G_FreeEntity/G_Spawn oldest-free lifecycle reuses the retained slot");
            game.mem.U16(entity + GE.s_eType) = 1; game.mem.I32(entity + GE.r_contents) = 0x800000;
            game.WriteVec(entity + GE.r_mins, [-15,-15,0]); game.WriteVec(entity + GE.r_maxs, [15,15,70]);
            Link(90);
            context.Epilog(Vector3.Zero);
            context.Prolog(Vector3.Zero);
            T6GjkTrace.PlayerTrace(context, trace, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000);
            var reusedInfo = context.QueryOutput.ListGeomInfo.Single();
            rig.Check(reusedInfo.Cg.GeomId == firstId && !ReferenceEquals(reusedInfo.EntityInfo, info.EntityInfo) &&
                reusedInfo.EntityInfo!.UseCount == game.mem.I32(entity + GE.useCount),
                "epilog replaces retired entity data while original pointer-key bpei survives one aging pass");
            context.Epilog(Vector3.Zero);
            game.mem.I32(entity + GE.r_contents) = 0;
            game.CM_UnlinkEntity(number);
            context.Prolog(Vector3.Zero);
            T6GjkTrace.PlayerTrace(context, trace, Vector3.Zero, new(-15,-15,0), new(15,15,70), new(140,0,0), 1023, 0x800000);
            rig.Check(trace.Fraction == 1f, "real unlink and collision contents retirement remove candidate");
            context.Epilog(Vector3.Zero);
            // 005284b0 general entity without a DObj: 006dea00 filters it through its DObj, there is none (0053fab0),
            // so gjk_query_output::add runs and the DObj arm (008e8460) returns at the null DObj: no geometry, no refusal.
            game.mem.I32(entity + GE.r_contents) = 0x800000; game.mem.U16(entity + GE.s_eType) = 17;
            Link(90);
            int priorQueries = context.QueryOutput.TotalQueryCount;
            context.QueryOutput.QueryAabbMin = new(-1000); context.QueryOutput.QueryAabbMax = new(1000);
            context.QueryOutput.Query(new T6GjkQueryInput { IsServerThread = true,
                Contents = 0x800000, QueryFlags = 2, PassEntityNum = 1023, PassOwnerNum = 1023 });
            rig.Check(context.QueryOutput.TotalQueryCount == priorQueries + 1 &&
                context.QueryOutput.TotalGeomInfos.All(gi => gi.EntityInfo?.Entity != entity),
                "general entity without a server DObj adds no geometry (008e8460 null DObj)");
            context.Epilog(Vector3.Zero);
            game.CM_UnlinkEntity(number);
            game.mem.I32(entity + GE.r_contents) = 0;

            GjkEntityGeometryChecks(rig, game, entity, number, map, source);
        }
        finally
        {
            for (int n = 0; n < 18; ++n) game.mem.U32(T6GameMemory.Ent(n) + GL.gentity_t.client) = clients[n];
            game.mem.I32(entity + GE.s_number) = number; game.mem.U16(entity + GE.r_ownerNum) = 0;
            game.CM_UnlinkEntity(number);
            if (game.mem.U8(entity + GE.r_inuse) != 0) game.G_FreeEntity(entity);
            if (ownerEntity != 0) game.G_FreeEntity(ownerEntity);
            foreach (uint extra in extraSlots) game.G_FreeEntity(extra);
        }
    }

    // create_gjk_geom 005284b0's asset arms over genuine loaded zone data: a model's collmap through its server DObj
    // (008e8460 -> 00601780) and a script brush model's brushes (0063b4e0 -> 004e6950). The expectations are read
    // independently from the zone's PhysGeomList / cLeafBrushNode_s records; no geometry or candidate is injected.
    static void GjkEntityGeometryChecks(T6HudRig rig, T6ServerGame game, uint entity, int number, T6CollisionMap map,
        ServerGjkSource source)
    {
        XMemory z = game.Database.Memory;
        static Vector3 V(XMemory z, uint a) => new(z.F32(a), z.F32(a + 4), z.F32(a + 8));
        T6GjkQueryOutput Query(int contents, Vector3 lo, Vector3 hi)
        {
            uint id = 0;
            var q = new T6GjkQueryOutput(map, () => ++id) { EntitySource = source, QueryAabbMin = lo, QueryAabbMax = hi };
            q.Query(new T6GjkQueryInput { IsServerThread = true, Contents = contents, QueryFlags = 2,
                PassEntityNum = 1023, PassOwnerNum = 1023 });
            return q;
        }
        bool Trace(Vector3 target, int contents)
        {
            var context = T6GjkContext.CreateZombiesActor(map, Vector3.Zero, new(map), contents);
            context.QueryOutput.EntitySource = source;
            var trace = new T6GjkTraceResult();
            T6GjkTrace.PlayerTrace(context, trace, target - new Vector3(400, 0, 0), new(-1, -1, -1), new(1, 1, 1), target,
                1023, contents);
            return trace.HitType == T6TraceHitType.Entity && trace.HitId == number && trace.Fraction < 1f;
        }
        void Place(Vector3 origin, Vector3 angles, float radius, int contents)
        {
            game.WriteVec(entity + GE.r_currentOrigin, [origin.X, origin.Y, origin.Z]);
            game.WriteVec(entity + GE.r_currentAngles, [angles.X, angles.Y, angles.Z]);
            game.mem.I32(entity + GE.r_contents) = contents;
            // SV_AreaEntities tests r.absmin / r.absmax, as SV_LinkEntity leaves them.
            game.WriteVec(entity + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), [origin.X - radius, origin.Y - radius, origin.Z - radius]);
            game.WriteVec(entity + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax), [origin.X + radius, origin.Y + radius, origin.Z + radius]);
            game.CM_LinkEntity(number, [origin.X - radius, origin.Y - radius, origin.Z - radius],
                [origin.X + radius, origin.Y + radius, origin.Z + radius], (uint)contents);
        }
        bool AxisOf(T6GjkEntityInfo info, Vector3 angles, Vector3 origin)
        {
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
            return info.Mat.X == new Vector3(axis[0], axis[1], axis[2]) && info.Mat.Y == new Vector3(axis[3], axis[4], axis[5]) &&
                info.Mat.Z == new Vector3(axis[6], axis[7], axis[8]) && info.Mat.W == origin;
        }

        // ---- 00601780: the first model's collmap geom list, through the DObj filter.
        // Prefer a list with a primitive (box / cylinder) geom so every shape kind present is exercised.
        uint model = 0, list = 0;
        foreach (var asset in game.Database.AssetsOfType(XAssetType.XModel))
        {
            if (game.Database.IsDefault(XAssetType.XModel, asset.Name) || z.U8(asset.Header + (uint)L.XModel.numCollmaps) == 0) continue;
            uint candidate = z.U32(z.U32(asset.Header + (uint)L.XModel.collmaps));
            if (candidate == 0 || z.U32(candidate + (uint)L.PhysGeomList.count) == 0 ||
                z.I32(candidate + (uint)L.PhysGeomList.contents) == 0) continue;
            uint first = z.U32(candidate + (uint)L.PhysGeomList.geoms);
            bool primitive = Enumerable.Range(0, (int)z.U32(candidate + (uint)L.PhysGeomList.count))
                .Any(g => z.U32(first + (uint)g * (uint)L.PhysGeomInfo.Size + (uint)L.PhysGeomInfo.brush) == 0);
            if (model == 0 || primitive) { model = asset.Header; list = candidate; }
            if (primitive) break;
        }
        rig.Check(model != 0, "loaded zones carry an XModel whose first collmap has geoms");
        if (model == 0) return;
        int listContents = z.I32(list + (uint)L.PhysGeomList.contents);
        game.mem.U16(entity + GE.s_eType) = 0; game.mem.I32(entity + GE.s_solid) = 0; game.mem.I32(entity + 0x58) = 0;
        game.mem.U16(entity + GE.classname) = 0;
        game.Com_ServerDObjCreate(number, [model], [0xff]);
        try
        {
            Vector3 origin = new(200, 50, 10), angles = new(10, 90, 5);
            float radius = z.F32(model + (uint)L.XModel.radius) + 1f;
            Place(origin, angles, radius, listContents);
            var q = Query(listContents, new(-1000), new(1000));
            var infos = q.TotalGeomInfos.Where(gi => gi.EntityInfo?.Entity == entity).ToList();
            // Expected shapes in list order: brushes meeting the mask (no sides: a brush aabb), type-1 boxes (an OBB
            // when any orientation row's squared length exceeds 0.01) and cylinders.
            var expected = new List<(int Type, int Contents, bool Brush)>();
            uint geoms = z.U32(list + (uint)L.PhysGeomList.geoms);
            for (uint g = 0; g < z.U32(list + (uint)L.PhysGeomList.count); ++g)
            {
                uint geom = geoms + g * (uint)L.PhysGeomInfo.Size, brush = z.U32(geom + (uint)L.PhysGeomInfo.brush);
                if (brush != 0)
                {
                    int bc = z.I32(brush + L.BrushWrapper.contents);
                    if ((bc & listContents) != 0)
                        expected.Add((z.U32(brush + L.BrushWrapper.numsides) == 0 ? 1 : 2, bc, true));
                    continue;
                }
                if (z.I32(geom + (uint)L.PhysGeomInfo.type) != 1) { expected.Add((5, listContents, false)); continue; }
                bool rotated = false;
                for (uint row = 0; row < 3; ++row)
                {
                    Vector3 o = V(z, geom + (uint)L.PhysGeomInfo.orientation + row * 12);
                    rotated |= (o.X * o.X + o.Y * o.Y) + o.Z * o.Z > 0.01f;
                }
                expected.Add((rotated ? 6 : 1, listContents, false));
            }
            rig.Check(infos.Count == expected.Count && infos.Select(gi => (gi.Cg.Type, gi.Cg.Contents, gi.Cg.HasBrush))
                .SequenceEqual(expected), $"collmap geoms are the list's shapes in order ({infos.Count} of {expected.Count}: " +
                string.Join(",", expected.GroupBy(e => e.Type).Select(g => $"type{g.Key}x{g.Count()}")) + ")");
            rig.Check(infos.All(gi => gi.Cg.Flags == 0x15 && AxisOf(gi.EntityInfo!, angles, origin)),
                "collmap geoms carry flags 0x15 under the AnglesToAxis entity transform (006c7700)");
            rig.Check(infos.All(gi => gi.AabbMin.X <= gi.AabbMax.X && gi.AabbMin.Y <= gi.AabbMax.Y && gi.AabbMin.Z <= gi.AabbMax.Z),
                "collmap geom world boxes come from each shape's calc_aabb");
            var solid = infos.FirstOrDefault(gi => !gi.Cg.HasBrush);
            if (solid is not null)
                rig.Check(Trace((solid.AabbMin + solid.AabbMax) * 0.5f, listContents),
                    "a hull swept into a collmap shape hits the DObj entity through the shared solver");
            game.CM_UnlinkEntity(number);
            // 0056bd40: an entity whose r.contents meet the mask but whose DObj contents do not is dropped.
            uint dobjContents = game.Com_GetServerDObj(number)!.Shapes[0].Contents;
            int other = 1;
            while (other != 0 && ((uint)other & dobjContents) != 0) other <<= 1;
            if (other != 0)
            {
                Place(origin, angles, radius, listContents | other);
                q = Query(other, new(-1000), new(1000));
                rig.Check(q.TotalGeomInfos.All(gi => gi.EntityInfo?.Entity != entity),
                    "DObjHasContents (0056bd40) drops an entity whose models miss the mask");
                game.CM_UnlinkEntity(number);
            }
        }
        finally
        {
            game.Com_SafeServerDObjFree(number);
            game.CM_UnlinkEntity(number);
        }

        // ---- 0063b4e0: a script brush model's brushes under its cmodel leaf.
        uint header = game.LevelClipMapHeader();
        uint cmodels = z.U32(header + L.clipMap_t.cmodels), nodes = z.U32(header + L.clipMap_t.info + L.ClipInfo.leafbrushNodes);
        uint brushes = z.U32(header + L.clipMap_t.info + L.ClipInfo.brushes);
        int subModels = z.I32(header + L.clipMap_t.numSubModels);
        int sub = -1;
        for (int i = 1; i < subModels && sub < 0; ++i)
        {
            uint leaf = cmodels + (uint)i * L.cmodel_t.Size + L.cmodel_t.leaf;
            if (z.I32(leaf + L.cLeaf_s.leafBrushNode) != 0 && z.I32(leaf + L.cLeaf_s.brushContents) != 0) sub = i;
        }
        rig.Check(sub > 0, "the level clip map has a brush submodel");
        if (sub < 0) return;
        uint subLeaf = cmodels + (uint)sub * L.cmodel_t.Size + L.cmodel_t.leaf;
        int mask = z.I32(subLeaf + L.cLeaf_s.brushContents);
        var brushSet = new HashSet<uint>();
        void Collect(uint node)
        {
            if ((mask & z.I32(node + L.cLeafBrushNode_s.contents)) == 0) return;
            short count = z.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (count > 0)
            {
                uint brushList = z.U32(node + L.cLeafBrushNode_s.data);
                for (int i = 0; i < count; ++i)
                {
                    uint brush = brushes + z.U16(brushList + (uint)i * 2) * (uint)L.cbrush_t.Size;
                    if ((z.I32(brush + L.cbrush_t.contents) & mask) != 0) brushSet.Add(brush);
                }
                return;
            }
            if (count < 0) Collect(node + (uint)L.cLeafBrushNode_s.Size);
            Collect(node + z.U16(node + L.cLeafBrushNode_s.data + 8) * (uint)L.cLeafBrushNode_s.Size);
            Collect(node + z.U16(node + L.cLeafBrushNode_s.data + 10) * (uint)L.cLeafBrushNode_s.Size);
        }
        Collect(nodes + (uint)z.I32(subLeaf + L.cLeaf_s.leafBrushNode) * L.cLeafBrushNode_s.Size);
        game.mem.U16(entity + GE.classname) = (ushort)game.scr_const["script_brushmodel"];
        game.mem.U16(entity + GL.gentity_t.s + GL.entityState_s.index) = (ushort)sub;
        game.mem.I32(entity + GE.s_solid) = 0xffffff;
        try
        {
            float modelRadius = z.F32(cmodels + (uint)sub * L.cmodel_t.Size + L.cmodel_t.radius) + 1f;
            foreach (Vector3 angles in new[] { Vector3.Zero, new Vector3(0, 90, 0) })
            {
                Vector3 origin = new(-150, 120, 30);
                Place(origin, angles, modelRadius, mask);
                var q = Query(mask, origin - new Vector3(modelRadius), origin + new Vector3(modelRadius));
                var infos = q.TotalGeomInfos.Where(gi => gi.EntityInfo?.Entity == entity).ToList();
                rig.Check(infos.Count == brushSet.Count && infos.All(gi => gi.Cg.HasBrush && gi.Cg.Flags == 0x15 &&
                    (gi.Cg.Type == 2 || gi.Cg.Type == 1) && AxisOf(gi.EntityInfo!, angles, origin)),
                    $"brush model {sub} yaw {angles.Y}: one brush geom per distinct leaf brush ({infos.Count} of {brushSet.Count})");
                game.CM_UnlinkEntity(number);
                // Brush model brushes sit at their authored world coordinates: shift the entity so the first brush aabb
                // centers on the origin, inside this suite's sector tree, and sweep a hull into it.
                var first = infos.FirstOrDefault(gi => gi.Cg.Type == 1);
                if (first is not null)
                {
                    Place(origin - (first.AabbMin + first.AabbMax) * 0.5f, angles, modelRadius, mask);
                    rig.Check(Trace(Vector3.Zero, mask),
                        $"brush model {sub} yaw {angles.Y}: a hull swept into a brush aabb hits the script brush model");
                    game.CM_UnlinkEntity(number);
                }
            }
        }
        finally
        {
            game.CM_UnlinkEntity(number);
            game.mem.U16(entity + GE.classname) = 0;
            game.mem.U16(entity + GL.gentity_t.s + GL.entityState_s.index) = 0;
            game.mem.I32(entity + GE.s_solid) = 0;
            game.mem.I32(entity + GE.r_contents) = 0;
        }
    }
}
