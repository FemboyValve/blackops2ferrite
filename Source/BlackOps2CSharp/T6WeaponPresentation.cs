using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// CG_AddViewWeapon's live model/animation bridge. WeaponRunXModelAnims still owns retail slot selection;
/// Ferrite owns mesh lifetime, per-bone clip blending, and the first-person render pass.
/// </summary>
internal sealed class T6WeaponPresentation : IT6WeaponViewAnimHost, IDisposable
{
    readonly World world;
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    readonly T6ZoneWeaponDefs defs;
    readonly T6CgView cg;
    readonly Action<string> log;
    readonly Func<string?> handsModel;
    readonly T6WeaponDvars weaponDvars;
    readonly Func<bool> drawGun;
    readonly Func<float> sprintCameraBob;
    readonly Func<T6PlayerState, int?> mantleDuration;
    readonly T6WeaponViewAnims animations;
    readonly global::T6.Content.T6LightGrid lighting;
    readonly T6ExplicitLightResolver explicitLights;
    readonly T6ViewModelInfo info = new();
    readonly List<Part> parts = [];
    readonly HashSet<string> reported = [];
    readonly HashSet<string> dispatchedNotetracks = new(StringComparer.OrdinalIgnoreCase);
    // A stream of the match seed (T6SessionRandom), not an unseeded Random: the view weapon's draws repeat run to run.
    readonly T6SessionRandom.Stream random = new(T6SessionRandom.WeaponPresentation);
    internal event Action<string, uint>? SoundNotetrack;
    T6PlayerState? player;
    uint currentWeapon;
    bool wasVisible;
    bool assembledAds;
    string? assembledHands;
    int assembledModel = -1;
    uint assembledAltModeSwitch;
    readonly uint[] viewModelHidePartBits = new uint[5];
    readonly T6ClientWeaponOptions weaponOptions = new();
    readonly T6ClientShaderConstantSet weaponShaderConstants = new();
    T6WeaponViewParts? assembledComposition;
    Part?[] assembledLoaded = [];
    uint appliedRenderOptions;
    uint appliedMeleeCamo;
    bool renderOptionsApplied;
    T6ClientWeaponAttachments.RangeFinderState rangeFinderState;
    Vector3 motionAngles,motionOrigin;
    int previousRecoilTime;
    readonly T6ClientWeaponEvents weaponEvents;
    readonly Queue<(T6ClientWeaponEvents.Fire Fire, T6PlayerState State)> recoilEvents = [];
    int pendingFireFlags;
    float previousRecoilRatio;
    uint recoilSeed = 0x89abcdef;
    bool disposed;
    ulong boltRevision;
    bool boltPoseReady;
    Matrix4x4 renderedDObjRoot;
    // Asynchronous part loading (Ferrite StreamableManager): a rebuild whose parts are not resident
    // requests them and assembles that same composition once the engine has published them, instead
    // of loading them on the game thread. Parts the view model prefetch made resident assemble at once.
    StreamableHandle? partsRequest;
    volatile bool partsPublished;
    T6WeaponViewParts? requestedParts;

    internal sealed class SlotPlayback(int layer, AnimSequenceHandle handle, float lastTime)
    {
        public readonly int Layer = layer;
        public readonly AnimSequenceHandle Handle = handle;
        public float LastTime = lastTime;
        public float Elapsed;
        public bool Wrapped;
        public bool EngineEnded;

        public void MarkEngineLooped() => Wrapped = true;
        public void MarkEngineEnded() => EngineEnded = true;

        public void Observe(float time, float playRate, float clipDuration, bool looping, double deltaSeconds)
        {
            if (looping)
            {
                if (clipDuration <= 0f || time < LastTime)
                    Wrapped = true;
                else if (deltaSeconds > 0 && playRate > 0f)
                {
                    Elapsed += (float)deltaSeconds * playRate;
                    if (Elapsed >= clipDuration)
                        Wrapped = true;
                }
            }
            LastTime = time;
        }

        public bool IsFinished(bool finished, float time, float playRate, float clipDuration, bool looping) =>
            EngineEnded || finished || playRate <= 0f || (looping && (Wrapped || time < LastTime || clipDuration <= 0f));
    }

    sealed class Part(SkeletalMesh mesh, CSkeletalMeshComponent component)
    {
        public readonly SkeletalMesh Mesh = mesh;
        public readonly CSkeletalMeshComponent Component = component;
        public readonly string[] BoneNames = mesh.GetBoneNames();
        public readonly int CameraBoneIndex = mesh.FindBoneIndex("tag_camera"u8);
        public readonly AnimBoneMask? CameraMask = T6EngineAnimationFeatures.TryCreateCameraBoneMask(mesh);
        public readonly Dictionary<int, AnimSequenceHandle> Slots = [];
        public readonly Dictionary<int, SlotPlayback> ClipSlots = [];
        public readonly T6LightingPublication Lighting = new();
        public float AdsDuration;
        public bool Attached;
    }

    public T6WeaponPresentation(World world, T6ZoneWeaponDefs defs, T6CgView cg, Action<string> log, Func<string?> handsModel,
        T6WeaponDvars weaponDvars, Func<bool> drawGun, Func<float> sprintCameraBob, Func<T6PlayerState, int?> mantleDuration,
        T6ClientWeaponEvents weaponEvents)
    {
        this.world = world;
        this.defs = defs;
        this.cg = cg;
        this.log = log;
        this.handsModel = handsModel;
        this.weaponDvars = weaponDvars;
        this.drawGun = drawGun;
        this.sprintCameraBob = sprintCameraBob;
        this.mantleDuration = mantleDuration;
        this.weaponEvents = weaponEvents;
        weaponEvents.Fired += ReceiveFire;
        weaponEvents.ResetOccurred += ClearReceivedFire;
        animations = new(defs, this);
        var session = T6.Content.T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Viewmodel lighting requires its loaded client world.");
        lighting = new global::T6.Content.T6LightGrid(session.Database, session.Map);
        explicitLights = new T6ExplicitLightResolver(world);
    }

    public void PredictionFrame(T6PlayerState ps, double deltaSeconds)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        boltPoseReady = false;
        ViewWeaponAdded = false;
        // CG_AddViewWeapon0059b410 clears damage output before any admission gate.
        cg.DamageKickAngles=Vector3.Zero;
        ps=cg.Predicted;
        bool newState = player is null || (!wasVisible && Visible(ps));
        player = ps;
        wasVisible = Visible(ps);
        uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        bool inAds = ps.FWeaponPosFrac > 0;
        string? hands = handsModel() ?? defs.HandModelName(weapon);
        int model = T6BgWeaponsPs.GetHeldWeapon(ps, weapon)?.Model ?? 0;
        bool reset = weapon != currentWeapon || newState;
        bool altModeChanged = (weapon & 0xff) is not (0 or 0xff) &&
            defs.Def(weapon).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
            ps.LastWeaponAltModeSwitch != assembledAltModeSwitch;
        bool rebuild = reset || inAds != assembledAds || hands != assembledHands || model != assembledModel || altModeChanged;
        if (rebuild)
        {
            ReleaseParts();
            currentWeapon = weapon;
            assembledAds = inAds;
            assembledHands = hands;
            assembledModel = model;
            assembledAltModeSwitch = ps.LastWeaponAltModeSwitch;
            info.Hand[0].PrevAnim = info.Hand[1].PrevAnim = -1;
            PrevViewmodelWeapon = 0;
            if ((weapon & 0xff) is not (0 or 0xff))
            {
                var composition = T6WeaponViewParts.Build(defs, new(weapon, hands, model, inAds, ps.LastWeaponAltModeSwitch));
                if (PartsResident(composition))
                    LoadParts(composition);
            }
        }
        else if (partsPublished && partsRequest != null && requestedParts != null)
        {
            // The requested parts are resident now: assemble them and start their animations as a rebuild.
            var composition = requestedParts;
            partsRequest.Dispose();
            partsRequest = null;
            partsPublished = false;
            requestedParts = null;
            info.Hand[0].PrevAnim = info.Hand[1].PrevAnim = -1;
            PrevViewmodelWeapon = 0;
            adsSlot = -1;
            LoadParts(composition);
            rebuild = true;
        }
        if (!Visible(ps))
        {
            recoilEvents.Clear();
            pendingFireFlags = 0;
            foreach (Part part in parts) part.Component.Visible = false;
            return;
        }
        // CG_AddPlayerWeapon's view-model arm also returns for vehicleType 3 before it reaches HoldBreathUpdate.
        ViewWeaponAdded = ps.VehicleType != 3;
        T6ViewWeaponFov.UpdatePositionToAds(defs, cg, ps);
        UpdateLoopWrapState(deltaSeconds);
        dispatchedNotetracks.Clear();
        foreach (Part part in parts) part.Component.AnimationInstance.DispatchNotifies();
        if (parts.Count != 0)
            animations.Run(ps, info, rebuild, HasPerk);
        pendingFireFlags = 0;
        var session=T6.Content.T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Weapon motion requires its active source client.");
        T6ClientWeaponMotion.ShellShock(cg,ps,session.Client.ClientEngine);
        var motionDvars=T6WeaponMotionDvars.Read(session.Client.ClientDvars);
        UpdateRecoil(ps,session.Client.ClientDvars);
        var motion=T6ClientWeaponMotion.Build(defs,cg,ps);
        int? duration=mantleDuration(ps);
        motionAngles=T6WeaponMotion.Calculate(defs,ps,motion,motionDvars,_=>duration.HasValue,
            p=>(float)p.MantleTimer/(duration ?? throw new InvalidOperationException("Weapon mantle requires the source animation owner.")));
        motionOrigin=T6WeaponMotion.Origin(ps,motion);
        T6ClientWeaponMotion.Save(cg,motion);
        UpdateWeaponAttachmentRuntime(ps);
    }

    void UpdateWeaponAttachmentRuntime(T6PlayerState ps)
    {
        if (assembledComposition is not null)
        {
            uint ro = RenderOptions?.Invoke() ?? 0u;
            uint mc = MeleeWeaponCamo?.Invoke() ?? 0u;
            if (!renderOptionsApplied || ro != appliedRenderOptions || mc != appliedMeleeCamo)
                ApplyRenderOptions(assembledComposition, assembledLoaded, ro, mc);
        }
        int ammoInClip = (ps.WeaponData & 0xff) != 0 ? T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) : 0;
        T6ClientWeaponAttachments.SetWeaponSharedShaderConstants(weaponShaderConstants, ammoInClip, ps.OtherFlags, ps.FWeaponPosFrac);
        T6ClientWeaponAttachments.SetRangeFinderShaderConstants(weaponShaderConstants, in rangeFinderState, cg.Time);
    }

    /// <summary>This frame's CG_AddViewWeapon reached CG_AddPlayerWeapon's view-model arm (where HoldBreathUpdate runs,
    /// cg_weapons.cpp 318).</summary>
    internal bool ViewWeaponAdded { get; private set; }

    bool Visible(T6PlayerState ps) => ps.PmType is not (5 or 6) &&
        (ps.EFlags & 0x300) == 0 && (ps.EFlags & 0x4000) == 0 &&
        // renderingThirdPerson == TP_FOR_MODEL draws no view weapon (recovered 004bff40: the killcam entity camera).
        cg.RenderingThirdPerson != 1 &&
        // CG_AddViewWeapon tests the selected viewmodel, including offhand/melee selection.
        (T6BgWeaponsPs.GetViewmodelWeapon(defs, ps) & 0xff) is not (0 or 0xff);

    // CG_UpdateViewModel's DObj: the composition's parts, each attached to its parent (or the fallback parent) at its tag.
    void LoadParts(T6WeaponViewParts composition)
    {
        var loaded = new Part?[composition.Parts.Count];
        for (int i = 0; i < loaded.Length; ++i)
        {
            var spec = composition.Parts[i];
            loaded[i] = LoadPart(spec.Identity);
            Part? parent = spec.Parent >= 0 ? loaded[spec.Parent] : null;
            parent ??= spec.FallbackParent >= 0 ? loaded[spec.FallbackParent] : null;
            Attach(loaded[i], parent, spec.Tag, spec.Offset, spec.Rotation);
        }
        ApplyViewModelHideTags(composition, loaded);
        assembledComposition = composition;
        assembledLoaded = loaded;
        renderOptionsApplied = false;
        ApplyRenderOptions(composition, loaded, RenderOptions?.Invoke() ?? 0u, MeleeWeaponCamo?.Invoke() ?? 0u);
        if (parts.Count != 0)
            log($"weapon viewmodel: {defs.Variant(composition.Key.Weapon).szInternalName}, {parts.Count} skeletal parts.");
    }

    /// <summary>Live weapon shader constants (weaponParam0/2/3/4) updated per frame (cg_weapon_options.cpp).</summary>
    internal T6ClientShaderConstantSet WeaponShaderConstants => weaponShaderConstants;
    /// <summary>Optional provider of the player's entityState_s.renderOptions word (camo/reticle/tag).</summary>
    internal Func<uint>? RenderOptions { get; set; }
    /// <summary>Optional provider of the player's meleeWeaponCamo byte.</summary>
    internal Func<uint>? MeleeWeaponCamo { get; set; }
    /// <summary>cg.weaponLaserOff (client event 0x1d).</summary>
    internal bool WeaponLaserOff { get; set; }
    /// <summary>The viewmodel laser sight beam computed on the last rendered frame (null when inactive).</summary>
    internal T6ClientLaser.LaserBeam? CurrentLaserBeam { get; private set; }

    void ApplyRenderOptions(T6WeaponViewParts composition, Part?[] loaded, uint renderOptions, uint meleeCamo)
    {
        appliedRenderOptions = renderOptions;
        appliedMeleeCamo = meleeCamo;
        renderOptionsApplied = true;
        if (renderOptions == 0 && meleeCamo == 0) return;
        var session = T6.Content.T6ContentPlugin.LiveSession;
        if (session is null) return;
        if (!weaponOptions.Initialized)
            weaponOptions.Init(session.Database, isZombies: session.Map.StartsWith("zm_", StringComparison.OrdinalIgnoreCase));
        var resolved = weaponOptions.Resolve(session.Database.Memory, defs, renderOptions, meleeCamo, composition.DObjInfo, firstPerson: true);
        if (resolved.HasWeaponParam2)
        {
            int slot = weaponShaderConstants.Alloc("weaponParam2"u8);
            if (slot >= 0) weaponShaderConstants.SetValue(slot, resolved.WeaponParam2);
        }
        if (resolved.MaterialSwaps.Count == 0) return;
        string[] modelNames = composition.Parts.Select(p => p.Model).ToArray();
        foreach (var ov in T6ClientWeaponOptions.ResolvePartMaterialOverrides(session.Database, modelNames, resolved))
            if ((uint)ov.PartIndex < (uint)loaded.Length)
                loaded[ov.PartIndex]?.Component.SetMaterial(ov.SlotIndex, ov.MaterialIdentity);
    }

    /// <summary>The viewmodel's current hidePartBits (five 32-bit words, matching ViewModelInfo.partBits / DObj.hidePartBits).</summary>
    internal ReadOnlySpan<uint> ViewModelHidePartBits => viewModelHidePartBits;

    // ChangeViewmodelDobj (004b8dd0) + CG_SetWeaponHidePartBits (004b8460): hides authored hideTags (iron sights,
    // replaced barrels/clips/rails) on the assembled viewmodel skeletal components via BoneGeometry.SetBoneHidden.
    void ApplyViewModelHideTags(T6WeaponViewParts composition, Part?[] loaded)
    {
        Array.Clear(viewModelHidePartBits);
        if (parts.Count == 0) return;
        var session = T6.Content.T6ContentPlugin.LiveSession;
        if (session is null) return;
        uint weapon = composition.Key.Weapon;
        var def = defs.Def(weapon);
        uint hideWeapon = def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
            !def.bUseOnlyAltWeaoponHideTagsInAltMode && (composition.Key.LastAltModeSwitch & 0xff) != 0
            ? composition.Key.LastAltModeSwitch : weapon;
        string[][] partBones = new string[loaded.Length][];
        for (int i = 0; i < loaded.Length; ++i) partBones[i] = loaded[i]?.BoneNames ?? [];
        void HideBone(int modelIndex, int boneIndex) => loaded[modelIndex]?.Component.BoneGeometry.SetBoneHidden(boneIndex, true);
        ComputeHidePartBits(partBones, T6BgWeaponsAttach.GetHideTagNames(defs, session.Database, hideWeapon), -1, viewModelHidePartBits, HideBone);
        if (T6BgWeapons.IsDualWield(defs, weapon) && composition.LeftGunPartIndex >= 0)
        {
            uint dualWieldWeapon = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
            ComputeHidePartBits(partBones, T6BgWeaponsAttach.GetHideTagNames(defs, session.Database, dualWieldWeapon),
                composition.LeftGunPartIndex, viewModelHidePartBits, HideBone);
        }
    }

    /// <summary>
    /// CG_SetWeaponHidePartBits (004b8460) / DObjGetBoneIndex (00717f00): resolves each hide tag across
    /// <paramref name="partBones"/> (all parts when <paramref name="modelIndex"/> is -1, or only that part), sets its
    /// bit in <paramref name="partBits"/>, and invokes <paramref name="onHideBone"/> with (partIndex, localBoneIndex).
    /// </summary>
    internal static void ComputeHidePartBits(IReadOnlyList<string[]> partBones, IEnumerable<string> hideTags,
        int modelIndex, Span<uint> partBits, Action<int, int>? onHideBone = null)
    {
        foreach (string tag in hideTags)
        {
            if (string.IsNullOrEmpty(tag)) continue;
            int flat = 0;
            for (int m = 0; m < partBones.Count; ++m)
            {
                string[] bones = partBones[m];
                if (modelIndex == -1 || modelIndex == m)
                {
                    for (int b = 0; b < bones.Length; ++b)
                    {
                        if (!bones[b].Equals(tag, StringComparison.OrdinalIgnoreCase)) continue;
                        int global = flat + b;
                        if ((uint)global < 160u && partBits.Length >= 5)
                            partBits[global >> 5] |= 0x80000000u >> (global & 31);
                        onHideBone?.Invoke(m, b);
                        goto NextTag;
                    }
                }
                flat += bones.Length;
            }
        NextTag:;
        }
    }

    /// <summary>True when the view DObj exists (Com_GetClientDObj(localClientNum + 0x700) is not null): its parts are assembled.</summary>
    internal bool HasViewDObj => !disposed && parts.Count != 0;

    // True when every part of the composition is resident (LoadParts then performs no load). Otherwise
    // the parts are requested asynchronously and false is returned; the presentation assembles them
    // on the frame after their publication.
    bool PartsResident(T6WeaponViewParts composition)
    {
        partsRequest?.Dispose();
        partsRequest = null;
        partsPublished = false;
        requestedParts = null;
        if (!world.StreamableManager.IsAvailable) return true;
        string[] identities = [.. composition.Identities];
        if (identities.Length == 0) return true;
        StreamableHandle request = world.StreamableManager.RequestAsyncLoad(
            identities.Select(AssetPath.SkeletalMesh), priority: AsyncLoadPriority.High, debugName: "weapon viewmodel");
        if (request.HasLoadCompleted)
        {
            request.Dispose();
            return true;
        }
        request.Completed += _ => partsPublished = true;
        partsRequest = request;
        requestedParts = composition;
        return false;
    }

    Part? LoadPart(string identity)
    {
        if (!world.TryLoadSkeletalMesh(identity, out SkeletalMesh? mesh))
        {
            Report("missing:" + identity, $"WARNING: weapon viewmodel asset unavailable: {identity}.");
            return null;
        }
        try
        {
            CSkeletalMeshComponent component = world.AddSkeletalMeshComponent(mesh, Matrix4x4.Identity, false);
            T6EngineAnimationFeatures.ConfigureLod(component, T6AnimationLodRole.FirstPersonViewmodel);
            // Paired R_SetViewParmsForScene007300b8..c6 stores native .1 at
            // GfxViewParms.depthHackNearClip+134. Gun/hands/attachments use
            // the weapon projection and source compressed foreground depth.
            component.ViewDrawProfile = new(SkeletalCameraProfile.Foreground,.1f,
                SkeletalDepthRangeProfile.Foreground,SkeletalCompositionProfile.Foreground);
            Part part = new(mesh, component);
            component.AnimationInstance.OnNotify += notify =>
            {
                if (notify.Kind == AnimNotifyKind.Notify)
                {
                    if (!string.IsNullOrEmpty(notify.Name) && dispatchedNotetracks.Add(notify.Name))
                        SoundNotetrack?.Invoke(notify.Name, currentWeapon);
                }
                else if (notify.Kind is AnimNotifyKind.Looped or AnimNotifyKind.Ended)
                {
                    foreach (SlotPlayback entry in part.ClipSlots.Values)
                    {
                        if (entry.Handle != notify.Sequence) continue;
                        if (notify.Kind == AnimNotifyKind.Looped) entry.MarkEngineLooped();
                        else entry.MarkEngineEnded();
                    }
                }
            };
            parts.Add(part);
            return part;
        }
        catch
        {
            mesh.Dispose();
            throw;
        }
    }

    void Attach(Part? child, Part? parent, string tag, Vector3 offset, Vector3 rotation)
    {
        if (child is null || parent is null) return;
        if (parent.Mesh.FindBoneIndex(tag) < 0 && parent.Mesh.FindSocket(tag) is null)
        {
            Report("tag:" + parent.Mesh.Identity + ":" + tag, $"WARNING: weapon attachment tag '{tag}' unavailable on {parent.Mesh.Identity}.");
            return;
        }
        child.Component.AttachToComponent(parent.Component, AttachmentTransformRules.KeepRelativeTransform, tag);
        Matrix4x4 relative = Axis(rotation);
        relative.Translation = offset;
        child.Component.SetRelativeTransform(relative);
        child.Attached = true;
    }

    /// <summary>Place the model against the render frame's interpolated camera, with the separately calculated weapon FOV.</summary>
    public void Render(in MinimalViewInfo camera)
    {
        boltPoseReady = false;
        if (disposed || player is not { } ps) return;
        bool visible = Visible(ps) && drawGun() && !T6HudWeaponGates.ScopeZoomActive(defs, cg, ps, currentWeapon);
        foreach (Part part in parts) part.Component.Visible = visible;
        if (!visible) return;
        // CG_AddPlayerWeapon sets cg.viewModelAxis from the weapon placement before it touches the view DObj, so the
        // placement (the DObj root, FX_GetBoneOrientation's bone 0x1ff) exists while the parts are still loading.
        if (parts.Count != 0) SampleLighting(ps);
        PlaceAndPose(camera, ps);
        CurrentLaserBeam = !WeaponLaserOff && T6BgWeaponsAttach.IsLaserSight(defs, currentWeapon)
            ? T6ClientLaser.ComputeBeam(defs, currentWeapon, ps.OtherFlags, ps.FWeaponPosFrac, camera.Location,
                T6ClientLaser.LaserOwner.Player, T6ClientLaser.LaserDvars.Default,
                tag =>
                {
                    if (CaptureWeaponBolt(tag, Vector3.Zero, out _, out var orient) != T6WeaponBoltPose.Result.Bone)
                        return (false, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
                    return (true, orient.Origin, orient.Forward, orient.Right, orient.Up);
                },
                (_, _) => (false, 1.0f))
            : null;
    }

    /// <summary>cg.predictedPlayerEntity.pose.constantSet (G-B7a: published to each viewmodel part as custom primitive data); null while no cgame owner is mounted.</summary>
    internal Func<T6ClientShaderConstantSet?>? ShaderConstants { get; set; }

    void SampleLighting(T6PlayerState ps)
    {
        Vector3 lightingOrigin = ps.Origin + new Vector3(0, 0, ps.ViewHeightCurrent);
        T6View.AddLeanToPosition(ref lightingOrigin, ps.ViewanglesYaw, ps.Leanf, 16, 20);
        var lightingDvars = T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars;
        lightDvars.Sample(lighting, lightingDvars, lightingOrigin, lightDvars.HeroLighting(lightingDvars));
        foreach (Part part in parts)
        {
            part.Lighting.Publish(part.Component, lighting, textureIdentities, explicitLights);
            T6ClientShaderConstantPublication.Publish(part.Component, ShaderConstants?.Invoke(), weaponShaderConstants);
        }
    }

    void PlaceAndPose(in MinimalViewInfo camera, T6PlayerState ps)
    {
        Vector3 angles=motionAngles;
        Vector3 origin=motionOrigin;
        Matrix4x4 cameraAxis = Axis(new Vector3(camera.Rotation.Pitch, camera.Rotation.Yaw, camera.Rotation.Roll) + cg.CameraKickAngles);
        Vector3 at = Vector3.TransformNormal(origin, cameraAxis) + camera.Location;
        int landed = cg.Time - cg.LandTime;
        float landScale = ps.FWeaponPosFrac > 0 && T6BgWeapons.WeaponHasAttachment(defs, ps.WeaponData, 19)
            ? (1 - ps.FWeaponPosFrac) * 0.25f + ps.FWeaponPosFrac * 0.02f : 0.25f;
        if (landed >= 0 && landed < 150) at.Z += landScale * cg.LandChange * landed / 150f;
        else if (landed >= 150 && landed <= 450) at.Z += landScale * cg.LandChange * (450 - landed) / 300f;
        Matrix4x4 transform = Axis(angles) * cameraAxis;
        transform.Translation = at;
        // Resolve the same evaluated pose that is about to be drawn, before
        // reattaching child models against the current interpolated hands.
        foreach (Part part in parts) part.Component.AnimationInstance.EvaluatePose();
        foreach (Part part in parts) if (!part.Attached) part.Component.SetWorldTransform(transform);
        // CalcCamera runs after the skeletal tick. Resolve child anchors again against this render frame's
        // interpolated hands transform instead of retaining the previous tick's camera placement.
        foreach (Part part in parts)
            if (part.Attached) part.Component.SetRelativeTransform(part.Component.GetRelativeTransform());
        renderedDObjRoot = transform;
        boltPoseReady = true;
    }

    internal T6WeaponBoltPose.Result CaptureWeaponBolt(string tag, Vector3 offset,
        out T6WeaponBoltPose.Binding binding, out T6FxEvaluation.Orientation orientation)
    {
        binding = default; orientation = default;
        if (disposed || !boltPoseReady || parts.Count == 0) return T6WeaponBoltPose.Result.Unavailable;
        T6WeaponBoltPose.ValidateComposition(parts.Select(part => part.BoneNames));
        bool found = T6WeaponBoltPose.FindBone(parts.Select(part => part.BoneNames), tag, out int model, out int bone, out int flat);
        binding = new(this, boltRevision, 0x700, 0, model, bone, flat, offset);
        if (!ResolveWeaponBolt(binding, out orientation)) return T6WeaponBoltPose.Result.Unavailable;
        return found ? T6WeaponBoltPose.Result.Bone : T6WeaponBoltPose.Result.MissingBone;
    }

    internal bool ResolveWeaponBolt(in T6WeaponBoltPose.Binding binding, out T6FxEvaluation.Orientation orientation)
    {
        orientation = default;
        if (disposed || !boltPoseReady || !binding.Matches(this, boltRevision, 0x700, 0)) return false;
        Matrix4x4 boneWorld;
        if (binding.DObjBone == 0x1ff) boneWorld = renderedDObjRoot;
        else
        {
            if ((uint)binding.Model >= parts.Count || (uint)binding.ModelBone >= parts[binding.Model].BoneNames.Length) return false;
            boneWorld = parts[binding.Model].Component.GetBoneTransform(binding.ModelBone, BoneSpace.World);
        }
        orientation = T6WeaponBoltPose.Compose(boneWorld, binding.Offset);
        return true;
    }

    internal T6WeaponFxEmitter.CapturedBolt CaptureFxBolt(int localClient, int dobj, string tag,
        bool requireExactTag = false)
    {
        if (localClient != 0 || dobj != 0x700)
            throw new InvalidOperationException("This presentation owns local-client zero's view DObj only.");
        var result = CaptureWeaponBolt(tag, Vector3.Zero, out var binding, out _);
        if (requireExactTag && result != T6WeaponBoltPose.Result.Bone) return default;
        return result == T6WeaponBoltPose.Result.Unavailable ? default : new(true, binding.DObjBone, 0, binding);
    }

    /// <summary>
    /// A client-script effect bolted to the view DObj handle (localClientNum + 0x700, as CScr_PlayViewmodelFX t6mp 007cb6a0 passes
    /// it) through CG_PlayBoltedEffect (004971e0): the bone the tag names when the view DObj exists and has it, else bone 0x1ff.
    /// CG_PlayBoltedEffect looks the tag up only when Com_GetClientDObj finds the DObj, and FX_GetBoneOrientation (005614c0) takes a
    /// handle at or above 0x700 with bone 0x1ff from CG_GetDObjOrientation: cg.viewModelAxis, the weapon placement, which exists
    /// whether or not the DObj does. So while the view model's parts load, the effect plays at the view weapon's placement and keeps
    /// following it (the bone stays 0x1ff); it is never refused. The FX runtime resolves the pose when it plays.
    /// </summary>
    internal T6WeaponFxEmitter.CapturedBolt CaptureScriptFxBolt(int localClient, int dobj, string tag)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (localClient != 0 || dobj != 0x700)
            throw new InvalidOperationException("This presentation owns local-client zero's view DObj only.");
        var (model, bone, flat) = ScriptFxBone(HasViewDObj ? parts.Select(part => part.BoneNames).ToArray() : null, tag);
        return new(true, flat, 0, new T6WeaponBoltPose.Binding(this, boltRevision, 0x700, 0, model, bone, flat, Vector3.Zero));
    }

    /// <summary>CG_PlayBoltedEffect's bone for the view DObj handle: DObjGetBoneIndex on the DObj when one exists (null: none),
    /// else, and for a tag the DObj lacks, the sentinel 0x1ff.</summary>
    internal static (int Model, int Bone, int Flat) ScriptFxBone(IReadOnlyList<string[]>? dobjBones, string tag)
    {
        if (dobjBones is null) return (-1, -1, 0x1ff);
        T6WeaponBoltPose.ValidateComposition(dobjBones);
        T6WeaponBoltPose.FindBone(dobjBones, tag, out int model, out int bone, out int flat);
        return (model, bone, flat);
    }

    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int time)
    {
        if (binding.OwnerIdentity is not T6WeaponBoltPose.Binding captured || binding.Bolt.DObj != 0x700)
            return default;
        // The runtime may select root bone1ff after the initial muzzle play.
        // The same captured owner/revision remains mandatory at either bone.
        if (!ResolveWeaponBolt(captured with { DObjBone = binding.Bolt.Bone, Offset = Vector3.Zero }, out var pose))
            return default;
        return new(true, 0, T6WeaponBoltPose.BoneFrame(pose));
    }

    /// <summary>The separate CG_CalcFov weapon projection, in the renderer's vertical degrees.</summary>
    public float WeaponVerticalFieldOfView => cg.WeaponTanHalfFovY > 0
        ? MathF.Atan(cg.WeaponTanHalfFovY) * 360 / MathF.PI : 65;

    /// <summary>CG_ApplyViewAnimation (00418b50): the animated tag_camera changes the camera after preserving the weapon's original view axis.</summary>
    public void ApplyCameraAnimation(ref MinimalViewInfo camera)
    {
        if (player is not { } ps || !Visible(ps)) return;
        camera = camera with { Rotation = new EulerRotation(camera.Rotation.Pitch + cg.CameraKickAngles.X,
            camera.Rotation.Yaw + cg.CameraKickAngles.Y, camera.Rotation.Roll + cg.CameraKickAngles.Z) };
        foreach (Part part in parts)
        {
            int tag = part.CameraBoneIndex;
            if (tag < 0) continue;
            part.Component.AnimationInstance.EvaluatePose();
            Matrix4x4 local = part.Component.GetBoneTransform(tag, BoneSpace.Component);
            Matrix4x4 axis = Axis(new(camera.Rotation.Pitch, camera.Rotation.Yaw, camera.Rotation.Roll));
            Vector3 location = Vector3.TransformNormal(local.Translation, axis) + camera.Location;
            local.Translation = Vector3.Zero;
            Matrix4x4 combined = local * axis;
            float pitch = MathF.Asin(Math.Clamp(-combined.M13, -1, 1)) * 180 / MathF.PI;
            float yaw = MathF.Atan2(combined.M12, combined.M11) * 180 / MathF.PI;
            float roll = MathF.Atan2(combined.M23, combined.M33) * 180 / MathF.PI;
            camera = camera with { Location = location, Rotation = new EulerRotation(pitch, yaw, roll) };
            SaveSourceCameraAxis(camera);
            return;
        }
        SaveSourceCameraAxis(camera);
    }

    void SaveSourceCameraAxis(in MinimalViewInfo camera)
    {
        // CG_DamageFeedback reads the previous completed refdef axis, including
        // camera recoil and tag_camera, rather than reconstructing it from PS.
        Span<float> axis=stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([camera.Rotation.Pitch,camera.Rotation.Yaw,camera.Rotation.Roll],axis);
        cg.RefdefAxis0=new(axis[0],axis[1],axis[2]);cg.RefdefAxis1=new(axis[3],axis[4],axis[5]);cg.RefdefAxis2=new(axis[6],axis[7],axis[8]);
    }

    // AnglesToAxis: X forward, Y left, Z up, positive pitch looks down (same convention as T6 and Ferrite).
    static Matrix4x4 Axis(Vector3 angles)
    {
        float pitch = angles.X * MathF.PI / 180, yaw = angles.Y * MathF.PI / 180, roll = angles.Z * MathF.PI / 180;
        return Matrix4x4.CreateRotationX(roll) * Matrix4x4.CreateRotationY(pitch) * Matrix4x4.CreateRotationZ(yaw);
    }

    void UpdateRecoil(T6PlayerState ps, T6.Content.LuiCod.Dvars dvars)
    {
        while (recoilEvents.TryDequeue(out var received))
        {
            var eventState = received.State;
            bool continuous = previousRecoilTime != 0 && received.Fire.Time - previousRecoilTime <=
                T6BgWeapons.GetFireTime(defs, received.Fire.Weapon) + 50;
            var speed=new Vector2(cg.WeaponRecoilSpeed.X,cg.WeaponRecoilSpeed.Y);
            T6WeaponRecoil.Fire(defs, eventState, ref speed, ref cg.CameraKickVelocity, ref previousRecoilTime,
                continuous, ref previousRecoilRatio, ref recoilSeed, received.Fire.Time);
            cg.WeaponRecoilSpeed.X=speed.X;cg.WeaponRecoilSpeed.Y=speed.Y;
        }
        T6ClientCameraKick.Step(defs,ps,cg,dvars);
    }

    void ReceiveFire(T6ClientWeaponEvents.Fire fire, T6PlayerState? state)
    {
        // CG_FireWeapon's first-person recoil gate. Remote entity shots never
        // change local recoil, even while their world muzzle flags are pending.
        if (fire.Source == T6ClientWeaponEvents.Lane.Entity || state is null ||
            (state.OtherFlags & 6) == 0 || (state.EFlags & 0x300) != 0) return;
        recoilEvents.Enqueue((fire, state.Clone()));
        pendingFireFlags |= fire.Left ? 8 : 4;
    }

    void ClearReceivedFire()
    {
        recoilEvents.Clear();
        pendingFireFlags = 0;
        boltPoseReady = false;
        boltRevision = checked(boltRevision + 1);
    }

    // g_animRateOffsets (00bd7320, initialized data image offset 1490901); GetWeaponAnimRate 004b5aa0.
    int? AnimationDuration(int slot)
    {
        T6WeaponDef def = defs.Def(currentWeapon);
        if (slot is 0x48 or 0x4d && player is { } ps && mantleDuration(ps) is { } length)
            return length;
        return slot switch
        {
            5 => def.iHoldFireTime, 7 or 80 => def.iFlourishTime, 8 => def.iRechamberTime,
            >= 9 and <= 13 => def.iMeleeTime, 14 or 15 => def.meleeChargeTime,
            16 => T6BgWeapons.GetReloadTime(defs, currentWeapon), 17 => def.iReloadTimeRight,
            18 or 83 => T6BgWeapons.GetReloadEmptyTime(defs, currentWeapon),
            19 => def.iReloadStartTime, 20 => def.iReloadEndTime,
            21 => T6BgWeapons.GetReloadQuickTime(defs, currentWeapon),
            22 => T6BgWeapons.GetReloadQuickEmptyTime(defs, currentWeapon),
            23 => def.iRaiseTime, 24 => T6BgWeapons.GetFirstRaiseTime(defs, currentWeapon),
            25 => def.iDropTime, 26 => T6BgWeapons.GetAltRaiseTime(defs, currentWeapon),
            27 => T6BgWeapons.GetAltDropTime(defs, currentWeapon), 28 => def.quickRaiseTime,
            29 => def.quickDropTime, 30 => def.iEmptyRaiseTime, 31 => def.iEmptyDropTime,
            32 or 35 => def.sprintInTime, 33 or 36 or 73 => def.sprintLoopTime,
            34 or 37 => def.sprintOutTime, 38 => def.lowReadyInTime, 39 => def.lowReadyLoopTime,
            40 => def.lowReadyOutTime, 41 => def.contFireInTime, 42 => def.contFireLoopTime,
            43 => def.contFireOutTime, 44 or 50 => def.crawlInTime, 45 or 51 => def.crawlForwardTime,
            46 or 52 => def.crawlBackTime, 47 or 53 => def.crawlRightTime,
            48 or 54 => def.crawlLeftTime, 49 or 55 => def.crawlOutTime, 56 => def.deployTime,
            57 => def.breakdownTime, 59 => def.nightVisionWearTime, 60 => def.nightVisionRemoveTime,
            65 or 68 or 74 => def.dtpInTime, 66 or 69 or 75 => def.dtpLoopTime,
            67 or 70 or 76 => def.dtpOutTime, 71 => def.slideInTime,
            84 => defs.Variant(currentWeapon).iReloadEmptyTime,
            _ => null,
        };
    }

    static float ClipDuration(Part part, int clipIndex) =>
        (uint)clipIndex < (uint)part.Mesh.Clips.Count ? part.Mesh.Clips[clipIndex].Duration : 0f;

    void UpdateLoopWrapState(double deltaSeconds)
    {
        foreach (Part part in parts)
        {
            if (part.ClipSlots.Count == 0) continue;
            AnimSequenceState[] sequences = part.Component.AnimationInstance.GetSequences();
            foreach (SlotPlayback entry in part.ClipSlots.Values)
            {
                if (entry.EngineEnded || entry.Wrapped) continue;
                for (int i = 0; i < sequences.Length; ++i)
                {
                    if (sequences[i].Handle != entry.Handle) continue;
                    ref readonly AnimSequenceState seq = ref sequences[i];
                    entry.Observe(seq.Time, seq.PlayRate, ClipDuration(part, seq.ClipIndex), seq.Looping, deltaSeconds);
                    break;
                }
            }
        }
    }

    static void ClearLayer(Part part, int layer, float blendOut, bool stopSequence)
    {
        if (stopSequence && part.Slots.Remove(layer, out var previousHandle))
            part.Component.AnimationInstance.Stop(previousHandle, blendOut);
        foreach (int previous in part.ClipSlots.Where(pair => pair.Value.Layer == layer).Select(pair => pair.Key).ToArray())
            part.ClipSlots.Remove(previous);
    }

    void Play(int slot, int layer, float transition, bool additive, float weight, bool newPlayerstate = false, bool frozen = false)
    {
        string? name = defs.ViewXAnimName(currentWeapon, slot);
        if (string.IsNullOrEmpty(name))
        {
            foreach (Part part in parts)
                ClearLayer(part, layer, transition, stopSequence: true);
            return;
        }
        foreach (Part part in parts)
        {
            AnimationClip? clip = part.Mesh.FindClip(name);
            if (clip is null)
            {
                // The extractor excludes clips that animate no bones of this part.
                // Clear any previous animation on this layer (matching retail StartWeaponAnim's
                // zeroing of other slots) so a looping clip such as sprint_loop cannot stay stuck.
                ClearLayer(part, layer, transition, stopSequence: true);
                continue;
            }
            int? duration = AnimationDuration(slot);
            float rate = duration is { } milliseconds ? milliseconds != 0 ? (int)(clip.Duration * 1000) / (float)milliseconds : 0 : 1;
            if (slot == 0x21 && duration is not null and not 0)
                rate /= defs.Def(currentWeapon).fSprintCycleScale * 0.5f * defs.Def(currentWeapon).moveSpeedScale / sprintCameraBob();
            if (layer is 0 or 1 && player is { } state) rate = WeaponAnimationRate(state, rate);
            if (frozen) rate = 0;
            float start = 0;
            if (newPlayerstate && player is { } ps && duration is > 0 &&
                (slot == 8 || slot is >= 16 and <= 31 || slot == 64 || slot is 83 or 84))
            {
                int remaining = slot is 83 or 84 ? ps.WeaponTimeLeft : ps.WeaponTime;
                start = Math.Clamp((duration.Value - remaining) / (float)duration.Value, 0, 1) * clip.Duration;
            }
            AnimBoneMask? mask = layer == 3 ? part.CameraMask : null;
            bool overlay = mask is not null;
            AnimSequenceHandle handle;
            try
            {
                handle = part.Component.AnimationInstance.PlaySequence(new AnimPlayRequest
                {
                    Clip = clip, Slot = layer, Looping = clip.Looping, BlendInTime = transition,
                    Additive = additive, Weight = weight, HoldAtEnd = !clip.Looping, PlayRate = rate, StartTime = start,
                    BoneMask = mask, Overlay = overlay,
                });
            }
            catch (NotSupportedException) when (overlay)
            {
                handle = part.Component.AnimationInstance.PlaySequence(new AnimPlayRequest
                {
                    Clip = clip, Slot = layer, Looping = clip.Looping, BlendInTime = transition,
                    Additive = additive, Weight = weight, HoldAtEnd = !clip.Looping, PlayRate = rate, StartTime = start,
                });
            }
            ClearLayer(part, layer, transition, stopSequence: false);
            part.Slots[layer] = handle;
            if (layer == 2) part.AdsDuration = clip.Duration;
            part.ClipSlots[slot] = new(layer, handle, start);
        }
    }

    // StartWeaponAnim (004b5dd0): priority is reload, rechamber, switch/melee, sprint-out, then offhand.
    float WeaponAnimationRate(T6PlayerState ps, float rate)
    {
        bool Perk(uint index) => HasPerk(ps, index) || T6BgWeaponsSpread.WeaponHasPerk(defs, currentWeapon, index);
        static float SafeDivide(float rate, float multiplier) => multiplier == 0 ? 1 : rate / multiplier;
        int state = ps.Weaponstate;
        if ((state is >= 0xb and <= 0x12 || ps.WeaponstateLeft is >= 0xb and <= 0x12) && Perk(0x14))
            return SafeDivide(rate, weaponDvars.PerkWeapReloadMultiplier);
        if (state is 7 or 8 && Perk(0x34)) return SafeDivide(rate, weaponDvars.PerkWeapRateMultiplier);
        if (state is >= 1 and <= 5 && Perk(0x16) && defs.Def(currentWeapon).offhandSlot != T6OffhandSlot.OFFHAND_SLOT_SPECIFIC_USE)
            return rate / weaponDvars.PerkWeapSwitchMultiplier;
        if (state == 0x15 && Perk(0x13)) return rate / weaponDvars.PerkWeapMeleeMultiplier;
        if (state == 0x26 && Perk(0x39)) return SafeDivide(rate, weaponDvars.PerkSprintRecoveryMultiplier);
        if (state is >= 0x16 and <= 0x1d && (ps.OffHandWeaponData & 0xff) != 0)
        {
            bool equipment = defs.Def(ps.OffHandWeaponData).offhandSlot == T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT;
            if (!equipment && Perk(0x15)) return rate / weaponDvars.PerkWeapTossMultiplier;
            if (equipment && Perk(0x10)) return rate / weaponDvars.PerkWeapEquipmentUseMultiplier;
        }
        return rate;
    }

    // XAnimHasFinished (xanim.cpp 0071aee0): returns true when the slot is inactive, reached its end,
    // has zero playback rate, or (for looping clips such as sprint_loop) completed a cycle wrap.
    public bool XAnimHasFinished(int slot) => parts.All(p =>
        !p.ClipSlots.TryGetValue(slot, out var entry) ||
        entry.EngineEnded || entry.Wrapped ||
        p.Component.AnimationInstance.GetSequence(entry.Handle) is not { } seq ||
        entry.IsFinished(seq.Finished, seq.Time, seq.PlayRate, ClipDuration(p, seq.ClipIndex), seq.Looping));

    public void StartWeaponAnim(uint weapon, int slot, float transitionTime, bool newPlayerstate)
    {
        int layer = slot >= 0x4e && slot <= 0x54 ? 1 : 0;
        // Retail StartWeaponAnim (004b5dd0) clears all slots 1..0x54 (including camera anims 0x49..0x4d).
        // Clearing layer 3 here ensures a skipped sprint_out/dtp_out cannot leave sprint_camera looping.
        if (layer == 0)
            StopCameraAnim();
        Play(slot, layer, transitionTime, false, 1, newPlayerstate);
    }
    int adsSlot = -1;
    public void PlayAdsAnim(float weaponPosFrac, uint weapon, int animIndex, bool isAltScope)
    {
        int selected = animIndex == 0x55 ? isAltScope ? 0x57 : 0x55 : 0x56;
        if (adsSlot != selected)
        {
            adsSlot = selected;
            Play(selected, 2, 0, false, 1, frozen: true);
        }
        float frac = Math.Clamp(selected == 0x56 ? 1 - weaponPosFrac : weaponPosFrac, 0, 1);
        Span<AnimSequenceEdit> edits = stackalloc AnimSequenceEdit[1];
        foreach (Part part in parts)
            if (part.Slots.TryGetValue(2, out var handle))
            {
                edits[0] = AnimSequenceEdit.OfTimeAndWeight(handle, frac * part.AdsDuration, 1f);
                part.Component.AnimationInstance.TrySetSequences(edits, out _);
            }
    }
    public void StartCameraAnim(uint weapon, int slot) => Play(slot, 3, 0, false, 1);
    public void StopCameraAnim()
    {
        foreach (Part part in parts)
        {
            if (part.Slots.Remove(3, out var handle)) part.Component.AnimationInstance.Stop(handle, 0);
            foreach (int slot in part.ClipSlots.Where(pair => pair.Value.Layer == 3).Select(pair => pair.Key).ToArray())
                part.ClipSlots.Remove(slot);
        }
    }
    public int Irand(int min, int max) => random.Next(min, max);
    public bool AnyLeftHandAnimActive() => parts.Any(p => p.Slots.TryGetValue(1, out var h) &&
        p.Component.AnimationInstance.GetSequence(h) is { Weight: > 0 });
    public bool PredictedEntityFlag(int mask) => (pendingFireFlags & mask) != 0;
    public bool SimulateFireAnimsEnabled =>
        T6.Content.T6ContentPlugin.LiveSession is { } session &&
        session.Client.ClientDvars.Dvar_FindVar("cg_weaponSimulateFireAnims"u8) is { } dvar
            ? T6.Content.LuiCod.Dvars.Dvar_GetBool(dvar) : true;
    public bool InKillCam =>
        T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray is { inKillCam: not 0 };
    public uint PrevViewmodelWeapon { get; set; }
    public bool WeaponForcedSelect { set { } }
    public uint SessionMode => 0;
    public float PerkWeapSwitchMultiplier => weaponDvars.PerkWeapSwitchMultiplier;
    public bool MantleDoAnim(T6PlayerState ps) => (ps.PmFlags & T6PmFlags.Mantle) != 0;
    public void Print(string text) => log(text);
    bool HasPerk(T6PlayerState ps, uint perk) => perk < 32 ? ((ps.Perks0 >> (int)perk) & 1) != 0 :
        perk < 64 && ((ps.Perks1 >> (int)(perk - 32)) & 1) != 0;
    void Report(string key, string message) { if (reported.Add(key)) log(message); }

    void ReleaseParts()
    {
        boltPoseReady = false;
        boltRevision = checked(boltRevision + 1);
        foreach (Part part in parts.AsEnumerable().Reverse()) { part.Component.Dispose(); part.Mesh.Dispose(); }
        parts.Clear();
        assembledComposition = null;
        assembledLoaded = [];
        renderOptionsApplied = false;
        CurrentLaserBeam = null;
        adsSlot = -1;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        weaponEvents.Fired -= ReceiveFire;
        weaponEvents.ResetOccurred -= ClearReceivedFire;
        recoilEvents.Clear();
        partsRequest?.Dispose();
        partsRequest = null;
        requestedParts = null;
        ReleaseParts();
        player = null;
    }
}
