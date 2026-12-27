using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// CG_PointTraceToEntity's model arm (t6mp 004914af..00491609) for an entity whose client DObj is not a character:
//
//   * the DObj CG_PreProcess_GetDObj (0054f920) made: models[0] (and the ignore-collision second model of a missile), then
//     CG_AddWeaponAttachedModel (007a1090: BG_AddWorldModelWeaponAttachments 0049d390, types 3 and 6), the script mover's
//     and the client script's attached models. DObjCreate resolves each bone name against the models before it (last to
//     first) and melds a model without one (DObjCreateDuplicateParts); a model with root offsets gets a root adjust matrix
//     (AnglesToAxis + AxisToQuat of its angles).
//   * the link bounds (cent->pose.absmin / absmax): CG_CalcWorldBounds (006804ee) of DObjCalcBounds (00687930).
//   * the pose: CG_DObjCalcPose (00478820): CG_DoControllers (004445f0), whose base origin controller (007b7c50) sets the
//     root bones of the first model to the entity's pose (AnglesToQuat 00560430, the pose origin, transWeight 0) before
//     DObjCalcSkel (004c9d20) composes the rest from the DObj's animation (its tree, else the models' base pose).
//   * DObjGeomTraceline (004432d0) of the world segment over that world-space skeleton (T6DObjGeomTrace.cs).
//
// The compositions of general entities, script movers, turrets and actors are the received cgame scene's (the same
// description it draws); an item's is CG_Item's own, a missile's CG_Missile's (its presentation's model choice).
// ============================================================================
internal sealed partial class T6ClientScriptWorld
{
    T6PlayerPoseSampler? traceSampler;
    // The received compositions of one CG_TracePoint call (the world does not change during a trace).
    Dictionary<int, T6ClientModelScene.Description>? traceDescriptions;

    internal readonly record struct TraceDObj(T6DObjModelSpec[] Models, T6BoneSample[][]? Animated, Vector3 Origin,
        Vector3 Angles, uint[] HidePartBits);

    T6PlayerPoseSampler TraceSampler => traceSampler ??= new(game.Database, game.WeaponRegistry);

    // CG_PreProcess_GetDObj's composition of entity `number`'s client DObj; null when its presentation owner has none.
    TraceDObj? ComposeTraceDObj(int number, int type, byte[] image)
    {
        uint[] hidden = Enumerable.Range(0, 5).Select(word =>
            BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.partBits + word * 4))).ToArray();
        var memory = game.Database.Memory;
        if (type == 3)
        {
            // CG_Item (007a12c8..007a135e): worldModel[1] when bUseDroppedModelAsStowed holds and the weapon is not a
            // grenade or a stored killstreak weapon, else worldModel[0]; then the weapon's world attachments on tag_weapon.
            uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon));
            var def = game.WeaponDefs.Def(weapon);
            int index = def.bUseDroppedModelAsStowed && memory.U32(def.worldModel + 4) != 0 &&
                def.weapClass != T6WeapClass.WEAPCLASS_GRENADE && def.weapClass != T6WeapClass.WEAPCLASS_KILLSTREAK_ALT_STORED_WEAPON ? 1 : 0;
            uint model = memory.U32(def.worldModel + (uint)index * 4);
            if (model == 0)
                throw new GscTrapException(0x007a132f, $"CG_Item: No XModel loaded for weap index {weapon & 0xff}, model {index}");
            var models = new List<T6DObjModelSpec> { new(model, null, 0, Vector3.Zero, Vector3.Zero, false) };
            AddWeaponAttachedModels(weapon, models);
            var pose = CentPose(number);
            return new(models.ToArray(), null, pose.Origin, pose.Angles, hidden);
        }
        if (type == 4)
        {
            // CG_Missile: the presentation's choice (worldModel[2] ahead of projectileModel while retrievable; the second
            // model is the ignore-collision one with no bone name), posed by the missile's animation tree when it plays.
            bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
            int generation = predicted ? 0 : entities[number].Generation;
            uint[]? headers = DObjs.Models(new(number, generation, predicted));
            if (headers == null || headers.Length == 0) return null;
            var models = headers.Select((header, m) => new T6DObjModelSpec(header, null, 0, Vector3.Zero, Vector3.Zero, m != 0)).ToArray();
            var pose = CentPose(number);
            return new(models, CentAnimLocals(number, generation, type, headers), pose.Origin, pose.Angles, hidden);
        }
        if (type is 1 or 2)
        {
            // CG_Player / CG_Corpse: the DObj BG_UpdatePlayerDObj (00830ea0) created, as its presentation composes it
            // (T6ClientDObjDispatch.Composed). DObjCreate's modelParents byte is the parent bone across the models before
            // it; DObjCreate is given its name (the models' boneName) and resolves it again, last model first.
            bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
            var composed = DObjs.Composed(new(number, predicted ? 0 : entities[number].Generation, predicted));
            if (composed is not { } character || character.Models.Length == 0) return null;
            var specs = new T6DObjModelSpec[character.Models.Length];
            int start = 0;
            var starts = new int[specs.Length];
            for (int m = 0; m < specs.Length; ++m) { starts[m] = start; start += TraceSampler.Model(character.Models[m]).Bones.Count; }
            for (int m = 0; m < specs.Length; ++m)
            {
                string? bone = null;
                int parentModel = 0;
                byte wide = character.ModelParents[m];
                if (wide != 0xff)
                {
                    for (int p = specs.Length - 1; p >= 0; --p)
                        if (wide >= starts[p]) { parentModel = p; break; }
                    var bones = TraceSampler.Model(character.Models[parentModel]).Bones;
                    if (wide - starts[parentModel] >= bones.Count)
                        throw new GscTrapException(0x004912f0, $"CG_PointTraceToEntity: entity {number} model {m} has parent bone {wide} past its DObj");
                    bone = bones[wide - starts[parentModel]].Name;
                }
                specs[m] = new(character.Models[m], bone, parentModel, Vector3.Zero, Vector3.Zero, (character.IgnoreCollision >> m & 1) != 0);
            }
            var pose = CentPose(number);
            return new(specs, null, pose.Origin, pose.Angles, hidden);
        }
        if (OwnsReceivedModel(type))
        {
            if (traceDescriptions == null)
            {
                var all = new Dictionary<int, T6ClientModelScene.Description>();
                CaptureOwnedReceivedModels(description =>
                {
                    if (description.Type == T6ClientTurret.EntityType)   // CG_Turret's bone controllers, as the scene draws them
                        description = TurretControllers(description, TraceSampler.Model, TraceSampler.BaseLocals);
                    all[description.Entity] = description;
                }, request => DObjs.SampleTag(request) is { } tag ? new(T6WeaponBoltPose.Result.Bone, tag) : default);
                traceDescriptions = all;
            }
            if (!traceDescriptions.TryGetValue(number, out var description) || description.Models.Length == 0) return null;
            var models = new List<T6DObjModelSpec>(description.Models.Length + 4);
            var animated = description.AnimatedLocals is null ? null : new List<T6BoneSample[]>(description.Models.Length + 4);
            for (int m = 0; m < description.Models.Length; ++m)
            {
                models.Add(new(description.Models[m].Header, description.Models[m].ParentTag, 0, Vector3.Zero, Vector3.Zero, false));
                animated?.Add(description.AnimatedLocals![m]);
                // CG_AddWeaponAttachedModel runs right after models[0] for a script mover with a weapon (types 3 and 6).
                if (m == 0 && type == 6)
                {
                    int before = models.Count;
                    AddWeaponAttachedModels(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon)), models);
                    for (int added = before; added < models.Count && animated != null; ++added)
                        animated.Add(TraceSampler.BaseLocals(models[added].Model));
                }
            }
            return new(models.ToArray(), animated?.ToArray(), description.Origin, description.Angles, description.HiddenParts);
        }
        throw new GscTrapException(0x004912f0,
            $"CG_PointTraceToEntity: entity {number} (type {type}) holds a client DObj whose composition has no cgame owner in this client");
    }

    // CG_AddWeaponAttachedModel (007a1090): a valid weapon (index at most bg_lastParsedWeaponIndex) adds its world model
    // attachments (BG_AddWorldModelWeaponAttachments 0049d390: tag_weapon, parent model 0, the clip shown).
    void AddWeaponAttachedModels(uint weapon, List<T6DObjModelSpec> models)
    {
        uint index = weapon & 0xff;
        if (weapon == 0 || index == 0 || index >= (uint)game.WeaponDefs.LastParsedWeaponIndex + 1) return;
        T6BgWorldModelAttachments.Add(game.WeaponDefs, game.Database.Memory, weapon, models, "tag_weapon", 0, false);
    }

    // DObjCreate's model table for a composition: each model's bone names (script string ids; 0 for an unnamed bone), its
    // parent (model, bone; 0xff none) and whether it melds into the models before it.
    sealed record TraceDObjTables(T6SkeletalModel[] Skeletons, ushort[][] Names, int[] ParentModels, byte[] ParentTags,
        byte[] WideParents, int[] Starts, int[][] Duplicates);

    TraceDObjTables TraceTables(T6DObjModelSpec[] models)
    {
        var memory = game.Database.Memory;
        var skeletons = models.Select(model => TraceSampler.Model(model.Model)).ToArray();
        var names = new ushort[models.Length][];
        int[] starts = new int[models.Length], parentModels = new int[models.Length];
        byte[] parentTags = new byte[models.Length], wide = new byte[models.Length];
        for (int m = 0; m < models.Length; ++m)
        {
            uint table = memory.U32(models[m].Model + (uint)L.XModel.field5_0x8);
            names[m] = new ushort[skeletons[m].Bones.Count];
            for (int b = 0; b < names[m].Length; ++b) names[m][b] = memory.U16(table + (uint)b * 2);
            if (m > 0) starts[m] = starts[m - 1] + names[m - 1].Length;
            parentTags[m] = wide[m] = 0xff;
            string? tag = models[m].BoneName;
            if (m == 0 || string.IsNullOrEmpty(tag)) continue;
            for (int previous = m - 1; previous >= 0 && parentTags[m] == 0xff; --previous)
                for (int b = 0; b < names[previous].Length; ++b)
                    if (names[previous][b] != 0 && skeletons[previous].Bones[b].Name.Equals(tag, StringComparison.OrdinalIgnoreCase))
                    {
                        parentModels[m] = previous; parentTags[m] = checked((byte)b);
                        wide[m] = checked((byte)(starts[previous] + b));
                        break;
                    }
        }
        if (starts[^1] + names[^1].Length > 160)
            throw new GscTrapException(0x00616420, $"DObjCreate: the client DObj has more than 160 bones");
        var duplicates = T6DObjPose.DuplicateSources(names, parentTags);
        // DObjCreateDuplicateParts melds only a model without a bone name; a named model whose bone was not found is
        // neither parented nor melded ("Part ... not found").
        for (int m = 1; m < models.Length; ++m)
            if (parentTags[m] == 0xff && !string.IsNullOrEmpty(models[m].BoneName)) Array.Fill(duplicates[m], -1);
        return new(skeletons, names, parentModels, parentTags, wide, starts, duplicates);
    }

    // ===== CG_DObjCalcPose (00478820) of a non-character DObj: the world-space skeleton DObjGeomTraceline reads =====
    T6DObjAnimMat[] TraceSkeleton(TraceDObj dobj, TraceDObjTables tables)
    {
        var models = dobj.Models;
        // CG_DoBaseOriginController (007b7c50): AnglesToQuat (00560430: AnglesToAxis 004d01f0, AxisToQuat 005de290).
        Span<float> axis = stackalloc float[9], quat = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis([dobj.Angles.X, dobj.Angles.Y, dobj.Angles.Z], axis);
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        var baseRoot = new T6BoneSample(dobj.Origin, new Quaternion(quat[0], quat[1], quat[2], quat[3]));
        int numRootBones = game.Database.Memory.U8(models[0].Model + (uint)L.XModel.numRootBones);
        var flat = new T6DObjAnimMat[tables.Starts[^1] + tables.Names[^1].Length];
        for (int m = 0; m < models.Length; ++m)
        {
            var bones = tables.Skeletons[m].Bones;
            var locals = dobj.Animated?[m] ?? TraceSampler.BaseLocals(models[m].Model);
            if (locals.Length != bones.Count)
                throw new GscTrapException(0x004c9d20, "DObjCalcSkel: the client DObj's local pose does not match its model's bones");
            // A root adjust matrix exists for a model with non-zero offsets (DObjCreate); CalcSkelRootBonesWithParent applies it.
            bool adjust = m != 0 && (models[m].Trans != Vector3.Zero || models[m].Rot != Vector3.Zero);
            Quaternion adjustQuat = Quaternion.Identity;
            if (adjust)
            {
                GscBuiltinsCommon.AnglesToAxis([models[m].Rot.X, models[m].Rot.Y, models[m].Rot.Z], axis);
                GscBuiltinsCommon.AxisToQuat(axis, quat);
                adjustQuat = new(quat[0], quat[1], quat[2], quat[3]);
            }
            int start = tables.Starts[m];
            for (int b = 0; b < bones.Count; ++b)
            {
                int duplicate = tables.Duplicates[m][b], parent = bones[b].Parent;
                T6DObjAnimMat composed;
                if (duplicate >= 0) composed = flat[duplicate];                                // CalcSkelDuplicateBones
                else if (parent >= 0) composed = T6DObjPose.Child(flat[start + parent], locals[b]);
                else if (m == 0 && b < numRootBones) composed = T6DObjPose.Root(baseRoot);     // the base origin controller's root
                else if (tables.ParentTags[m] == 0xff) composed = T6DObjPose.Root(locals[b]);
                else
                {
                    var local = adjust ? T6DObjPose.AdjustRoot(locals[b], adjustQuat, models[m].Trans) : locals[b];
                    composed = T6DObjPose.Child(flat[tables.Starts[tables.ParentModels[m]] + tables.ParentTags[m]], local);
                }
                flat[start + b] = composed;
            }
        }
        return flat;
    }

    // The model arm of CG_PointTraceToEntity past the DObj's contents (00491479): the link bounds, then DObjGeomTraceline.
    void TraceClientDObjGeometry(int number, TraceDObj dobj, uint contents, ReadOnlySpan<float> a, ReadOnlySpan<float> b,
        ReadOnlySpan<float> inv, Vector3 start, Vector3 end, uint contentMask, ref T6Trace trace, bool linkBounds)
    {
        var memory = game.Database.Memory;
        var tables = TraceTables(dobj.Models);
        float before = trace.Fraction;
        if (linkBounds && !DObjLinkBoundsMeet(dobj, tables, a, b, inv, before)) return;
        // 0049155d..00491589: DObjGeomTracelinePartBits, CG_DObjCalcPose, DObjGeomTraceline over the world segment.
        var skeleton = TraceSkeleton(dobj, tables);
        var result = new T6DObjGeomTrace.DObjTrace { Fraction = before };
        T6DObjGeomTrace.DObjGeomTraceline(memory, dobj.Models.Select(model => model.Model).ToArray(), dobj.HidePartBits,
            skeleton, start, end, contentMask, ref result);
        if (!(result.Fraction < before)) return;                                                // 00491597 comiss / jae
        // 004915a1..00491609, 004917bf..004917d5: the DObjTrace members, walkable from the normal (0.7, c5104c); the entity
        // and the DObj's contents. allsolid / startsolid are not touched.
        trace = trace with { Fraction = result.Fraction, Sflags = result.Sflags, ModelIndex = result.ModelIndex,
            PartName = result.PartName, PartGroup = result.PartGroup, BoneIndex = (byte)result.LocalBoneIndex,
            Normal = result.Normal, Walkable = result.Normal.Z >= 0.7f,
            HitType = T6TraceHitType.Entity, HitId = number, Cflags = contents };
    }

    // The bullet priority map CG_TracePoint's wrapper passes (t6mp 00d4cff4: 21 classifications and the padding before the
    // rifle map; a classification is a hit location below 21).
    static readonly byte[] BulletPriorityMap = [1, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0x65, 0, 0, 0];

    // ===== 0049151d..00491551: the hit-location arm of a character (or a surfType-7 DObj without collision maps) =====
    // DObjTracelinePartBits, CG_DObjCalcPose and DObjTraceline (00499ce0, T6DObjTraceline.cs) over the world segment. A player's
    // or corpse's DObj and pose are its presentation's (T6RemotePlayerPresentation.CharacterDObj); any other type's is the
    // composition CG_PreProcess_GetDObj made, posed by CG_DObjCalcPose here (an actor's CG_Actor_DoControllers is not ported:
    // its bones are its animation tree's).
    void TraceClientDObjHitBoxes(int number, int type, byte[] image, TraceDObj? composition, uint contents, Vector3 start,
        Vector3 end, ref T6Trace trace)
    {
        var memory = game.Database.Memory;
        uint[] models, hidden;
        byte[] parents;
        uint ignore = 0;
        T6DObjAnimMat[] skeleton;
        int[][] duplicates;
        if (type is 1 or 2)
        {
            bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
            var character = DObjs.Character(new(number, predicted ? 0 : entities[number].Generation, predicted)) ??
                throw new GscTrapException(0x00499ce0, $"DObjTraceline: entity {number} (type {type}) has a client DObj but no posed skeleton");
            models = character.Models; parents = character.ModelParents; ignore = character.IgnoreCollision; skeleton = character.Skeleton;
            var names = models.Select(model =>
            {
                uint table = memory.U32(model + (uint)L.XModel.field5_0x8);
                return Enumerable.Range(0, memory.U8(model + (uint)L.XModel.numBones)).Select(b => memory.U16(table + (uint)b * 2)).ToArray();
            }).ToArray();
            // DObjCreateDuplicateParts: a model without a parent bone melds into the models before it.
            duplicates = T6DObjPose.DuplicateSources(names, parents.Select(parent => parent == 0xff ? (byte)0xff : (byte)0).ToArray());
            hidden = Enumerable.Range(0, 5).Select(word =>
                BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.partBits + word * 4))).ToArray();
        }
        else
        {
            var dobj = composition ?? ComposeTraceDObj(number, type, image);
            if (dobj is not { } posed || posed.Models.Length == 0) return;
            var tables = TraceTables(posed.Models);
            skeleton = TraceSkeleton(posed, tables);
            models = posed.Models.Select(model => model.Model).ToArray();
            parents = tables.WideParents;
            for (int m = 0; m < posed.Models.Length; ++m) if (posed.Models[m].IgnoreCollision) ignore |= 1u << m;
            duplicates = tables.Duplicates;
            hidden = posed.HidePartBits;
        }
        float before = trace.Fraction;
        var result = new T6DObjGeomTrace.DObjTrace { Fraction = before };
        T6DObjTraceline.Trace(memory, new(models, parents, ignore, T6DObjTraceline.DuplicatePairs(duplicates), hidden, skeleton),
            start, end, BulletPriorityMap, ref result);
        if (!(result.Fraction < before)) return;                                                // 00491597 comiss / jae
        trace = trace with { Fraction = result.Fraction, Sflags = result.Sflags, ModelIndex = result.ModelIndex,
            PartName = result.PartName, PartGroup = result.PartGroup, BoneIndex = (byte)result.LocalBoneIndex,
            Normal = result.Normal, Walkable = result.Normal.Z >= 0.7f,
            HitType = T6TraceHitType.Entity, HitId = number, Cflags = contents };
    }

    // cent->pose.absmin / absmax of a DObj that is not a character, as CG_LinkEntity left them, against the segment.
    bool DObjLinkBoundsMeet(TraceDObj dobj, TraceDObjTables tables, ReadOnlySpan<float> a, ReadOnlySpan<float> b,
        ReadOnlySpan<float> inv, float fraction)
    {
        DObjLocalBounds(dobj, tables, out Vector3 mins, out Vector3 maxs);
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        T6DObjGeomTrace.CalcWorldBounds(mins, maxs, dobj.Origin, dobj.Angles, lo, hi);
        return T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, fraction);               // 0049149f 0046a440
    }

    // DObjCalcBounds (00687930) of a composition: the local box CG_CalcWorldBounds (006804ee) places under the pose.
    void DObjLocalBounds(TraceDObj dobj, TraceDObjTables tables, out Vector3 mins, out Vector3 maxs)
    {
        var memory = game.Database.Memory;
        // DObjCalcBounds (00687930) over the models' shapes, the first model's base pose and the collision surface boxes.
        var shapes = new T6XModelShape[dobj.Models.Length];
        var boxes = new (Vector3 Mins, Vector3 Maxs)[dobj.Models.Length][];
        Vector3 V(uint at) => new(memory.F32(at), memory.F32(at + 4), memory.F32(at + 8));
        for (int m = 0; m < shapes.Length; ++m)
        {
            uint header = dobj.Models[m].Model;
            shapes[m] = new(memory.F32(header + (uint)L.XModel.radius), V(header + (uint)L.XModel.mins),
                V(header + (uint)L.XModel.maxs), 0, tables.Names[m].Length);
            uint surfaces = memory.U32(header + (uint)L.XModel.collSurfs);
            boxes[m] = new (Vector3, Vector3)[Math.Max(0, memory.I32(header + (uint)L.XModel.numCollSurfs))];
            for (uint n = 0; n < boxes[m].Length; ++n)
            {
                uint surface = surfaces + n * (uint)L.XModelCollSurf_s.Size;
                boxes[m][n] = (V(surface + (uint)L.XModelCollSurf_s.mins), V(surface + (uint)L.XModelCollSurf_s.maxs));
            }
        }
        var basePose = new T6DObjAnimMat[tables.Names[0].Length];
        for (int bone = 0; bone < basePose.Length; ++bone) basePose[bone] = T6DObjGeomTrace.BaseMat(memory, dobj.Models[0].Model, bone);
        T6ServerDObjMath.CalcBounds(shapes, tables.WideParents, out mins, out maxs, basePose, boxes);
    }
}
