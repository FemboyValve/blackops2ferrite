using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The client triggers at run time: the client-only trigger entities of the map (CG_SP_trigger_multiple / _radius /
// _box / _once, T6ClientScriptEntities.cs) are linked into the client collision world by their first
// CG_ProcessFakeEntity (00437410), CG_Player (0046aad0) runs CG_DoTouchTriggers (0048cdb0) for every drawn player of
// local client 0, a contact (CG_EntityContact 0048c760) notifies "touch" both ways and queues the pair
// (CG_Touch_Multi 00459ee0 / CG_Trigger 00459e30), and the next frame's CG_AddPacketEntities (00437ad0) turns the
// queue into "trigger" notifies (CG_NotifyTriggers 00459ca0) ahead of the script time step. `istouching`
// (t6mp 007cac80, CScrCmd_IsTouching 00488260) asks the same contact test for two entities.
//
// CG_AreaEntities_r walks the client collision sectors for the entities whose link bounds meet the player's box; here
// the client triggers are walked in entity order against the same bounds (only an entity with flag 0x40000 passes
// the loop's test, and only a client trigger entity carries it). Retail's list holds 0x20 entities of any kind.
internal sealed partial class T6ClientScriptWorld
{
    internal sealed partial class ClientCent
    {
        // The byte of the pose union CG_ProcessFakeEntity sets with the trigger's one CG_LinkEntity, and the
        // pose.absmin / absmax that link left.
        internal bool TriggerLinked;
        internal Vector3 AbsMin, AbsMax;
    }

    // trigger_info_t (0xc bytes): entnum, otherEntnum, useCount, otherUseCount.
    internal readonly record struct TriggerInfo(ushort Entnum, ushort OtherEntnum, int UseCount, int OtherUseCount);

    // cg_level.pendingTriggerList / currentTriggerList (0x100 each), triggerIndex, entTriggerIndex.
    readonly List<TriggerInfo> pendingTriggers = new(0x100), currentTriggers = new(0x100);
    readonly Dictionary<int, int> entTriggerIndex = [];
    int triggerIndex;

    /// <summary>cg_level.currentTriggerList of the frame: what CG_SoundUpdateAmbient reads for the ambient package triggers.</summary>
    internal IReadOnlyList<TriggerInfo> CurrentTriggerList => currentTriggers;
    internal IReadOnlyList<TriggerInfo> PendingTriggerList => pendingTriggers;

    /// <summary>Diagnostics: the "trigger" notifies sent since the level started.</summary>
    internal int TriggerNotifies { get; private set; }

    void ClearClientTriggers()
    {
        pendingTriggers.Clear(); currentTriggers.Clear(); entTriggerIndex.Clear();
        triggerIndex = 0; TriggerNotifies = 0;
        // CG_SoundInitAmbientColliders (0049f400) with the level's GAME_RESET (T6ClientSoundAmbient.cs).
        InitAmbientColliders();
    }

    /// <summary>Diagnostics: the client triggers of the level by shape, and the notifies so far.</summary>
    internal string ClientTriggerSummary()
    {
        int brush = 0, radius = 0, box = 0, linked = 0;
        foreach (var cent in clientCents.Values)
        {
            if ((cent.Flags & 0x40000) == 0) continue;
            if ((cent.Flags & 0x80000) != 0) ++radius; else if ((cent.Flags & 0x100000) != 0) ++box; else ++brush;
            if (cent.TriggerLinked) ++linked;
        }
        return $"{brush} brush, {radius} radius, {box} box ({linked} linked); {TriggerNotifies} trigger notifies, {pendingTriggers.Count} pairs pending";
    }

    /// <summary>CG_CallSpawn (004a0f60) on one entity's spawn vars, for the suites.</summary>
    internal int SpawnClientEntityFromFields(GscInstance instance, params (string Key, string Value)[] fields)
    {
        var used = new HashSet<int>();
        for (int slot = 0; slot < T6ClientFakeEntities.Capacity; ++slot)
            if (FakeEntities.FindEntity(slot + T6ClientFakeEntities.FirstEntity) != null) used.Add(slot);
        CallSpawn(instance, fields.Select(field => new KeyValuePair<string, string>(field.Key, field.Value)).ToList());
        for (int slot = 0; slot < T6ClientFakeEntities.Capacity; ++slot)
            if (FakeEntities.FindEntity(slot + T6ClientFakeEntities.FirstEntity) != null && !used.Contains(slot))
                return slot + T6ClientFakeEntities.FirstEntity;
        throw new InvalidOperationException("The spawn vars made no client entity.");
    }

    bool HasClientTriggers
    {
        get
        {
            foreach (var cent in clientCents.Values)
                if ((cent.Flags & 0x40000) != 0) return true;
            return false;
        }
    }

    // ===== CG_ProcessFakeEntity (00437410), case 0, a trigger: CG_LinkEntity (004c6ed0) once =====
    // Without a DObj and with solid != 0: a radius trigger links its own mins / maxs about the origin, any other its
    // brush model's bounds under the pose (CG_GetEntityBModelBounds 004c66e0 with absmin / absmax).
    void LinkClientTrigger(int number, Entity entity, ClientCent cent)
    {
        if (cent.TriggerLinked) return;
        cent.TriggerLinked = true;
        var trigger = cent.Trigger ?? throw new GscTrapException(0x004c6ed0, $"Client trigger {number} has no trigger volume.");
        Vector3 origin = entity.Origin;
        if ((cent.Flags & 0x80000) != 0)
        {
            cent.AbsMin = new(trigger.Mins.X + origin.X, trigger.Mins.Y + origin.Y, trigger.Mins.Z + origin.Z);
            cent.AbsMax = new(trigger.Maxs.X + origin.X, trigger.Maxs.Y + origin.Y, trigger.Maxs.Z + origin.Z);
            return;
        }
        int model = BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index));
        var (mins, maxs) = BrushModelBounds(model & 0xffff);
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        WorldAabb(mins, maxs, origin, entity.Angles, lo, hi);
        cent.AbsMin = new(lo[0], lo[1], lo[2]);
        cent.AbsMax = new(hi[0], hi[1], hi[2]);
    }

    // ===== CG_DoTouchTriggers (0048cdb0; t6zm 006a5b30) for a player or an actor on local client 0 =====
    // CG_Player (0046aad0) and CG_Actor (t6zm 00694713) call it with the centity's pose origin. A player touches the
    // triggers whose sentient word has 0x40000000 (spawnflag 8 clear); an actor by its team (lerp.u.actor.team & 3,
    // t6zm 006a5b87): 2 0x40000, 1 0x80000, 0 0x100000, another touches nothing. Both use the player hull.
    internal void DoTouchTriggers(T6ClientScriptRuntime runtime, int number, byte[] image, Vector3 origin)
    {
        if (xanimFrametime == 0) return;                                    // cg.frametime
        uint mask;
        if (EntityType(image) == 1) mask = 0x40000000;
        else if (EntityType(image) == ActorEntityType)
        {
            mask = (ActorTeam(image) & 3) switch { 2 => 0x40000u, 1 => 0x80000u, 0 => 0x100000u, _ => 0u };
            if (mask == 0) return;                                          // 006a5be8 -> 006a5ee9
        }
        else throw new GscTrapException(0x0048cdb0,
            $"CG_DoTouchTriggers for entity type {EntityType(image)}: only the player and actor calls are ported (vehicles have no cgame owner).");
        // The player hull: playerMins.x on x and y, ACTOR_NEAR_NODE_DIST (15) and playerMaxs.z (70).
        Vector3 boxMins = new(-15f, -15f, 0f), boxMaxs = new(15f, 15f, 70f);
        // The area query: the hull about the origin, 20 units out on every side.
        Vector3 areaMins = new((origin.X - 15f) - 20f, (origin.Y - 15f) - 20f, origin.Z - 20f);
        Vector3 areaMaxs = new((origin.X + 15f) + 20f, (origin.Y + 15f) + 20f, (origin.Z + 70f) + 20f);
        var touched = new List<int>();
        for (int slot = 0; slot < T6ClientFakeEntities.Capacity; ++slot)
        {
            if (!clientCents.TryGetValue(slot, out var candidate) || (candidate.Flags & 0x40000) == 0 || !candidate.TriggerLinked) continue;
            if (FakeEntities.FindEntity(slot + T6ClientFakeEntities.FirstEntity) == null) continue;
            if (candidate.AbsMin.X > areaMaxs.X || candidate.AbsMin.Y > areaMaxs.Y || candidate.AbsMin.Z > areaMaxs.Z ||
                candidate.AbsMax.X < areaMins.X || candidate.AbsMax.Y < areaMins.Y || candidate.AbsMax.Z < areaMins.Z) continue;
            touched.Add(slot + T6ClientFakeEntities.FirstEntity);
        }
        if (touched.Count > 0x20) throw new GscTrapException(0x0048cdb0,
            $"{touched.Count} client triggers meet the box of player {number}: retail's area list holds 0x20 entities in sector order.");
        Vector3 mins = new(origin.X + boxMins.X, origin.Y + boxMins.Y, origin.Z + boxMins.Z);
        Vector3 maxs = new(origin.X + boxMaxs.X, origin.Y + boxMaxs.Y, origin.Z + boxMaxs.Z);
        TallBox(ref mins, ref maxs);
        var instance = runtime.Instance;
        foreach (int other in touched)
        {
            // An earlier trigger's script may have freed this one.
            if (FindClientCent(other) is not { } cent || (cent.Flags & 0x40000) == 0) continue;
            if (((cent.Trigger?.SentientFlags ?? 0) & mask) == 0 || !EntityContact(mins, maxs, other)) continue;
            if (instance.gScrVarPub.timeArrayId != 0)                      // Scr_IsSystemActive
            {
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
                GscVm.CScr_NotifyNum(instance, 0, other, 0, instance.scr_const!["touch"], 1);
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, other, 0, 0));
                GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["touch"], 1);
            }
            if (FindClientCent(other) is { } alive && (alive.Flags & 2) != 0) TouchMulti(runtime, other, alive, number, image);
        }
    }

    // The box grows on z to the larger of its x and y extents (CG_DoTouchTriggers, CScrCmd_IsTouching).
    static void TallBox(ref Vector3 mins, ref Vector3 maxs)
    {
        float extent = maxs.X - mins.X;
        if ((maxs.X - mins.X) - (maxs.Y - mins.Y) < 0f) extent = maxs.Y - mins.Y;
        if (maxs.Z - mins.Z < extent)
        {
            extent = (extent - (maxs.Z - mins.Z)) * 0.5f;
            mins.Z -= extent;
            maxs.Z += extent;
        }
    }

    // ===== CG_Touch_Multi (00459ee0): CG_Trigger, then codescripts/delete::main on a "wait <= 0" / once trigger =====
    void TouchMulti(T6ClientScriptRuntime runtime, int self, ClientCent cent, int other, byte[] otherImage)
    {
        Trigger(runtime.Instance, self, other, otherImage);
        if ((cent.Flags & 0x200000) != 0 && runtime.HasCallback("delete")) runtime.ExecuteEntityCallback("delete", self, 0);
    }

    // ===== CG_Trigger (00459e30) =====
    // While the script system runs without an error: the pair joins the pending list, or (the list full) the trigger
    // is notified at once.
    void Trigger(GscInstance instance, int self, int other, byte[] otherImage)
    {
        if (instance.gScrVarPub.timeArrayId == 0 || instance.gScrVarPub.error_message != null) return;
        if (pendingTriggers.Count == 0x100)
        {
            GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, other, 0, 0));
            GscVm.CScr_NotifyNum(instance, 0, self, 0, instance.scr_const!["trigger"], 1);
            ++TriggerNotifies;
            return;
        }
        var entity = FakeEntities.FindEntity(self) ?? throw new GscTrapException(0x00459e30, $"CG_Trigger on client entity {self}, which is not in use.");
        pendingTriggers.Add(new((ushort)self, (ushort)other, UseCount(entity.Image), UseCount(otherImage)));
    }

    // ===== CG_AddPacketEntities (00437ad0): the pending list becomes the current one =====
    // (CG_SoundUpdateAmbient 0049f8b0 reads it next: the ambient package colliders.)
    public void TransferClientTriggers()
    {
        RequireGameplayPhase();
        if (snapshot == null) return;
        currentTriggers.Clear();
        currentTriggers.AddRange(pendingTriggers);
        pendingTriggers.Clear();
    }

    // ===== CG_AddPacketEntities (00437ad0): CG_NotifyTriggers until no pair waits, the threads of the script time
    // run after each pass =====
    public void NotifyClientTriggers(GscInstance instance)
    {
        RequireGameplayPhase();
        if (snapshot == null) return;
        int waiting = currentTriggers.Count;
        while (waiting != 0)
        {
            waiting = NotifyTriggers(instance) ? 1 : 0;
            if (!instance.gScrVmPub.block_execution) GscVm.VM_SetTime(instance);
        }
    }

    // The centity a trigger_info_t's other entity names: cg.predictedPlayerEntity while it is valid and has that
    // number, else cg_entities[otherEntnum].
    bool TriggerOther(int number, out int useCount, out bool valid)
    {
        if ((PredictedEntityFlags & 2) != 0 && PredictedEntityImage is { } predicted && PredictedEntityNumber == number)
        {
            useCount = UseCount(predicted); valid = true;
            return true;
        }
        var entity = FakeEntities.FindEntity(number) ?? FindPacketEntity(number);
        useCount = entity == null ? 0 : UseCount(entity.Image);
        valid = CentityValid(number);
        return entity != null;
    }

    // ===== CG_NotifyTriggers (00459ca0) =====
    // One "trigger" notify per trigger entity a pass: a second pair of the same trigger stays for the next pass
    // (the return value). A pair whose entity or toucher changed incarnation or left is dropped; a removed entry is
    // replaced by the list's last.
    bool NotifyTriggers(GscInstance instance)
    {
        ++triggerIndex;
        bool deferred = false;
        for (int index = 0; index < currentTriggers.Count; ++index)
        {
            var info = currentTriggers[index];
            int number = info.Entnum;
            var entity = FakeEntities.FindEntity(number) ?? FindPacketEntity(number);
            if ((entity == null ? 0 : UseCount(entity.Image)) == info.UseCount)
            {
                TriggerOther(info.OtherEntnum, out int otherUseCount, out bool otherValid);
                if (otherUseCount == info.OtherUseCount && CentityValid(number) && otherValid)
                {
                    if (entTriggerIndex.GetValueOrDefault(number) == triggerIndex)
                    {
                        deferred = true;
                        continue;
                    }
                    entTriggerIndex[number] = triggerIndex;
                    GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, info.OtherEntnum, 0, 0));
                    GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["trigger"], 1);
                    ++TriggerNotifies;
                }
            }
            int last = currentTriggers.Count - 1;
            currentTriggers[index] = currentTriggers[last];
            currentTriggers.RemoveAt(last);
            --index;
        }
        return deferred;
    }

    // ===== CG_EntityContact (0048c760): whether the box (mins, maxs) touches the client trigger =====
    internal bool EntityContact(Vector3 mins, Vector3 maxs, int number)
    {
        if (FindClientCent(number) is not { } cent || (cent.Flags & 0x40000) == 0) return false;
        var entity = FakeEntities.FindEntity(number)!;
        var trigger = cent.Trigger ?? throw new GscTrapException(0x0048c760, $"Client trigger {number} has no trigger volume.");
        Vector3 origin = entity.Origin;
        if ((cent.Flags & 0x80000) != 0)
        {
            // A radius trigger: the z ranges overlap and the box centre is within the box's x reach plus the radius.
            float z = origin.Z;
            if (z < maxs.Z && mins.Z < trigger.Maxs.Z + z)
            {
                float dy = (mins.Y + maxs.Y) * 0.5f - origin.Y;
                float centre = (maxs.X + mins.X) * 0.5f;
                float dx = centre - origin.X;
                float reach = (maxs.X - centre) + trigger.Maxs.X;
                if (dy * dy + dx * dx < reach * reach) return true;
            }
            return false;
        }
        if ((cent.Flags & 0x100000) == 0)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid)) != 0xffffff) return false;
            // CM_TransformedBoxTraceExternal (00659b00) of the brush model at the pose: trace.startsolid.
            int model = BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index));
            return game.CM_BoxStartsSolid(mins, maxs, unchecked((uint)model), origin, entity.Angles);
        }
        // A box trigger: the box shrunk to a cube of half its x extent, as the segment between its two corners,
        // against the trigger's box grown by the same half; both in the trigger's axes.
        float half = (maxs.X - mins.X) * 0.5f;
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([entity.Angles.X, entity.Angles.Y, entity.Angles.Z], axis);
        float p1x = (mins.X + half) - origin.X, p1y = (mins.Y + half) - origin.Y, p1z = (mins.Z + half) - origin.Z;
        float p2x = (maxs.X - half) - origin.X;
        float ax = axis[1] * p1y + axis[0] * p1x + axis[2] * p1z;
        float ay = axis[4] * p1y + axis[3] * p1x + axis[5] * p1z;
        float p2y = (maxs.Y - half) - origin.Y;
        float az = axis[7] * p1y + axis[6] * p1x + axis[8] * p1z;
        float p2z = (maxs.Z - half) - origin.Z;
        float bx = p2y * axis[1] + p2x * axis[0] + p2z * axis[2];
        float by = p2y * axis[4] + p2x * axis[3] + p2z * axis[5];
        float bz = p2y * axis[7] + p2x * axis[6] + p2z * axis[8];
        float maxY = trigger.Maxs.Y + half, maxZ = trigger.Maxs.Z + half;
        float minX = trigger.Mins.X - half, minY = trigger.Mins.Y - half, minZ = trigger.Mins.Z - half;
        float maxX = trigger.Maxs.X + half;
        float loX = ax < bx ? ax : bx, loY = ay < by ? ay : by, loZ = az < bz ? az : bz;
        float hiX = bx < ax ? ax : bx, hiY = by < ay ? ay : by, hiZ = bz < az ? az : bz;
        if (!(loX <= maxX && loY <= maxY && loZ <= maxZ && minX <= hiX && minY <= hiY && minZ <= hiZ)) return false;
        float dx2 = bx - ax, dz2 = bz - az, dy2 = by - ay;
        float cy = ay - (minY + maxY) * 0.5f;
        float ex = (maxX - minX) * 0.5f;
        float cx = ax - (minX + maxX) * 0.5f;
        float ey = (maxY - minY) * 0.5f;
        float ez = (maxZ - minZ) * 0.5f;
        float cz = az - (minZ + maxZ) * 0.5f;
        float adx = MathF.Abs(dx2), ady = MathF.Abs(dy2), adz = MathF.Abs(dz2);
        float t1 = MathF.Abs(cx * dy2 - cy * dx2);
        float t2 = MathF.Abs(cy * dz2 - cz * dy2);
        float t3 = MathF.Abs(cz * dx2 - cx * dz2);
        return 0f <= (adx * ey + ady * ex) - t1 && 0f <= (ez * ady + adz * ey) - t2 && 0f <= (ex * adz + adx * ez) - t3;
    }

    // "brush/cylinder/box" as CScrCmd_IsTouching reads a centity: a brush model, or a radius / box client trigger.
    bool TriggerLike(int number, Entity entity)
    {
        if (BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid)) == 0xffffff) return true;
        uint flags = FindClientCent(number)?.Flags ?? 0;
        return (flags & 0x40000) != 0 && (flags & 0x180000) != 0;
    }

    // ===== CScrCmd_IsTouching (t6mp 007cac80, body 00488260): (entity) =====
    // One of the two is the brush / cylinder / box entity; the other's box is tested against it: the player hull for
    // a player or actor, the DObj's radius for an entity without solid, else the bounds its solid word or brush
    // model gives (CG_GetEntityBModelBounds 004c66e0).
    internal void IsTouching(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007cac80, "istouching has no local-client owner.");
        int self = reference.entnum, toucher, volume;
        var selfEntity = RequireEntity(self);
        var parameter = GscVm.Scr_GetEntityRef(instance, 0);
        if (parameter.client != 0) throw new GscTrapException(0x007cac80, "istouching has no local-client owner.");
        if (TriggerLike(self, selfEntity))
        {
            toucher = parameter.entnum; volume = self;
            if (TriggerLike(toucher, RequireEntity(toucher)))
            {
                GscVm.Scr_Error(instance, "istouching cannot be called on 2 brush/cylinder/box entities", false);
                return;
            }
        }
        else
        {
            toucher = self; volume = parameter.entnum;
            RequireEntity(volume);
        }
        var entity = RequireEntity(toucher);
        int type = EntityType(entity.Image);
        uint solid = BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid));
        Vector3 mins, maxs;
        if (type is 1 or 0x10)
        {
            mins = new(-15f, -15f, 0f);
            maxs = new(15f, 15f, 70f);
        }
        else if (solid == 0)
        {
            if (!HasClientDObj(toucher))
            {
                GscVm.Scr_AddInt(instance, 0);
                return;
            }
            float radius = ClientDObjRadius(toucher, entity);
            mins = new(-radius, -radius, -radius);
            maxs = new(radius, radius, radius);
        }
        else (mins, maxs) = EntityBModelBounds(entity.Image, type, solid);
        Vector3 origin = CentPose(toucher).Origin; // cent->pose.origin (00488260)
        mins = new(origin.X + mins.X, origin.Y + mins.Y, origin.Z + mins.Z);
        maxs = new(origin.X + maxs.X, origin.Y + maxs.Y, origin.Z + maxs.Z);
        TallBox(ref mins, ref maxs);
        GscVm.Scr_AddInt(instance, EntityContact(mins, maxs, volume) ? 1 : 0);
    }

    // DObj.radius (+0x58): DObjComputeRadius, the largest XModelGetRadius of the models. A model parented to a bone of
    // the first one adds that bone's base offset, which the owner of the composition holds.
    float ClientDObjRadius(int number, Entity entity)
    {
        bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
        uint[] models = DObjs.Models(new(number, predicted ? 0 : entity.Generation, predicted)) ?? throw new GscTrapException(0x00488260,
            $"The cgame DObj owner of entity {number} reports a DObj without its models.");
        if (models.Length != 1) throw new GscTrapException(0x00488260,
            $"istouching reads DObj.radius of entity {number}, a DObj of {models.Length} models: DObjComputeRadius needs the parent tags of the composition, which its presentation owner holds.");
        return game.Database.Memory.F32(models[0] + (uint)L.XModel.radius);
    }

    // ===== CG_GetEntityBModelBounds (004c66e0), mins / maxs =====
    (Vector3 Mins, Vector3 Maxs) EntityBModelBounds(byte[] image, int type, uint solid)
    {
        if (solid == 0xffffff)
            return BrushModelBounds(BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index)) & 0xffff);
        if (type is 0xe or 0xc or 0xd or 0xf)
        {
            float radius = solid & 0xff;
            float centre = (float)(int)((solid >> 8 & 0xff) - 0x80);
            return (new(-radius, -radius, centre - radius), new(radius, radius, centre + radius));
        }
        float xy = solid & 0xff;
        return (new(1.0f - xy, 1.0f - xy, 1.0f - (float)(int)((solid >> 8 & 0xff) - 1)),
            new(xy - 1.0f, xy - 1.0f, (float)(int)((solid >> 16 & 0xff) - 0x20) - 1.0f));
    }
}

internal sealed partial class T6ServerGame
{
    // ===== CM_TransformedBoxTraceExternal (t6mp 006e99e0) as CG_EntityContact (0048c760) reads it: trace.startsolid =====
    // A box that does not move starts solid exactly when it is all solid in the brush and capsule position tests
    // (CM_TestBoxInBrush / CM_TestCapsuleInCapsule set both); a rotated or terrain model answers from the full trace.
    internal bool CM_BoxStartsSolid(System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs, uint model,
        System.Numerics.Vector3 origin, System.Numerics.Vector3 angles)
    {
        bool rotated = angles.X != 0f || angles.Y != 0f || angles.Z != 0f;
        bool terrain = false;
        uint header = LevelClipMapHeader();
        var memory = Database.Memory;
        if (model != 0 && model < memory.U32(header + L.clipMap_t.numSubModels))
        {
            uint leaf = memory.U32(header + L.clipMap_t.cmodels) + model * (uint)L.cmodel_t.Size + L.cmodel_t.leaf;
            terrain = memory.U32(leaf + L.cLeaf_s.terrainContents) != 0 && memory.U16(leaf + L.cLeaf_s.collAabbCount) != 0;
        }
        if (model != 0 && (rotated || terrain))
        {
            var trace = new T6Trace(1f, System.Numerics.Vector3.Zero, 0, T6TraceHitType.None, EntityNone, false, false, false, 0);
            CM_TransformedSubmodelTrace(System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, mins, maxs, model, 0xffffffffu,
                origin, angles, ref trace);
            return trace.StartSolid;
        }
        return CM_TransformedBoxTraceExternal([mins.X, mins.Y, mins.Z], [maxs.X, maxs.Y, maxs.Z], model,
            [origin.X, origin.Y, origin.Z], [angles.X, angles.Y, angles.Z]);
    }
}

internal static class T6ClientTriggerBuiltins
{
    internal static void Register() => GscNatives.Register(0x007cac80, (GscBuiltinMethod)((instance, reference) =>
        T6ClientEntityQueryBuiltins.World(instance, 0x007cac80).IsTouching(instance, reference)));
}
