using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Presentation role used to configure Ferrite's Animation LOD per skeletal component.
/// </summary>
internal enum T6AnimationLodRole
{
    /// <summary>Local first-person viewmodel (hands, gun, attachments): always tier 0, player-owned.</summary>
    FirstPersonViewmodel,
    /// <summary>Remote player character: network-relevant and authoritative for hit/bolt queries.</summary>
    RemotePlayer,
    /// <summary>Player or character corpse: automatic LOD with modest staleness allowance.</summary>
    Corpse,
    /// <summary>World item or missile: automatic LOD with modest staleness allowance.</summary>
    ItemOrMissile,
    /// <summary>Received script mover, general entity, or destructible prop: automatic LOD.</summary>
    WorldProp,
}

/// <summary>
/// Centralizes BlackOps2CSharp's adoption of Ferrite's native skeletal animation features:
/// Animation LOD policies and authoritative full-detail reads, bulk <c>ReadPose</c> readback,
/// biped Foot Placement IK, <c>PoseSnapshot</c>/<c>PoseLayer</c> transition blending, and
/// <c>AnimBoneMask</c> viewmodel layering. Every entry point guards capability availability so
/// headless and mock hosts remain unaffected.
/// </summary>
internal static class T6EngineAnimationFeatures
{
    // BO2 uses inches (UnitsPerMeter = 39.3701). These settings match humanoid stride and step heights.
    internal const float FootProbeUp = 24f;
    internal const float FootProbeDown = 36f;
    internal const float MaxPelvisDrop = 18f;
    internal const float FootSoleOffset = 4f;

    internal static T6AnimationLodRole RoleForEntityType(int entityType) => entityType switch
    {
        1 => T6AnimationLodRole.RemotePlayer,
        2 => T6AnimationLodRole.Corpse,
        3 or 4 => T6AnimationLodRole.ItemOrMissile,
        _ => T6AnimationLodRole.WorldProp,
    };

    /// <summary>
    /// Configures Ferrite's Animation LOD flags, forced tier, and staleness policy on <paramref name="component"/>
    /// when the engine host exposes <see cref="GraphStateFamilies.AnimationLod"/>.
    /// </summary>
    internal static void ConfigureLod(CSkeletalMeshComponent component, T6AnimationLodRole role)
    {
        var anim = component.AnimationInstance;
        if (!anim.IsGraphStateAvailable || !anim.GraphStateSupport.Families.HasFlag(GraphStateFamilies.AnimationLod))
            return;
        try
        {
            switch (role)
            {
                case T6AnimationLodRole.FirstPersonViewmodel:
                    anim.LodFlags = AnimationLodFlags.PlayerOwned;
                    anim.ForcedLodTier = 0;
                    anim.MaxStalenessTicks = 0;
                    break;
                case T6AnimationLodRole.RemotePlayer:
                    anim.LodFlags = AnimationLodFlags.NetRelevant | AnimationLodFlags.Authoritative;
                    anim.ForcedLodTier = -1;
                    anim.MaxStalenessTicks = 0;
                    break;
                case T6AnimationLodRole.Corpse:
                case T6AnimationLodRole.ItemOrMissile:
                case T6AnimationLodRole.WorldProp:
                    anim.LodFlags = AnimationLodFlags.None;
                    anim.ForcedLodTier = -1;
                    anim.MaxStalenessTicks = 2;
                    break;
            }
        }
        catch (NotSupportedException) { }
    }

    /// <summary>
    /// Ensures <paramref name="component"/> has a current full-detail pose before an authoritative
    /// bone/bolt/hit-trace read when Animation LOD is active.
    /// </summary>
    internal static void EnsureAuthoritativeFullDetail(CSkeletalMeshComponent component)
    {
        var anim = component.AnimationInstance;
        if (!anim.IsGraphStateAvailable || !anim.GraphStateSupport.Families.HasFlag(GraphStateFamilies.AnimationLod))
            return;
        try
        {
            if (!anim.IsPoseFullDetail)
                anim.RequireFullDetail();
        }
        catch (NotSupportedException) { }
    }

    /// <summary>
    /// Reads all world-space bone matrices of <paramref name="component"/> in one native call via
    /// <see cref="CSkeletalMeshComponent.ReadPose"/> (owner ABI v57), falling back to per-bone
    /// <see cref="CSkeletalMeshComponent.GetBoneTransform"/> on older/mock hosts.
    /// </summary>
    internal static int ReadWorldPose(CSkeletalMeshComponent component, Span<Matrix4x4> destination)
    {
        EnsureAuthoritativeFullDetail(component);
        int count = component.SkeletalMesh.BoneCount;
        if (destination.Length < count)
            throw new ArgumentException($"Destination span ({destination.Length}) is smaller than skeleton bone count ({count}).", nameof(destination));
        try
        {
            return component.ReadPose(destination, BoneSpace.World);
        }
        catch (NotSupportedException)
        {
            for (int i = 0; i < count; ++i)
                destination[i] = component.GetBoneTransform(i, BoneSpace.World);
            return count;
        }
    }

    /// <summary>
    /// Builds <see cref="FootPlacementSettings"/> for a BO2 biped skeleton if the bone hierarchy contains
    /// a pelvis outside both legs and exact 3-bone leg chains (hip -> knee -> ankle). Returns null for
    /// non-biped skeletons (weapons, heads, gear, vehicles, props).
    /// </summary>
    internal static FootPlacementSettings? TryBuildBipedFootPlacement(IReadOnlyList<SkeletalBone> bones)
    {
        if (bones.Count < 7) return null;
        int pelvis = FindBone(bones, "pelvis");
        if (pelvis < 0) pelvis = FindBone(bones, "j_mainroot");
        if (pelvis < 0) return null;

        int hipL = FindBone(bones, "j_hip_le");
        int kneeL = FindBone(bones, "j_knee_le");
        int ankleL = FindBone(bones, "j_ankle_le");
        int hipR = FindBone(bones, "j_hip_ri");
        int kneeR = FindBone(bones, "j_knee_ri");
        int ankleR = FindBone(bones, "j_ankle_ri");

        if (!IsValidThreeBoneLeg(bones, pelvis, hipL, kneeL, ankleL) ||
            !IsValidThreeBoneLeg(bones, pelvis, hipR, kneeR, ankleR))
            return null;

        return new FootPlacementSettings(
            PelvisBone: bones[pelvis].Name,
            Feet:
            [
                new FootPlacementFoot(bones[hipL].Name, bones[ankleL].Name, SoleOffset: FootSoleOffset),
                new FootPlacementFoot(bones[hipR].Name, bones[ankleR].Name, SoleOffset: FootSoleOffset),
            ],
            Up: Vector3.UnitZ,
            ProbeUp: FootProbeUp,
            ProbeDown: FootProbeDown,
            ProbeRadius: 2f,
            MaxPelvisDrop: MaxPelvisDrop,
            MaxPelvisRaise: 0f,
            PelvisHalfLife: 0.08f,
            FootHalfLife: 0.04f,
            MaxSlopeCos: 0.5f,
            AlignFootToGround: true,
            MaxFootTilt: 0.55f,
            SwingBlendHeight: 8f,
            LockFeet: true,
            UnlockDistance: 10f,
            PlantSpeed: 18f,
            Alpha: 1f);
    }

    /// <summary>
    /// Enables or disables native Foot Placement IK on <paramref name="component"/> according to
    /// <paramref name="desiredActive"/>, only touching the engine when the active state changes.
    /// </summary>
    internal static void SyncBipedFootPlacement(CSkeletalMeshComponent component, bool desiredActive,
        ref bool activeState, ref bool probed, ref FootPlacementSettings? cachedSettings)
    {
        if (desiredActive == activeState) return;
        var anim = component.AnimationInstance;
        if (!anim.IkAvailable)
        {
            activeState = false;
            return;
        }
        if (!desiredActive)
        {
            try { anim.ClearFootPlacement(); }
            catch (NotSupportedException) { }
            activeState = false;
            return;
        }
        if (!probed)
        {
            probed = true;
            cachedSettings = TryBuildBipedFootPlacement(component.SkeletalMesh.Bones);
        }
        if (cachedSettings is null)
            return;
        try
        {
            anim.SetFootPlacement(cachedSettings);
            activeState = true;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            cachedSettings = null;
            activeState = false;
        }
    }

    /// <summary>
    /// Captures the component's currently displayed pose into a <see cref="PoseSnapshot"/> and holds it
    /// in a <see cref="CSkeletalMeshComponent.SetPoseLayer"/> that blends out to 0 over
    /// <paramref name="blendOutSeconds"/> and releases automatically.
    /// </summary>
    internal static bool TryBlendFromCurrentPose(CSkeletalMeshComponent component, float blendOutSeconds)
    {
        if (blendOutSeconds <= 0f || !component.IsPoseLayerAvailable) return false;
        var support = component.PoseLayerSupport;
        if (!support.Available || !support.Families.HasFlag(AnimationLayerFamilies.PoseSnapshot | AnimationLayerFamilies.PoseLayer))
            return false;
        try
        {
            var snapshot = component.CapturePoseSnapshot();
            component.SetPoseLayer(snapshot, new PoseLayerSettings(Weight: 1f, BlendSeconds: 0f, ReleaseAtZero: true));
            component.SetPoseLayerWeight(0f, blendOutSeconds);
            return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a reusable <see cref="AnimBoneMask"/> isolating <c>tag_camera</c> on a viewmodel mesh,
    /// or returns null when the mesh does not contain <c>tag_camera</c>.
    /// </summary>
    internal static AnimBoneMask? TryCreateCameraBoneMask(SkeletalMesh mesh)
    {
        int index = mesh.FindBoneIndex("tag_camera"u8);
        if (index < 0) return null;
        return AnimBoneMask.FromBones(mesh, [mesh.Bones[index].Name], includeDescendants: false);
    }

    static int FindBone(IReadOnlyList<SkeletalBone> bones, string name)
    {
        for (int i = 0; i < bones.Count; ++i)
            if (string.Equals(bones[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    static bool IsValidThreeBoneLeg(IReadOnlyList<SkeletalBone> bones, int pelvis, int hip, int knee, int ankle) =>
        hip >= 0 && knee >= 0 && ankle >= 0 &&
        pelvis != hip && pelvis != knee && pelvis != ankle &&
        bones[ankle].ParentIndex == knee &&
        bones[knee].ParentIndex == hip;
}
