using System.Numerics;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// The zone-backed content of the retail player presentation (T6RetailPlayerPresentation): models by name from the client's database and the weapon half
// of BG_UpdatePlayerDObj 00830ea0, over the client's weapon registry.
//
//   CG_AttachWeaponWorldModel 004b4d00 (Game/Client/src/CGame/cg_weapon_utils.cpp:7-109)
//     * not a riot shield: worldModel[es->weaponModel] of the DObj weapon (BG_GetPlayerWeaponForDObj = lerp.u.player.primaryWeapon), unless the weapon hides
//       its third person model, on CG_GetWeaponAttachBone's bone (cg_weapon_utils.cpp:116: a grenade / mine that is not an item: tag_inhand, any other
//       weapon tag_weapon_right, the dual wield weapon tag_weapon_left), then BG_AddWorldModelWeaponAttachments (tag_weapon default, hideClip =
//       ci->hideWeaponClipModel || the rocket launcher's eFlags2 0x400 alternate model);
//     * a dual wield weapon (BG_IsDualWield / BG_GetDualWieldWeapon): its worldModel[es->weaponModel] on tag_weapon_left, with its attachments;
//     * the weapon's additionalMeleeModel on tag_weapon_left of the body. The melee weapon model (ci->usingKnife), the in-hand offhand grenade
//       (ci->usingGrenade) and the reload clip in hand (ci->showReloadClipInHand) belong to the client animation state this client does not keep yet.
//   BG_AttachWeaponStowedModel 00830d30 (Game/Shared/src/BG/bg_animation.cpp:550-615): the stowed weapon's worldModel[1] (worldModel[0] when it is
//       empty) on tag_stowed_back with the variant's stowedModelOffsets / Rotations, its attachments hidden-clip when (eFlags2 & 0x800) and the weapon
//       type is 6 (a mine, weapType_t WEAPTYPE_MINE).
//   BG_UpdatePlayerDObj 2204-2289: the hide tags (BG_GetHideTags): the held weapon's (es->weapon, its primaryWeapon for an alternate-mode weapon) over the
//       whole DObj, the dual wield weapon's (weaponIdx replaced by dualWieldWeaponIndex) and the stowed weapon's over their own models.
internal sealed class T6RetailPlayerZoneContent : IT6RetailPlayerContent
{
    readonly XAssetDatabase database;
    readonly T6PlayerPoseSampler sampler;
    readonly T6ZoneWeaponDefs defs;
    readonly Dictionary<uint, T6RetailModelRef> refs = [];

    public T6RetailPlayerZoneContent(XAssetDatabase database, BgWeapons registry)
    {
        this.database = database ?? throw new ArgumentNullException(nameof(database));
        sampler = new T6PlayerPoseSampler(database, registry);
        defs = new T6ZoneWeaponDefs(database.Memory, registry);
    }

    /// <summary>The weapon registry holds the level's weapons (a composition made before that has no weapon models and would be cached that way).</summary>
    public bool WeaponsReady => defs.LastParsedWeaponIndex > 0;

    /// <summary>
    /// The lane of the live client session (T6ContentPlugin.LiveSession): its database and weapon registry, once both are loaded; dvars from its client.
    /// Used by the retail connect (T6RemoteClientDriver). The content is created once and kept while its database stays.
    /// </summary>
    internal static IT6RetailPlayerLane CreateLiveLane(Action<string>? log = null)
    {
        T6RetailPlayerZoneContent? held = null;
        XAssetDatabase? heldFor = null;
        var handles = new Dictionary<string, T6DvarHandle>();
        T6DvarHandle Handle(string name) => handles.TryGetValue(name, out var h) ? h : handles[name] = new T6DvarHandle(name);
        IT6RetailPlayerContent? Content()
        {
            var session = T6.Content.T6ContentPlugin.LiveSession;
            if (session is null || !session.Database.Zones.Any(z => z.IsLoaded && z.Complete)) return null;
            if (held is null || !ReferenceEquals(heldFor, session.Database))
            {
                held = new T6RetailPlayerZoneContent(session.Database, session.Client.ClientEngine.Weapons);
                heldFor = session.Database;
            }
            return held.WeaponsReady ? held : null;
        }
        float Dvar(string name) => Handle(name).GetFloat(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars);
        bool DisableWeaponsOnVehicle() => Handle("player_disableWeaponsOnVehicle").GetBool(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars);
        return new T6RetailPlayerPresentation(Content, Dvar, DisableWeaponsOnVehicle, log);
    }

    T6RetailModelRef Ref(uint header)
    {
        if (refs.TryGetValue(header, out var model)) return model;
        var bones = sampler.Model(header).Bones;
        string[] names = new string[bones.Count];
        for (int b = 0; b < names.Length; ++b) names[b] = bones[b].Name;
        return refs[header] = new T6RetailModelRef(header, database.Memory.CString(database.Memory.U32(header + L.XModel.name)), names);
    }

    public bool TryModel(string name, out T6RetailModelRef model)
    {
        var asset = database.Find(XAssetType.XModel, name);
        if (asset is null) { model = default; return false; }
        model = Ref(asset.Header);
        return true;
    }

    /// <summary>The registry's highest weapon index: a composition made before the level's weapons registered is rebuilt when it moves.</summary>
    public int Revision => defs.LastParsedWeaponIndex;

    // CG_UpdateWeaponVisibilityInternal 0046c020 (CIL_library/source_part26.cpp:1556-1620). ci->usingKnife = BG_IsKnifeMeleeAnim(es->un2.anim.torsoAnim) (0082e660:
    // animation flag 0x400); ci->usingGrenade = the offhand weapon is visible (clientState offhandWeaponVisible) and its offhandSlot is EQUIPMENT. The retail
    // transitions set the DObj dirty; here the flags are inputs of the composition key. (ci->hideWeapon is the weapon-in-the-view-frustum test with
    // CG_IsWeaponVisible: not owned here.)
    public void ConditionState(int torsoAnim, uint offhandWeapon, bool offhandVisible, out bool usingKnife, out bool usingGrenade)
    {
        usingKnife = (sampler.AnimationFlags(torsoAnim) & 0x400) != 0;
        usingGrenade = offhandVisible && IsWeapon(offhandWeapon) && defs.Def(offhandWeapon).offhandSlot == T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT;
    }

    // CG_Item 00432b20 (CIL_library/source_part22.cpp:1463-1538), the DObj model choice (007a12c8..007a135e): worldModel[1] when the weapon uses its dropped model as the
    // stowed one, has a second world model and is neither a grenade nor a stored killstreak weapon class, else worldModel[0]; then BG_AddWorldModelWeaponAttachments
    // on tag_weapon (as T6ClientScriptWorld.AddWeaponAttachedModels). CG_Item errors "No XModel loaded for weap index" for no model: nothing is drawn here.
    public bool ComposeItem(uint weapon, out T6RetailModelRef model, List<T6RetailModelSpec> attachments)
    {
        model = default;
        if (!IsWeapon(weapon)) return false;
        var def = defs.Def(weapon);
        int index = def.bUseDroppedModelAsStowed && WorldModel(def.worldModel, 1) != 0 &&
            def.weapClass != T6WeapClass.WEAPCLASS_GRENADE && def.weapClass != T6WeapClass.WEAPCLASS_KILLSTREAK_ALT_STORED_WEAPON ? 1 : 0;
        uint header = WorldModel(def.worldModel, (uint)index);
        if (header == 0) return false;
        model = Ref(header);
        var specs = new List<T6DObjModelSpec>(8);
        T6BgWorldModelAttachments.Add(defs, database.Memory, weapon, specs, "tag_weapon", 0, false);
        foreach (var spec in specs)
            if (spec.Model != 0)
                attachments.Add(new(Ref(spec.Model), string.IsNullOrEmpty(spec.BoneName) ? "tag_weapon" : spec.BoneName, spec.ParentModel, spec.IgnoreCollision, spec.Trans, spec.Rot));
        return true;
    }

    // What an unanimated DObj publishes: each bone's model-space base translation / rotation (GPlayerPresentation DObjBindPoses).
    public (Vector3 Translation, Quaternion Rotation)[] BindPose(in T6RetailModelRef model)
    {
        var bones = sampler.Model(model.Header).Bones;
        var pose = new (Vector3, Quaternion)[bones.Count];
        for (int b = 0; b < pose.Length; ++b) pose[b] = (bones[b].ModelTranslation, bones[b].ModelRotation);
        return pose;
    }

    bool IsWeapon(uint weapon) => (weapon & 0xff) != 0 && (weapon & 0xff) <= (uint)defs.LastParsedWeaponIndex;

    uint WorldModel(uint worldModelTable, uint index) => worldModelTable == 0 ? 0 : database.Memory.U32(worldModelTable + index * 4);

    string[] HideTags(uint weapon) => IsWeapon(weapon) ? T6BgWeaponsAttach.GetHideTagNames(defs, database, weapon) : [];

    public T6RetailWeaponComposition ComposeWeapons(in T6RetailWeaponInputs inputs)
    {
        var composition = new T6RetailWeaponComposition();
        var models = composition.Models;
        // Absolute DObj index of the next model: the body is 0 (AttachWeapon is called with count 1).
        int Next() => models.Count + 1;
        void Attach(uint header, string tag, int parent, bool ignore, Vector3 translation = default, Vector3 angles = default)
        {
            if (header != 0) models.Add(new(Ref(header), tag, parent, ignore, translation, angles));
        }
        void AddWorldAttachments(uint weapon, int parent, bool hideClip)
        {
            var specs = new List<T6DObjModelSpec>(8);
            T6BgWorldModelAttachments.Add(defs, database.Memory, weapon, specs, "tag_weapon", parent, hideClip);   // 00830950, default tag tag_weapon
            foreach (var spec in specs)
                Attach(spec.Model, string.IsNullOrEmpty(spec.BoneName) ? "tag_weapon" : spec.BoneName, spec.ParentModel, spec.IgnoreCollision, spec.Trans, spec.Rot);
        }

        // ---- CG_AttachWeaponWorldModel 004b4d00 (the DObj weapon is lerp.u.player.primaryWeapon)
        uint weapon = inputs.Primary;
        bool alternateModel = (inputs.EFlags2 & 0x400) != 0 && IsWeapon(inputs.Weapon) &&
            defs.Def(inputs.Weapon).weapClass == T6WeapClass.WEAPCLASS_ROCKETLAUNCHER;   // 008310ef: useAltWeaponModel
        // 004b4d1c: nothing without a DObj weapon and without an offhand weapon
        bool attach = IsWeapon(weapon) || IsWeapon(inputs.Offhand);
        T6WeaponDef? heldDef = IsWeapon(weapon) ? defs.Def(weapon) : null;
        if (heldDef is not null)
        {
            var def = heldDef;
            if (def.weapType != T6WeapType.WEAPTYPE_RIOTSHIELD)
            {
                uint model = WorldModel(def.worldModel, inputs.WeaponModel);
                if (model != 0 && !def.bHideThirdPerson)
                {
                    string tag = IsGrenadeLike(def) ?(def.inventoryType != T6InventoryType.WEAPINVENTORY_ITEM ? "tag_inhand" : "tag_weapon_right") : (inputs.LeftHandGun ? "tag_weapon_left" : "tag_weapon_right");   // CG_GetWeaponAttachBone 004b4ca0
                    int held = Next();
                    composition.Held = held;
                    Attach(model, tag, 0, false);
                    AddWorldAttachments(weapon, held, alternateModel || inputs.HideClip);   // ci->hideWeaponClipModel || useAltWeaponModel
                }
                if (T6BgWeapons.IsDualWield(defs, weapon))
                {
                    uint dualWeapon = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
                    if (IsWeapon(dualWeapon))
                    {
                        uint dualModel = WorldModel(defs.Def(dualWeapon).worldModel, inputs.WeaponModel);
                        if (dualModel != 0 && !inputs.UsingKnife)                                 // 004b4e4b: !ci->usingKnife
                        {
                            // leftHandGun = 1 for the bone lookup, with the HELD weapon's type (the retail call passes weapDef's): a grenade-like held weapon keeps
                            // its tag, every other one is tag_weapon_left.
                            string dualTag = IsGrenadeLike(def) ? (def.inventoryType != T6InventoryType.WEAPINVENTORY_ITEM ? "tag_inhand" : "tag_weapon_right") : "tag_weapon_left";
                            int dual = Next();
                            composition.Dual = dual;
                            Attach(dualModel, dualTag, 0, false);
                            AddWorldAttachments(dualWeapon, dual, false);
                        }
                    }
                }
            }
        }
        if (!attach) { }
        else if (heldDef is { additionalMeleeModel: not 0 })
            Attach(heldDef.additionalMeleeModel, "tag_weapon_left", 0, false);                    // 004b4d7e..: scr_const.tag_weapon_left
        else if (inputs.UsingKnife && IsWeapon(inputs.Melee))
        {
            // the knife in the off hand: the melee weapon's worldModel[meleeWeaponModel] on tag_weapon_left
            uint melee = WorldModel(defs.Def(inputs.Melee).worldModel, inputs.MeleeModel);
            Attach(melee, "tag_weapon_left", 0, false);
        }
        else if (inputs.UsingGrenade && IsWeapon(inputs.Offhand))
            Attach(WorldModel(defs.Def(inputs.Offhand).worldModel, 0), "tag_inhand", 0, false);   // the equipment in hand: worldModel[0] on tag_inhand
        // cg_weapon_utils.cpp:94-107: ci->showReloadClipInHand puts BG_GetClipWorldModel(weapon) in the left hand
        if (attach && inputs.ShowClip && IsWeapon(weapon))
            Attach(ClipWorldModel(weapon), "tag_weapon_left", 0, false);
        composition.WeaponEnd = Next();

        // ---- BG_AttachWeaponStowedModel 00830d30
        if (IsWeapon(inputs.Stowed))
        {
            var def = defs.Def(inputs.Stowed);
            var variant = defs.Variant(inputs.Stowed);
            uint model = WorldModel(def.worldModel, 1);
            if (model == 0 || database.Memory.CString(database.Memory.U32(model)).Length == 0) model = WorldModel(def.worldModel, 0);
            if (model != 0)
            {
                int stowed = Next();
                composition.Stowed = stowed;
                Attach(model, "tag_stowed_back", 0, false, variant.stowedModelOffsets, variant.stowedModelRotations);
                AddWorldAttachments(inputs.Stowed, stowed, (inputs.EFlags2 & 0x800) != 0 && def.weapType == T6WeapType.WEAPTYPE_MINE);
            }
        }

        // ---- the hide tags (bg_animation.cpp:2204-2289); ci->hideWeapon is false here
        if (IsWeapon(inputs.Weapon))
        {
            var hideDef = defs.Def(inputs.Weapon);
            // 2201: an alternate-mode weapon hides the tags of its primary weapon
            composition.HeldHideTags = HideTags(hideDef.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE ? inputs.Primary : inputs.Weapon);
            if (hideDef.bDualWield && !inputs.UsingKnife)     // 2218: ci->usingKnife == false
            {
                // 2219: weaponData's bytes 1..3 cleared, weaponIdx = dualWieldWeaponIndex
                uint dualWeapon = (uint)hideDef.dualWieldWeaponIndex & 0xff;
                composition.DualHideTags = HideTags(dualWeapon);
            }
        }
        composition.StowedHideTags = HideTags(inputs.Stowed);
        return composition;
    }

    // BG_GetClipWorldModel 00878600 (Game/Shared/src/BG/bg_weapons_util.cpp:1029): the first listed attachment unique that disables the base weapon clip gives its worldModel,
    // else attachWorldModel[6] of the variant.
    public uint ClipWorldModel(uint weapon)
    {
        if (!IsWeapon(weapon)) return 0;
        foreach (var unique in T6BgWeapons.AttachmentUniques(defs, weapon))
        {
            if (unique is null) break;
            if (unique.disableBaseWeaponClip) return unique.worldModel;
        }
        var variant = defs.Variant(weapon);
        return variant.attachWorldModel == 0 ? 0 : database.Memory.U32(variant.attachWorldModel + 6 * 4);
    }

    // Clip notetracks: XAnimParts.notify (name, time as a fraction of the clip: frame = time * numframes), decoded with the clip (T6AnimClip.Notifies). A looping clip repeats
    // every (frames - 1) / fps seconds. Notes crossed in (from, to] fire; the first update of an animation also takes the notes at time 0.
    public void CrossedNotetracks(uint bodyHeader, int animation, int fromMilliseconds, int toMilliseconds, bool fromStart, List<string> names)
    {
        var clip = sampler.Clip(bodyHeader, animation);
        if (clip is null || clip.Notifies.Count == 0 || clip.FramesPerSecond <= 0 || clip.FrameCount < 2) return;
        double length = (clip.FrameCount - 1) / (double)clip.FramesPerSecond;      // seconds of one pass
        double fromSeconds = fromStart ? -1e-9 : fromMilliseconds * 0.001, toSeconds = toMilliseconds * 0.001;
        if (toSeconds <= fromSeconds) return;
        int firstPass = clip.Looping ? Math.Max(0, (int)Math.Floor(fromSeconds / length)) : 0;
        int lastPass = clip.Looping ? Math.Max(firstPass, Math.Min((int)Math.Floor(toSeconds / length), firstPass + 8)) : 0;   // a long gap fires at most nine passes
        var due = new List<(double Time, string Name)>();
        for (int pass = firstPass; pass <= lastPass; ++pass)
            foreach (var note in clip.Notifies)
            {
                double at = (pass + note.Time) * length;
                if (at > fromSeconds && at <= toSeconds) due.Add((at, note.Name));
            }
        due.Sort((a, b) => a.Time.CompareTo(b.Time));
        foreach (var (_, name) in due) names.Add(name);
    }

    // CG_UpdateWeaponVisibilityInternal: the held weapon's world model box (XModel mins.x / maxs.x, baseMat->trans.x) and the bone the DObj hangs it on. A riot shield and a weapon with no model or one
    // that hides its third person model are not tested (0046c121: weapType != RIOTSHIELD, the model non-null).
    public bool WeaponGeometry(uint weapon, byte weaponModel, bool leftHandGun, out float minsX, out float maxsX, out float baseTransX, out string tag)
    {
        minsX = maxsX = baseTransX = 0; tag = "";
        if (!IsWeapon(weapon)) return false;
        var def = defs.Def(weapon);
        if (def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD) return false;
        uint model = WorldModel(def.worldModel, weaponModel);
        if (model == 0) return false;
        var z = database.Memory;
        minsX = z.F32(model + L.XModel.mins);
        maxsX = z.F32(model + L.XModel.maxs);
        uint baseMat = z.U32(model + L.XModel.baseMat);
        baseTransX = baseMat == 0 ? 0 : z.F32(baseMat + L.DObjAnimMat.trans);
        tag = IsGrenadeLike(def) ? (def.inventoryType != T6InventoryType.WEAPINVENTORY_ITEM ? "tag_inhand" : "tag_weapon_right") : (leftHandGun ? "tag_weapon_left" : "tag_weapon_right");
        return true;
    }

    // CG_ProcessClientNote 00435ef0 "drop clip" (source_part23.cpp:2131): bg_weaponVariantDefs[weapon]->weapDef->weapClass != WEAPCLASS_ROCKETLAUNCHER
    public bool IsRocketLauncher(uint weapon) => IsWeapon(weapon) && defs.Def(weapon).weapClass == T6WeapClass.WEAPCLASS_ROCKETLAUNCHER;

    static bool IsGrenadeLike(T6WeaponDef def) => def.weapType is T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE;
}
