using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    T6PlayerPoseSampler? playerPoseSampler;
    T6PlayerPoseSampler PoseSampler => playerPoseSampler ??= new(Database, WeaponRegistry);
    readonly Dictionary<string, ushort> hitPartStrings = new(StringComparer.Ordinal);
    ushort HitPartString(string name)
    {
        if (!hitPartStrings.TryGetValue(name, out ushort id))
            hitPartStrings[name] = id = (ushort)sl.SL_GetString_(Z(name), 1);
        return id;
    }
    // Server image 00bd2dbc / 00bd2dd4; the shared source's bullet/rifle part-class priorities.
    static readonly byte[] BulletPartPriority = [1,3,3,3,3,3,3,3,3,3,3,3,3,3,3,3,3,3,3,0,101];
    static readonly byte[] RiflePartPriority = [1,11,11,11,10,9,8,7,7,6,6,5,5,4,4,4,4,3,3,0,101];

    // G_UpdateClientInfo: propagate the script's entity model and six attachment slots into the snapshot clientState.
    void UpdatePlayerModel(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0) return;
        ushort modelIndex = mem.U16(ent + GE.model);
        mem.U32(client + GC.sess_cs + GL.clientState_s.modelindex) = modelIndex;
        for (uint i = 0; i < 6; ++i)
        {
            mem.U32(client + GC.sess_cs + GL.clientState_s.attachModelIndex + i * 4) = mem.U16(ent + GL.gentity_t.attachModelNames + i * 2);
            mem.U32(client + GC.sess_cs + GL.clientState_s.attachTagIndex + i * 4) = mem.U16(ent + GL.gentity_t.attachTagNames + i * 2);
        }
        int number = mem.I32(ent + GE.s_number);
        if (modelIndex == 0)
        {
            Com_SafeServerDObjFree(number);
            RelinkTagChildrenCore(ent);
            return;
        }
        uint attachIgnore = mem.U32(ent + GL.gentity_t.attachIgnoreCollision);
        uint weaponData = mem.U32(client + GL.playerState_s.weapon);
        uint stowedWeapon = mem.U32(client + GL.playerState_s.stowedWeapon);
        uint meleeWeapon = mem.U32(client + GL.playerState_s.meleeWeapon);
        int torsoAnim = mem.I16(client + GL.playerState_s.torsoAnim);
        bool usingKnife = (PoseSampler.AnimationFlags(torsoAnim) & 0x400) != 0;
        byte weaponModel = (weaponData & 0xff) != 0 ? BG_GetPlayerWeaponModel(client, weaponData) : (byte)0;
        byte dualWieldModel = (weaponData & 0xff) != 0 && T6BgWeapons.IsDualWield(WeaponDefs, weaponData) && !usingKnife
            ? BG_GetPlayerWeaponModel(client, T6BgWeapons.GetDualWieldWeapon(WeaponDefs, weaponData)) : (byte)0;
        byte meleeModel = usingKnife && (meleeWeapon & 0xff) != 0 ? BG_GetPlayerWeaponModel(client, meleeWeapon) : (byte)0;
        ReadOnlySpan<byte> attachModelsSpan = mem.Bytes(ent + GL.gentity_t.attachModelNames, 19 * 2);
        ReadOnlySpan<byte> attachTagsSpan = mem.Bytes(ent + GL.gentity_t.attachTagNames, 19 * 2);
        var existingFast = Com_GetServerDObj(number);
        if (existingFast is { HasPlayerModelCache: true }
            && existingFast.CachedPlayerModelIndex == modelIndex
            && existingFast.CachedAttachIgnoreCollision == attachIgnore
            && existingFast.CachedWeaponData == weaponData
            && existingFast.CachedStowedWeapon == stowedWeapon
            && existingFast.CachedWeaponModel == weaponModel
            && existingFast.CachedDualWieldModel == dualWieldModel
            && existingFast.CachedUsingKnife == usingKnife
            && existingFast.CachedMeleeWeapon == meleeWeapon
            && existingFast.CachedMeleeModel == meleeModel
            && existingFast.CachedAttachModels is not null && attachModelsSpan.SequenceEqual(existingFast.CachedAttachModels)
            && existingFast.CachedAttachTags is not null && attachTagsSpan.SequenceEqual(existingFast.CachedAttachTags))
        {
            UpdatePlayerPose(existingFast, mem.I16(client + GL.playerState_s.legsAnim), torsoAnim);
            return;
        }
        uint body = cached_models[modelIndex];
        if (body == 0) throw Trap(0x004721c0, "Player DObj: selected body model is not loaded.");
        List<uint> headers = [body]; List<byte> parents = [0xff];
        List<byte> parentModels = [0xff]; List<bool> ignoreCollision = [false];
        List<Vector3> translations = [Vector3.Zero]; List<Quaternion> rotations = [Quaternion.Identity];
        var skeleton = PoseSampler.Model(body);
        for (uint i = 0; i < 19; ++i)
        {
            ushort attached = mem.U16(ent + GL.gentity_t.attachModelNames + i * 2);
            if (attached == 0) continue;
            uint header = cached_models[attached];
            if (header == 0) throw Trap(0x004721c0, "Player DObj: attached model is not loaded.");
            ushort tag = mem.U16(ent + GL.gentity_t.attachTagNames + i * 2);
            string tagName = tag == 0 ? "" : S(sl.SL_ConvertToString(tag));
            int bone = tagName.Length == 0 ? -1 : skeleton.Bones.FindIndex(b => b.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));
            if (tagName.Length != 0 && bone < 0) throw Trap(0x0064c140, $"Player attachment tag '{tagName}' is absent from the selected body.");
            headers.Add(header); parents.Add(bone < 0 ? (byte)0xff : checked((byte)bone));
            parentModels.Add(0); ignoreCollision.Add((mem.U32(ent+GL.gentity_t.attachIgnoreCollision)&(1u<<(int)i))!=0);
            translations.Add(Vector3.Zero); rotations.Add(Quaternion.Identity);
        }
        void Attach(uint header, string tag, int parent, bool ignore, Vector3 translation = default, Vector3 angles = default)
        {
            if (header == 0) return;
            int bone = PoseSampler.Model(headers[parent]).Bones.FindIndex(b => b.Name.Equals(tag, StringComparison.OrdinalIgnoreCase));
            if (bone < 0) throw Trap(0x0064c140, $"Weapon attachment tag '{tag}' is absent from its parent model.");
            if (headers.Count >= 32) throw Trap(0x0059cca0, "Player DObj exceeds the retail model mask capacity.");
            T6View.AngleVectors(angles, out var f, out var r, out var up);
            var matrix = new Matrix4x4(f.X,f.Y,f.Z,0,-r.X,-r.Y,-r.Z,0,up.X,up.Y,up.Z,0,0,0,0,1);
            headers.Add(header); parents.Add(checked((byte)bone)); parentModels.Add(checked((byte)parent)); ignoreCollision.Add(ignore);
            translations.Add(translation); rotations.Add(Quaternion.CreateFromRotationMatrix(matrix));
        }
        int AttachWeapon(uint weapon, bool left, bool stowed = false)
        {
            if ((weapon & 0xff) == 0) return -1;
            var def = WeaponDefs.Def(weapon);
            if (!stowed && def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
            {
                if (!left) Attach(def.additionalMeleeModel, "tag_weapon_left", 0, false);
                return -1;
            }
            if ((!stowed && def.bHideThirdPerson) || def.worldModel == 0) return -1;
            byte index = stowed ? (byte)1 : BG_GetPlayerWeaponModel(client, weapon);
            uint model = Database.Memory.U32(def.worldModel + (uint)index * 4);
            if (stowed && (model == 0 || ZoneString(Database.Memory.U32(model)).Length == 0)) model = Database.Memory.U32(def.worldModel);
            if (model == 0) return -1;
            string tag = def.weapType is T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE
                && def.inventoryType != T6InventoryType.WEAPINVENTORY_ITEM ? "tag_inhand" : left ? "tag_weapon_left" : "tag_weapon_right";
            int parent = headers.Count;
            var variant = WeaponDefs.Variant(weapon);
            Attach(model, stowed ? "tag_stowed_back" : tag, 0, !stowed,
                stowed ? variant.stowedModelOffsets : Vector3.Zero, stowed ? variant.stowedModelRotations : Vector3.Zero);
            var worldSpecs = new List<T6DObjModelSpec>(8);
            T6BgWorldModelAttachments.Add(WeaponDefs, Database.Memory, weapon, worldSpecs, "tag_weapon", parent, hideClip: false);
            foreach (var spec in worldSpecs)
                Attach(spec.Model, string.IsNullOrEmpty(spec.BoneName) ? "tag_weapon" : spec.BoneName, parent, spec.IgnoreCollision, spec.Trans, spec.Rot);
            if (!stowed && !left) Attach(def.additionalMeleeModel, "tag_weapon_left", 0, false);
            return parent;
        }
        var state = LoadPlayerState(ent);
        int heldModelIndex = AttachWeapon(state.WeaponData, false);
        int dualWieldModelIndex = -1;
        uint dualWieldWeapon = 0;
        if ((state.WeaponData & 0xff) != 0 && T6BgWeapons.IsDualWield(WeaponDefs, state.WeaponData) && !usingKnife)
        {
            dualWieldWeapon = T6BgWeapons.GetDualWieldWeapon(WeaponDefs, state.WeaponData);
            dualWieldModelIndex = AttachWeapon(dualWieldWeapon, true);
        }
        bool hasAdditionalMelee = (state.WeaponData & 0xff) != 0 && WeaponDefs.Def(state.WeaponData).additionalMeleeModel != 0;
        if (!hasAdditionalMelee && usingKnife && (state.MeleeWeaponData & 0xff) != 0)
        {
            var meleeDef = WeaponDefs.Def(state.MeleeWeaponData);
            if (meleeDef.worldModel != 0)
                Attach(Database.Memory.U32(meleeDef.worldModel + (uint)meleeModel * 4), "tag_weapon_left", 0, false);
        }
        int stowedModelIndex = AttachWeapon(state.StowedWeapon, false, true);
        // BG_UpdatePlayerDObj (bg_animation.cpp 00830ea0): compute weapon hidePartBits for held, dual-wield and stowed weapons.
        uint[] hidePartBits = new uint[5];
        string[][] dobjBones = new string[headers.Count][];
        for (int m = 0; m < headers.Count; ++m)
        {
            var modelSkel = PoseSampler.Model(headers[m]);
            string[] names = new string[modelSkel.Bones.Count];
            for (int b = 0; b < names.Length; ++b) names[b] = modelSkel.Bones[b].Name;
            dobjBones[m] = names;
        }
        var zoneDefs = (T6ZoneWeaponDefs)WeaponDefs;
        if ((state.WeaponData & 0xff) != 0)
        {
            var heldDef = WeaponDefs.Def(state.WeaponData);
            uint hideWeapon = heldDef.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
                !heldDef.bUseOnlyAltWeaoponHideTagsInAltMode && (state.LastWeaponAltModeSwitch & 0xff) != 0
                ? state.LastWeaponAltModeSwitch : state.WeaponData;
            T6WeaponPresentation.ComputeHidePartBits(dobjBones,
                T6BgWeaponsAttach.GetHideTagNames(zoneDefs, Database, hideWeapon), -1, hidePartBits);
            if (dualWieldModelIndex >= 0 && (dualWieldWeapon & 0xff) != 0)
                T6WeaponPresentation.ComputeHidePartBits(dobjBones,
                    T6BgWeaponsAttach.GetHideTagNames(zoneDefs, Database, dualWieldWeapon), dualWieldModelIndex, hidePartBits);
        }
        if (stowedModelIndex >= 0 && (state.StowedWeapon & 0xff) != 0)
            T6WeaponPresentation.ComputeHidePartBits(dobjBones,
                T6BgWeaponsAttach.GetHideTagNames(zoneDefs, Database, state.StowedWeapon), stowedModelIndex, hidePartBits);
        void StorePlayerModelCache(T6ServerDObj target)
        {
            target.CachedPlayerModelIndex = modelIndex;
            target.CachedAttachIgnoreCollision = attachIgnore;
            target.CachedWeaponData = weaponData;
            target.CachedStowedWeapon = stowedWeapon;
            target.CachedWeaponModel = weaponModel;
            target.CachedDualWieldModel = dualWieldModel;
            target.CachedUsingKnife = usingKnife;
            target.CachedMeleeWeapon = meleeWeapon;
            target.CachedMeleeModel = meleeModel;
            target.CachedAttachModels ??= new byte[19 * 2];
            target.CachedAttachTags ??= new byte[19 * 2];
            mem.Bytes(ent + GL.gentity_t.attachModelNames, 19 * 2).CopyTo(target.CachedAttachModels);
            mem.Bytes(ent + GL.gentity_t.attachTagNames, 19 * 2).CopyTo(target.CachedAttachTags);
            target.HasPlayerModelCache = true;
        }
        var existing = Com_GetServerDObj(number);
        if (existing is not null && existing.Models.SequenceEqual(headers) && existing.ParentTags.SequenceEqual(parents)
            && existing.ParentModels.SequenceEqual(parentModels) && existing.IgnoreCollision.SequenceEqual(ignoreCollision)
            && existing.AttachmentTranslations.SequenceEqual(translations) && existing.AttachmentRotations.SequenceEqual(rotations))
        {
            DObjSetHidePartBits(existing, hidePartBits);
            for (uint w = 0; w < 5; ++w) mem.U32(ent + 0xa4 + w * 4) = hidePartBits[w];
            StorePlayerModelCache(existing); UpdatePlayerPose(existing, state); return;
        }
        var shapes = headers.Select(XModelShape).ToArray();
        var dobj = new T6ServerDObj { AnimationTree = playerAnimTree_, Entity = number, Models = headers.ToArray(), ParentTags = parents.ToArray(), Shapes = shapes };
        dobj.ParentModels = parentModels.ToArray(); dobj.IgnoreCollision = ignoreCollision.ToArray();
        dobj.AttachmentTranslations = translations.ToArray(); dobj.AttachmentRotations = rotations.ToArray();
        DObjSetHidePartBits(dobj, hidePartBits);
        for (uint w = 0; w < 5; ++w) mem.U32(ent + 0xa4 + w * 4) = hidePartBits[w];
        dobj.Playback = headers.Select(_ => new T6PlayerPoseSampler.Playback()).ToArray();
        for (int i = 0; i < shapes.Length; ++i)
        {
            float radius = shapes[i].Radius;
            if (parents[i] != 0xff) radius += PoseSampler.Model(headers[parentModels[i]]).Bones[parents[i]].ModelTranslation.Length() + translations[i].Length();
            dobj.Radius = Math.Max(dobj.Radius, radius);
        }
        StorePlayerModelCache(dobj);
        serverDObjs_[number] = dobj;
        UpdatePlayerPose(dobj, state);
        var composed = PlayerDObjPoses(dobj);
        for (int i = 1; i < shapes.Length; ++i)
            if (parents[i] != 0xff)
                dobj.Radius = Math.Max(dobj.Radius, shapes[i].Radius + composed[parentModels[i]][parents[i]].Translation.Length() + translations[i].Length());
        RelinkTagChildrenCore(ent);
    }

    void UpdatePlayerPose(uint ent, T6ServerDObj dobj)
    {
        uint client = mem.U32(ent + GE.client);
        UpdatePlayerPose(dobj, mem.I16(client + GL.playerState_s.legsAnim), mem.I16(client + GL.playerState_s.torsoAnim));
    }

    // With the playerState the caller has just read (nothing wrote the client since).
    void UpdatePlayerPose(T6ServerDObj dobj, T6PlayerState ps) => UpdatePlayerPose(dobj, ps.LegsAnim, ps.TorsoAnim);

    void UpdatePlayerPose(T6ServerDObj dobj, int legsAnim, int torsoAnim)
    {
        if (dobj.LastPoseTime == level_time && dobj.LastLegsAnim == legsAnim && dobj.LastTorsoAnim == torsoAnim)
            return;
        dobj.LastPoseTime = level_time;
        dobj.LastLegsAnim = legsAnim;
        dobj.LastTorsoAnim = torsoAnim;
        for (int i = 0; i < dobj.Models.Length; ++i)
            PoseSampler.Sample(dobj.Models[i], legsAnim, torsoAnim, level_time, dobj.Playback[i]);
    }

    // ===== Server pose cache =====
    // The composed pose is a pure function of (a) the DObj's structure: Models, ParentTags, ParentModels, AttachmentTranslations,
    // AttachmentRotations; (b) the per-model local pose (Playback[m].LocalPose, or BaseLocals when the DObj is not posed); and
    // (c) the entity controller's bones, which read arbitrary entity memory. level_time reaches the pose only through
    // PoseSampler.Sample, which replaces LocalPose, so it is not a key of its own. Structure and locals are compared by value
    // (bit patterns) on every call; a DObj whose entity has a ported controller (c) is never cached.
    internal sealed class DObjPoseCache
    {
        uint[] models = [];
        byte[] parentTags = [], parentModels = [];
        Vector3[] attachmentTranslations = [];
        Quaternion[] attachmentRotations = [];
        public bool HasStatics;
        public T6SkeletalModel[] Skeletons = [];
        public int[][] Duplicates = [];
        public int[] BoneCounts = [];
        /// <summary>Neutral base pose of every model (XModel.baseMat), what an unposed DObj publishes.</summary>
        public T6BoneSample[][]? Bind;
        public uint[] BindModels = [];
        /// <summary>Scratch: the locals of the call in flight, by model.</summary>
        public T6BoneSample[][] Live = [];
        /// <summary>The locals the cached result was composed from (private copies), by model.</summary>
        public T6BoneSample[][] Snapshot = [];
        public T6DObjAnimMat[][]? Raw;
        public T6BoneSample[][]? Neutral;

        internal static bool SameBits<T>(T[] a, T[] b) where T : unmanaged =>
            MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));

        public bool StaticsMatch(T6ServerDObj dobj) => HasStatics && SameBits(models, dobj.Models)
            && SameBits(parentTags, dobj.ParentTags) && SameBits(parentModels, dobj.ParentModels)
            && SameBits(attachmentTranslations, dobj.AttachmentTranslations) && SameBits(attachmentRotations, dobj.AttachmentRotations);

        public void StoreStatics(T6ServerDObj dobj, T6SkeletalModel[] skeletons, int[][] duplicates, int[] boneCounts)
        {
            models = (uint[])dobj.Models.Clone(); parentTags = (byte[])dobj.ParentTags.Clone();
            parentModels = (byte[])dobj.ParentModels.Clone();
            attachmentTranslations = (Vector3[])dobj.AttachmentTranslations.Clone();
            attachmentRotations = (Quaternion[])dobj.AttachmentRotations.Clone();
            Skeletons = skeletons; Duplicates = duplicates; BoneCounts = boneCounts;
            Live = new T6BoneSample[skeletons.Length][]; Snapshot = new T6BoneSample[skeletons.Length][];
            Raw = null; Neutral = null; HasStatics = true;
        }

        public bool LocalsMatchSnapshot(int model, T6BoneSample[] local) => SameBits(local, Snapshot[model]);

        public void StoreSnapshot(int model, T6BoneSample[] local)
        {
            var copy = Snapshot[model];
            if (copy == null || copy.Length != local.Length) Snapshot[model] = (T6BoneSample[])local.Clone();
            else Array.Copy(local, copy, local.Length);
        }
    }

    readonly ConditionalWeakTable<T6ServerDObj, DObjPoseCache> dobjPoseCaches_ = new();
    /// <summary>DObj-wide composed bones of the pose in flight (a DObj has at most 160 bones, DuplicateSources enforces it).</summary>
    readonly T6DObjAnimMat[] dobjFlatScratch_ = new T6DObjAnimMat[160];
    readonly List<ushort> hitClassifications_ = new(160);

    // The structure-derived tables of a DObj, rebuilt only when Models / ParentTags / ParentModels / attachments change.
    DObjPoseCache DObjPoseStatics(T6ServerDObj dobj)
    {
        var cache = dobjPoseCaches_.GetValue(dobj, static _ => new DObjPoseCache());
        if (cache.StaticsMatch(dobj)) return cache;
        var skeletons = new T6SkeletalModel[dobj.Models.Length];
        for (int m = 0; m < skeletons.Length; ++m) skeletons[m] = PoseSampler.Model(dobj.Models[m]);
        var names = new ushort[skeletons.Length][];
        var boneCounts = new int[skeletons.Length];
        for (int m = 0; m < skeletons.Length; ++m)
        {
            names[m] = new ushort[skeletons[m].Bones.Count];
            boneCounts[m] = names[m].Length;
            uint table = Database.Memory.U32(dobj.Models[m] + L.XModel.field5_0x8);
            for (int b = 0; b < names[m].Length; ++b) names[m][b] = Database.Memory.U16(table + (uint)b * 2);
        }
        int[][] duplicates = T6DObjPose.DuplicateSources(names, dobj.ParentTags);
        cache.StoreStatics(dobj, skeletons, duplicates, boneCounts);
        return cache;
    }

    /// <summary>Neutral base pose of each model (what a DObj without a playback publishes). Shared: callers must not write it.</summary>
    T6BoneSample[][] DObjBindPoses(T6ServerDObj dobj)
    {
        // Keyed on Models alone and built from the shared skeletons directly: an unposed DObj never needed the duplicate-bone tables.
        var cache = dobjPoseCaches_.GetValue(dobj, static _ => new DObjPoseCache());
        if (cache.Bind != null && DObjPoseCache.SameBits(cache.BindModels, dobj.Models)) return cache.Bind;
        var bind = new T6BoneSample[dobj.Models.Length][];
        for (int m = 0; m < bind.Length; ++m)
        {
            var bones = PoseSampler.Model(dobj.Models[m]).Bones;
            bind[m] = new T6BoneSample[bones.Count];
            for (int b = 0; b < bind[m].Length; ++b) bind[m][b] = new T6BoneSample(bones[b].ModelTranslation, bones[b].ModelRotation);
        }
        cache.BindModels = (uint[])dobj.Models.Clone();
        return cache.Bind = bind;
    }

    // Compose model-local bones through the DObj's parent-model/tag hierarchy. Shared by hit tracing and snapshots.
    // The result is cached per DObj and shared between callers: it must not be written. A later recompute allocates fresh arrays,
    // so a result a caller still holds stays valid.
    T6BoneSample[][] PlayerDObjPoses(T6ServerDObj dobj)
    {
        var raw = PlayerDObjRawPoses(dobj);
        dobjPoseCaches_.TryGetValue(dobj, out var cache);
        if (cache != null && ReferenceEquals(cache.Raw, raw) && cache.Neutral != null) return cache.Neutral;
        var neutral = new T6BoneSample[raw.Length][];
        for (int m = 0; m < raw.Length; ++m)
        {
            var model = raw[m];
            var bones = neutral[m] = new T6BoneSample[model.Length];
            for (int b = 0; b < model.Length; ++b) bones[b] = model[b].ToNeutral();
        }
        if (cache != null && ReferenceEquals(cache.Raw, raw)) cache.Neutral = neutral;
        return neutral;
    }

    // Shared like PlayerDObjPoses: do not write the result.
    T6DObjAnimMat[][] PlayerDObjRawPoses(T6ServerDObj dobj)
    {
        var cache = DObjPoseStatics(dobj);
        var models = cache.Skeletons;
        int[][] duplicates = cache.Duplicates;
        // entityHandlers[handler].controller (G_DObjCalcPose 00471370): the bones the entity's controller poses (GDObjControllers.cs).
        T6DObjControl[]? controls = ServerDObjControllers(dobj);
        bool animated = dobj.Playback.Length == models.Length;
        // An actor's DObj: DObjCalcAnim over its animation tree (GActorDObjPose.cs).
        var actorLocals = ActorDObjLocals(dobj);
        bool unchanged = controls == null && cache.Raw != null;
        for (int m = 0; m < models.Length; ++m)
        {
            var local = actorLocals != null ? actorLocals[m] : animated ? dobj.Playback[m].LocalPose : PoseSampler.BaseLocals(dobj.Models[m]);
            if (local.Length != models[m].Bones.Count)
                throw Trap(0x00717640, "DObjCalcSkel: retained local pose does not match the model bone table.");
            cache.Live[m] = local;
            if (unchanged && !cache.LocalsMatchSnapshot(m, local)) unchanged = false;
        }
        if (unchanged) return cache.Raw!;
        var result = new T6DObjAnimMat[models.Length][];
        var flat = dobjFlatScratch_;
        int flatCount = 0;
        for (int m = 0; m < models.Length; ++m)
        {
            var local = cache.Live[m];
            result[m] = new T6DObjAnimMat[local.Length];
            for (int b = 0; b < local.Length; ++b)
            {
                T6DObjAnimMat composed;
                int duplicate = duplicates[m][b], parentBone = models[m].Bones[b].Parent;
                T6BoneSample localBone = local[b];
                byte control = controls != null && duplicate < 0 && flatCount < controls.Length ? controls[flatCount].Kind : T6DObjControl.None;
                if (control != T6DObjControl.None)
                {
                    // A controlled bone's matrix is the controller's (DObjSetLocalTag 005b6010 / DObjSetControlTagAngles 0059af00):
                    // its rotation, and its translation over the model's local translation of a non-root bone.
                    T6DObjControl c = controls![flatCount];
                    localBone = new T6BoneSample(parentBone >= 0 ? models[m].Bones[b].ArrayTranslation + c.Trans : c.Trans, c.Quat);
                }
                if (duplicate >= 0)
                {
                    // CalcSkelDuplicateBones copies all eight raw floats and the
                    // duplicate mask suppresses both root and nonroot calculation.
                    composed = flat[duplicate];
                }
                else if (parentBone >= 0)
                    composed = control == T6DObjControl.ControlAngles
                        ? T6DObjControlMath.ControlChild(flat[0], result[m][parentBone], localBone.Rotation, localBone.Translation)
                        : T6DObjPose.Child(result[m][parentBone], localBone);
                else if (m == 0 || dobj.ParentTags[m] == 0xff) composed = T6DObjPose.Root(localBone);
                else
                {
                    if (control != T6DObjControl.None)
                        throw Trap(0x008db980, "CalcSkelRootBonesWithParent: a controlled root bone of an attached model is not ported");
                    int parentModel = dobj.ParentModels[m], tag = dobj.ParentTags[m];
                    if (parentModel >= m || tag >= result[parentModel].Length)
                        throw Trap(0x00717640, "DObjCalcSkel: invalid authored model parent/tag.");
                    var adjusted = T6DObjPose.AdjustRoot(localBone, dobj.AttachmentRotations[m], dobj.AttachmentTranslations[m]);
                    composed = T6DObjPose.Child(result[parentModel][tag], adjusted);
                }
                result[m][b] = composed;
                flat[flatCount++] = composed;
            }
        }
        if (controls == null)
        {
            for (int m = 0; m < models.Length; ++m) cache.StoreSnapshot(m, cache.Live[m]);
            cache.Raw = result; cache.Neutral = null;
        }
        return result;
    }

    void TracePlayerDObj(uint ent, T6ServerDObj dobj, Vector3 start, Vector3 end, ref T6Trace trace, bool riflePriority = false,
        ReadOnlySpan<byte> priorityMap = default)
    {
        uint client = mem.U32(ent + GE.client);
        // A zombie actor (eType 0x10) poses through its own animation tree (GActorDObjPose.cs). An actor corpse (0x12) has
        // none on the server: Actor_BecomeCorpse (005c3510) leaves the clone entity's pAnimTree (+2f8) 0, so G_DObjUpdate
        // (00684b50) creates its DObj without a tree and DObjCalcSkel poses it from the models' own rotations.
        int eType = mem.I16(ent + GL.entityState_s.eType);
        if (client == 0 && !(eType == 2 && dobj.Playback.Length == dobj.Models.Length) &&
            !(eType == 0x10 && dobj.ActorAnimationTree != null) && eType != 0x12)
            throw Trap(0x00616500, "DObjGeomTraceline: non-player animated mesh collision remains unported.");
        T6View.AngleVectors(new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)),
            out var forward, out var right, out var up);
        Vector3 origin = EntOrigin(ent);
        Vector3 axisY = -right;
        Vector3 ToLocal(Vector3 p) { p -= origin; return new(Vector3.Dot(p, forward), Vector3.Dot(p, axisY), Vector3.Dot(p, up)); }
        Vector3 a = ToLocal(start), b = ToLocal(end), delta = b - a;
        float lengthSquared = delta.LengthSquared();
        if (lengthSquared == 0f) return;
        ReadOnlySpan<byte> priorities = priorityMap.IsEmpty ? (riflePriority ? RiflePartPriority : BulletPartPriority) : priorityMap;
        // Posed body and attached models share the body animation's authored bone masks.
        if(client!=0) UpdatePlayerPose(ent, dobj);
        var poses = PlayerDObjPoses(dobj);
        int chosenPriority = 2;
        float originalLimit = trace.Fraction;
        int globalBone = 0;
        var classifications = hitClassifications_;
        classifications.Clear();
        var statics = DObjPoseStatics(dobj);
        int[] boneCounts = statics.BoneCounts;
        for (int m = 0; m < dobj.Models.Length; ++m)
        {
            var model = statics.Skeletons[m];
            var pose = poses[m];
            for (int i = 0; i < model.Bones.Count; ++i, ++globalBone)
            {
                var bone = model.Bones[i];
                ushort classification = bone.PartClassification;
                if (classification >= priorities.Length) { classifications.Add(classification); continue; }
                if (priorities[classification] == 1)
                {
                    if (bone.Parent >= 0) classification = classifications[globalBone - i + bone.Parent];
                    else classification = InheritedRootClassification(m, dobj.ParentTags, dobj.ParentModels, boneCounts, classifications);
                }
                classifications.Add(classification);
                // Retail stores resolved classifications for every bone, including ignored models,
                // before suppressing collision. Later model roots can inherit this classification.
                if (dobj.IgnoreCollision[m]) continue;
                int priority = classification < priorities.Length ? priorities[classification] : 0;
                if (!(bone.HitRadiusSquared >= 4f) || priority < chosenPriority) continue;
                if (globalBone < 160 && (mem.U32(ent + GL.entityState_s.partBits + (uint)(globalBone >> 5) * 4) & (0x80000000u >> (globalBone & 31))) != 0) continue;
                var transform = pose[i];
                Vector3 centre = Vector3.Transform(bone.HitOffset, transform.Rotation) + transform.Translation;
                float t = -Vector3.Dot(a - centre, delta) / lengthSquared;
                Vector3 closest = a + delta * Math.Clamp(t, 0f, 1f) - centre;
                float discriminant = bone.HitRadiusSquared - closest.LengthSquared();
                if (!(discriminant > 0f)) continue;
                float limit = priority == chosenPriority || priority >= 101 ? trace.Fraction : originalLimit;
                if ((priority == chosenPriority || priority >= 101) && t - MathF.Sqrt(discriminant / lengthSquared) >= limit) continue;
                Quaternion inverse = Quaternion.Conjugate(transform.Rotation);
                Vector3 localA = Vector3.Transform(a - transform.Translation, inverse), localB = Vector3.Transform(b - transform.Translation, inverse);
                if (!TraceBoneBox(localA, localB, bone.HitMins, bone.HitMaxs, limit, out float fraction, out Vector3 normal)) continue;
                if (priority == 101)
                {
                    if (!ConfirmAnimatedModelHit(ent, dobj.Models[m], model, pose, globalBone - i, a, b)) continue;
                    originalLimit = fraction;
                }
                else if (priority != chosenPriority) chosenPriority = priority;
                Vector3 n = Vector3.Transform(normal, transform.Rotation);
                n = forward * n.X + axisY * n.Y + up * n.Z;
                trace = trace with { Fraction = fraction, Normal = n, HitType = T6TraceHitType.Entity, HitId = mem.I32(ent + GE.s_number),
                    ModelIndex = (ushort)m, BoneIndex = (byte)i, PartGroup = classification, PartName = HitPartString(bone.Name),
                    Sflags = 0, Cflags = mem.U32(ent + GE.r_contents), Walkable = n.Z >= .7f, AllSolid = false, StartSolid = false };
            }
        }
    }

    // DObjTraceline: an unparented root inherits HITLOC_NONE. 0xff is a sentinel,
    // never a model index; only a parented root consults prior models' classifications.
    internal static ushort InheritedRootClassification(int model, ReadOnlySpan<byte> parentTags,
        ReadOnlySpan<byte> parentModels, ReadOnlySpan<int> boneCounts, IReadOnlyList<ushort> classifications)
    {
        int tag = parentTags[model];
        if (tag == 0xff) return 0;
        int parent = parentModels[model];
        if (parent >= model || tag >= boneCounts[parent])
            throw new InvalidDataException($"DObj model {model}: invalid root attachment {parent}:{tag}");
        int offset = 0;
        for (int p = 0; p < parent; ++p) offset += boneCounts[p];
        return classifications[offset + tag];
    }

    // DObjTraceline's six plane tests of the bone-local XBoneInfo.bounds (not the entity capsule).
    internal static bool TraceBoneBox(Vector3 a, Vector3 b, Vector3 mins, Vector3 maxs, float limit, out float fraction, out Vector3 normal)
    {
        float enter = 0f, exit = limit;
        bool inside = true, endInside = true;
        normal = default; fraction = limit;
        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1f : 1f;
            Vector3 box = side == 0 ? mins : maxs;
            for (int axis = 0; axis < 3; ++axis)
            {
                float s = (a[axis] - box[axis]) * sign, e = (b[axis] - box[axis]) * sign;
                if (s <= 0f)
                {
                    if (e > 0f) { endInside = false; if ((s - e) * exit < s) { exit = s / (s - e); if (exit <= enter) return false; } }
                }
                else
                {
                    if (e > 0f) return false;
                    inside = false;
                    if ((s - e) * enter < s)
                    { enter = s / (s - e); normal = Vector3.Zero; normal[axis] = sign; if (exit <= enter) return false; }
                }
            }
        }
        if (inside)
        {
            if (!endInside || a.Y * (b.Y - a.Y) + a.X * (b.X - a.X) >= 0f) return false;
            fraction = 0f; var v = new Vector2(a.X, a.Y); if (v.LengthSquared() > 0f) v = Vector2.Normalize(v);
            normal = new(v.X, v.Y, 0f); return true;
        }
        if (!(enter < limit)) return false;
        fraction = enter; return true;
    }
}
