using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// Direct texture loads (docs/direct_asset_load_api.md 12.1; IFerriteDirectContentPlugin). Resolve names textures as
// direct (RuntimeAssetKind.Texture) and mints a RESOLUTION TOKEN for each: the token names the request and the product
// digest resolve computed, so the direct write needs no state carried by the resolving thread (no [ThreadStatic]) and
// may run on any engine thread with no engine lock held. A token is used once; one whose source state changed (another
// zone set is loaded, so the digest differs) or that the plugin no longer knows answers Deferred: the engine resolves
// again. The direct product is a different product from TJ01 (authored BC chain, runtime layout), so its digest folds
// in DirectWriterVersion.
public sealed partial class T6ContentPlugin : IFerriteDirectContentPlugin
{
    /// <summary>Bumped whenever the direct texture writer's output changes for the same source.</summary>
    internal const uint DirectWriterVersion = 1;
    const int MaximumDirectTokens = 16384;

    sealed record DirectResolution(string Identity, string Representation, string PathId, uint Domain, uint Variant,
        uint FourCC, uint Subtype, ExternalContentDigest Digest, RuntimeAssetKind Kind = RuntimeAssetKind.Texture)
    {
        public bool Matches(ExternalContentRequest request) =>
            Identity == request.Identity && Representation == request.Representation && PathId == request.PathId &&
            Domain == request.Domain && Variant == request.Variant && FourCC == request.RepresentationFourCC &&
            Subtype == request.RepresentationSubtype;
    }

    readonly object directTokensGate_ = new();
    readonly Dictionary<ulong, DirectResolution> directTokens_ = [];
    readonly Queue<ulong> directTokenOrder_ = new();
    ulong nextDirectToken_ = 1;

    /// <summary>Called by Resolve (under gate_) for a digest-bearing texture resolution: names it direct.</summary>
    ExternalContentResolution WithDirectTexture(ExternalContentRequest request, Target target, ExternalContentResolution resolved)
    {
        if (resolved.ProductDigest is not { } digest)
            return resolved;
        // A texture is a direct texture; the mesh of a skeletal model is a direct skeletal mesh and its animation
        // bank (the ANM0 of the same identity) a direct animation set.
        RuntimeAssetKind kind;
        ExternalContentDigest direct;
        if (target.Kind == TargetKind.Texture)
        {
            kind = RuntimeAssetKind.Texture;
            direct = DirectDigest(digest);
        }
        else if (target.Kind == TargetKind.SkeletalMesh)
        {
            // Direct only when the model is one the planner takes (a collision model is not): naming every skeletal
            // identity direct cost each such model a refused direct capture and a second resolve, every run.
            if (!HasDirectMeshForm(request))
                return resolved;
            kind = RuntimeAssetKind.SkeletalMesh;
            direct = DirectMeshDigest(digest);
        }
        else if (target.Kind == TargetKind.SkeletalAnimations)
        {
            kind = RuntimeAssetKind.Animation;
            direct = DirectAnimationDigest(digest);
        }
        else
            return resolved;
        ulong token;
        lock (directTokensGate_)
        {
            token = nextDirectToken_++;
            directTokens_[token] = new DirectResolution(request.Identity, request.Representation, request.PathId,
                request.Domain, request.Variant, request.RepresentationFourCC, request.RepresentationSubtype, direct, kind);
            directTokenOrder_.Enqueue(token);
            // Bounded: a resolution the engine never wrote (it read the persisted image, or the request was
            // cancelled) is forgotten oldest first; forgetting one only costs a re-resolve (Deferred).
            while (directTokenOrder_.Count > MaximumDirectTokens) directTokens_.Remove(directTokenOrder_.Dequeue());
        }
        return resolved with { ProductDigest = direct, DirectKind = (uint)kind, ResolutionToken = token };
    }

    static ExternalContentDigest DirectDigest(ExternalContentDigest product) =>
        new ExternalContentDigestBuilder().Field("t6content.direct-texture").Value(DirectWriterVersion)
            .Digest(product).Finish();

    public DirectPlanStatus PlanDirect(ExternalContentRequest request, ulong resolutionToken,
        DirectLoadCapabilities capabilities, out DirectAssetPlan? plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        plan = null;
        DirectResolution? resolved;
        lock (directTokensGate_)
            if (directTokens_.Remove(resolutionToken, out resolved) == false) return DirectPlanStatus.Deferred;
        if (!resolved!.Matches(request)) return DirectPlanStatus.Deferred;
        if (resolved.Kind == RuntimeAssetKind.SkeletalMesh) return PlanDirectSkeletalMesh(request, resolved, capabilities, out plan);
        if (resolved.Kind == RuntimeAssetKind.Animation) return PlanDirectAnimationSet(request, resolved, capabilities, out plan);
        if (!capabilities.GpuDestinations) return DirectPlanStatus.NotDirect;
        T6DirectTexture.Selection? selection;
        lock (gate_)
        {
            try
            {
                Target target = Classify(request);
                if (target.Kind != TargetKind.Texture) return DirectPlanStatus.NotDirect;
                // The token names a source state: if another zone set is loaded now, the product differs.
                if (ProductDigest(request, target, null) is not { } digest || DirectDigest(digest) != resolved.Digest)
                    return DirectPlanStatus.Deferred;
                IndexedAsset asset = textureIndex_[target.Key];
                LoadZone(PreferredMap(asset));
                if (database_!.IsDefault(XAssetType.Image, asset.Name))
                    return DirectPlanStatus.NotDirect; // the default texture keeps the neutral path
                selection = images_!.SelectDirect(database_, asset.Name, cubeTextures_.Contains(target.Key));
            }
            catch (DeferredCaptureException) { return DirectPlanStatus.Deferred; }
            catch (Exception error)
            {
                LastFailure = Describe(error);
                return DirectPlanStatus.NotDirect;
            }
        }
        if (selection is null) return DirectPlanStatus.NotDirect;
        if (T6DirectTexture.Describe(selection, capabilities) is not { } desc)
        {
            selection.Dispose();
            return DirectPlanStatus.NotDirect;
        }
        plan = DirectAssetPlan.Texture(desc, resolved.Digest, selection);
        return DirectPlanStatus.Planned;
    }

    public void WriteDirect(ExternalContentRequest request, DirectAssetPlan plan, DirectAssetWriter writer)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Kind == RuntimeAssetKind.SkeletalMesh)
        {
            WriteDirectSkeletalMesh(plan, writer);
            return;
        }
        if (plan.Kind == RuntimeAssetKind.Animation)
        {
            WriteDirectAnimationSet(plan, writer);
            return;
        }
        var selection = plan.State as T6DirectTexture.Selection
            ?? throw new ArgumentException("The plan was not made by this plugin", nameof(plan));
        using (selection)
        using (T6ContentLoadingProfile.Measure("direct-texture-write"))
        {
            TextureRuntimeDesc desc = plan.TextureDesc;
            if (selection.Fastfile is { } fastfile)
                T6DirectTexture.WriteFastfile(fastfile, desc, writer);
            else if (selection.Pack != null)
                T6DirectTexture.WritePack(selection, desc, writer, CancellationToken.None);
            else
                T6DirectTexture.WriteLoose(selection, desc, writer, CancellationToken.None);
        }
    }
}
