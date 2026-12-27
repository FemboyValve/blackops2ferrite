using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// The client thread's entity domain of the GJK player query: what gjk_query (t6zm 00468830, t6mp 006efe1e) visits for
// flag 2 when the query is not the server thread's (gjk_query_input.m_is_server_thread, set by setup_gjkcc_input t6zm
// 0066ae80 / t6mp 00406640 from pm->handler == 1). The predicting local player's Pmove (CG_PredictPlayerState, handler 0)
// therefore collides with the centities the server's Pmove collides with as gentities: closed zombie doors (script
// brushmodels), perk machines and other script models (DObj collmaps), other players and actors (hull cylinders), glass.
//
//   gjk_query_cents  t6zm 00492f90 / t6mp 00454700 (recovered server 00742840):
//       ++m_cent_query_visitor_count; the cg.movers list (cgArray +0x84558, count +0x84658: every processed centity whose
//       nextState.lerp.eFlags2 has 0x80000000, 005439a0), then CG_AreaEntities (006275b0 -> CG_AreaEntities_r 004b3460,
//       each linked entity through 007e42f0) over the query box. Each candidate: not eFlags2 0x1000000, not the pass entity,
//       not eFlags 1, below 0x400; the DObj filter (006dea00) with Com_GetClientDObj (00612dd0): a DObj without a collmap on
//       its first model (00543ed0) is skipped, else DObjHasContents (0056bd40); without that DObj the brush model arm:
//       solid 0, or a brush model with eFlags 1, is skipped, else CG_GetEntityBModelContents (0047e4e0) & contents.
//   gjk_query_output::add(centity_t*)  t6zm 004c17f0 / t6mp 00686090: the ET_CENT entity info (identity axes at
//       cent->pose.origin for eType 1 / 0x10 whose lerp.u.loopFx.period is not 1, 004f9830; else AnglesToAxis of
//       cent->pose.angles), then create_gjk_geom(cgCollWorldLocalClientNum, cent, query, 1, contents, 0, 0).
//   create_gjk_geom (client)  t6zm 005bcf60 / t6mp (recovered server 0073d9f0): the hull cylinder, the brush model
//       (0063b4e0) or the DObj arm (008e8460), with CG_GetEntityDObjContents (0058cd50) as the proxy contents.
//   query_should_pass_centity  (recovered server 007427e0): the cached query's filter of an ET_CENT geom.
//   gjk_query_glass  t6zm 006d30a0: the client arm lists clGlasses' records (GlassesClient::AreaGlasses 004743e0 ->
//       004034e0) and adds each through gjk_query_output::add(Glass*) (00404b10), shared with the server.
//
// The cgame entity collision sectors (cgEntCollWorld: CG_LinkEntity / CG_UnlinkEntity and the sector lists CG_AreaEntities_r
// walks) are T6ClientEntCollWorld.cs / T6ClientEntCollLink.cs: the packet entities are linked where CG_AddPacketEntities runs
// (CG_UpdatePacketEntityMovers) and the query visits them in sector-list order, each through CG_EntityInArea's own test (its link
// contents and the cent->pose.absmin / absmax CG_LinkEntity left). cg.movers is visited first, in snapshot order.
// PORT-DIVERGENCE (pose time): cent->pose is read through the cgame pose resolver at cg.time (CentPose). Retail's
// CG_DrawActiveFrame runs CG_AddPacketEntities (cg_view_mp.cpp:275) before CL_Input (:331) and CG_PredictPlayerState
// (:332), so the Pmove reads this frame's composed pose; T6ListenServer.Step runs T6ClientConnection.FinalClientScriptFrame (the
// CG_AddPacketEntities equivalent) before Prediction.AddCommand in the same order.
// A carrying mover's pose inside the Pmove is the one AdjustMovers (handler 0) set from its client record
// (CentPoseInPmove, Client/T6ClientMovers.cs), as retail's.
// ============================================================================
internal sealed partial class T6ClientScriptWorld
{
    ClientGjkSource? clientGjkSource;
    /// <summary>The admitted snapshot (nextSnap) as an identity: a DIAGNOSTIC owner's per-snapshot cache key.</summary>
    internal object? SnapshotIdentity => snapshot;
    /// <summary>The centity domain of this client's GJK player queries (the predicting local player's Pmove).</summary>
    internal T6GjkEntitySource GjkEntitySource => clientGjkSource ??= new(this);

    internal sealed class ClientGjkSource(T6ClientScriptWorld world) : T6GjkEntitySource
    {
        // setup_query_input (00853800) never reads a pass owner for a client thread's query (0x008538b6: -1).
        internal override int PassOwner(int number) => -1;

        internal override bool ShouldPass(T6GjkQueryInput input, uint entity) =>
            world.CG_GjkShouldPassCentity(input, (int)entity);

        // centity_t pointers are not retired: cg_entities keeps every slot (an entity that leaves the snapshot keeps its last
        // nextState), so retail has no use count to check. Only the domain's own kind may reach it.
        internal override void Validate(T6GjkEntityInfo info)
        {
            if (info.Type != T6GjkEntityType.Cent)
                throw new GscTrapException(0x00492f90, "GJK client query holds an entity info that is not a centity");
        }

        // Not a client thread's query (the server's gentity domain), or the dynent query (flag 4: gjk_query_dents 004c2550).
        internal override void PreflightAuxiliary(T6GjkQueryInput input)
        {
            if (input.IsServerThread)
                throw new GscTrapException(0x00468904, "GJK server-thread query bound to the client centity domain");
            if ((input.QueryFlags & 4) != 0)
                throw new GscTrapException(0x004c2550, "GJK dynamic entity query owner (gjk_query_dents) is not ported");
        }

        internal override void PreflightRegularDomain(T6GjkQueryInput input) => PreflightAuxiliary(input);

        internal override void Query(T6GjkQueryInput input, T6GjkQueryOutput output)
        {
            PreflightAuxiliary(input);
            world.CG_GjkQueryCents(input, output);                                              // 00468913 00492f90
            world.CG_GjkQueryGlasses(input, output);                                            // 0046891d 006d30a0
        }

        // gjk_trace (t6zm 0058e5d7..0058e5f0): an ET_CENT geom is a sentient when its nextState.eType is 0x10 or 1.
        internal override bool IsSentientSource(T6GjkEntityInfo info) =>
            world.GjkCentImage((int)info.Entity) is var image && GjkI16(image, GL.entityState_s.eType) is 0x10 or 1;

        /// <summary>Updates client glass state from the snapshot's t6.glass section (GlassesClient::ParseSnapshot).</summary>
        internal void AdmitGlassSnapshot(ServerSnapshot snap) => world.GlassesClient_ParseSnapshot(snap);

        /// <summary>Resets client glass records back to their initial intact state on restart.</summary>
        internal void ResetGlasses() => world.GlassesClient_Reset();
    }

    static short GjkI16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset));
    static uint GjkU32(byte[] image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));
    static int GjkI32(byte[] image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
    static uint GjkEFlags(byte[] image) => GjkU32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags);
    static uint GjkEFlags2(byte[] image) => GjkU32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2);
    static int GjkLoopFxPeriod(byte[] image) => GjkI32(image, GL.entityState_s.lerp + GL.LerpEntityState.u + 4);

    // cg_entities[slot].nextState of a slot the domain reached. A slot the snapshot no longer holds is not reachable within
    // one Pmove (the query's lists are reset at its epilog).
    byte[] GjkCentImage(int number) => entities.TryGetValue(number, out var entity) ? entity.Image :
        throw new InvalidOperationException($"GJK client query reached centity {number}, which the snapshot does not hold");

    // ===== query_should_pass_centity (recovered server 007427e0; inlined at t6zm 0049308e..004930c3) =====
    bool CG_GjkShouldPassCentity(T6GjkQueryInput input, int number)
    {
        byte[] image = GjkCentImage(number);
        if ((GjkEFlags2(image) & 0x1000000) != 0 || number == input.PassEntityNum) return true;
        return (GjkEFlags(image) & 1) != 0;
    }

    // ---- the client DObjs of one frame -------------------------------------------------------------------------------
    // Com_GetClientDObj (00612dd0) of each slot a query asks about, kept for the frame: a client frame runs every pending
    // command's Pmove against the same cg_entities, and the DObj owners answer from the frame's scene.
    readonly Dictionary<int, uint[]?> gjkFrameDObjs = [];
    (ServerSnapshot? Snapshot, int Time) gjkFrameKey;

    uint[]? GjkClientDObj(int number)
    {
        var key = (snapshot, ClientTime);
        if (gjkFrameKey != key)
        {
            gjkFrameDObjs.Clear();
            gjkFrameKey = key;
        }
        if (gjkFrameDObjs.TryGetValue(number, out var models)) return models;
        models = null;
        if (HasClientDObj(number))
        {
            bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
            models = DObjs.Models(new(number, predicted ? 0 : entities[number].Generation, predicted)) ??
                throw new GscTrapException(0x00612dd0, $"Com_GetClientDObj: entity {number} has a client DObj without its model list");
        }
        gjkFrameDObjs[number] = models;
        return models;
    }

    // ===== t6zm 00546790: XModelGetContents(model): its contents | each collision map's geometry list contents =====
    uint XModelGetContents(uint model)
    {
        XMemory m = game.Database.Memory;
        uint contents = m.U32(model + (uint)L.XModel.contents);
        uint collmaps = m.U32(model + (uint)L.XModel.collmaps);
        for (uint i = 0, count = m.U8(model + (uint)L.XModel.numCollmaps); i < count; ++i)
            if (m.U32(collmaps + i * 4) is var geomList and not 0)
                contents |= m.U32(geomList + (uint)L.PhysGeomList.contents);
        return contents;
    }

    // ===== t6zm 006fb220: DObjGetContents(dobj) =====
    uint DObjGetContents(uint[] models)
    {
        uint contents = 0;
        foreach (uint model in models) contents |= XModelGetContents(model);
        return contents;
    }

    // ===== t6zm 0056bd40: DObjHasContents(dobj, contents) =====
    bool DObjHasContents(uint[] models, int contents)
    {
        foreach (uint model in models)
            if (((uint)contents & XModelGetContents(model)) != 0) return true;
        return false;
    }

    // ===== t6zm 00543ed0: the DObj's first model has a collision map (0 models: none) =====
    bool DObjHasCollmap(uint[] models) =>
        models.Length != 0 && game.Database.Memory.U8(models[0] + (uint)L.XModel.numCollmaps) != 0;

    // ===== t6zm 006dea00: whether the entity is filtered through its DObj (eType 14 / 15 or loopFx.period 1: yes; a brush
    // model, an actor or a player: no; anything else: yes) =====
    static bool GjkClipsThroughDObj(byte[] image)
    {
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        if (type is 0xe or 0xf || GjkLoopFxPeriod(image) == 1) return true;
        if (GjkU32(image, GL.entityState_s.solid) == 0xffffff || type is 0x10 or 1) return false;
        return true;
    }

    // ===== t6zm 0058cd50: CG_GetEntityDObjContents(cent, dobj) =====
    // DObjGetContents, then the eType's own bit: players / corpses 0x2000000, vehicles (14 / 15) 0x800000, actors / actor
    // corpses 0x8000. The collmap test 00543ed0 of the other types' tail is discarded.
    uint CG_GetEntityDObjContents(byte[] image, uint[] models)
    {
        uint contents = DObjGetContents(models);
        return (ushort)GjkI16(image, GL.entityState_s.eType) switch
        {
            1 or 2 => contents | 0x2000000,
            0xe or 0xf => contents | 0x800000,
            0x10 or 0x12 => contents | 0x8000,
            _ => contents,
        };
    }

    // ===== t6zm 0047e4e0: CG_GetEntityBModelContents(cent) =====
    // A brush model: CM_ContentsOfModel (0067d300) of nextState.index (movsx); else by eType: player 0x2000000, actor 0x8000,
    // actor corpse 0x4000000, anything else 1.
    uint CG_GetEntityBModelContents(byte[] image)
    {
        if (GjkU32(image, GL.entityState_s.solid) == 0xffffff)
            return game.CM_SubmodelContents(GjkI16(image, GL.entityState_s.index));
        return (ushort)GjkI16(image, GL.entityState_s.eType) switch
        {
            1 => 0x2000000u,
            0x10 => 0x8000u,
            0x12 => 0x4000000u,
            _ => 1u,
        };
    }

    // ===== t6zm 0045f080: CG_GetEntityBModelBounds(cent, mins, maxs, NULL, NULL) =====
    // A brush model: CM_ModelBounds (005d6d60). A vehicle type (0xc..0xf): the radius in the low byte, (zd - 0x80) the
    // center height, the half height the radius again. Any other: the solid word's box (1 - xy .. xy - 1 across,
    // 1 - (zd - 1) .. (zu - 0x20) - 1 up).
    (Vector3 Mins, Vector3 Maxs) CG_GetEntityBModelBounds(byte[] image)
    {
        uint solid = GjkU32(image, GL.entityState_s.solid);
        if (solid == 0xffffff) return game.CM_ModelBounds(GjkI16(image, GL.entityState_s.index));
        return SolidBoxBounds((ushort)GjkI16(image, GL.entityState_s.eType), solid);
    }

    // 0045f0bb..0045f1bb: the box a non-brush solid word encodes (sar: the word is signed).
    internal static (Vector3 Mins, Vector3 Maxs) SolidBoxBounds(int type, uint solid)
    {
        int word = unchecked((int)solid);
        if (type is 0xe or 0xc or 0xd or 0xf)
        {
            float r = word & 0xff;
            float z = ((word >> 8) & 0xff) - 0x80;
            return (new(-r, -r, z - r), new(r, r, z + r));
        }
        float xy = word & 0xff;
        float down = ((word >> 8) & 0xff) - 1, up = ((word >> 16) & 0xff) - 0x20;
        return (new(1.0f - xy, 1.0f - xy, 1.0f - down), new(xy - 1.0f, xy - 1.0f, up - 1.0f));
    }

    // ---- the candidates ----------------------------------------------------------------------------------------------

    // gjk_query_cents' per-candidate test (t6zm 0049308e..00493170 / 004931ec..004932cc): the pass tests, then the DObj filter
    // or the brush model arm against the query's contents.
    bool CG_GjkCentCandidate(T6GjkQueryInput input, int number)
    {
        if (number >= 0x400 || !entities.TryGetValue(number, out var entity)) return false;
        byte[] image = entity.Image;
        if ((GjkEFlags2(image) & 0x1000000) != 0 || number == input.PassEntityNum || (GjkEFlags(image) & 1) != 0) return false;
        if (GjkClipsThroughDObj(image) && GjkClientDObj(number) is { } models)                   // 006dea00, 00612dd0
        {
            if (!DObjHasCollmap(models)) return false;                                          // 00543ed0
            return DObjHasContents(models, input.Contents);                                     // 0056bd40
        }
        uint solid = GjkU32(image, GL.entityState_s.solid);
        if (solid == 0 || solid == 0xffffff && (GjkEFlags(image) & 1) != 0) return false;
        return ((uint)input.Contents & CG_GetEntityBModelContents(image)) != 0;                 // 0047e4e0
    }

    // The DObjCalcBounds box of each composed non-character DObj, by entity incarnation and model list.
    readonly Dictionary<int, (int Generation, uint[] Models, Vector3 Mins, Vector3 Maxs)> gjkDObjLocalBounds = [];

    // cent->pose.absmin / absmax as CG_LinkEntity sets them. A DObj: CG_CalcWorldBounds (t6zm 007028a0, t6mp 00680380): a
    // character (eType 1 / 2 / 0x10 / 0x12, or surfType 7 whose first model has no collmap; not with loopFx.period 1) takes
    // the pose origin plus actorLocationalMins / Maxs (no client ragdoll exists: cent +5 is never set here), any other DObj
    // its DObjCalcBounds box (every model of the composition) under the pose, scaled by 1.0 (0046cb5f). Without a DObj:
    // CG_GetEntityBModelBounds (0045f080) with absmin / absmax: phys_calc_world_aabb (00690a10) of the brush model's bounds
    // or the box the solid word encodes (the vehicle encoding for eType 0xc..0xf). The caller has ruled out solid 0.
    void CentLinkBounds(int number, byte[] image, uint[]? models, Span<float> lo, Span<float> hi)
    {
        var pose = CentPose(number);
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        if (models is null)
        {
            var (mins, maxs) = CG_GetEntityBModelBounds(image);
            WorldAabb(mins, maxs, pose.Origin, pose.Angles, lo, hi);
            return;
        }
        bool character = (type is 1 or 2 or 0x10 or 0x12 || image[GL.entityState_s.surfType] == 7 && !DObjHasCollmap(models)) &&
            GjkLoopFxPeriod(image) != 1;
        if (character)
        {
            lo[0] = pose.Origin.X + -36.0f; lo[1] = pose.Origin.Y + -36.0f; lo[2] = pose.Origin.Z + -10.0f;
            hi[0] = pose.Origin.X + 36.0f; hi[1] = pose.Origin.Y + 36.0f; hi[2] = pose.Origin.Z + 72.0f;
            return;
        }
        int generation = entities[number].Generation;
        if (!gjkDObjLocalBounds.TryGetValue(number, out var local) || local.Generation != generation ||
            !local.Models.AsSpan().SequenceEqual(models))
        {
            // The received compositions are read once per link box (CG_LinkEntity / CentAbsBounds reset them around it).
            var dobj = ComposeTraceDObj(number, type, image) ??
                throw new GscTrapException(0x006804ee, $"CG_CalcWorldBounds: entity {number} (type {type}) holds a client DObj with no composition");
            DObjLocalBounds(dobj, TraceTables(dobj.Models), out Vector3 mins, out Vector3 maxs);
            local = (generation, models.ToArray(), mins, maxs);
            gjkDObjLocalBounds[number] = local;
        }
        T6DObjGeomTrace.CalcWorldBounds(local.Mins, local.Maxs, pose.Origin, pose.Angles, lo, hi);
    }

    /// <summary>The world box CG_GetEntityBModelBounds gives absMins / absMaxs (phys_calc_world_aabb 00690a10).</summary>
    internal static void BModelWorldBounds(Vector3 mins, Vector3 maxs, Vector3 origin, Vector3 angles, Span<float> lo, Span<float> hi) =>
        WorldAabb(mins, maxs, origin, angles, lo, hi);

    // ===== t6zm 0046cb10: CG_LinkEntity(lcn, entIndex), the cent->pose.absmin / absmax it leaves =====
    // A client DObj (Com_GetClientDObj 00612dd0): CG_CalcWorldBounds (007028a0). Without one and with a solid: the client
    // script bounds of cent flag 0x80000 (cent +0x378, set only on a client-script entity above 0x3ff, never on a packet
    // entity), else CG_GetEntityBModelBounds (0045f080) with the world box. Without one and solid 0: CG_UnlinkEntity
    // (005e7be0) leaves absmin / absmax as an earlier link wrote them, which this client does not keep.
    /// <summary>cent->pose.absmin / absmax of admitted entity <paramref name="number"/> as CG_LinkEntity sets them.</summary>
    internal (Vector3 Min, Vector3 Max) CentAbsBounds(int number)
    {
        byte[] image = FindPacketEntity(number)?.Image ??
            throw new GscTrapException(0x0046cb10, $"CG_LinkEntity: entity {number} is not admitted");
        uint[]? models = GjkClientDObj(number);
        if (models is null && GjkU32(image, GL.entityState_s.solid) == 0)
            throw new GscTrapException(0x0046cc99, $"CG_LinkEntity: entity {number} has neither a client DObj nor a solid; " +
                "CG_UnlinkEntity keeps the absmin / absmax of an earlier link, which the client owner does not keep (PORT-OMITTED)");
        bool owns = traceDescriptions == null;   // the received compositions are read once for this link box
        try
        {
            Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
            CentLinkBounds(number, image, models, lo, hi);
            return (new(lo[0], lo[1], lo[2]), new(hi[0], hi[1], hi[2]));
        }
        finally { if (owns) traceDescriptions = null; }
    }

    // ===== t6zm 00509800: DObjPhysicsGetBounds(obj, mins, maxs) -> XModelGetBounds (0047c6a0) of the first model =====
    /// <summary>The first model's XModel mins / maxs of entity <paramref name="number"/>'s client DObj; null without one.</summary>
    internal (Vector3 Mins, Vector3 Maxs)? DObjPhysicsGetBounds(int number)
    {
        if (GjkClientDObj(number) is not { } models) return null;
        if (models.Length == 0)
            throw new GscTrapException(0x00509800, $"DObjPhysicsGetBounds: entity {number}'s client DObj has no models");
        XMemory m = game.Database.Memory;
        uint at = models[0];
        Vector3 V(uint offset) => new(m.F32(offset), m.F32(offset + 4), m.F32(offset + 8));
        return (V(at + (uint)L.XModel.mins), V(at + (uint)L.XModel.maxs));                     // +0xac / +0xb8
    }

    // ===== t6zm 00492f90: gjk_query_cents(input, output) =====
    internal void CG_GjkQueryCents(T6GjkQueryInput input, T6GjkQueryOutput output)
    {
        RequireGameplayPhase();
        using var query = T6Profile.Scope(T6ProfileScopes.ClientGjkQuerycents);
        Vector3 mins = output.QueryAabbMin, maxs = output.QueryAabbMax;
        // Every candidate is decided (and its unported shapes refused) before the query's state changes.
        var candidates = new List<int>();
        // cg.movers (00493040..0049319a): the carrying movers the last CG_AddPacketEntities listed (T6ClientMovers.cs), at
        // most 0x40 (005439d3).
        foreach (int number in CgMovers)
            if (CG_GjkCentCandidate(input, number)) candidates.Add(number);
        // CG_AreaEntities (0049300c 006275b0), at most 0x400, in the sector lists' order.
        foreach (int number in CG_AreaEntities(mins, maxs, input.Contents, 0x400))
            if (CG_GjkCentCandidate(input, number)) candidates.Add(number);
        foreach (int number in candidates) CG_GjkPreflightGeom(number);
        output.BeginCentQuery();                                                                // 00492fa9
        foreach (int number in candidates) CG_GjkAddCent(input, number, output);                // 0049317d / 004932de 004c17f0
    }

    // The create_gjk_geom branches whose owners are not ported, refused before any query state changes: a brush model past
    // the clip map's submodels and a DObj without models (the same refusals as the gent query's).
    void CG_GjkPreflightGeom(int number)
    {
        byte[] image = entities[number].Image;
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        if (type is 0x10 or 1 && GjkLoopFxPeriod(image) != 1) return;
        if (GjkU32(image, GL.entityState_s.solid) == 0xffffff && type is not (0xe or 0xf))
        {
            game.Gjk_PreflightBrushModel((ushort)GjkI16(image, GL.entityState_s.index));
            return;
        }
        T6ServerGame.Gjk_PreflightDObjGeom(GjkClientDObj(number));
    }

    // ===== t6zm 004c17f0: gjk_query_output::add(input, centity_t*) =====
    void CG_GjkAddCent(T6GjkQueryInput input, int number, T6GjkQueryOutput output)
    {
        byte[] image = entities[number].Image;
        // cent->pose: a listed mover's is the one AdjustMovers set for the Pmove (T6ClientMovers.cs).
        var pose = CentPoseInPmove(number);
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        T6PhysMat44 mat;
        if (type is 0x10 or 1 && GjkLoopFxPeriod(image) != 1)                                     // 004c1890..004c18b4 004f9830
            mat = T6PhysMat44.Translation(pose.Origin);                                         // 004c18b6 02bb84b0
        else
        {
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([pose.Angles.X, pose.Angles.Y, pose.Angles.Z], axis);   // 004c18ee 00429360
            mat = new T6PhysMat44
            {
                X = new(axis[0], axis[1], axis[2]), Y = new(axis[3], axis[4], axis[5]),
                Z = new(axis[6], axis[7], axis[8]), W = pose.Origin,
            };
        }
        var captured = new T6GjkEntityInfo
        {
            Type = T6GjkEntityType.Cent,
            Entity = (uint)number,
            Number = (ushort)GjkI16(image, GL.entityState_s.number),
            Mat = mat,
        };
        if (!output.BeginCent(captured)) return;
        CG_GjkCreateGeom(number, image, output, input.Contents, fallback: false, smallerBox: false);   // 004c19b5 005bcf60
    }

    // ===== t6zm 005bcf60: create_gjk_geom(localClientNum, cent, allocator, 1, brush_mask, fallback, smaller box) =====
    void CG_GjkCreateGeom(int number, byte[] image, T6GjkQueryOutput output, int brushMask, bool fallback, bool smallerBox)
    {
        uint[]? models = GjkClientDObj(number);                                                 // 005bcf76 00612dd0
        int proxyContents = models is null ? -1 : unchecked((int)CG_GetEntityDObjContents(image, models));   // 005bcf84 0058cd50
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        uint solid = GjkU32(image, GL.entityState_s.solid);
        if (type is 0x10 or 1 && GjkLoopFxPeriod(image) != 1)                                     // 005bcf93..005bcfbb
        {
            Vector3 mins, maxs;
            if (solid != 0)
            {
                (mins, maxs) = CG_GetEntityBModelBounds(image);                                 // 005bcfd9 0045f080
                mins = new(mins.X - 1.0f, mins.Y - 1.0f, mins.Z - 1.0f);                        // c62600
                maxs = new(maxs.X + 1.0f, maxs.Y + 1.0f, maxs.Z + 1.0f);
            }
            else
            {
                mins = new(-15.0f, -15.0f, 0.0f);                                               // playerMins (c81c54..c81c5c)
                maxs = new(15.0f, 15.0f, 70.0f + 2.0f);                                         // playerMaxs (c81c60..c81c68) + c4dc88
            }
            if (smallerBox) mins = mins with { Z = mins.Z + 15.0f };                            // c81c18
            Vector3 queryMin = mins, queryMax = maxs;
            T6GjkQueryOutput.ExpandRegularHullBounds(ref queryMin, ref queryMax);               // 005bd0c6 005cd7f0
            if (!output.QueryCreateProlog(queryMin, queryMax, (uint)number, zoneSource: false)) return;   // 005bd0e4 [vtable +0x14]
            // 004515b0: gjk_polygon_cylinder_t (stype 0x1d) over the box; flag 0x10 and the proxy contents (+0x44).
            var cylinder = new T6GjkPolygonCylinder { Flags = 1 | 0x10, Contents = proxyContents };
            cylinder.Setup(mins, maxs);
            output.QueryCreateEpilog(cylinder, (uint)number);                                   // 005bd112 [vtable +0x18]
            return;
        }
        if (solid == 0xffffff && type is not (0xe or 0xf))                                     // 005bd11b..005bd138
        {
            game.Gjk_CreateBrushModelGeom((ushort)GjkI16(image, GL.entityState_s.index), brushMask, output);   // 005bd14c 0063b4e0
            return;
        }
        game.Gjk_CreateDObjGeom(models, output, brushMask, fallback, proxyContents);           // 005bd177 008e8460
    }

    // ---- client glass state (clGlasses / GlassesClient, glass_client.cpp) --------------------------------------------
    // GlassCl_AllocateMemory (t6zm 00530b60 / t6mp 007f71a0) -> GlassesClient::GlassesClient (t6zm 0067cda0 / t6mp 007f5d70):
    // one GlassClient record per glass of the level's Glasses asset (GetGlasses_FastFile t6zm 0056def0), initial state
    // (state & ~0xc) | 3 (low nibble: 0 pristine, 1 cracked, 2 shattered, 3 uninitialized/intact).
    // GlassesClient::ParseSnapshot (t6mp 007f5f60; called from CL_ParseGamestate / CL_ParseSnapshot) decodes the t6.glass
    // snapshot extension (written by GlassesServer::WriteSnapshotToClient, t6zm 0061e260 / t6mp 00697570) and updates each
    // record's low-nibble state via GlassClient::SetState (t6mp 007f65e0; visual/sound/FX/CScr_GlassSmash side effects are
    // not part of the collision prediction domain).
    internal struct T6GlassClient
    {
        public uint Glass;      // +0x00 Glass* in database memory
        public uint State;      // +0x04 low nibble: 0 pristine, 1 cracked, 2 shattered, 3 initial
        public Vector3 HitPos;  // last shatter hit position decoded from snapshot
        public Vector3 HitDir;  // last shatter hit direction decoded from snapshot
    }

    bool glassClInitialized;
    T6GlassClient[]? glassClRecords;
    ServerSnapshot? glassClSnapshot;
    int glassClStateVersion;

    /// <summary>Monotonically increasing version bumped whenever any client glass record changes state or resets.</summary>
    internal int GlassStateVersion => glassClStateVersion;

    /// <summary>Fired when a client glass record transitions state: (index, glassPtr, newState, hitPos, hitDir, gameState).</summary>
    internal event Action<int, uint, uint, Vector3, Vector3, bool>? GlassStateChanged;

    /// <summary>Fired when client glass state resets (level restart / reconnect).</summary>
    internal event Action? GlassReset;

    /// <summary>Read-only view of all client glass records (initializing from the level's Glasses asset if needed).</summary>
    internal ReadOnlySpan<T6GlassClient> GlassesClient_Records()
    {
        if (snapshot is not null && !ReferenceEquals(glassClSnapshot, snapshot))
            GlassesClient_ParseSnapshot(snapshot);
        else
            GlassesClient_EnsureInitialized();
        return glassClRecords;
    }

    void GlassesClient_EnsureInitialized()
    {
        if (glassClInitialized) return;
        glassClInitialized = true;
        XMemory m = game.Database.Memory;
        foreach (var asset in game.Database.AssetsOfType(XAssetType.Glasses))
        {
            int count = m.I32(asset.Header + L.Glasses.numGlasses);
            if (count > 0)
            {
                uint glasses = m.U32(asset.Header + L.Glasses.glasses);
                var records = new T6GlassClient[count];
                for (int i = 0; i < count; ++i)
                    records[i] = new T6GlassClient { Glass = glasses + (uint)(i * L.Glass.Size), State = 3u };
                glassClRecords = records;
                ++glassClStateVersion;
            }
            break;                                                                              // the first Glasses asset (0056def0)
        }
    }

    internal void GlassesClient_Reset()
    {
        glassClSnapshot = null;
        glassClGameStateParsed = false;
        if (glassClRecords is { } records)
        {
            for (int i = 0; i < records.Length; ++i)
            {
                records[i].State = (records[i].State & 0xfffffff3u) | 3u;
                records[i].HitPos = Vector3.Zero;
                records[i].HitDir = Vector3.Zero;
            }
            ++glassClStateVersion;
        }
        GlassReset?.Invoke();
    }

    // ===== t6mp 007f65e0: GlassClient::SetState (collision state nibble + shatter hit vector) =====
    // Outside a game state parse: CRACKED plays the glass def's crackSound, SHATTERED its shatterShound, or
    // autoShatterShound for a zero hit direction, at the glass origin (CG_PlaySound(localClientNum, origin, name)
    // 0049dfd0: the world sound entity 0x3fe, volume 1; glass_client.cpp 521 / 539), and SHATTERED plays the
    // glass def's shatterEffect along the longest outline edges (GlassClient::PlayShatterFX 007f6780).
    bool GlassClient_SetState(int index, ref T6GlassClient rec, uint newState, Vector3 hitPos = default, Vector3 hitDir = default,
        bool gameState = false)
    {
        uint state = newState & 0xf;
        if (state == (rec.State & 0xf)) return false;
        rec.State ^= (rec.State ^ state) & 0xf;
        if (state == 2)
        {
            rec.HitPos = hitPos;
            rec.HitDir = hitDir;
        }
        ++glassClStateVersion;
        if (!gameState && state is 1 or 2)
        {
            XMemory m = game.Database.Memory;
            uint def = m.U32(rec.Glass + L.Glass.glassDef);
            int field = state == 1 ? L.GlassDef.crackSound
                // 007f66c0: hitDir . hitDir == 0.0f (single precision) picks the auto-shatter sound.
                : hitDir.X * hitDir.X + hitDir.Y * hitDir.Y + hitDir.Z * hitDir.Z == 0f ? L.GlassDef.autoShatterShound
                : L.GlassDef.shatterShound;
            uint name = def == 0 ? 0 : m.U32(def + (uint)field);
            uint alias = name == 0 ? 0 : T6SndEmitterCommands.HashName(System.Text.Encoding.Latin1.GetBytes(m.CString(name)));
            if (alias != 0)
            {
                uint origin = rec.Glass + L.Glass.origin;
                AudioContext.PlayOneShot(new(0, 0x3fe, alias, new(m.F32(origin), m.F32(origin + 4), m.F32(origin + 8)), 0, 1f));
            }
            if (state == 2)
            {
                uint shatterEffect = def == 0 ? 0 : m.U32(def + L.GlassDef.shatterEffect);
                if (shatterEffect != 0 && ScriptFx.Bound)
                    GlassClient_PlayShatterFX(rec.Glass, shatterEffect, hitDir);
            }
        }
        GlassStateChanged?.Invoke(index, rec.Glass, state, hitPos, hitDir, gameState);
        return true;
    }

    // ===== t6mp 007f6780: GlassClient::PlayShatterFX =====
    // Computes 2D outline edges, sorts descending by edge length, builds a hit-facing orientation from outlineAxis,
    // and spawns clamp((int)(edgeLen * 0.018181818f + 0.5f), 1, 3) evenly spaced shatter FX instances along the
    // longest edges (capped at 10 total).
    void GlassClient_PlayShatterFX(uint glass, uint shatterEffect, Vector3 hitDir)
    {
        if (glass == 0) return;
        XMemory m = game.Database.Memory;
        int numVerts = m.U8(glass + L.Glass.numOutlineVerts);
        if (numVerts < 2 || numVerts > 64) return;
        uint outlinePtr = m.U32(glass + L.Glass.outline);
        if (outlinePtr == 0) return;

        uint a = glass + L.Glass.outlineAxis;
        Vector3 axis0 = new(m.F32(a), m.F32(a + 4), m.F32(a + 8));
        Vector3 axis1 = new(m.F32(a + 12), m.F32(a + 16), m.F32(a + 20));
        Vector3 axis2 = new(m.F32(a + 24), m.F32(a + 28), m.F32(a + 32));
        uint o = glass + L.Glass.outlineOrigin;
        Vector3 outlineOrigin = new(m.F32(o), m.F32(o + 4), m.F32(o + 8));

        Span<Vector2> outline = stackalloc Vector2[numVerts];
        for (int i = 0; i < numVerts; ++i)
        {
            uint addr = outlinePtr + (uint)(i * 8);
            outline[i] = new Vector2(m.F32(addr), m.F32(addr + 4));
        }

        Span<int> edgeOrder = stackalloc int[numVerts];
        Span<float> edgeLengths = stackalloc float[numVerts];
        for (int i = 0; i < numVerts; ++i)
        {
            edgeOrder[i] = i;
            edgeLengths[i] = Vector2.Distance(outline[i], outline[(i + 1) % numVerts]);
        }

        // Insertion sort edge indices descending by edge length.
        for (int i = 1; i < numVerts; ++i)
        {
            int keyIdx = edgeOrder[i];
            float keyLen = edgeLengths[i];
            int j = i - 1;
            while (j >= 0 && edgeLengths[j] < keyLen)
            {
                edgeOrder[j + 1] = edgeOrder[j];
                edgeLengths[j + 1] = edgeLengths[j];
                --j;
            }
            edgeOrder[j + 1] = keyIdx;
            edgeLengths[j + 1] = keyLen;
        }

        // Build orthonormal hit-facing 3x3 axis and convert to quaternion.
        Vector3 forward = Vector3.Dot(hitDir, axis2) > 0f ? axis2 : -axis2;
        float fwdLenSq = forward.LengthSquared();
        forward = fwdLenSq > 1e-12f ? forward / MathF.Sqrt(fwdLenSq) : Vector3.UnitZ;

        Vector3 right = axis0 - forward * Vector3.Dot(axis0, forward);
        float rightLenSq = right.LengthSquared();
        if (rightLenSq > 1e-12f)
        {
            right /= MathF.Sqrt(rightLenSq);
        }
        else
        {
            Vector3 fallback = MathF.Abs(forward.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
            right = Vector3.Normalize(Vector3.Cross(fallback, forward));
        }
        Vector3 up = Vector3.Cross(forward, right);

        Span<float> axis = stackalloc float[9]
        {
            forward.X, forward.Y, forward.Z,
            right.X, right.Y, right.Z,
            up.X, up.Y, up.Z,
        };
        Span<float> q = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, q);
        Quaternion quat = new(q[0], q[1], q[2], q[3]);

        int spawned = 0;
        const int MaxShatterFx = 10;
        for (int e = 0; e < numVerts && spawned < MaxShatterFx; ++e)
        {
            float edgeLen = edgeLengths[e];
            if (edgeLen <= 1e-4f) break;

            int v0Idx = edgeOrder[e];
            Vector2 v0 = outline[v0Idx];
            Vector2 v1 = outline[(v0Idx + 1) % numVerts];

            int count = Math.Clamp((int)(edgeLen * 0.018181818f + 0.5f), 1, 3);
            for (int k = 0; k < count && spawned < MaxShatterFx; ++k)
            {
                float t = (k + 0.5f) / count;
                Vector2 p2 = Vector2.Lerp(v0, v1, t);
                Vector3 pos = outlineOrigin + axis0 * p2.X + axis1 * p2.Y;
                ScriptFx.Play(shatterEffect, new T6FxScheduling.Frame(pos, quat), ClientTime);
                ++spawned;
            }
        }
    }

    // The first parse of a level's (or reset) glass table stands for CL_ParseGamestate's GlassesClient::ParseSnapshot
    // (gameState true, cl_parse.cpp 486): the port has no game state message, its first snapshot carries the full table.
    bool glassClGameStateParsed;

    // ===== t6mp 007f5f60: GlassesClient::ParseSnapshot(localClientNum, msg, gameState) =====
    // Inverse of GlassesServer::WriteSnapshotToClient (T6GlassMsg in GGlassServer.cs):
    //   bit 0: no changes; else bit 1:
    //     bit 1: full table (short count == numGlasses, per glass: 2-bit state; if 2, 6 raw 32-bit floats hitPos/hitDir)
    //     bit 0: delta table (short count, per change: 10-bit index, 2-bit state; if 2, 6 raw 32-bit floats)
    //   followed by short 0x75ca end marker.
    internal void GlassesClient_ParseSnapshot(ServerSnapshot snap)
    {
        if (ReferenceEquals(glassClSnapshot, snap)) return;
        glassClSnapshot = snap;
        GlassesClient_EnsureInitialized();
        if (glassClRecords is not { Length: > 0 } records) return;
        if (!snap.Extensions.TryGetValue(T6ServerGame.GlassStateExtension, out byte[]? data) || data.Length == 0)
            return;
        bool gameState = !glassClGameStateParsed;
        glassClGameStateParsed = true;

        int readcount = 0, bit = 0;
        bool overflowed = false;

        int ReadBit()
        {
            if ((bit & 7) == 0)
            {
                if (readcount >= data.Length) { overflowed = true; return 0; }
                bit = readcount * 8;
                ++readcount;
            }
            int v = (data[bit >> 3] >> (bit & 7)) & 1;
            ++bit;
            return v;
        }

        uint ReadBits(int bits)
        {
            uint value = 0;
            for (int i = 0; i < bits; ++i)
                if (ReadBit() != 0) value |= 1u << i;
            return value;
        }

        int ReadShort()
        {
            if (readcount + 2 > data.Length) { overflowed = true; return -1; }
            short v = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(readcount));
            readcount += 2;
            return v;
        }

        int ReadLong()
        {
            if (readcount + 4 > data.Length) { overflowed = true; return -1; }
            int v = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(readcount));
            readcount += 4;
            return v;
        }

        if (ReadBit() == 1)
        {
            if (ReadBit() == 1)                                                                 // 007f5f91: full table
            {
                int count = ReadShort();
                if (overflowed || count != records.Length) return;
                for (int i = 0; i < records.Length; ++i)
                {
                    uint state = ReadBits(2);
                    Vector3 hitPos = default, hitDir = default;
                    if (state == 2)
                    {
                        hitPos = new(BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()));
                        hitDir = new(BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()));
                    }
                    GlassClient_SetState(i, ref records[i], state, hitPos, hitDir, gameState);
                }
            }
            else                                                                                // 007f6143: delta table
            {
                int count = ReadShort();
                if (overflowed || count < 0) return;
                for (int n = 0; n < count; ++n)
                {
                    uint index = ReadBits(10);
                    if (overflowed || index >= (uint)records.Length) return;
                    uint state = ReadBits(2);
                    Vector3 hitPos = default, hitDir = default;
                    if (state == 2)
                    {
                        hitPos = new(BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()));
                        hitDir = new(BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()),
                            BitConverter.Int32BitsToSingle(ReadLong()));
                    }
                    GlassClient_SetState((int)index, ref records[index], state, hitPos, hitDir, gameState);
                }
            }
        }
        _ = ReadShort();                                                                        // 0x75ca end marker
    }

    // ===== t6zm 006d30a0, the client arm: gjk_query_glass over clGlasses =====
    internal void CG_GjkQueryGlasses(T6GjkQueryInput input, T6GjkQueryOutput output)
    {
        if ((input.Contents & 0x10) == 0) return;                                               // 006d30b2
        foreach (uint glass in GlassesClient_AreaGlasses(output.QueryAabbMin, output.QueryAabbMax, 0x400))   // 006d3128 004743e0
            game.Gjk_AddGlass(input, glass, output);                                            // 006d3148 00404b10
    }

    // ===== t6zm 004743e0 -> 004034e0 / t6mp 007f74d0: GlassesClient::AreaGlasses(clGlasses, mins, maxs, list, maxCount) =====
    // Walks clGlasses' records in index order; any record whose state's low nibble is 2 (shattered) is skipped; a glass is
    // listed when maxs >= absmin and absmax >= mins on every axis (comiss / jb: an unordered lane skips it), up to maxCount.
    List<uint> GlassesClient_AreaGlasses(Vector3 mins, Vector3 maxs, int maxCount)
    {
        if (snapshot is not null && !ReferenceEquals(glassClSnapshot, snapshot))
            GlassesClient_ParseSnapshot(snapshot);
        else
            GlassesClient_EnsureInitialized();
        var list = new List<uint>();
        if (glassClRecords is not { Length: > 0 } records)
            return list;
        XMemory m = game.Database.Memory;
        for (int i = 0; i < records.Length && list.Count < maxCount; ++i)
        {
            if ((records[i].State & 0xf) == 2)
                continue;                                                                       // 00403513 / 007f7510
            uint glass = records[i].Glass;
            uint absmin = glass + L.Glass.absmin, absmax = glass + L.Glass.absmax;
            if (!(maxs.X >= m.F32(absmin) && maxs.Y >= m.F32(absmin + 4) && maxs.Z >= m.F32(absmin + 8) &&
                  m.F32(absmax) >= mins.X && m.F32(absmax + 4) >= mins.Y && m.F32(absmax + 8) >= mins.Z))
                continue;                                                                       // 0040351d..0040355f
            list.Add(glass);
        }
        return list;
    }
}
