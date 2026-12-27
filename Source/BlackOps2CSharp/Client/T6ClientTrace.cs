using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The cgame point trace: CG_TracePoint (t6mp 007e54f0, reached through the wrapper 006c6c00 that builds the default
// col_context with 005704d0 and passes locational = 1, staticModels = 1).
//
//   1. the world: G_Trace 005cae50 (the clip map trace the server's G_LocationalTrace calls too), hit type / id from the
//      fraction (1.0: none, else entity 0x3fe);
//   2. unless the fraction is 0: the static-model pass 004eb460, the same function as the server's;
//   3. unless the fraction is 0: CG_PointTraceToEntities_r 007e5220 over the client entity collision tree (cgEntCollWorld,
//      cg_colltree), each candidate through CG_PointTraceToEntity 004912f0;
//   4. with checkRopes: the rope trace 005a0fd0 and the glass trace 005a3ba0.
//
// The entity pass here walks the admitted centities in entity-number order. Retail walks its sector tree; the two differ
// only in which of two entities hit at exactly the same fraction is reported (a later hit must be strictly nearer:
// 00491597 / 004917ac) and the tree itself is a broad phase over the same link bounds the per-entity test repeats.
//
// What CG_PointTraceToEntity needs per entity, and what exists:
//   * an entity without a client DObj and with solid != 0: its brush model (solid 0xffffff) or the temp box of its
//     solid-encoded bounds, at its cgame pose. Ported for general entities and script movers (their interpolated pose
//     is the cgame model owner's); another type needs its interpolated pose angles and traps.
//   * a character with a DObj (player, corpse, actor): contents 0x8000 and the locational box (-36 -36 -10)..(36 36 72)
//     about the pose origin (CG_CalcWorldBounds 00680477), then DObjTraceline over the posed hitboxes
//     (T6ClientDObjTrace.cs: a player's or corpse's posed DObj is its presentation's).
//   * any other entity with a DObj: DObjGetContents of the DObj CG_PreProcess_GetDObj composed, its link bounds
//     (CG_CalcWorldBounds of DObjCalcBounds) and DObjGeomTraceline over the client skeleton: T6ClientDObjTrace.cs.
// ============================================================================
internal sealed partial class T6ClientScriptWorld
{
    internal T6Trace CG_TracePoint(Vector3 start, Vector3 end, int passEntityNum, uint contentMask, bool locational,
        bool staticModels, bool checkRopes)
    {
        RequireGameplayPhase();
        T6Trace trace = game.CM_PointTraceWorld(start, end, contentMask);                       // 007e5512 005cae50
        if (trace.Fraction == 0.0f) return trace;                                               // 007e554b
        if (staticModels)
        {
            trace = game.CM_PointTraceStaticModels(start, end, contentMask, trace);             // 007e557b 004eb460
            if (trace.Fraction == 0.0f) return trace;
        }
        // 007e5599..007e5698: the extents (start, end, 1 / (start - end), 005772f0), the ignore parameters (the pass
        // entity itself, no parent), the surface priority map of bullets (00d4cff4).
        Span<float> a = [start.X, start.Y, start.Z], b = [end.X, end.Y, end.Z], inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i) inv[i] = a[i] - b[i] == 0.0f ? 0.0f : 1.0f / (a[i] - b[i]);
        traceDescriptions = null;   // the received compositions are read once per trace (T6ClientDObjTrace.cs)
        try
        {
            foreach (int number in entities.Keys.OrderBy(number => number).ToArray())
            {
                if (number == passEntityNum) continue;                                          // 007e52ee
                PointTraceToEntity(number, a, b, inv, start, end, passEntityNum, contentMask, locational, ref trace);
                if (trace.Fraction == 0.0f) return trace;                                       // 007e5344
            }
        }
        finally { traceDescriptions = null; }
        if (checkRopes)
            throw new GscTrapException(0x007e56a6, "CG_TracePoint with checkRopes: the rope trace (005a0fd0) and the glass trace (005a3ba0) are not ported");
        return trace;
    }

    // ===== t6mp 004912f0: CG_PointTraceToEntity =====
    void PointTraceToEntity(int number, ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> inv, Vector3 start,
        Vector3 end, int passEntityNum, uint contentMask, bool locational, ref T6Trace trace)
    {
        // 00491332..00491369: ignoreSelf with a base entity other than 0x3ff (ignoreParent has no parent here).
        if (passEntityNum != 0x3ff && number == passEntityNum) return;
        byte[] image = entities[number].Image;
        int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        uint solid = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.solid));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        bool dobj = locational && HasClientDObj(number);                                     // 0049136f 005d2590
        if (solid == 0 && !dobj) return;                                                        // 00491393
        if ((flags & 1) != 0 || type == 0x14) return;                                           // 004913a4, 004913b1
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        if (dobj)
        {
            // A player, corpse or actor is a character whatever its models: only another type's DObj is read, as
            // CG_PreProcess_GetDObj composed it (T6ClientDObjTrace.cs). An actor whose loopFx.period is 1 traces its model
            // collision (00491506) and is composed too.
            bool modelArmActor = type == 0x10 &&
                BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 4)) == 1;
            TraceDObj? composition = type is 1 or 2 or 0x12 || type == 0x10 && !modelArmActor ? null : ComposeTraceDObj(number, type, image);
            uint[] models = composition?.Models.Select(model => model.Model).ToArray() ?? [];
            var memory = game.Database.Memory;
            // 004913c8..00491418: a character (player, corpse, actor, actor corpse), a surfType-7 entity whose first
            // model has no collision map (005ce870 -> 0048eb30: XModel.numCollmaps), or a ragdoll (none exists here)
            // takes contents 0x8000 and the hit-location trace.
            bool character = type is 1 or 2 or 0x10 or 0x12 ||
                image[GL.entityState_s.surfType] == 7 && (models.Length == 0 || memory.U8(models[0] + (uint)T6.Content.Loader.L.XModel.numCollmaps) == 0);
            // DObjGetContents (006ab680): XModelGetContents (00471070) of every model, its own contents and those of
            // its collision maps' geometry lists.
            uint contents = 0;
            if (character) contents = 0x8000;
            else
                foreach (uint xmodel in models)
                {
                    contents |= memory.U32(xmodel + (uint)T6.Content.Loader.L.XModel.contents);
                    uint collmaps = memory.U32(xmodel + (uint)T6.Content.Loader.L.XModel.collmaps);
                    for (uint n = 0, count = memory.U8(xmodel + (uint)T6.Content.Loader.L.XModel.numCollmaps); n < count; ++n)
                        if (memory.U32(collmaps + n * 4) is var geomList and not 0)
                            contents |= memory.U32(geomList + (uint)T6.Content.Loader.L.PhysGeomList.contents);
                }
            if ((contentMask & contents) == 0) return;                                          // 00491479
            // CG_CalcWorldBounds 00680477: the pose origin plus actorLocationalMins / Maxs (00d5fb8c / 00d5fb98). A ragdoll
            // takes the larger box (00d5fb74 / 00d5fb80); no client ragdoll exists.
            if (!character)
            {
                // CG_CalcWorldBounds 006804ee (DObjCalcBounds under the pose), then DObjGeomTraceline (004432d0).
                TraceClientDObjGeometry(number, composition!.Value, contents, a, b, inv, start, end, contentMask, ref trace, true);
                return;
            }
            Vector3 origin = CentPose(number).Origin;
            lo[0] = origin.X + -36.0f; lo[1] = origin.Y + -36.0f; lo[2] = origin.Z + -10.0f;
            hi[0] = origin.X + 36.0f; hi[1] = origin.Y + 36.0f; hi[2] = origin.Z + 72.0f;
            if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) return;   // 0049149f 0046a440
            if (modelArmActor && composition is { } actorDObj)
            {
                // 00491515: an actor with loopFx.period 1 takes DObjGeomTraceline inside its locational box.
                TraceClientDObjGeometry(number, actorDObj, contents, a, b, inv, start, end, contentMask, ref trace, false);
                return;
            }
            // 0049151d: DObjTraceline (00499ce0) over the posed hit boxes (T6ClientDObjTrace.cs).
            TraceClientDObjHitBoxes(number, type, image, composition, contents, start, end, ref trace);
            return;
        }
        // ---- no DObj: the brush model or the temp box (00491611..004917b8) ----
        // CG_GetEntityBModelContents 0068f170.
        bool brush = solid == 0xffffff;
        int model = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
        uint bmodelContents = brush ? game.CM_SubmodelContents(model) : type == 1 ? 0x2000000u : type == 0x10 ? 0x8000u : type == 0x12 ? 0x4000000u : 1u;
        if ((contentMask & bmodelContents) == 0) return;                                        // 0049161e
        // cent->pose of any entity type (a planted missile, an item, a player without a DObj...): the cgame pose resolver.
        var pose = CentPose(number);
        // CG_GetEntityBModelBounds 0044d190: the brush model's bounds, or the box the solid word encodes.
        Vector3 mins, maxs;
        if (brush) (mins, maxs) = game.CM_ModelBounds(model);
        else
        {
            float xy = solid & 0xff;
            mins = new(1.0f - xy, 1.0f - xy, 1.0f - (float)(int)((solid >> 8 & 0xff) - 1));
            maxs = new(xy - 1.0f, xy - 1.0f, (float)(int)((solid >> 16 & 0xff) - 0x20) - 1.0f);
        }
        // pose.absmin / absmax as CG_LinkEntity keeps them: phys_calc_world_aabb (004c6450) of the box under the pose.
        WorldAabb(mins, maxs, pose.Origin, pose.Angles, lo, hi);
        if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) return;   // 00491642 0046a440
        float before = trace.Fraction;
        if (brush)
            // 0049179f 00481bb0: CM_TransformedBoxTrace of the submodel at the pose origin and angles.
            game.CM_TransformedSubmodelTrace(start, end, Vector3.Zero, Vector3.Zero, (uint)model, contentMask, pose.Origin, pose.Angles, ref trace);
        else
        {
            // 00491759 00502710: CM_TempBoxModel(mins, maxs, contents), unrotated, at the pose origin.
            var state = new T6EntityCapsuleTrace.State { Fraction = trace.Fraction, Normal = trace.Normal, SurfaceFlags = trace.Sflags,
                Contents = trace.Cflags ?? 0, AllSolid = trace.AllSolid, StartSolid = trace.StartSolid, Walkable = trace.Walkable };
            T6EntityCapsuleTrace.Clip(start - pose.Origin, end - pose.Origin, Vector3.Zero, mins, maxs, bmodelContents, state);
            // CM_Trace 00556b28: the walkability fallback follows the model trace.
            if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
            trace = trace with { Fraction = state.Fraction, Normal = state.Normal, Sflags = state.SurfaceFlags,
                Cflags = state.Contents, AllSolid = state.AllSolid, StartSolid = state.StartSolid, Walkable = state.Walkable };
        }
        if (!(trace.Fraction < before)) return;                                                 // 004917ac
        // 004917b3..004917d5: modelIndex / partName / partGroup 0, boneIndex 0xfe; the entity and its contents.
        trace = trace with { ModelIndex = 0, PartName = 0, PartGroup = 0, BoneIndex = 0xfe,
            HitType = T6TraceHitType.Entity, HitId = number, Cflags = bmodelContents };
    }

    // phys_calc_world_aabb (004c6450) of the local box (mins, maxs) under AnglesToAxis(angles) and the origin.
    static void WorldAabb(Vector3 mins, Vector3 maxs, Vector3 origin, Vector3 angles, Span<float> lo, Span<float> hi)
    {
        Vector3 half = new((maxs.X - mins.X) * 0.5f, (maxs.Y - mins.Y) * 0.5f, (maxs.Z - mins.Z) * 0.5f);
        Vector3 center = new((mins.X + maxs.X) * 0.5f, (maxs.Y + mins.Y) * 0.5f, (maxs.Z + mins.Z) * 0.5f);
        T6View.AngleVectors(angles, out var forward, out var right, out var up);
        // AnglesToAxis: axis[0] forward, axis[1] left (the right vector negated), axis[2] up.
        Vector3 x = forward, y = new(-right.X, -right.Y, -right.Z), z = up;
        float ex = half.Y * MathF.Abs(y.X) + half.X * MathF.Abs(x.X) + half.Z * MathF.Abs(z.X);
        float ez = half.X * MathF.Abs(x.Z) + half.Y * MathF.Abs(y.Z) + half.Z * MathF.Abs(z.Z);
        float ey = half.Y * MathF.Abs(y.Y) + half.X * MathF.Abs(x.Y) + half.Z * MathF.Abs(z.Y);
        float cy = origin.Y + x.Y * center.X + y.Y * center.Y + z.Y * center.Z;
        float cx = origin.X + x.X * center.X + center.Y * y.X + z.X * center.Z;
        float cz = origin.Z + x.Z * center.X + y.Z * center.Y + z.Z * center.Z;
        lo[0] = cx - ex; lo[1] = cy - ey; lo[2] = cz - ez;
        hi[0] = cx + ex; hi[1] = cy + ey; hi[2] = cz + ez;
    }
}

// The clip map half of the client trace: the functions CG_TracePoint shares with the server's G_LocationalTrace. They read
// the level's collision data only, never a server entity.
internal sealed partial class T6ServerGame
{
    // ===== t6mp 005cae50 as CG_TracePoint calls it (007e5512): the point trace of the level =====
    internal T6Trace CM_PointTraceWorld(Vector3 start, Vector3 end, uint mask)
    {
        T6Trace world = T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, start, Vector3.Zero, Vector3.Zero, end, mask);
        bool noHit = world.Fraction == 1.0f;                                                    // 007e551f
        return world with { HitType = noHit ? T6TraceHitType.None : T6TraceHitType.Entity, HitId = noHit ? 0 : T6CmTrace.WorldEntityNum };
    }

    // ===== t6mp 004eb460 as CG_TracePoint calls it (007e557b): the static-model pass =====
    internal T6Trace CM_PointTraceStaticModels(Vector3 start, Vector3 end, uint mask, T6Trace trace)
    {
        var state = new StaticModelTraceState
        {
            Fraction = trace.Fraction, Normal = trace.Normal, Sflags = trace.Sflags, Cflags = trace.Cflags ?? 0,
            HitType = trace.HitType, HitId = trace.HitId, AllSolid = trace.AllSolid, StartSolid = trace.StartSolid,
        };
        LocationalStaticModels(start, end, state, mask);
        return state.HitModel == 0 ? trace : trace with
        {
            Fraction = state.Fraction, Normal = state.Normal, Sflags = state.Sflags, Cflags = state.Cflags,
            HitType = state.HitType, HitId = state.HitId, AllSolid = state.AllSolid, StartSolid = state.StartSolid,
        };
    }

    // intersect_extents_aabb (t6mp 0046a440).
    internal static bool CM_IntersectExtentsAabb(ReadOnlySpan<float> start, ReadOnlySpan<float> end, ReadOnlySpan<float> invDelta,
        ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, float fraction) =>
        IntersectExtentsAabb(start, end, invDelta, mins, maxs, fraction);

    uint SubmodelAddress(int model, uint address)
    {
        uint header = LevelClipMapHeader();
        XMemory m = Database.Memory;
        if ((uint)model >= (uint)m.I32(header + L.clipMap_t.numSubModels))
            throw Trap(address, $"brush model {model} is outside cm.cmodels (retail reads the thread's temp box model)");
        return m.U32(header + L.clipMap_t.cmodels) + (uint)(model * L.cmodel_t.Size);
    }

    // CG_GetEntityBModelContents (t6mp 0068f170): cm.cmodels[model].leaf.terrainContents | brushContents.
    internal uint CM_SubmodelContents(int model)
    {
        uint leaf = SubmodelAddress(model, 0x0068f170) + L.cmodel_t.leaf;
        return Database.Memory.U32(leaf + L.cLeaf_s.terrainContents) | Database.Memory.U32(leaf + L.cLeaf_s.brushContents);
    }

    // CM_ModelBounds: cm.cmodels[model].mins / maxs.
    internal (Vector3 Mins, Vector3 Maxs) CM_ModelBounds(int model)
    {
        uint address = SubmodelAddress(model, 0x0044d190);
        XMemory m = Database.Memory;
        Vector3 V(uint at) => new(m.F32(at), m.F32(at + 4), m.F32(at + 8));
        return (V(address + L.cmodel_t.mins), V(address + L.cmodel_t.maxs));
    }
}

// The client trace builtins.
internal static class T6ClientTraceBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007ca650 (body 00480c80): CScr_BulletTrace =====
        // (start, end, hitCharacters, ignoreEntity [, flag]): mask 0x280e833, 0x806833 when hitCharacters is 0; an entity
        // object in parameter 3 is the pass entity; with exactly five parameters a set fifth clears mask bit 0x20.
        GscNatives.Register(0x007ca650, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ca650);
            Span<float> s = stackalloc float[3], e = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, s);                                                // 007ca677 006be970
            GscVm.Scr_GetVector(instance, 1, e);
            uint mask = GscVm.Scr_GetInt(instance, 2) == 0 ? 0x806833u : 0x280e833u;            // 007ca68e
            int pass = 0x3ff;
            // 007ca6a3..007ca6ff: a pointer of type entity: cg_entities[ref.client][ref.entnum].nextState.number.
            if (GscVm.Scr_GetType(instance, 3) == 1 && GscVm.Scr_GetPointerType(instance, 3) == 0x14) // VAR_ENTITY
            {
                var reference = GscVm.Scr_GetEntityRef(instance, 3);
                if (reference.client != 0) throw new GscTrapException(0x007ca650, "bullettrace ignore entity has no local-client owner");
                pass = reference.entnum;
            }
            if (GscVm.Scr_GetNumParam(instance) == 5 && GscVm.Scr_GetInt(instance, 4) != 0) mask &= 0xffffffdf;   // 007ca708
            Vector3 start = new(s[0], s[1], s[2]), end = new(e[0], e[1], e[2]);
            T6Trace trace = world.CG_TracePoint(start, end, pass, mask, locational: true, staticModels: true, checkRopes: false);   // 007ca73d 006c6c00
            GscVm.Scr_MakeArray(instance);
            GscVm.Scr_AddFloat(instance, trace.Fraction);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["fraction"]);
            float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
            GscVm.Scr_AddVector(instance, [dx * trace.Fraction + start.X, dy * trace.Fraction + start.Y, dz * trace.Fraction + start.Z]);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["position"]);
            // Trace_GetEntityHitId 004ac3d0: dynents and glass report the world; the world and no hit add undefined.
            int hit = trace.HitType is 2 or 3 or 4 ? 0x3fe : trace.HitType == 1 ? trace.HitId : 0x3ff;
            if (hit is 0x3ff or 0x3fe) GscVm.Scr_AddUndefined(instance);
            else GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, hit, 0, 0));
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["entity"]);
            AddNormalAndSurface(instance, trace.Fraction, trace.Normal, trace.Sflags, dx, dy, dz);
        }));
        // ===== t6mp 007c1260 (body 004810b0): CScr_TracePoint =====
        // (start, end): CM_TracePointDown (0052e720) with mask 0x280e833: the level only. The position is the end for a
        // trace that reached it, else CM_TracePointDown's endpos: the hit point when the surface has a type or the trace
        // started solid, and the start otherwise.
        GscNatives.Register(0x007c1260, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c1260);
            Span<float> s = stackalloc float[3], e = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, s);
            GscVm.Scr_GetVector(instance, 1, e);
            Vector3 start = new(s[0], s[1], s[2]), end = new(e[0], e[1], e[2]);
            T6Trace trace = T6CmTrace.ToPmoveTrace(T6CmTrace.Clip(world.Game.LevelCollision.Geometry, start, end, Vector3.Zero, Vector3.Zero, 0x280e833));
            float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
            uint sflags; Vector3 position;
            if (trace.Fraction != 1.0f && (trace.Sflags & 0x3f00000) != 0)
            {
                position = new(dx * trace.Fraction + start.X, dy * trace.Fraction + start.Y, dz * trace.Fraction + start.Z);
                sflags = trace.Sflags;
            }
            else if (trace.StartSolid) { position = start; sflags = trace.Sflags; }
            else { position = start; sflags = 0; }
            GscVm.Scr_MakeArray(instance);
            GscVm.Scr_AddFloat(instance, trace.Fraction);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["fraction"]);
            if (1.0f <= trace.Fraction) position = end;
            GscVm.Scr_AddVector(instance, [position.X, position.Y, position.Z]);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["position"]);
            AddNormalAndSurface(instance, trace.Fraction, trace.Normal, sflags, dx, dy, dz);
        }));
    }

    // The tail both builtins share: a trace that reached its end reports the normalised start-to-end direction and the
    // surface type "none"; otherwise the hit normal and the surface type's name (sflags >> 20 & 0x3f: 1..31 by 0064e8f0,
    // else "default").
    static void AddNormalAndSurface(GscInstance instance, float fraction, Vector3 normal, uint sflags, float dx, float dy, float dz)
    {
        if (1.0f > fraction)
        {
            GscVm.Scr_AddVector(instance, [normal.X, normal.Y, normal.Z]);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["normal"]);
            int type = T6SurfaceTypes.SurfaceType(sflags);
            string name = (uint)(type - 1) < 0x1f ? T6SurfaceTypes.InfoParms[type - 1].Name : "default";
            GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(name + "\0"));
        }
        else
        {
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (!(-length < 0.0f)) length = 1.0f;
            float scale = 1.0f / length;
            GscVm.Scr_AddVector(instance, [dx * scale, dy * scale, dz * scale]);
            GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["normal"]);
            GscVm.Scr_AddConstString(instance, instance.scr_const!["none"]);
        }
        GscVm.Scr_AddArrayStringIndexed(instance, instance.scr_const!["surfacetype"]);
    }
}
