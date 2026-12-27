using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// The centities' side of the cgame entity collision world (T6ClientEntCollWorld.cs holds the sector tree): which packet
// centity is linked into it, with what bounds, and what CG_AreaEntities asks of a linked one.
//
//   CG_AddPacketEntity tail  recovered 004368c0: after the entity's pose is computed it is (re)linked when its pose changed (or it
//                            is not linked yet and CG_EntityNeedsLinked, recovered 004c6a50); UpdatePacketEnt (recovered 004378b0)
//                            runs it for eType below 0x15, minus the fx entities (8, 9)
//   CG_LinkEntity            t6zm 0046cb10 (recovered 004c6ed0): cent->pose.absmin / absmax (CG_CalcWorldBounds 007028a0 for a client
//                            DObj, CG_GetEntityBModelBounds 0045f080 without), then CG_LinkEntityColl when the entity collides
//   CG_UnlinkEntity          t6zm 005e7be0 (recovered 004c6ab0): CG_UnlinkEntityColl; CG_TransitionSnapshot calls it for an entity that
//                            left the snapshot (cg_snapshot_mp.cpp:1205)
//   CG_EntityHasCollision    recovered 004c6a00     CG_EntityInArea  recovered 004c8490 (t6zm 007e42f0)
//   CG_ClearEntityCollWorld  at CG_SetInitialSnapshot (recovered cg_snapshot_mp.cpp:187); here when the first link or query needs it
//
// PORT-DIVERGENCE (what is linked): the admitted packet entities (cg_entities[0..0x3ff]). The client script entities
// (CG_ProcessFakeEntity's trigger and mover links) have their own owners (T6ClientTriggers.cs) and are not in this tree.
// PORT-DIVERGENCE (order): the packet entities are linked in the snapshot's own order, not UpdateDelayedPacketEnts' (a child
// whose link parent has not been processed yet is retail's last); the order shapes the sectors only when the 1021 sectors run out.
// PORT-OMITTED: cent->pose.physObjId == -1 (cg_ents_mp.cpp: unlink and stop) - no packet centity here carries a physics object id.
// PORT-OMITTED: CG_DrawActiveFrame's CG_UnlinkEntity of the local player's own centity while it is not drawn in third person
// (cg_view_mp.cpp:258, clientCollisionLinked). The local player is the pass entity of its own Pmove's queries, which
// CG_GjkCentCandidate refuses after the list is built; it only counts towards the list's 0x400.
// PORT-DIVERGENCE (DObj rebuild): retail relinks a DObj entity whose oldLinkOrigin (set to 131072 when the DObj is built) is
// farther than AI_THREAT_MIN_DIST_TO_IGNORE from its pose. The only state that clause decides beyond "the pose changed" is a DObj
// that appeared this frame, which is what is tracked (an entity that had none last frame and has one now relinks).
// PORT-DIVERGENCE (bounds timing): CG_LinkEntity computes cent->pose.absmin / absmax before it asks CG_EntityHasCollision;
// here the collision test comes first and an entity without collision computes no bounds (no tree entry or query reads the
// pose bounds of an unlinked entity, and CG_CalcWorldBounds' DObjCalcBounds can refuse a DObj no one asked about).
// ============================================================================
internal sealed partial class T6ClientScriptWorld
{
    /// <summary>cgEntCollWorld[0] / cgEntCollNodes[0]: the linked packet centities.</summary>
    readonly T6ClientEntCollWorld entColl = new();

    /// <summary>What the last link pass saw of one centity: cent->pose, cent->pose.absmin / absmax, and whether it had a client DObj.</summary>
    struct EntCollCent
    {
        internal Vector3 Origin, Angles, AbsMin, AbsMax;
        internal bool HadDObj;
        /// <summary>The incarnation of the number (a new one is a new centity in a slot: its link is its own).</summary>
        internal int Generation;
    }

    readonly EntCollCent[] entCollCents = new EntCollCent[T6ClientFakeEntities.FirstEntity];
    /// <summary>nextSnap->entities in snapshot order: the order CG_AddPacketEntities processes them in.</summary>
    List<int> entityOrder_ = [];

    /// <summary>The collision world, for the oracle tests.</summary>
    internal T6ClientEntCollWorld EntColl => entColl;

    // CG_SetInitialSnapshot's CG_ClearEntityCollWorld: the world bounds are cmodel 0's.
    void EnsureEntColl()
    {
        if (entColl.Initialized) return;
        var (worldMins, worldMaxs) = game.CM_ModelBounds(0);
        entColl.Clear(worldMins, worldMaxs);
    }

    void ResetEntColl()
    {
        entColl.Reset();
        Array.Clear(entCollCents);
        entityOrder_.Clear();
    }

    // AdmitSnapshot's tail: the entities nextSnap holds, in its order (the local player's projected centity, which need not
    // be among them, last), and CG_TransitionSnapshot's CG_UnlinkEntity of each centity that left.
    void NoteEntCollSnapshot(Dictionary<int, Entity> left, Dictionary<int, Entity> admitted, List<int> order, int projectedLocal)
    {
        entityOrder_ = [.. order];
        if (projectedLocal >= 0 && !order.Contains(projectedLocal)) entityOrder_.Add(projectedLocal);
        foreach (int number in left.Keys)
            if (!admitted.ContainsKey(number) && number < T6ClientFakeEntities.FirstEntity)
                entColl.Unlink(number);                                                         // cg_snapshot_mp.cpp CG_UnlinkEntity 005e7be0
    }

    // ===== recovered 004c6a00: CG_EntityHasCollision(cent, dobj) =====
    // A character type (1, 2, 0x10, 0x12) always; any other with a DObj: surfType 7 without a collmap on its first model, else
    // any model with a collmap or a collision LOD (DObjHasCollision, 00718100).
    bool CG_EntityHasCollision(byte[] image, uint[] models)
    {
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        if (type is 1 or 2 or 0x10 or 0x12) return true;
        if (image[GL.entityState_s.surfType] == 7 && !DObjHasCollmap(models)) return true;
        XMemory m = game.Database.Memory;
        foreach (uint model in models)
            if (m.U8(model + (uint)L.XModel.numCollmaps) != 0 || m.I16(model + (uint)L.XModel.collLod) >= 0) return true;
        return false;
    }

    // ===== recovered 004c6a50: CG_EntityNeedsLinked(lcn, entIndex) =====
    bool CG_EntityNeedsLinked(int number, byte[] image) =>
        GjkU32(image, GL.entityState_s.solid) != 0 ||
        GjkClientDObj(number) is { } models && CG_EntityHasCollision(image, models);

    // ===== t6zm 0046cb10 (recovered 004c6ed0): CG_LinkEntity(lcn, entIndex) =====
    // A client DObj that collides: its CG_CalcWorldBounds box is cent->pose.absmin / absmax and the link bounds. Without a DObj
    // and with a solid: CG_GetEntityBModelBounds' world box (the client script bounds of flag 0x80000 never apply to a packet
    // entity). Without either, CG_UnlinkEntity.
    void CG_LinkEntity(int number, byte[] image)
    {
        uint[]? models = GjkClientDObj(number);                                                 // 00612dd0
        if (models is null ? GjkU32(image, GL.entityState_s.solid) == 0 : !CG_EntityHasCollision(image, models))
        {
            if (models is null) entColl.Unlink(number);                                         // CG_UnlinkEntity 005e7be0
            return;
        }
        bool owns = traceDescriptions == null;   // the received compositions are read once for this link box
        try
        {
            Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
            CentLinkBounds(number, image, models, lo, hi);
            ref EntCollCent cent = ref entCollCents[number];
            cent.AbsMin = new(lo[0], lo[1], lo[2]);
            cent.AbsMax = new(hi[0], hi[1], hi[2]);
            entColl.Link(number, lo, hi);                                                       // CG_LinkEntityColl
        }
        finally { if (owns) traceDescriptions = null; }
    }

    // ===== recovered 004368c0, its tail (cg_ents_mp.cpp): the link decision of CG_AddPacketEntity =====
    void CG_LinkPacketEntity(int number, Entity entity)
    {
        byte[] image = entity.Image;
        int type = (ushort)GjkI16(image, GL.entityState_s.eType);
        if (type >= 0x15 || type is 8 or 9 || number >= T6ClientFakeEntities.FirstEntity) return;   // UpdatePacketEnt
        ref EntCollCent cent = ref entCollCents[number];
        var pose = CentPose(number);
        bool hasDObj = HasClientDObj(number);
        bool brushModel = type is 6 or 0xd && GjkU32(image, GL.entityState_s.solid) == 0xffffff;
        bool changed = pose.Origin != cent.Origin || pose.Angles != cent.Angles;               
        if (cent.Generation != entity.Generation) changed = true;
        if (!brushModel && hasDObj && !cent.HadDObj) changed = true;                            // a fresh DObj: oldLinkOrigin = 131072
        if (cent.HadDObj && !hasDObj && entColl.IsLinked(number))
            entColl.Unlink(number);                                                             // cg_ents_mp.cpp CG_DObjUpdate: CG_UnlinkEntity
        if (!changed && !entColl.IsLinked(number))
            changed = CG_EntityNeedsLinked(number, image);                                      // CG_EntityNeedsLinked
        cent.Origin = pose.Origin;
        cent.Angles = pose.Angles;
        cent.HadDObj = hasDObj;
        cent.Generation = entity.Generation;
        if (changed) CG_LinkEntity(number, image);                                              // CG_LinkEntity
    }

    // ===== recovered 004c8490 (t6zm 007e42f0): CG_EntityInArea(entIndex, mins, maxs, contentMask) =====
    // The entity's link contents (a client DObj: CG_GetEntityDObjContents; else only a brush model that is not a vehicle: the
    // 0x405c0008 of a client-script entity's flag 0x40000 (never a packet entity), else CG_GetEntityBModelContents) must meet
    // the mask; then cent->pose.absmin / absmax must meet the box (comiss / jb: an unordered lane fails).
    bool CG_EntityInArea(int number, Vector3 mins, Vector3 maxs, int contentMask)
    {
        byte[] image = (entities.TryGetValue(number, out var entity) ? entity :
            throw new GscTrapException(0x004c8490, $"CG_EntityInArea: linked entity {number} is not in the snapshot")).Image;
        uint[]? models = GjkClientDObj(number);                                                 // 00612dd0
        uint contents;
        if (models is not null) contents = CG_GetEntityDObjContents(image, models);              // CG_GetEntityDObjContents
        else
        {
            if (GjkU32(image, GL.entityState_s.solid) != 0xffffff) return false;
            int type = (ushort)GjkI16(image, GL.entityState_s.eType);
            if (type is 0xe or 0xf) return false;
            contents = CG_GetEntityBModelContents(image);                                       // CG_GetEntityBModelContents
        }
        if (((uint)contentMask & contents) == 0) return false;
        ref readonly EntCollCent cent = ref entCollCents[number];
        return mins.X <= cent.AbsMax.X && mins.Y <= cent.AbsMax.Y && mins.Z <= cent.AbsMax.Z &&
            cent.AbsMin.X <= maxs.X && cent.AbsMin.Y <= maxs.Y && cent.AbsMin.Z <= maxs.Z;
    }

    /// <summary>CG_AreaEntities_r's CG_EntityInArea over one query.</summary>
    struct CentAreaTest(T6ClientScriptWorld world, Vector3 mins, Vector3 maxs, int contentMask) : IT6ClientEntityAreaTest
    {
        public readonly bool InArea(int entity) => world.CG_EntityInArea(entity, mins, maxs, contentMask);
    }

    // ===== t6zm 006275b0: CG_AreaEntities(lcn, mins, maxs, list, maxCount, contentMask) -> CG_AreaEntities_r (t6zm 004b3460) =====
    /// <summary>The linked centities in the box under the mask, in sector-list order, at most <paramref name="maxCount"/>.</summary>
    internal List<int> CG_AreaEntities(Vector3 mins, Vector3 maxs, int contentMask, int maxCount)
    {
        EnsureEntColl();
        var list = new List<int>();
        var test = new CentAreaTest(this, mins, maxs, contentMask);
        entColl.AreaEntities(mins, maxs, ref test, list, maxCount);                              // CG_AreaEntities_r
        return list;
    }
}
