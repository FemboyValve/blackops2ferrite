using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The server DObj (Com_GetServerDObj 00459e30 / G_DObjUpdate 004bd5e0), the part of it the entity code reads: the model list of the
// entity, its contents, its bounds and its radius. Every number comes from the zone's XModel headers (the game's cached_models),
// never from a guess:
//
//   DObjGetContents    006ab680  OR of XModelGetContents (00471070) of every model: XModel.contents | each collmap's contents (+8).
//   DObjCalcBounds     00687930  the box starts as (-4 -4 0)..(4 4 10); the first model's XModel mins / maxs (00463aa0) widen it, once per
//                                 unparented model (retail reads models[0] for each). A model parented to a bone of the FIRST
//                                 model contributes its collision surfaces' boxes turned by the bone's base-pose rotation
//                                 (QuatToAxis 0058d740, XModelGetStaticBounds 0064c140) and moved by its base-pose translation;
//                                 a model parented to a bone of a later model contributes nothing (006879be).
//   DObjComputeRadius  008db300  max over the models of XModelGetRadius (00536350, XModel + 0xa8); a model parented to a bone of
//                                 the first model adds the length of that bone's base-pose translation, one parented to a later
//                                 model's bone is skipped (008db36b).
//   DObjCreate         00616420  DObjCreateDuplicateParts (008db3e0): each attached model's bone name is resolved against the
//                                 models before it (last to first), or the model is melded when it has no name; then the radius.
//   SV_LinkEntity      004095d4  an entity with a DObj and svFlags 2 / 4 links with the box (-r..r) around its origin (00679760).
//
// The animation side of a DObj (anim trees, posed tag orientations) is not in this class. The arithmetic is T6ServerDObjMath over
// plain model shapes, replayed against t6mp.exe by Tests/WeaponOracle/dobj_oracle.py (`BlackOps2CSharpTests dobj-oracle`); the
// bone-parented branches take the first model's base pose (XModel.baseMat, 0059dec0) and the models' collision surface boxes.
// ============================================================================

/// <summary>The XModel header members a server DObj reads (t6mp: contents +0xa0, radius +0xa8, mins +0xac, maxs +0xb8, numBones +4, and the
/// contents of the collision maps).</summary>
internal readonly record struct T6XModelShape(float Radius, Vector3 Mins, Vector3 Maxs, uint Contents, int NumBones);

/// <summary>One server DObj: the entity's models and the bone each is parented to (0xff: none), with their shapes.</summary>
internal sealed class T6ServerDObj
{
    public int Entity;
    public T6PlayerAnimTreeIdentity? AnimationTree;
    /// <summary>The active actor's server tree (ZM00684b50 passes entity.pAnimTree to DObjCreate).
    /// The actor owns its lifetime; rebuilding a model only rebinds this reference.</summary>
    public T6XAnimTree? ActorAnimationTree;
    public uint[] Models = [];
    public T6XModelShape[] Shapes = [];
    public byte[] ParentTags = [];
    public byte[] ParentModels = [];
    public bool[] IgnoreCollision = [];
    public Vector3[] AttachmentTranslations = [];
    public Quaternion[] AttachmentRotations = [];
    public float Radius;
    public T6PlayerPoseSampler.Playback[] Playback = [];
    /// <summary>DObjModel_s.boneName of each model as G_DObjUpdate gave it (a game script string; 0: none). Empty for a DObj that was
    /// not built from bone names.</summary>
    public ushort[] BoneNames = [];
    /// <summary>The models DObjCreateDuplicateParts melds into the models before them (008db3e0: no bone name, or an empty one). A
    /// named model whose bone was not found is neither parented nor melded. Empty: every unparented model melds.</summary>
    public bool[] Meld = [];
    /// <summary>DObj.hidePartBits (+0x5c, five words; bit 0x80000000 >> (bone &amp; 31) of word bone >> 5): DObjSetHidePartBits 00460ad0.</summary>
    public readonly uint[] HidePartBits = new uint[5];
    /// <summary>The first model's base pose (XModelGetBasePose 0059dec0) and, per model, its collision surface boxes
    /// (XModel.collSurfs: mins +8, maxs +0x14): what the radius and the bounds of a bone-parented model read.</summary>
    public T6DObjAnimMat[] BasePose = [];
    public (Vector3 Mins, Vector3 Maxs)[][] CollisionBoxes = [];

    // Cached player-model key and last sampled pose so UpdatePlayerModel / UpdatePlayerPose skip redundant rebuilds.
    public bool HasPlayerModelCache;
    public ushort CachedPlayerModelIndex;
    public uint CachedAttachIgnoreCollision;
    public uint CachedWeaponData;
    public uint CachedStowedWeapon;
    public byte CachedWeaponModel;
    public byte CachedDualWieldModel;
    public bool CachedUsingKnife;
    public uint CachedMeleeWeapon;
    public byte CachedMeleeModel;
    public byte[]? CachedAttachModels;
    public byte[]? CachedAttachTags;
    public int LastPoseTime = int.MinValue;
    public int LastLegsAnim = int.MinValue;
    public int LastTorsoAnim = int.MinValue;

    /// <summary>The DObj-wide bone index each model hangs from, as retail's modelParents bytes (0xff: none): the bones of the
    /// models before the parent model, plus the bone within it.</summary>
    public byte[] WideParents()
    {
        var wide = new byte[Models.Length];
        var starts = new int[Models.Length];
        for (int i = 1; i < Models.Length; ++i)
            starts[i] = starts[i - 1] + Shapes[i - 1].NumBones;
        for (int i = 0; i < wide.Length; ++i)
            wide[i] = ParentTags[i] == 0xff ? (byte)0xff : (byte)(starts[ParentModels[i] == 0xff ? 0 : ParentModels[i]] + ParentTags[i]);
        return wide;
    }
}

/// <summary>The DObj arithmetic over the model shapes (no zone, no game): radius 008db300, contents 006ab680, bounds 00687930.</summary>
internal static class T6ServerDObjMath
{
    // ===== t6mp 008db300: the DObj's radius =====
    // `tags` are the DObj-wide parent bone indices (0xff: none); `basePose` is the first model's base pose.
    internal static float Radius(ReadOnlySpan<T6XModelShape> shapes, ReadOnlySpan<byte> tags, ReadOnlySpan<T6DObjAnimMat> basePose = default)
    {
        float radius = 0.0f;
        for (int i = 0; i < shapes.Length; ++i)
        {
            float r = shapes[i].Radius;                                                         // 008db354 00536350
            if (tags[i] != 0xff)
            {
                if (tags[i] >= shapes[0].NumBones)
                    continue;                                                                   // 008db36b jae: the model is skipped
                if (basePose.IsEmpty)
                    throw new T6DObjBoneRequired(0x008db370, "DObj radius: a model parented to a bone needs the first model's base pose");
                Vector3 t = basePose[tags[i]].Translation;
                r = MathF.Sqrt((t.X * t.X + t.Y * t.Y) + t.Z * t.Z) + r;                        // 008db377..008db3a5
            }
            if (r > radius)
                radius = r;                                                                     // 008db3b3 comiss / jbe
        }
        return radius;
    }

    // ===== t6mp 006ab680: DObjGetContents =====
    internal static uint Contents(ReadOnlySpan<T6XModelShape> shapes)
    {
        uint contents = 0;
        foreach (T6XModelShape shape in shapes)
            contents |= shape.Contents;
        return contents;
    }

    // ===== t6mp 00687930: DObjCalcBounds =====
    // The box starts as (-4 -4 0)..(4 4 10); each model's mins / maxs widen it. `tags` are the DObj-wide parent bone indices;
    // `basePose` is the first model's base pose and `collisionBoxes` each model's collision surface boxes.
    internal static void CalcBounds(ReadOnlySpan<T6XModelShape> shapes, ReadOnlySpan<byte> tags, out Vector3 mins, out Vector3 maxs,
        ReadOnlySpan<T6DObjAnimMat> basePose = default, (Vector3 Mins, Vector3 Maxs)[][]? collisionBoxes = null)
    {
        float minX = -4.0f, minY = -4.0f, minZ = 0.0f, maxX = 4.0f, maxY = 4.0f, maxZ = 10.0f;
        Span<float> axis = stackalloc float[9];
        for (int i = 0; i < shapes.Length; ++i)
        {
            Vector3 lo, hi;
            if (i != 0 && tags[i] != 0xff)
            {
                if (tags[i] >= shapes[0].NumBones)
                    continue;                                                                   // 006879be jae 00687b00
                if (basePose.IsEmpty || collisionBoxes == null)
                    throw new T6DObjBoneRequired(0x006879c4, "DObjCalcBounds: a model parented to a bone needs the first model's base pose");
                T6DObjAnimMat bone = basePose[tags[i]];                                         // 006879c5 0059dec0
                QuatToAxis(bone.Rotation, axis);                                                // 006879d8 0058d740
                if (StaticBounds(collisionBoxes[i], axis, out lo, out hi))                      // 006879f7 0064c140
                {
                    lo += bone.Translation;                                                     // 00687a03..00687a63
                    hi += bone.Translation;
                }
                else
                {
                    lo = new Vector3(float.MaxValue);                                           // 00687a6b: c57664 / c36f74, nothing widens
                    hi = new Vector3(-float.MaxValue);
                }
            }
            else
            {
                // 00687aa1..00687aac: the box of an unparented model is read from the FIRST model (edx stays models[0] through the loop):
                // every unparented model contributes the first model's box. (Retail behaviour, confirmed by the unicorn oracle.)
                lo = shapes[0].Mins;
                hi = shapes[0].Maxs;
            }
            if (minX > lo.X) minX = lo.X;
            if (hi.X > maxX) maxX = hi.X;
            if (minY > lo.Y) minY = lo.Y;
            if (hi.Y > maxY) maxY = hi.Y;
            if (minZ > lo.Z) minZ = lo.Z;
            if (hi.Z > maxZ) maxZ = hi.Z;
        }
        mins = new Vector3(minX, minY, minZ);
        maxs = new Vector3(maxX, maxY, maxZ);
    }

    // ===== t6mp 0058d740: QuatToAxis(quat, axis) =====
    // The rotation matrix of a quaternion that need not be of unit length (scale 2 / |q|^2).
    internal static void QuatToAxis(Quaternion q, Span<float> axis)
    {
        float yy = q.Y * q.Y, zz = q.Z * q.Z, xx = q.X * q.X;
        float scale = 2.0f / (((yy + xx) + zz) + q.W * q.W);                                    // 0058d76f..0058d790 (2.0 at d30a00)
        float sxx = scale * xx, xs = q.X * scale;
        float xzs = q.Z * xs, syy = scale * yy, szz = scale * zz;
        float wxs = q.W * xs, ys = q.Y * scale, xys = q.Y * xs;
        float wzs = (q.Z * scale) * q.W, yzs = q.Z * ys, wys = q.W * ys;
        axis[0] = 1.0f - (szz + syy);
        axis[1] = wzs + xys;
        axis[2] = xzs - wys;
        axis[3] = xys - wzs;
        axis[4] = 1.0f - (szz + sxx);
        axis[5] = yzs + wxs;
        axis[6] = wys + xzs;
        axis[7] = yzs - wxs;
        axis[8] = 1.0f - (syy + sxx);
    }

    // ===== t6mp 0064c140: XModelGetStaticBounds(model, axis, mins, maxs) =====
    // No collision surface: 0 and the outputs untouched. Else the eight corners of every surface's box turned by the axis; corner
    // bit 0 / 1 / 2 set picks the box's mins x / y / z, clear its maxs.
    internal static bool StaticBounds(ReadOnlySpan<(Vector3 Mins, Vector3 Maxs)> boxes, ReadOnlySpan<float> axis, out Vector3 mins, out Vector3 maxs)
    {
        mins = default;
        maxs = default;
        if (boxes.Length == 0)
            return false;                                                                       // 0064c14a
        Span<float> lo = [float.MaxValue, float.MaxValue, float.MaxValue];                     // c57664
        Span<float> hi = [-float.MaxValue, -float.MaxValue, -float.MaxValue];                  // c36f74
        Span<float> p = stackalloc float[3];
        foreach ((Vector3 boxMins, Vector3 boxMaxs) in boxes)
        {
            for (int corner = 0; corner < 8; ++corner)
            {
                float x = (corner & 1) != 0 ? boxMins.X : boxMaxs.X;
                float y = (corner & 2) != 0 ? boxMins.Y : boxMaxs.Y;
                float z = (corner & 4) != 0 ? boxMins.Z : boxMaxs.Z;
                p[0] = (axis[0] * x + axis[3] * y) + axis[6] * z;                               // 0064c1f3..0064c211
                p[1] = (axis[4] * y + axis[1] * x) + axis[7] * z;                               // 0064c215..0064c251
                p[2] = (y * axis[5] + x * axis[2]) + axis[8] * z;                               // 0064c229..0064c255
                for (int k = 0; k < 3; ++k)
                {
                    if (lo[k] > p[k]) lo[k] = p[k];
                    if (p[k] > hi[k]) hi[k] = p[k];
                }
            }
        }
        mins = new Vector3(lo[0], lo[1], lo[2]);
        maxs = new Vector3(hi[0], hi[1], hi[2]);
        return true;
    }
}

/// <summary>A DObj feature that needs the model's bone table (a bone-parented attachment) was reached.</summary>
internal sealed class T6DObjBoneRequired(uint address, string what) : Exception($"{what} (t6mp {address:x8})")
{
    public readonly uint Address = address;
}

internal sealed partial class T6ServerGame
{
    // serverObjMap (t6mp 025ee1b8, ushort per entity) / the DObj buffer: one slot per entity number.
    readonly T6ServerDObj?[] serverDObjs_ = new T6ServerDObj?[0x400];

    // ===== t6mp 00459e30: Com_GetServerDObj(number) =====
    internal T6ServerDObj? Com_GetServerDObj(int number) => serverDObjs_[number];

    // ===== t6mp 0052dcb0: Com_SafeServerDObjFree(number) =====
    // The slot is released (no DObj: nothing to do).
    internal void Com_SafeServerDObjFree(int number) => serverDObjs_[number] = null;

    /// <summary>The DObj of a model list whose parents are already known (0xff: none; else a bone of the first model).</summary>
    internal void Com_ServerDObjCreate(int number, uint[] models, byte[] parentTags)
    {
        if (models.Length == 0 || models.Length != parentTags.Length)
            throw new ArgumentException("A server DObj has at least one model and one parent tag per model.");
        var parentModels = new byte[models.Length];
        for (int i = 0; i < models.Length; ++i)
            parentModels[i] = parentTags[i] == 0xff ? (byte)0xff : (byte)0;
        ServerDObjInstall(number, models, parentTags, parentModels, new bool[models.Length], [], []);
    }

    // ===== t6mp 004721c0 -> 00667bf0 -> 00616420: Com_ServerDObjCreate / DObjCreate(models, count, tree, buffer, entnum) =====
    // DObjCreateDuplicateParts (008db3e0) over G_DObjUpdate's DObjModel_s list (model, boneName, ignoreCollision; parentModel 0,
    // no offsets). For each model after the first:
    //   no bone name, or an empty one  the model is melded: its bones that share a name with a bone of an earlier model become
    //                                  duplicates of it (the pose code's concern: T6DObjPose.DuplicateSources);
    //   a bone name                    the models before it are searched from the last to the first, bones in order, for that name
    //                                  (the names are script strings, compared by id); the first hit is the parent bone;
    //   not found                      retail prints "WARNING: Part '%s' not found in model '%s' or any of its descendants" and the
    //                                  model stays unparented (and is not melded).
    // More than 0xa0 bones in all is retail's ERR_DROP "dobj for xmodel '%s' has more than %d bones".
    internal void Com_ServerDObjCreate(int number, uint[] models, ushort[] boneNames, bool[] ignoreCollision)
    {
        if (models.Length == 0 || models.Length != boneNames.Length || models.Length != ignoreCollision.Length)
            throw new ArgumentException("A server DObj has at least one model, and one bone name and collision flag per model.");
        XMemory z = Database.Memory;
        var parentTags = new byte[models.Length];
        var parentModels = new byte[models.Length];
        var meld = new bool[models.Length];
        var names = new string?[models.Length][];
        int bones = 0;
        for (int i = 0; i < models.Length; ++i)
        {
            names[i] = XModelBoneNames(models[i]);
            bones += names[i].Length;
            if (bones > 0xa0)                                                                   // 008db46b
                throw Com_Error(1, $"dobj for xmodel '{ZoneString(z.U32(models[0]))}' has more than {0xa0} bones (see console for details)");
            parentTags[i] = parentModels[i] = 0xff;
            if (i == 0)
                continue;
            string tag = boneNames[i] == 0 ? "" : S(sl.SL_ConvertToString(boneNames[i]));
            if (tag.Length == 0)
            {
                meld[i] = true;                                                                 // 008db5a0: the duplicate-parts branch
                continue;
            }
            for (int m = i - 1; m >= 0 && parentTags[i] == 0xff; --m)
            {
                int bone = Array.IndexOf(names[m], tag);
                if (bone < 0)
                    continue;
                parentModels[i] = (byte)m;
                parentTags[i] = (byte)bone;
            }
            if (parentTags[i] == 0xff)
                Com_Printf(0x12, $"WARNING: Part '{tag}' not found in model '{ZoneString(z.U32(models[0]))}' or any of its descendants\n");   // 008db6c9 (Com_PrintWarning)
        }
        ServerDObjInstall(number, models, parentTags, parentModels, ignoreCollision, boneNames, meld);
    }

    void ServerDObjInstall(int number, uint[] models, byte[] parentTags, byte[] parentModels, bool[] ignoreCollision, ushort[] boneNames, bool[] meld)
    {
        var shapes = new T6XModelShape[models.Length];
        for (int i = 0; i < models.Length; ++i)
            shapes[i] = XModelShape(models[i]);
        // G_DObjUpdate's descriptors carry identity attachment transforms (no offsets). These arrays are also read by posed
        // corpse tracing, not just by the player-specific DObj constructor.
        var dobj = new T6ServerDObj
        {
            Entity = number, Models = models, Shapes = shapes, ParentTags = parentTags, ParentModels = parentModels,
            IgnoreCollision = ignoreCollision, BoneNames = boneNames, Meld = meld,
            AttachmentTranslations = new Vector3[models.Length],
            AttachmentRotations = Enumerable.Repeat(Quaternion.Identity, models.Length).ToArray(),
        };
        if (Array.Exists(parentTags, t => t != 0xff))
        {
            dobj.BasePose = XModelBasePose(models[0]);
            dobj.CollisionBoxes = models.Select(XModelCollisionBoxes).ToArray();
        }
        dobj.Radius = T6ServerDObjMath.Radius(shapes, dobj.WideParents(), dobj.BasePose);       // 0061646f 008db300
        serverDObjs_[number] = dobj;
    }

    readonly Dictionary<uint, string?[]> modelBoneNames_ = [];

    /// <summary>XModel.boneNames (+8): the name of each bone (a script string; null for the id 0, which matches no name).</summary>
    internal string?[] XModelBoneNames(uint model)
    {
        if (modelBoneNames_.TryGetValue(model, out string?[]? names))
            return names;
        XMemory z = Database.Memory;
        names = new string?[z.U8(model + (uint)L.XModel.numBones)];
        uint table = z.U32(model + (uint)L.XModel.field5_0x8);
        for (int b = 0; b < names.Length; ++b)
        {
            ushort id = z.U16(table + (uint)b * 2);
            names[b] = id == 0 ? null : Database.ScriptString(id);
        }
        return modelBoneNames_[model] = names;
    }

    // ===== t6mp 0059dec0: XModelGetBasePose(model): XModel.baseMat (+0x1c), one 32-byte DObjAnimMat per bone =====
    T6DObjAnimMat[] XModelBasePose(uint model)
    {
        XMemory z = Database.Memory;
        var pose = new T6DObjAnimMat[z.U8(model + (uint)L.XModel.numBones)];
        uint mats = z.U32(model + (uint)L.XModel.baseMat);
        for (uint b = 0; b < pose.Length; ++b)
        {
            uint m = mats + b * 32;
            pose[b] = new T6DObjAnimMat(new Quaternion(z.F32(m), z.F32(m + 4), z.F32(m + 8), z.F32(m + 12)),
                new Vector3(z.F32(m + 16), z.F32(m + 20), z.F32(m + 24)), z.F32(m + 28));
        }
        return pose;
    }

    /// <summary>XModel.collSurfs (+0x98, numCollSurfs +0x9c, 0x2c each): the box (mins +8, maxs +0x14) of every collision surface.</summary>
    (Vector3 Mins, Vector3 Maxs)[] XModelCollisionBoxes(uint model)
    {
        XMemory z = Database.Memory;
        int count = z.I32(model + (uint)L.XModel.numCollSurfs);
        uint surfs = z.U32(model + (uint)L.XModel.collSurfs);
        var boxes = new (Vector3, Vector3)[Math.Max(count, 0)];
        for (uint i = 0; i < boxes.Length; ++i)
        {
            uint surf = surfs + i * 0x2c;
            boxes[i] = (new Vector3(z.F32(surf + 8), z.F32(surf + 12), z.F32(surf + 16)), new Vector3(z.F32(surf + 20), z.F32(surf + 24), z.F32(surf + 28)));
        }
        return boxes;
    }

    // ===== t6mp 00460ad0: DObjSetHidePartBits(dobj, partBits): the five words at DObj + 0x5c =====
    internal static void DObjSetHidePartBits(T6ServerDObj dobj, ReadOnlySpan<uint> partBits) => partBits[..5].CopyTo(dobj.HidePartBits);

    // ===== t6mp 0050bd80: DObjGetBoneIndex(dobj, name, &index, modelNum) with no cached index and modelNum -1 =====
    // The models in order, each through XModelGetBoneIndex (00440a10: the first bone of that name); the result is the DObj-wide
    // bone index (the bones of the models before it, plus the bone), or -1 (retail writes 0xff and returns 0).
    internal int DObjGetBoneIndex(T6ServerDObj dobj, ushort name)
    {
        string text = name == 0 ? "" : S(sl.SL_ConvertToString(name));
        int offset = 0;
        foreach (uint model in dobj.Models)
        {
            string?[] names = XModelBoneNames(model);
            int bone = name == 0 ? -1 : Array.IndexOf(names, text);
            if (bone >= 0)
                return offset + bone;
            offset += names.Length;
        }
        return -1;
    }

    // ===== t6mp 005f2e40: DObjGetModelBoneIndex(dobj, modelName, name, &index) =====
    // As DObjGetBoneIndex, over the models whose name is modelName only (I_stricmp 005b9a00).
    internal int DObjGetModelBoneIndex(T6ServerDObj dobj, string modelName, ushort name)
    {
        string text = name == 0 ? "" : S(sl.SL_ConvertToString(name));
        int offset = 0;
        foreach (uint model in dobj.Models)
        {
            string?[] names = XModelBoneNames(model);
            if (string.Equals(modelName, ZoneString(Database.Memory.U32(model)), StringComparison.OrdinalIgnoreCase))
            {
                int bone = name == 0 ? -1 : Array.IndexOf(names, text);
                if (bone >= 0)
                    return offset + bone;
            }
            offset += names.Length;
        }
        return -1;
    }

    // ===== t6mp 00536350 / 00463aa0 / 00471070: XModelGetRadius, XModelGetBounds, XModelGetContents =====
    // The contents are the model's own OR'ed with those of its collision maps (each map's contents at +8).
    T6XModelShape XModelShape(uint model)
    {
        XMemory z = Database.Memory;
        uint contents = z.U32(model + (uint)L.XModel.contents);
        int numCollmaps = z.U8(model + (uint)L.XModel.numCollmaps);
        uint collmaps = z.U32(model + (uint)L.XModel.collmaps);
        for (int i = 0; i < numCollmaps; ++i)
        {
            uint collmap = z.U32(collmaps + (uint)i * 4);
            if (collmap != 0)
                contents |= z.U32(collmap + 8);
        }
        return new T6XModelShape(z.F32(model + (uint)L.XModel.radius),
            new Vector3(z.F32(model + (uint)L.XModel.mins), z.F32(model + (uint)L.XModel.mins + 4), z.F32(model + (uint)L.XModel.mins + 8)),
            new Vector3(z.F32(model + (uint)L.XModel.maxs), z.F32(model + (uint)L.XModel.maxs + 4), z.F32(model + (uint)L.XModel.maxs + 8)),
            contents, z.U8(model + (uint)L.XModel.numBones));
    }

    // ===== t6mp 006ab680: DObjGetContents(dobj) =====
    internal static uint DObjGetContents(T6ServerDObj dobj) => T6ServerDObjMath.Contents(dobj.Shapes);

    // t6mp 005ca4d0 tailcalls XModelGetBounds(00463aa0) on models[0].
    // Attachments and the DObjCalcBounds baseline do not participate.
    internal static void DObjPhysicsGetBounds(T6ServerDObj dobj,out Vector3 mins,out Vector3 maxs)
    {
        if(dobj.Shapes.Length==0)throw Trap(0x005ca4d0,"DObjPhysicsGetBounds: server DObj has no model shape");
        mins=dobj.Shapes[0].Mins;maxs=dobj.Shapes[0].Maxs;
    }

    // ===== t6mp 00687930: DObjCalcBounds(dobj, mins, maxs) =====
    internal void DObjCalcBounds(T6ServerDObj dobj, out Vector3 mins, out Vector3 maxs)
    {
        try
        {
            T6ServerDObjMath.CalcBounds(dobj.Shapes, dobj.WideParents(), out mins, out maxs, dobj.BasePose, dobj.CollisionBoxes);
        }
        catch (T6DObjBoneRequired e)
        {
            throw Trap(e.Address, e.Message);
        }
    }

    // ===== t6mp 0058ff46..0058ff6f / 005ed72d..005ed756: the entity's contents gain its DObj's, its bounds are the DObj's =====
    // Nothing for an entity without a server DObj.
    internal void G_AddDObjContentsAndBounds(uint ent)
    {
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (dobj == null)
            return;
        mem.U32(ent + GE.r_contents) |= DObjGetContents(dobj);
        DObjCalcBounds(dobj, out Vector3 mins, out Vector3 maxs);
        WriteVector(ent + GE.r_mins, mins);
        WriteVector(ent + GE.r_maxs, maxs);
    }

    // ===== t6mp 00679760: the box an entity with a DObj and svFlags & 6 (not 2) links with: (-radius)..(radius) =====
    internal static void DObjLinkBox(T6ServerDObj dobj, Span<float> mins, Span<float> maxs)
    {
        float r = -dobj.Radius;
        mins[0] = mins[1] = mins[2] = r;
        float m = dobj.Radius;
        maxs[0] = maxs[1] = maxs[2] = m;
    }
}
