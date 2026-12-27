using System.Numerics;
using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// Direct animation sets (docs/direct_asset_load_api.md 6.4, 12.1). The animation bank of a skeletal model (its
// skeleton, the clips of the requested set bound to it, their notetracks and the hit boxes) is written as the engine's
// animation set runtime image instead of an AJ01 document: the set's tables, then every track's dense samples as the
// 28 bytes per frame they already are in memory. The engine builds the same asset from either form (it runs the same
// construction on both), so the two paths are interchangeable per request. Tokens, digests and the Deferred rules are
// those of direct textures (T6ContentPlugin.DirectTextures.cs).
public sealed partial class T6ContentPlugin
{
    /// <summary>Bumped whenever the direct animation writer's output changes for the same source.</summary>
    internal const uint DirectAnimationWriterVersion = 1;

    static ExternalContentDigest DirectAnimationDigest(ExternalContentDigest product) =>
        new ExternalContentDigestBuilder().Field("t6content.direct-animation-set").Value(DirectAnimationWriterVersion)
            .Digest(product).Finish();

    DirectPlanStatus PlanDirectAnimationSet(ExternalContentRequest request, DirectResolution resolved,
        DirectLoadCapabilities capabilities, out DirectAssetPlan? plan)
    {
        plan = null;
        if (capabilities.AnimationSetLayoutVersion != 1) return DirectPlanStatus.NotDirect;
        lock (gate_)
        {
            try
            {
                Target target = Classify(request);
                if (target.Kind != TargetKind.SkeletalAnimations || !TryParseSkeletalIdentity(target.Key, out SkeletalTarget skeletal))
                    return DirectPlanStatus.NotDirect;
                // The token names a source state: if another zone set is loaded now, the product differs.
                if (ProductDigest(request, target, null) is not { } digest || DirectAnimationDigest(digest) != resolved.Digest)
                    return DirectPlanStatus.Deferred;
                T6SkeletalModel? model = SkeletalModel(skeletal.Model, out LoadedZone zone);
                if (model is null || model.Bones.Count is < 1 or > AnimationSetBuilder.MaxBones)
                    return DirectPlanStatus.NotDirect; // the neutral path gives the authoritative answer
                List<T6AnimClip>? clips = SkeletalAnimationClips(model, zone, skeletal, null);
                if (clips is null) return DirectPlanStatus.NotDirect;
                plan = PlanAnimationSet(model, clips, resolved.Digest);
                if (plan is null) return DirectPlanStatus.NotDirect;
                // A set larger than the engine takes in one session keeps the neutral path and its limits.
                ulong bytes = plan.Regions.Aggregate(0UL, (sum, region) => sum + region.Bytes);
                if ((capabilities.MaxSessionBytes != 0 && bytes > capabilities.MaxSessionBytes) ||
                    (capabilities.MaxRegionBytes != 0 && plan.Regions.Any(region => region.Bytes > capabilities.MaxRegionBytes)))
                {
                    plan = null;
                    return DirectPlanStatus.NotDirect;
                }
                return DirectPlanStatus.Planned;
            }
            catch (DeferredCaptureException) { return DirectPlanStatus.Deferred; }
            catch (Exception error)
            {
                LastFailure = Describe(error);
                return DirectPlanStatus.NotDirect;
            }
        }
    }

    // The clips whose tracks the plan declared, in declaration order.
    internal sealed record DirectAnimationState(List<T6AnimClip> Clips);

    /// <summary>
    /// The runtime layout of a skeletal model's animation bank: what WriteAnimationSetDocument says of the same model
    /// and clips (the skeleton, each distinctly named clip with its tracks and time-ordered notifies, a one-frame
    /// "reference" clip when there is none, and the bones' hit boxes). Null when the set exceeds the layout.
    /// </summary>
    internal static DirectAssetPlan? PlanAnimationSet(T6SkeletalModel model, IReadOnlyList<T6AnimClip> clips,
        ExternalContentDigest digest)
    {
        var builder = new AnimationSetBuilder();
        foreach (T6Bone bone in model.Bones)
        {
            if (!Finite(bone.BindTranslation) || !float.IsFinite(bone.BindRotation.X + bone.BindRotation.Y + bone.BindRotation.Z + bone.BindRotation.W))
                throw new InvalidDataException($"skeletal model '{model.Name}' bone '{bone.Name}' bind pose is not finite");
            builder.AddBone(bone.Name, bone.Parent, bone.BindTranslation, bone.BindRotation);
        }
        var written = new List<T6AnimClip>();
        // A set without clips still needs one (the asset always holds a sequence): the bind pose, driving no bone.
        if (clips.Count == 0)
            builder.BeginClip("reference", 30, 1, false);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (T6AnimClip clip in clips)
        {
            if (!names.Add(clip.Name))
                continue;
            if (clip.FrameCount is < 1 or > AnimationSetBuilder.MaxFrames ||
                (long)clip.Tracks.Count * clip.FrameCount > AnimationSetBuilder.MaxClipSamples)
                return null;
            builder.BeginClip(clip.Name, clip.FramesPerSecond, clip.FrameCount, clip.Looping);
            foreach (T6AnimTrack track in clip.Tracks)
            {
                if (track.Samples.Length != clip.FrameCount)
                    throw new InvalidDataException($"animation '{clip.Name}' bone '{model.Bones[track.Bone].Name}' does not hold one sample per frame");
                builder.AddTrack(track.Bone);
            }
            foreach (T6AnimNotify notify in clip.Notifies.OrderBy(n => n.Time))
                builder.AddNotify(notify.Name, Math.Clamp(notify.Time, 0f, 1f));
            written.Add(clip);
        }
        // XBoneInfo: the retail hit box of every bone with a hit location (see WriteAnimationSetDocument).
        foreach ((T6Bone bone, int index) in model.Bones.Select((b, i) => (b, i)))
        {
            if (bone.PartClassification == 0 || bone.HitMins.X > bone.HitMaxs.X || bone.HitMins.Y > bone.HitMaxs.Y ||
                bone.HitMins.Z > bone.HitMaxs.Z || !Finite(bone.HitMins) || !Finite(bone.HitMaxs) ||
                bone.HitMins == bone.HitMaxs)
                continue;
            builder.AddHitbox(bone.Name, index, bone.PartClassification, bone.HitMins, bone.HitMaxs);
        }
        return DirectAssetPlan.AnimationSet(builder, digest, new DirectAnimationState(written));
    }

    static void WriteDirectAnimationSet(DirectAssetPlan plan, DirectAssetWriter writer)
    {
        var state = plan.State as DirectAnimationState
            ?? throw new ArgumentException("The plan was not made by this plugin", nameof(plan));
        using (T6ContentLoadingProfile.Measure("direct-animation-write"))
            WriteAnimationSetRegions(state.Clips, plan, writer);
    }

    /// <summary>Writes the tables and every track's samples of a planned animation set, once.</summary>
    internal static void WriteAnimationSetRegions(IReadOnlyList<T6AnimClip> clips, DirectAssetPlan plan, DirectAssetWriter writer)
    {
        writer.WriteAnimationTables();
        if (plan.AnimationSampleRegion < 0) return;
        if (System.Runtime.CompilerServices.Unsafe.SizeOf<T6BoneSample>() != AnimationSetBuilder.SampleBytes)
            throw new InvalidOperationException("T6BoneSample is no longer the runtime sample layout");
        Span<byte> samples = writer.Region(plan.AnimationSampleRegion).Bytes;
        int cursor = 0;
        foreach (T6AnimClip clip in clips)
            foreach (T6AnimTrack track in clip.Tracks)
            {
                for (int f = 0; f < track.Samples.Length; ++f)
                {
                    T6BoneSample s = track.Samples[f];
                    if (!Finite(s.Translation) || !float.IsFinite(s.Rotation.X + s.Rotation.Y + s.Rotation.Z + s.Rotation.W))
                        throw new InvalidDataException($"animation '{clip.Name}' track of bone {track.Bone} frame {f} is not finite");
                }
                // A sample is its 28 bytes: translation xyz, rotation xyzw.
                ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(track.Samples.AsSpan());
                bytes.CopyTo(samples[cursor..]);
                cursor += bytes.Length;
            }
        if (cursor != samples.Length)
            throw new InvalidDataException("the animation set's tracks do not fill the planned samples");
        writer.MarkWritten(plan.AnimationSampleRegion, 0, cursor);
    }
}
