using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using T6.Content.LuiCod;
using T6.Content.Hks;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Session owner: source weapon requests -> captured DObj -> authored simulation
// -> immutable indexed draws/lights. Ferrite contains no weapon/alias policy.
internal sealed class T6ClientFxScene : IDisposable
{
    internal sealed record ViewInputs(T6FxViewConstants Constants, T6FxGeometry.Camera Camera,
        Vector4[] SourcePlanes, float LinearExposure, bool AuthenticatedSourceDepth,
        WorldViewTexture? FloatZ)
    {
        internal bool InfraredDraw { get; init; }
        /// <summary>The depth convention of the scene depth buffer the published programs are tested against
        /// (<see cref="T6FxSceneMaterials.DepthProfile"/>); the publisher mirrors the source compare for it.</summary>
        internal T6FxSceneMaterials.DepthProfile DepthProfile { get; init; }
        /// <summary>The capabilities a definition's admission depends on: a definition refused for one of them is
        /// re-examined when they change.</summary>
        internal int AdmissionCapabilities => (FloatZ is null ? 0 : 1) | (InfraredDraw ? 4 : 0)
            | (AuthenticatedSourceDepth ? 8 : 0) | ((int)DepthProfile << 4);
    }
    internal Func<MinimalViewInfo, int, T6FxViewExposure.Sample, ViewInputs>? CaptureViewInputs;
    internal Action<string, Vector3>? PlaySoundAlias;
    /// <summary>FX_AddVisBlocker (00564640): records an active FX_ELEM_BLOCK_SIGHT (flags 0x2000) element sphere
    /// (origin, radius, opacity) into the write vis buffer.</summary>
    internal Action<Vector3, float, float>? AddVisBlocker { get; set; }
    /// <summary>FX_ToggleVisBlockerFrame (005646c0): swaps the write vis buffer into the read vis buffer once per FX
    /// frame after all elements have published.</summary>
    internal Action? SwapVisState { get; set; }
    readonly World world;
    readonly IT6WeaponDefs defs;
    readonly T6ClientWeaponEvents events;
    readonly T6WeaponPresentation viewModel;
    readonly T6RemotePlayerPresentation remote;
    internal T6ReceivedCgameModelScene? ReceivedModels { get; set; }
    readonly T6ClientViewExposure viewExposure;
    readonly T6UiAssets assets;
    readonly T6FxGraph graph;
    readonly Dictionary<(uint Header, int Index), T6FxCloud.Density> cloudDensities;
    readonly T6FxCloudFrameOwner cloudOwner = new();
    internal IReadOnlyList<T6FxCloud.Packet> CloudPackets { get; private set; } = [];
    readonly T6FxMotion motion;
    readonly T6FxCollisionWorld collision;
    readonly T6FxRuntime runtime;
    readonly Dictionary<int, (float Visibility, int Time)> effectOcclusion = [];
    readonly List<int> occlusionPruneScratch = [];
    internal T6ClientSmokeGrenades SmokeGrenades { get; }
    readonly LuiCodEngine clientEngine;
    readonly T6FxLightScene lights;
    readonly T6FxModelScene models;
    internal T6FxModelScene ModelScene => models;
    readonly T6FxSceneMaterials publisher;
    readonly T6FxFloatZProducer floatZProducer;
    readonly T6WeaponFxEmitter emitter;
    readonly Action<string> log;
    readonly bool profileFxCounters = Environment.GetEnvironmentVariable("T6_PROFILE_FX_COUNTERS") == "1";
    int profileFxPublications;
    readonly Dictionary<int, T6ClientWeaponEvents.Fire> fired = [];
    readonly Dictionary<int, bool> foreground = [];
    /// <summary>A live effect of this client's FX system can spawn a sight-blocking element (AimTarget_IsTargetVisible's
    /// FX visibility).</summary>
    internal bool HasSightBlockingEffects => runtime.HasSightBlockingEffects;
    readonly Dictionary<uint, T6FxMaterials.Material> materials = [];
    sealed class CachedMarkMaterial(WorldCapturedTexture albedo, RuntimeDecalMaterial material) : IDisposable
    {
        internal RuntimeDecalMaterial Material { get; } = material;
        public void Dispose() => albedo.Dispose();
    }
    readonly Dictionary<uint, CachedMarkMaterial?> markMaterials = [];
    // The scene's published draws, replaced in place each frame (WorldIndexedDraw.Update) instead of disposed and re-added:
    // draw i of this frame takes over handle i of the last, and handles beyond this frame's count are retired. drawCursor is
    // the next handle to take over while Publish runs.
    readonly List<WorldIndexedDraw> draws = [];
    int drawCursor;
    // Pack/geometry scratch. The host copies a draw's vertices and indices before AddIndexedDraw/Update returns, so one
    // growing buffer serves every draw of every frame.
    byte[] vertexBytes = [];
    readonly T6FxGeometry.Vertex[] quadScratch = new T6FxGeometry.Vertex[4];
    T6FxTrailGeometry.Vertex[] trailVertexScratch = [];
    uint[] trailIndexScratch = [];
    sealed class PreparedTrail
    {
        public readonly List<T6FxTrailGeometry.Segment> Segments = [];
        public T6FxTrailGeometry.Vertex[] Vertices = [];
        public uint[] Indices = [];
        public int VertexCount;
        public int IndexCount;
        public uint Material;
        public int Effect;
        public bool Draw;
    }
    PreparedTrail[] preparedTrails = [];
    readonly HashSet<string> rejected = [];
    // SND_IsInitialized (00673ff0) as the client audio context reads it: FX_ProcessSoundActions passes it as
    // `initialized`; an uninitialized sound system consumes the actions without playing (the retail path).
    readonly Func<bool> soundInitialized;
    // R_ClearScene's light admission (one sequence per rendered scene) and the FX camera origin of the frame.
    readonly T6FxLightAdmission lightAdmission = new();
    ulong lightSequence;
    Vector3 frameCameraOrigin;
    // The FX camera (FX_SetupCamera) the elements spawned during this frame's update are culled against.
    (Vector3 Origin, Vector4[] Planes)? spawnCamera;
    /// <summary>FX_CullElemForSpawn (00558f20): outside the spawn range (camera distance below base or above
    /// base + amplitude, amplitude 0 = no range), or with flags 4 the spawn frustum sphere (FX_CullSphere over the
    /// camera's planes) outside the frustum. The demo-playing exception does not arise (no demo playback).</summary>
    bool CullElemForSpawn(uint header, T6FxGraph.Element definition, Vector3 origin)
    {
        if (spawnCamera is not { } camera) return false;
        bool culled = false; string reason = "";
        if (definition.SpawnRange.Amplitude != 0)
        {
            float dx = camera.Origin.X - origin.X, dy = camera.Origin.Y - origin.Y, dz = camera.Origin.Z - origin.Z;
            float squared = dy * dy + dx * dx + dz * dz, near = definition.SpawnRange.Base;
            if (squared < near * near) { culled = true; reason = "below spawn range"; }
            else
            {
                float far = near + definition.SpawnRange.Amplitude;
                if (far * far < squared) { culled = true; reason = "beyond spawn range"; }
            }
        }
        if (!culled && (definition.Flags & 4) != 0 && T6FxLight.Culled(origin, definition.SpawnFrustumCullRadius, 0, camera.Planes))
        { culled = true; reason = "outside spawn frustum"; }
        if (traceMaterial is not null && graph[header].Name.Contains(traceMaterial, StringComparison.OrdinalIgnoreCase) && culled &&
            Vector3.Distance(camera.Origin, origin) < 200)
            log($"T6 FX trace spawn cull '{graph[header].Name}' element {definition.Index}: {reason}; origin {origin} camera {camera.Origin} " +
                $"radius {definition.SpawnFrustumCullRadius} range {definition.SpawnRange} planes [{string.Join(" ", camera.Planes)}]");
        return culled;
    }
    // Per-element admission of a view (PreflightElement): the refusal message, or null when admitted, keyed by the
    // definition, its element and the view capabilities it was examined under.
    readonly Dictionary<(uint Header, int Element, int Capabilities), string?> admission = [];
    // The outcome of `admission` as a row per (definition, capabilities) indexed by element (0 unknown, 1 admitted, 2 refused), with
    // the last row in hand: a publication lists the elements of an effect together, so most elements are answered by an array read.
    readonly Dictionary<(uint Header, int Capabilities), sbyte[]> admissionRows = [];
    uint admissionRowHeader; int admissionRowCapabilities; sbyte[]? admissionRow;
    readonly List<T6FxRuntime.ElementFrame> admittedElements = [];
    readonly List<T6FxRuntime.TrailFrame> admittedTrails = [];
    // Per-frame scratch, cleared at each use; never retained across calls.
    readonly List<T6ClientWeaponEvents.Fire> firedScratch = [];
    readonly List<int> foregroundScratch = [];
    readonly List<T6FxTrailGeometry.Segment> segmentScratch = [];
    readonly T6PlayerWeaponFx.Counters counters = new();
    T6WeaponFxEmitter.Snapshot snapshot;
    readonly List<(int Effect, Vector3 Origin, int FadeIn, int FadeOut)> occlusionPending = [];
    readonly HashSet<int> occlusionQueued = [];
    TraceQuery[] occlusionQueries = [];
    HitResultCore[] occlusionHits = [];
    TraceResult[] occlusionResults = [];
    bool occlusionBatchUnsupported;
    bool disposed, retiring;
    T6ClientScriptFx? scriptFx;
    int lastTime = int.MinValue;
    static readonly WorldProgramVertexAttribute[] Attributes =
    [new("POSITION", 0, WorldProgramFormat.Float3, 0), new("COLOR", 0, WorldProgramFormat.Rgba8, 12),
     new("TEXCOORD", 0, WorldProgramFormat.Float2, 16), new("NORMAL", 0, WorldProgramFormat.Float3, 24)];

    // R_SetHDRControlConstants00890870 and the actual client fog owner.
    // Near-plane encoding must be supplied by the authenticated view adapter.
    internal static T6FxViewConstants SourceConstants(Matrix4x4 sourceToRender,
        T6ClientFog.Constants fog, float exposureRemap, Vector4 sourceNear)
    {
        if (!float.IsFinite(exposureRemap) || exposureRemap <= 0)
            throw new InvalidDataException("T6 FX needs the actual positive postFx exposureRemap.");
        float inverse = 1 / exposureRemap;
        return new(sourceToRender, new Dictionary<int, Vector4>
        {
            [123] = new(exposureRemap, 0, inverse, inverse), [40] = sourceNear,
            [49] = fog.FogColor, [47] = fog.FogConsts, [48] = fog.FogConsts2,
            [51] = fog.SunFogDirection, [52] = fog.SunFogColor, [50] = fog.SunFog,
            // R_DrawEmissiveFXCallback 0089ed10 sets both before every emissive FX draw list:
            // CONST_SRC_CODE_FRAMEBUFFER_READ (86) = (0, 0, 1, 1) and CONST_SRC_CODE_POSTFX_CONTROL0 (107).x = 0 when
            // the list draws into the MSAA main scene target, else 1. The scene target here is single-sample
            // (SceneProgramViewContext.samples == 1), so the retail non-MSAA value applies.
            [86] = new(0, 0, 1, 1), [107] = new(1, 0, 0, 0)
        });
    }

    internal T6ClientFxScene(World world, T6LiveSession session, IT6WeaponDefs defs,
        T6ClientWeaponEvents events, T6WeaponPresentation viewModel, T6RemotePlayerPresentation remote,
        T6ClientViewExposure viewExposure, Action<string> log)
    {
        this.world = world; this.defs = defs; this.events = events; this.viewModel = viewModel;
        this.remote = remote; this.viewExposure = viewExposure; this.log = log; assets = session.Assets;
        clientEngine = session.Client.ClientEngine;
        // One client pool, including runner/impact/attachment dependencies.
        graph = T6FxGraph.Capture(session.Database.Memory,
            session.Database.AssetsOfType(XAssetType.Fx).Select(asset => asset.Header).ToArray());
        cloudDensities = T6FxCloud.CaptureDensity(session.Database.Memory, graph);
        collision = T6FxCollisionWorld.Capture(world, session);
        motion = new(graph) { TraceSource = collision.Trace };
        // R_GetAverageLightingAtPoint of the level (its GfxWorld light grid and ComWorld primary lights), with
        // r_showMissingLightGrid as the client reads it: FX_SpawnEffect samples it once per lit effect (flags 1).
        var lightGrid = new T6LightGrid(session.Database, session.Map);
        var clientDvars = session.Client.ClientDvars;
        var showMissingLightGrid = new T6DvarHandle("r_showMissingLightGrid");
        runtime = new(graph, HksCrt.rand, motion.Position)
        { ResetMotionForRewind = motion.ResetEffects, ResolveBolt = ResolveBolt, CullElemForSpawn = CullElemForSpawn,
          SpawnMark = OnSpawnMark,
          AverageLightingAtPoint = (point, fraction) => lightGrid.AverageLightingAtPoint(point, fraction,
              showMissingLightGrid.GetBool(clientDvars)) };
        SmokeGrenades = new(defs, runtime);
        SmokeGrenades.RegisterItems(clientEngine.gameState.Get(0xa81));
        var database = session.Database;
        soundInitialized = () => T6SndDatabaseSession.TryGet(database, out var owner) && owner?.DeviceInitialized == true;
        lights = new(world, graph)
        {
            // R_ClearScene advances the scene once per rendered frame; the renderer and the world are this scene's.
            CaptureSourceFrame = () => lightAdmission.BeginFrame(++lightSequence, true, true),
            CaptureSourceCamera = () => frameCameraOrigin,
            CaptureOcclusionVisibility = frame => effectOcclusion.TryGetValue(frame.Effect, out var occ) ? occ.Visibility : 1f
        };
        models = new(world, session, graph, motion)
        {
            ApplySourceDepthHack = (component, near) => component.ViewDrawProfile = new(
                SkeletalCameraProfile.Scene, near, SkeletalDepthRangeProfile.Foreground,
                SkeletalCompositionProfile.Scene)
        };
        int quality = T6.Content.LuiCod.Dvars.Dvar_GetInt(session.Client.ClientDvars.Dvar_FindVar("r_texFilterQuality"u8));
        // Sampler quality is an actual renderer policy; no clamp substitutes for
        // unsupported settings. The caller can select the supported source tier.
        publisher = new(world, quality);
        floatZProducer = new(world, log);
        emitter = new(defs, runtime, CaptureBolt, TouchWorldWeaponBones);
        events.Fired += OnFire; events.ResetOccurred += Reset;
    }

    void OnFire(T6ClientWeaponEvents.Fire fire, T6PlayerState? _) => fired[fire.Entity] = fire;
    internal void BindScriptFx(T6ClientScriptFx owner,
        Func<int, string, T6FxBoltLifecycle.Binding> captureTag)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        if (scriptFx != null) throw new InvalidOperationException("The client scene already owns CSC FX.");
        // NativeFX_PlayEffect allocates simulation before render publication.
        // Camera/depth are not script arguments; admission checks immutable
        // capabilities, while publication checks the real current view below.
        owner.Bind(runtime, header => PreflightDefinition(header, null), captureTag);
        owner.Blocked = Report;
        scriptFx = owner;
    }
    /// <summary>The cgame of the bound CSC FX owner shuts down (CG_Shutdown t6mp 00459710: FX_KillAllEffects, then
    /// FX_ShutdownSystem): the owner is unbound and every effect of the scene ends, so the next cgame's owner
    /// (<see cref="BindScriptFx"/>) starts on an empty system.</summary>
    internal void ReleaseScriptFx()
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        var owner = scriptFx;
        scriptFx = null;
        owner?.Unbind();
        Reset();
    }
    // Actual per-view owners are evaluated at publication, after simulation
    // allocation. This does not impose a camera dependency on CSC Play.
    internal ViewInputs PrepareScriptView(MinimalViewInfo camera, int time)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        var exposure = viewExposure.LatestSample;
        var inputs = (CaptureViewInputs ?? throw new NotSupportedException(
            "T6 FX requires actual per-view depth/FLOATZ, postFx exposureRemap and source frame constants."))(camera, time, exposure);
        if (inputs.LinearExposure != exposure.LinearExposure)
            throw new InvalidDataException("FX view input must retain the actual source render exposure sample.");
        // A program that reads the scene depth (FLOATZ) needs the source depth encoding: that is the per-definition
        // FloatZ admission below. Plain depth testing is the publisher's mirrored compare (ViewInputs.DepthProfile).
        if (!float.IsFinite(inputs.LinearExposure) || inputs.LinearExposure <= 0)
            throw new InvalidDataException("T6 FX requires the actual refdef linear exposure.");
        if (inputs.FloatZ is null && !inputs.AuthenticatedSourceDepth &&
            inputs.Constants.TryGetCode(40, out var zNear) && float.IsFinite(zNear.X) && zNear.X > 0f &&
            floatZProducer.TryEnsure(zNear.X) is { } floatZ)
            inputs = inputs with { FloatZ = floatZ, AuthenticatedSourceDepth = true };
        return inputs;
    }
    // fx_marksSystemPool[localClient]: the one client marks pool. FX_ClearViewmodelMarks (recovered 00554160) frees its
    // view model list at both killcam boundaries; the mark producers (impacts, destructibles) feed it once they are mounted.
    internal T6FxMarkPool Marks { get; } = new();
    internal T6FxRuntime Runtime => runtime;
    internal T6ClientDestructiblePresentation? Destructibles { get; set; }
    internal T6ClientDebrisBodies? DebrisBodies { get; set; }
    // CG_RestartSmokeGrenades (recovered 004563c0), from T6ClientKillcamReset at both killcam boundaries.
    internal void RestartSmokeGrenades(ServerSnapshot snapshot, int clientTime)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        // CG_RestartSmokeGrenades selects only registered grenade definitions;
        // unrelated world effects survive both boundaries.
        SmokeGrenades.RegisterItems(clientEngine.gameState.Get(0xa81));
        SmokeGrenades.Restart(snapshot, clientTime);
    }
    internal void PlayMissileFx(int slot, int generation, T6MissilePresentation.Entity missile,
        T6WeaponDef def, Vector3 origin, int clientTime)
    {
        if (retiring || disposed) return;
        PlayMissileFx(runtime, (s, g, tag) => remote.CaptureFxBolt(0, s, g, tag, requireExactTag: false),
            PlaySoundAlias, slot, generation, missile, def, origin, clientTime);
    }
    internal static void PlayMissileFx(T6FxRuntime runtime,
        Func<int, int, string, T6WeaponFxEmitter.CapturedBolt> captureBolt,
        Action<string, Vector3>? playSoundAlias,
        int slot, int generation, T6MissilePresentation.Entity missile,
        T6WeaponDef def, Vector3 origin, int clientTime)
    {
        if (clientTime < missile.Current.LaunchTime + def.projIgnitionDelay) return;
        if (!missile.IgnitionPlayed)
        {
            missile.IgnitionPlayed = true;
            if (def.projIgnitionEffect != 0)
            {
                var captured = captureBolt(slot, generation, "tag_fx");
                if (captured.Available)
                    runtime.PlayBolted(def.projIgnitionEffect, clientTime,
                        new(new(slot, captured.Bone, 0x3ff), T6FxScheduling.Frame.Identity, captured.TemporalBit, captured.Owner));
            }
            if (!string.IsNullOrEmpty(def.projIgnitionSound))
                playSoundAlias?.Invoke(def.projIgnitionSound, origin);
        }
        if (!missile.TrailStarted && def.projTrailEffect != 0)
        {
            var captured = captureBolt(slot, generation, "tag_fx");
            if (captured.Available)
            {
                int handle = runtime.PlayBolted(def.projTrailEffect, clientTime,
                    new(new(slot, captured.Bone, 0x3ff), T6FxScheduling.Frame.Identity, captured.TemporalBit, captured.Owner));
                missile.TrailEffectId = handle;
                missile.TrailStarted = handle != 0;
            }
        }
    }
    T6WeaponFxEmitter.CapturedBolt CaptureBolt(int localClient, int dobj, string tag)
    {
        if (dobj >= 0x700) return viewModel.CaptureFxBolt(localClient, dobj, tag);
        if (!fired.TryGetValue(dobj, out var fire)) return default;
        return fire.Source == T6ClientWeaponEvents.Lane.Entity
            ? remote.CaptureFxBolt(localClient, dobj, fire.Generation, tag)
            : remote.CaptureLocalFxBolt(localClient, dobj, tag);
    }
    T6FxBoltLifecycle.Sample ResolveBolt(T6FxBoltLifecycle.Binding binding, int time) =>
        binding.Bolt.DObj >= 0x700 ? viewModel.ResolveFxBolt(binding, time) :
        Destructibles is { } destructibles && destructibles.OwnsFxBolt(binding) ? destructibles.ResolveFxBolt(binding, time) :
        DebrisBodies is { } debris && debris.OwnsFxBolt(binding) ? debris.ResolveFxBolt(binding, time) :
        ReceivedModels is { } received && received.OwnsFxBolt(binding) ? received.ResolveFxBolt(binding, time) :
        remote.ResolveFxBolt(binding, time);
    void TouchWorldWeaponBones(int localClient, int entity)
    {
        // CG_Hack_TouchPlayerWeaponBones004be660 legitimately has no operation
        // outside this snapshot gate. Eligible existing DObjs evaluate tag_flash.
        if ((snapshot.OtherFlags & 6) == 0 || entity != snapshot.Client) return;
        _ = CaptureBolt(localClient, entity, "tag_flash");
    }
    internal void Frame(MinimalViewInfo camera, T6PlayerState player, uint snapshotOtherFlags,
        int snapshotClient, int thirdPerson, int time, bool drawGun)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        SmokeGrenades.RegisterItems(clientEngine.gameState.Get(0xa81));
        if (fired.Count == 0 && lastTime == int.MinValue && !runtime.HasActiveEffects &&
            !(scriptFx?.HasPendingTriggers(time) ?? false)) return;
        if (lastTime != int.MinValue && time < lastTime) runtime.RewindTo(time);
        // The cgame trigger and shared simulation do not depend on render
        // publication. Missing view inputs must not freeze their lifetimes.
        scriptFx?.Frame(time);
        ViewInputs inputs;
        try
        {
            inputs = PrepareScriptView(camera, time);
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
        {
            var unpublished = runtime.Update(time); lastTime = time;
            motion.Retain(unpublished);
            Report(error); RetireDraws(); models.Clear();
            lights.Update(new(time, [], []), []);
            SwapVisState?.Invoke();
            ProfilePublication(unpublished, false);
            return;
        }
        // Snapshot: dispatching a request may mutate the fired table.
        firedScratch.Clear(); firedScratch.AddRange(fired.Values);
        for (int fireIndex = 0; fireIndex < firedScratch.Count; ++fireIndex)
        {
            var fire = firedScratch[fireIndex];
            bool view = fire.Entity == player.ClientNum && thirdPerson == 0 && player.PmType is not (5 or 6);
            uint weapon = view ? T6BgWeaponsPs.GetViewmodelWeapon(defs, player) : fire.Weapon;
            if ((weapon & 0xff) == 0) continue;
            snapshot = new(snapshotOtherFlags, snapshotClient, thirdPerson, fire.EntityType);
            var frame = new T6PlayerWeaponFx.Frame(0, fire.Entity, weapon, fire.Weapon, view, view ? drawGun : true,
                snapshotOtherFlags, snapshotClient, thirdPerson, view ? new(player.Weaponstate, player.WeaponstateLeft, (int)player.ChargeShotLevel) : null);
            try
            {
                var requests = events.PreviewWeaponDraw(frame, fire.Generation, counters);
                foreach (var request in requests) Preflight(request, inputs);
                events.ConsumeWeaponDraw(frame, fire.Generation, counters, request =>
                {
                    var selected = request.Kind == T6PlayerWeaponFx.Kind.TouchWeaponBones ? default : T6WeaponFxEmitter.Select(defs, request, snapshot);
                    int effect = emitter.Emit(request, snapshot, time);
                    if (effect != 0) foreground[effect] = selected.DObj >= 0x700;
                });
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
            { Report(error); }
        }
        spawnCamera = (inputs.Camera.Origin, inputs.SourcePlanes);
        Marks.BeginFrame();
        if (lastTime != int.MinValue && time > lastTime) Marks.UpdateGrid(time - lastTime);
        var publication = runtime.Update(time); lastTime = time;
        motion.Retain(publication);
        // FX_ProcessSoundActions with SND_IsInitialized: an uninitialized sound system consumes without playing.
        if (runtime.SoundActions.Pending != 0)
            runtime.SoundActions.Process(soundInitialized(), PlaySoundAlias);
        // Retail draws every effect. A definition this scene has no owner for is reported once and left out of
        // this view's publication; the others are published (the admission is per definition, never per frame).
        var admitted = Admit(publication, inputs);
        frameCameraOrigin = inputs.Camera.Origin;
        UpdateOcclusionVisibilities(admitted, inputs);
        Publish(admitted, inputs);
        SwapVisState?.Invoke();
        lights.Update(admitted, inputs.SourcePlanes);
        ProfilePublication(publication, ReferenceEquals(admitted, publication));
        foregroundScratch.Clear();
        foreach (int effect in foreground.Keys)
            if (!runtime.Contains(effect)) foregroundScratch.Add(effect);
        foreach (int effect in foregroundScratch) foreground.Remove(effect);
        foregroundScratch.Clear();
        occlusionPruneScratch.Clear();
        foreach (int effect in effectOcclusion.Keys)
            if (!runtime.Contains(effect)) occlusionPruneScratch.Add(effect);
        foreach (int effect in occlusionPruneScratch) effectOcclusion.Remove(effect);
        occlusionPruneScratch.Clear();
    }

    internal readonly record struct MarkMaterialInfo(string Name, T6CapturedImage ColorMap,
        WorldProgramFormat Format, RuntimeDecalBlend Blend);

    static readonly int[] MarkBlendTechniques = [4, 5, 7, 9, 11, 13, 6, 8, 10, 12, 14, 3, 2];

    internal static RuntimeDecalBlend ClassifyMarkBlend(uint loadBits0)
    {
        uint colorOp = (loadBits0 >> 8) & 7u;
        if (colorOp == 0) return RuntimeDecalBlend.Alpha;
        uint srcColor = loadBits0 & 15u;
        uint dstColor = (loadBits0 >> 4) & 15u;
        if (srcColor == 9u || dstColor == 3u) return RuntimeDecalBlend.Multiply;
        if (dstColor == 2u && srcColor is 2u or 5u) return RuntimeDecalBlend.Additive;
        return RuntimeDecalBlend.Alpha;
    }

    internal static MarkMaterialInfo? ExtractMarkMaterial(T6UiAssets assets, uint materialHeader)
    {
        if (materialHeader == 0) return null;
        var material = assets.MaterialAt(materialHeader);
        var textures = material.Textures;
        T6MaterialTexture? chosen = null;
        for (int i = 0; i < textures.Count; ++i)
            if (textures[i].Image != 0 && textures[i].NameHash == 0xa0ab1041u) { chosen = textures[i]; break; }
        if (chosen is null)
            for (int i = 0; i < textures.Count; ++i)
                if (textures[i].Image != 0 && textures[i].Semantic == 2) { chosen = textures[i]; break; }
        if (chosen is null)
            for (int i = 0; i < textures.Count; ++i)
                if (textures[i].Image != 0) { chosen = textures[i]; break; }
        if (chosen is not { Image: not 0 } tex) return null;
        var captured = assets.CaptureImage(tex.Image);
        if (!captured.Mips.Any() || !T6FxSceneMaterials.TryFormat(captured.Format, out var format))
            return null;
        RuntimeDecalBlend blend = RuntimeDecalBlend.Alpha;
        foreach (int tech in MarkBlendTechniques)
        {
            var selected = material.Technique(tech);
            if (selected is { Passes.Count: > 0 })
            {
                blend = ClassifyMarkBlend(selected.Passes[0].LoadBits0);
                break;
            }
        }
        return new(material.Name, captured, format, blend);
    }

    CachedMarkMaterial? ResolveMarkMaterial(uint materialHeader)
    {
        if (materialHeader == 0) return null;
        if (markMaterials.TryGetValue(materialHeader, out var cached)) return cached;
        var info = ExtractMarkMaterial(assets, materialHeader);
        if (info is null) { markMaterials[materialHeader] = null; return null; }
        var mips = info.Value.ColorMap.Mips
            .Select(m => new WorldProgramMip(m.Width, m.Height, m.RowPitch, m.Bytes.ToArray()))
            .ToArray();
        var texture = world.CreateCapturedTexture(info.Value.Format, mips);
        var runtimeMaterial = new RuntimeDecalMaterial
        {
            Albedo = texture,
            Blend = info.Value.Blend,
            Roughness = 0.9f,
        };
        var entry = new CachedMarkMaterial(texture, runtimeMaterial);
        markMaterials[materialHeader] = entry;
        return entry;
    }

    void ClearMarkMaterials()
    {
        foreach (var entry in markMaterials.Values) entry?.Dispose();
        markMaterials.Clear();
        if (world is not null && world.Decals.IsAvailable && world.Decals.SupportsRuntimeMaterials)
        {
            try { world.Decals.Clear(); }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ObjectDisposedException) { }
        }
    }

    // FX_CreateImpactMarkInternal (00553b00 / fx_system.cpp:1816-1833): range-checks and records a decal mark
    // quad into the client's T6FxMarkPool so lifecycle, grid density and LRU eviction follow retail, and projects
    // a GPU runtime decal through World.Decals when supported.
    void OnSpawnMark(T6FxMarkProducer.Request request)
    {
        if (request.Radius <= 0f || !float.IsFinite(request.Radius)) return;
        if (!T6FxMarkProducer.WithinRange(spawnCamera.HasValue, spawnCamera?.Origin ?? default, 1024f, request.Frame.Origin)) return;
        if (Marks.TooManyMarksInVicinity(request.Frame.Origin)) return;
        var o = request.Frame.Orientation;
        float c = MathF.Cos(request.Rotation), s = MathF.Sin(request.Rotation);
        Vector3 right = o.Right * c + o.Up * s;
        Vector3 up = o.Up * c - o.Right * s;
        Vector3 origin = request.Frame.Origin;
        float r = request.Radius;
        Span<T6FxMarkPool.Point> pts =
        [
            new(origin - right * r - up * r, Vector2.Zero, o.Forward),
            new(origin + right * r - up * r, new(1, 0), o.Forward),
            new(origin + right * r + up * r, Vector2.One, o.Forward),
            new(origin - right * r + up * r, new(0, 1), o.Forward),
        ];
        byte modelType = request.Viewmodel ? (byte)0xe0 : (byte)0;
        ushort modelIndex = request.Entity is >= 0 and < T6FxMarkPool.EntityCapacity ? (ushort)request.Entity : (ushort)0;
        var context = new T6FxMarkPool.Context(0, 0, 0, modelType, modelIndex);
        Span<T6FxMarkPool.Triangle> tris = [new(0, 1, 2, context), new(0, 2, 3, context)];
        uint materialHeader = request.WorldMaterial != 0 ? request.WorldMaterial : request.ModelMaterial;
        Marks.Allocate(materialHeader, tris, pts, origin, r, right, request.Color, request.Fade);

        if (request.Viewmodel || world is null || !world.Decals.IsAvailable || !world.Decals.SupportsRuntimeMaterials)
            return;
        if (!world.Decals.QuerySupport().RuntimeDecals) return;
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z)) return;
        if (!float.IsFinite(o.Forward.X) || !float.IsFinite(o.Forward.Y) || !float.IsFinite(o.Forward.Z) || o.Forward.LengthSquared() < 1e-12f)
            return;
        float diameter = r * 2f;
        if (!(diameter > 0f) || !float.IsFinite(diameter)) return;
        const float inv255 = 1f / 255f;
        Vector4 tint = new(
            Math.Clamp((request.Color & 0xffu) * inv255, 0f, 1f),
            Math.Clamp(((request.Color >> 8) & 0xffu) * inv255, 0f, 1f),
            Math.Clamp(((request.Color >> 16) & 0xffu) * inv255, 0f, 1f),
            Math.Clamp(((request.Color >> 24) & 0xffu) * inv255, 0f, 1f));
        float lifetime = request.Fade.AgeLimit > 0 ? request.Fade.AgeLimit / 1000f : 0f;
        float fadeDuration = lifetime > 0f && request.Fade.StartAge < request.Fade.AgeLimit
            ? Math.Clamp((request.Fade.AgeLimit - Math.Max(0, request.Fade.StartAge)) / 1000f, 0f, lifetime)
            : 0f;
        Vector3? axisS = float.IsFinite(right.X) && float.IsFinite(right.Y) && float.IsFinite(right.Z) && right.LengthSquared() >= 1e-12f
            ? right : null;
        try
        {
            if (ResolveMarkMaterial(materialHeader) is not { } markMaterial) return;
            world.Decals.Spawn(new DecalDescription
            {
                RuntimeMaterial = markMaterial.Material,
                Position = origin,
                Normal = o.Forward,
                AxisS = axisS,
                Size = new Vector2(diameter, diameter),
                Color = tint,
                Lifetime = lifetime,
                FadeDuration = fadeDuration,
            });
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            Report(error);
        }
    }

    // FX_EvaluateOcclusionVisibility (0054d830, source_part54.cpp:829-876): fades effect occlusion visibility
    // toward target over fadeInTime / fadeOutTime milliseconds.
    internal static float EvaluateOcclusionVisibility(int msecDelta, float current, int fadeInTime, int fadeOutTime, float target)
    {
        int clampedDelta = msecDelta < 0 ? 0 : msecDelta;
        if (current < target)
        {
            if (fadeInTime <= 0) return target;
            float next = (float)clampedDelta / fadeInTime + current;
            return next <= target ? next : target;
        }
        if (target < current)
        {
            if (fadeOutTime <= 0) return target;
            float next = current - (float)clampedDelta / fadeOutTime;
            return target <= next ? next : target;
        }
        return current;
    }

    internal static float ResolveBatchOcclusionTarget(in TraceResult result, in HitResultCore hit)
    {
        bool blocked = result.Succeeded && result.HasHits &&
            (hit.BlockingHit || hit.StartPenetrating || hit.AllSolid || hit.Time < 1f);
        return blocked ? 0f : 1f;
    }

    void UpdateOcclusionVisibilities(T6FxRuntime.Publication publication, ViewInputs inputs)
    {
        var elementFrames = publication.ElementSpan;
        occlusionPending.Clear();
        occlusionQueued.Clear();
        T6FxGraph.Effect? effectDef = null;
        for (int i = 0; i < elementFrames.Length; ++i)
        {
            ref readonly var frame = ref elementFrames[i];
            if (effectDef is null || effectDef.Header != frame.Header) effectDef = graph[frame.Header];
            if ((effectDef.Elements[frame.Definition].Flags & 0x8000) == 0) continue;
            if (effectOcclusion.TryGetValue(frame.Effect, out var prev) && prev.Time == publication.Time) continue;
            if (!occlusionQueued.Add(frame.Effect)) continue;
            occlusionPending.Add((frame.Effect, frame.CurrentFrame.Origin, effectDef.OcclusionFadeIn, effectDef.OcclusionFadeOut));
        }
        int count = occlusionPending.Count;
        if (count == 0) return;

        bool batched = false;
        if (!occlusionBatchUnsupported && world is not null && count <= World.MaxTraceBatchQueries)
        {
            if (occlusionQueries.Length < count)
            {
                int nextCap = Math.Min(World.MaxTraceBatchQueries, Math.Max(count, Math.Max(16, occlusionQueries.Length * 2)));
                occlusionQueries = new TraceQuery[nextCap];
                occlusionHits = new HitResultCore[nextCap];
                occlusionResults = new TraceResult[nextCap];
            }
            Vector3 cameraOrigin = inputs.Camera.Origin;
            for (int i = 0; i < count; ++i)
                occlusionQueries[i] = TraceQuery.Raycast(cameraOrigin, occlusionPending[i].Origin, CollisionChannel.Visibility);
            try
            {
                world.TraceBatch(
                    occlusionQueries.AsSpan(0, count),
                    occlusionHits.AsSpan(0, count),
                    occlusionResults.AsSpan(0, count));
                batched = true;
            }
            catch (NotSupportedException) { occlusionBatchUnsupported = true; }
            catch (InvalidOperationException) { }
        }

        for (int i = 0; i < count; ++i)
        {
            var item = occlusionPending[i];
            float target;
            if (batched)
            {
                target = ResolveBatchOcclusionTarget(occlusionResults[i], occlusionHits[i]);
            }
            else
            {
                var trace = collision.Trace(new(inputs.Camera.Origin, item.Origin, Vector3.Zero, Vector3.Zero, 1));
                target = !trace.StartSolid && !trace.AllSolid && trace.Fraction >= 1f ? 1f : 0f;
            }
            float vis = effectOcclusion.TryGetValue(item.Effect, out var prior)
                ? EvaluateOcclusionVisibility(publication.Time - prior.Time, prior.Visibility,
                    item.FadeIn, item.FadeOut, target)
                : target;
            effectOcclusion[item.Effect] = (vis, publication.Time);
        }
    }

    /// <summary>The elements and trails of <paramref name="publication"/> this view can publish: each distinct
    /// element definition passes PreflightElement once per capability set, a refusal is reported once, and its frames
    /// are left out until the capabilities change (retail draws each element on its own).</summary>
    T6FxRuntime.Publication Admit(T6FxRuntime.Publication publication, ViewInputs inputs)
    {
        int capabilities = inputs.AdmissionCapabilities;
        bool Admitted(uint header, int element)
        {
            if (admissionRow is null || header != admissionRowHeader || capabilities != admissionRowCapabilities)
            {
                if (!admissionRows.TryGetValue((header, capabilities), out admissionRow))
                    admissionRows.Add((header, capabilities), admissionRow = new sbyte[graph[header].Elements.Length]);
                admissionRowHeader = header; admissionRowCapabilities = capabilities;
            }
            sbyte known = admissionRow[element];
            if (known != 0) return known == 1;
            var key = (header, element, capabilities);
            if (!admission.TryGetValue(key, out string? refusal))
            {
                try { var effect = graph[header]; PreflightElement(effect, effect.Elements[element], inputs); refusal = null; }
                catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
                { refusal = error.Message; Report(error); }
                admission.Add(key, refusal);
            }
            admissionRow[element] = (sbyte)(refusal is null ? 1 : 2);
            return refusal is null;
        }
        admittedElements.Clear(); admittedTrails.Clear();
        bool complete = true;
        int tracedFrames = 0, tracedCulled = 0, tracedRefused = 0;
        var elementFrames = publication.ElementSpan;
        for (int i = 0; i < elementFrames.Length; ++i)
        {
            ref readonly var frame = ref elementFrames[i];
            // The draw loops skip an element whose spawn visibility bit for this camera is clear.
            bool admitted = frame.MainCameraVisible && Admitted(frame.Header, frame.Definition);
            if (admitted) admittedElements.Add(frame); else complete = false;
            if (traceMaterial is not null && graph[frame.Header].Name.Contains(traceMaterial, StringComparison.OrdinalIgnoreCase))
            { ++tracedFrames; if (!frame.MainCameraVisible) ++tracedCulled; else if (!admitted) ++tracedRefused; }
        }
        if (traceMaterial is not null && publication.Time - lastAdmitTraceTime >= 1000)
        {
            lastAdmitTraceTime = publication.Time;
            log($"T6 FX trace admit '{traceMaterial}': {tracedFrames} element frames, {tracedCulled} spawn-culled, {tracedRefused} refused; " +
                $"camera {inputs.Camera.Origin} planes {inputs.SourcePlanes.Length}; active effects {runtime.ActiveEffects}");
        }
        for (int i = 0; i < publication.Trails.Count; ++i)
        {
            var trail = publication.Trails[i];
            if (Admitted(trail.Header, trail.Definition)) admittedTrails.Add(trail); else complete = false;
        }
        return complete ? publication : new T6FxRuntime.Publication(publication.Time, admittedElements, admittedTrails);
    }

    void ProfilePublication(T6FxRuntime.Publication publication, bool viewReady)
    {
        if (!profileFxCounters || ++profileFxPublications % 120 != 0) return;
        log($"T6 FX profile: publication={profileFxPublications} time={publication.Time} " +
            $"effects={runtime.ActiveEffects} elements={publication.Elements.Count} trails={publication.Trails.Count} " +
            $"draws={draws.Count} viewReady={viewReady} elementStorageReused={runtime.LastElementStorageReused}");
    }

    void Preflight(T6PlayerWeaponFx.Request request, ViewInputs inputs)
    {
        if (request.Kind == T6PlayerWeaponFx.Kind.TouchWeaponBones) return;
        var selected = T6WeaponFxEmitter.Select(defs, request, snapshot);
        if (selected.Effect == 0) return;
        if (!CaptureBolt(request.LocalClient, selected.DObj, selected.Tag).Available)
            throw new InvalidOperationException("T6 weapon FX evaluated DObj owner is unavailable; pending flags retained.");
        PreflightDefinition(selected.Effect, inputs);
    }
    // What no view can change about a definition: an element this scene has no owner for.
    // All retail element types (0..12) and emission distance/residual paths now have owners.
    static string? ImmutableRefusal(T6FxGraph.Effect effect, T6FxGraph.Element element) => null;
    /// <summary>The admission test of a script effect without a scene (the headless client VM probe): throws what
    /// PreflightDefinition throws for a definition, or one it plays, that holds such an element.</summary>
    internal static void PreflightImmutable(T6FxGraph graph, uint rootHeader)
    {
        var visited = new HashSet<uint>();
        void Check(uint header)
        {
            if (header == 0 || !visited.Add(header)) return;
            var effect = graph[header];
            foreach (var element in effect.Elements)
            {
                if (ImmutableRefusal(effect, element) is { } refusal) throw new NotSupportedException(refusal);
                Check(element.OnImpact); Check(element.OnDeath); Check(element.Emitted); Check(element.Attached);
                if (element.Type == 12) foreach (uint child in element.AssetVisuals) Check(child);
            }
        }
        Check(rootHeader);
    }
    void PreflightDefinition(uint rootHeader, ViewInputs? inputs)
    {
        var visited = new HashSet<uint>();
        void Check(uint header)
        {
            if (header == 0 || !visited.Add(header)) return;
            var effect = graph[header];
            foreach (var element in effect.Elements)
            {
                PreflightElement(effect, element, inputs);
                Check(element.OnImpact); Check(element.OnDeath); Check(element.Emitted); Check(element.Attached);
                if (element.Type == 12) foreach (uint child in element.AssetVisuals) Check(child);
            }
        }
        Check(rootHeader);
    }
    /// <summary>The admission of one element of a definition for a view (null: the CSC admission, before any view);
    /// throws what this scene cannot publish. Retail draws each element on its own (FX_ShouldDrawElement), so a
    /// published frame admits per element.</summary>
    void PreflightElement(T6FxGraph.Effect effect, T6FxGraph.Element element, ViewInputs? inputs)
    {
        if (ImmutableRefusal(effect, element) is { } refusal) throw new NotSupportedException(refusal);
        if (element.Type == 7 && inputs != null) models.Preflight(effect, element, inputs.InfraredDraw);
        if ((element.Type == 10 && element.SoundVisuals.Length != 0 || element.SpawnSound.Length != 0) && PlaySoundAlias is null && soundInitialized())
            throw new NotSupportedException($"T6 FX '{effect.Name}' authored sound requires the real captured alias playback owner.");
        if (inputs != null && (element.Type is 0 or 1 or 2 or 3 or 4 or 5))
            foreach (uint material in element.AssetVisuals)
            {
                var source = Material(material);
                if (source is null) continue; // Retail absent emissive technique skips its draw.
                foreach (var pass in source.Passes)
                {
                    var captured = publisher.Capture(source, pass, inputs.Constants, 36, Attributes, inputs.DepthProfile);
                    if (captured.FloatZBinding >= 0 && (inputs.FloatZ is null || !inputs.AuthenticatedSourceDepth))
                        throw new NotSupportedException($"T6 zfeather '{source.Name}' requires this actual view's FLOATZ producer (source depth encoding) before emission.");
                }
            }
    }
    T6FxMaterials.Material? Material(uint header)
    {
        if (header == 0) return null;
        if (materials.TryGetValue(header, out var material)) return material;
        var capture = T6FxMaterials.Capture(assets, [header], 3);
        if (!capture.Captured.TryGetValue(header, out material)) return null;
        materials.Add(header, material); return material;
    }
    bool IsForeground(int effect)
    {
        if (foreground.TryGetValue(effect, out bool result)) return result;
        return runtime.OwnerOf(effect) is { } owner && foreground.GetValueOrDefault(owner);
    }
    void Publish(T6FxRuntime.Publication publication, ViewInputs inputs)
    {
        using var profile = T6Profile.Scope(T6ProfileScopes.FxScenePublish);
        drawCursor = 0;
        try { PublishDraws(publication, inputs); }
        finally { RetireDrawsFrom(drawCursor); }
    }
    struct PreparedQuad
    {
        public bool Draw;
        public bool VisBlocker;
        public Vector3 VisOrigin;
        public float VisRadius;
        public float VisOpacity;
        public uint Material;
        public int Effect;
        public T6FxGeometry.Vertex V0, V1, V2, V3;
    }
    PreparedQuad[] preparedQuads = [];

    const uint FxElemBlockSight = 0x2000u;
    static readonly float UNorm8Scale = BitConverter.UInt32BitsToSingle(0x3b808081u);

    // FX_AddElementAsVisBlocker (0054c760) / FX_SpriteElemMakeQuads (0054e1a0): unquantized alpha interpolation
    // using g_UNorm8 (0x3b808081) and fx_randomTable[randomSeed + 0x17] scaled by distanceFade.
    static float VisBlockerOpacity(T6FxGraph.Element definition, int seed, int sampleIndex, float sampleLerp, float distanceFade)
    {
        var visuals = definition.Visuals;
        VisualSample a = visuals[sampleIndex];
        VisualSample b = visuals[Math.Min(sampleIndex + 1, visuals.Length - 1)];
        float r = T6FxRandom.Float(seed + 23);
        float rInv = 1f - r;
        float lerpInv = 1f - sampleLerp;
        float a0 = ((a.Base.Color >> 24) & 0xffu) * UNorm8Scale;
        float a1 = ((a.Amplitude.Color >> 24) & 0xffu) * UNorm8Scale;
        float b0 = ((b.Base.Color >> 24) & 0xffu) * UNorm8Scale;
        float b1 = ((b.Amplitude.Color >> 24) & 0xffu) * UNorm8Scale;
        return ((a0 * rInv + a1 * r) * lerpInv + (b0 * rInv + b1 * r) * sampleLerp) * distanceFade;
    }

    void PublishDraws(T6FxRuntime.Publication publication, ViewInputs inputs)
    {
        models.Update(publication, inputs.InfraredDraw);
        cloudOwner.BeginFrame();
        var addVisBlocker = AddVisBlocker;
        var elementFrames = publication.ElementSpan;
        bool hasClouds = false;
        if (elementFrames.Length >= 32 && traceMaterial is null)
        {
            if (preparedQuads.Length < elementFrames.Length)
                preparedQuads = new PreparedQuad[Math.Max(elementFrames.Length, preparedQuads.Length * 2)];
            int pubTime = publication.Time;
            var quads = preparedQuads;
            var elementsList = publication.Elements;
            Parallel.For(0, elementFrames.Length, frameIndex =>
            {
                quads[frameIndex].Draw = false;
                quads[frameIndex].VisBlocker = false;
                var frame = elementsList[frameIndex];
                if (frame.Life <= 0) return;
                var effectDefinition = graph[frame.Header];
                var definition = effectDefinition.Elements[frame.Definition];
                // FX_DrawElement (0054caa0): an element with visualCount 0 draws nothing (no quad, no vis-blocker).
                if (definition.AssetVisuals.Length == 0) return;
                if (definition.Type == 6) hasClouds = true;
                if (definition.Type is 6 or 7 or 8 or 9)
                {
                    // FX_DrawElement (0054caa0): non-sprite elements with FX_ELEM_BLOCK_SIGHT emit a vis-blocker
                    // before the distance-fade draw gate.
                    if (addVisBlocker is not null && (definition.Flags & FxElemBlockSight) != 0)
                    {
                        float nonSpriteElapsed = pubTime - frame.Begin;
                        float nonSpriteFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, frame.Origin);
                        float nonSpriteOcc = (definition.Flags & 0x8000) != 0 && effectOcclusion.TryGetValue(frame.Effect, out var nOcc) ? nOcc.Visibility : 1f;
                        var nonSpriteVisual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
                            nonSpriteElapsed / frame.Life, frame.Life, definition.InitialRotation, nonSpriteFade, nonSpriteOcc, effectDefinition.OcclusionSize);
                        quads[frameIndex].VisBlocker = true;
                        quads[frameIndex].VisOrigin = frame.Origin;
                        quads[frameIndex].VisRadius = nonSpriteVisual.Size.X;
                        quads[frameIndex].VisOpacity = VisBlockerOpacity(definition, frame.Seed,
                            nonSpriteVisual.SampleIndex, nonSpriteVisual.SampleLerp, nonSpriteFade);
                    }
                    return;
                }
                float elapsed = pubTime - frame.Begin;
                float distanceFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, frame.Origin);
                if (!(distanceFade > OneOver255)) return;
                float occVis = (definition.Flags & 0x8000) != 0 && effectOcclusion.TryGetValue(frame.Effect, out var occ) ? occ.Visibility : 1f;
                var visual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
                    elapsed / frame.Life, frame.Life, definition.InitialRotation, distanceFade, occVis, effectDefinition.OcclusionSize);
                if ((visual.Color >> 24) <= ((definition.Flags & 0x40000) != 0 ? 0u : 6u)) return;
                bool visBlocker = addVisBlocker is not null && (definition.Flags & FxElemBlockSight) != 0;
                var orientation = T6FxMotion.Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
                var velocity = definition.Type is 3 or 4 ? motion.DrawVelocity(frame, pubTime) : Vector3.Zero;
                uint color = ApplyLighting(visual.Color, definition.LightingFraction,
                    SpawnedLightGridColor(frame.LightGridColor, definition), inputs.LinearExposure);
                Span<T6FxGeometry.Vertex> localQuad = stackalloc T6FxGeometry.Vertex[4];
                var (spriteMaterial, _, _) = T6FxGeometry.SpriteInto(definition, frame.Seed, frame.Sequence, frame.Origin, orientation,
                    velocity, visual, elapsed, frame.Life, inputs.Camera, color, localQuad);
                quads[frameIndex] = new PreparedQuad
                {
                    Draw = true,
                    VisBlocker = visBlocker,
                    VisOrigin = frame.Origin,
                    VisRadius = visual.Size.X,
                    VisOpacity = visBlocker ? VisBlockerOpacity(definition, frame.Seed, visual.SampleIndex, visual.SampleLerp, distanceFade) : 0f,
                    Material = spriteMaterial,
                    Effect = frame.Effect,
                    V0 = localQuad[0],
                    V1 = localQuad[1],
                    V2 = localQuad[2],
                    V3 = localQuad[3],
                };
            });
            for (int frameIndex = 0; frameIndex < elementFrames.Length; ++frameIndex)
            {
                ref readonly var q = ref quads[frameIndex];
                if (q.VisBlocker) addVisBlocker!(q.VisOrigin, q.VisRadius, q.VisOpacity);
                if (!q.Draw) continue;
                quadScratch[0] = q.V0;
                quadScratch[1] = q.V1;
                quadScratch[2] = q.V2;
                quadScratch[3] = q.V3;
                DrawQuad(q.Material, quadScratch, IsForeground(q.Effect), inputs);
            }
        }
        else
        {
            // The elements of an effect are listed together: its definition is looked up when the header changes.
            T6FxGraph.Effect? effectDefinition = null;
            for (int frameIndex = 0; frameIndex < elementFrames.Length; ++frameIndex)
            {
                ref readonly var frame = ref elementFrames[frameIndex];
                if (frame.Life <= 0) continue;
                if (effectDefinition is null || effectDefinition.Header != frame.Header) effectDefinition = graph[frame.Header];
                var definition = effectDefinition.Elements[frame.Definition];
                // FX_DrawElement (0054caa0): an element with visualCount 0 draws nothing (no quad, no vis-blocker).
                if (definition.AssetVisuals.Length == 0) continue;
                if (definition.Type == 6) hasClouds = true;
                if (definition.Type is 6 or 7 or 8 or 9)
                {
                    if (addVisBlocker is not null && (definition.Flags & FxElemBlockSight) != 0)
                    {
                        float nonSpriteElapsed = publication.Time - frame.Begin;
                        float nonSpriteFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, frame.Origin);
                        float nonSpriteOcc = (definition.Flags & 0x8000) != 0 && effectOcclusion.TryGetValue(frame.Effect, out var nOcc) ? nOcc.Visibility : 1f;
                        var nonSpriteVisual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
                            nonSpriteElapsed / frame.Life, frame.Life, definition.InitialRotation, nonSpriteFade, nonSpriteOcc, effectDefinition.OcclusionSize);
                        addVisBlocker(frame.Origin, nonSpriteVisual.Size.X,
                            VisBlockerOpacity(definition, frame.Seed, nonSpriteVisual.SampleIndex, nonSpriteVisual.SampleLerp, nonSpriteFade));
                    }
                    continue;
                }
                float elapsed = publication.Time - frame.Begin;
                // FX_DrawElement_Setup: the camera distance fade of this element's world position (FX_EvaluateDistanceFade
                // 0054bed0, camera = the FX camera's origin, refdef.vieworg) and effect occlusion visibility (0054d830).
                // FX_ShouldDrawElement (0054dbb0) hands the element to its cull handler only above fade 1/255 and alpha 6 (0 with flags 0x40000).
                float distanceFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, frame.Origin);
                if (!(distanceFade > OneOver255)) continue;
                float occVis = (definition.Flags & 0x8000) != 0 && effectOcclusion.TryGetValue(frame.Effect, out var occ) ? occ.Visibility : 1f;
                var visual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
                    elapsed / frame.Life, frame.Life, definition.InitialRotation, distanceFade, occVis, effectDefinition.OcclusionSize);
                if ((visual.Color >> 24) <= ((definition.Flags & 0x40000) != 0 ? 0u : 6u)) continue;
                if (addVisBlocker is not null && (definition.Flags & FxElemBlockSight) != 0)
                    addVisBlocker(frame.Origin, visual.Size.X,
                        VisBlockerOpacity(definition, frame.Seed, visual.SampleIndex, visual.SampleLerp, distanceFade));
                var orientation = T6FxMotion.Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
                var velocity = definition.Type is 3 or 4 ? motion.DrawVelocity(frame, publication.Time) : Vector3.Zero;
                uint color = ApplyLighting(visual.Color, definition.LightingFraction,
                    SpawnedLightGridColor(frame.LightGridColor, definition), inputs.LinearExposure);
                var (spriteMaterial, _, _) = T6FxGeometry.SpriteInto(definition, frame.Seed, frame.Sequence, frame.Origin, orientation,
                    velocity, visual, elapsed, frame.Life, inputs.Camera, color, quadScratch);
                if (traceMaterial is not null) TraceDraw(spriteMaterial, quadScratch, frame, inputs, publication.Time);
                DrawQuad(spriteMaterial, quadScratch, IsForeground(frame.Effect), inputs);
            }
        }
        if (hasClouds)
        {
            T6FxGraph.Effect? cloudEffect = null;
            for (int frameIndex = 0; frameIndex < elementFrames.Length; ++frameIndex)
            {
                ref readonly var frame = ref elementFrames[frameIndex];
                if (frame.Life <= 0) continue;
                if (cloudEffect is null || cloudEffect.Header != frame.Header) cloudEffect = graph[frame.Header];
                var definition = cloudEffect.Elements[frame.Definition];
                if (definition.Type != 6 || definition.AssetVisuals.Length == 0) continue;
                if (!cloudDensities.TryGetValue((frame.Header, frame.Definition), out var density)) continue;
                float elapsed = publication.Time - frame.Begin;
                float distanceFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, frame.Origin);
                if (!(distanceFade > OneOver255)) continue;
                float occVis = (definition.Flags & 0x8000) != 0 && effectOcclusion.TryGetValue(frame.Effect, out var occ) ? occ.Visibility : 1f;
                var visual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
                    elapsed / frame.Life, frame.Life, definition.InitialRotation, distanceFade, occVis, cloudEffect.OcclusionSize);
                if (visual.Scale == 0f || (visual.Color >> 24) <= ((definition.Flags & 0x40000) != 0 ? 0u : 6u)) continue;
                if (T6FxCloud.Culled(definition.Flags, frame.Origin, visual.Size, visual.Scale, inputs.SourcePlanes, inputs.SourcePlanes.Length)) continue;
                var reservation = cloudOwner.Reserve(1);
                if (reservation.Count == 0) break;
                var worldVelocity = (definition.Flags & 0x3000000) != 0 && definition.Velocities.Length > 1
                    ? motion.DrawVelocity(frame, publication.Time)
                    : motion.Find(frame)?.BaseVelocity ?? Vector3.Zero;
                cloudOwner.Write(reservation, 0, T6FxCloud.Evaluate(definition, density, frame, publication.Time,
                    motion.AtRestFraction(frame), visual, visual.Color, worldVelocity));
            }
        }
        CloudPackets = cloudOwner.Seal();
        int trailCount = publication.Trails.Count;
        if (trailCount >= 4)
        {
            if (preparedTrails.Length < trailCount)
            {
                int oldLength = preparedTrails.Length;
                Array.Resize(ref preparedTrails, Math.Max(trailCount, Math.Max(4, oldLength * 2)));
                for (int i = oldLength; i < preparedTrails.Length; ++i) preparedTrails[i] = new PreparedTrail();
            }
            var trailsList = publication.Trails;
            var trailSlots = preparedTrails;
            int pubTime = publication.Time;
            Vector3 cameraOrigin = inputs.Camera.Origin;
            float linearExposure = inputs.LinearExposure;
            Parallel.For(0, trailCount, trailIndex =>
            {
                var prepared = trailSlots[trailIndex];
                prepared.Draw = false;
                var trail = trailsList[trailIndex];
                if (trail.Rings.Count < 2) return;
                var definition = graph[trail.Header].Elements[trail.Definition];
                float offset = T6FxTrailGeometry.TextureOffset(trail.Topology, trail.Rings[0].Distance, pubTime);
                var segments = prepared.Segments;
                segments.Clear();
                for (int ringIndex = 0; ringIndex < trail.Rings.Count; ++ringIndex)
                {
                    var ring = trail.Rings[ringIndex];
                    float ringFade = DistanceFade(definition.FadeIn, definition.FadeOut, cameraOrigin, ring.Origin);
                    var visual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, ring.Seed,
                        (float)(pubTime - ring.Begin) / ring.Life, ring.Life, definition.InitialRotation, ringFade);
                    var basis = T6FxTrailGeometry.Basis(ring);
                    uint color = ApplyLighting(visual.Color, definition.LightingFraction,
                        SpawnedLightGridColor(trail.LightGridColor, definition), linearExposure);
                    segments.Add(new T6FxTrailGeometry.Segment(ring.Origin, basis.Right, basis.Up, visual.Size,
                        visual.Rotation, ring.Distance / trail.Topology.RepeatDistance + offset, color));
                }
                T6FxTrailGeometry.JoinInto(trail.Topology, segments, ref prepared.Vertices, ref prepared.Indices,
                    out prepared.VertexCount, out prepared.IndexCount);
                segments.Clear();
                prepared.Material = definition.AssetVisuals[VisualIndex(trail.Rings[0].Seed, definition.AssetVisuals.Length)];
                prepared.Effect = trail.Effect;
                prepared.Draw = true;
            });
            for (int trailIndex = 0; trailIndex < trailCount; ++trailIndex)
            {
                var prepared = trailSlots[trailIndex];
                if (!prepared.Draw) continue;
                DrawTrail(prepared.Material,
                    prepared.Vertices.AsSpan(0, prepared.VertexCount), prepared.Indices.AsMemory(0, prepared.IndexCount),
                    IsForeground(prepared.Effect), inputs);
            }
        }
        else
        {
            for (int trailIndex = 0; trailIndex < trailCount; ++trailIndex)
            {
                var trail = publication.Trails[trailIndex];
                if (trail.Rings.Count < 2) continue;
                var definition = graph[trail.Header].Elements[trail.Definition];
                float offset = T6FxTrailGeometry.TextureOffset(trail.Topology, trail.Rings[0].Distance, publication.Time);
                segmentScratch.Clear();
                for (int ringIndex = 0; ringIndex < trail.Rings.Count; ++ringIndex)
                {
                    var ring = trail.Rings[ringIndex];
                    // FX_DrawTrail 0054ccf0: every trail element runs FX_DrawElement_Setup<1> 0054f700, whose
                    // FX_EvaluateDistanceFade of the element's world position scales the base colour's alpha
                    // (FX_EvaluateBaseColor); a trail segment is not culled by the fade, only faded.
                    float ringFade = DistanceFade(definition.FadeIn, definition.FadeOut, inputs.Camera.Origin, ring.Origin);
                    var visual = Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, ring.Seed,
                        (float)(publication.Time - ring.Begin) / ring.Life, ring.Life, definition.InitialRotation, ringFade);
                    var basis = T6FxTrailGeometry.Basis(ring);
                    uint color = ApplyLighting(visual.Color, definition.LightingFraction,
                        SpawnedLightGridColor(trail.LightGridColor, definition), inputs.LinearExposure);
                    segmentScratch.Add(new T6FxTrailGeometry.Segment(ring.Origin, basis.Right, basis.Up, visual.Size,
                        visual.Rotation, ring.Distance / trail.Topology.RepeatDistance + offset, color));
                }
                T6FxTrailGeometry.JoinInto(trail.Topology, segmentScratch, ref trailVertexScratch, ref trailIndexScratch,
                    out int trailVertexCount, out int trailIndexCount);
                segmentScratch.Clear();
                DrawTrail(definition.AssetVisuals[VisualIndex(trail.Rings[0].Seed, definition.AssetVisuals.Length)],
                    trailVertexScratch.AsSpan(0, trailVertexCount), trailIndexScratch.AsMemory(0, trailIndexCount),
                    IsForeground(trail.Effect), inputs);
            }
        }
    }
    static readonly float OneOver255 = BitConverter.UInt32BitsToSingle(0x3c808081);
    /// <summary>FX_ApplyLightingFrac (00549260) reads effect->lightGridColor, the colour FX_SpawnEffect stored at the
    /// effect's spawn (T6FxRuntime.AverageLightingAtPoint): not the element's current position, not per frame. An
    /// unlit element (lightingFrac 0) never reads it. This scene's runtime always samples, so a lit element's colour
    /// is never missing.</summary>
    internal static Vector3 SpawnedLightGridColor(Vector3? color, T6FxGraph.Element definition) =>
        definition.LightingFraction == 0 ? Vector3.Zero : color ?? throw new InvalidOperationException(
            "FX_ApplyLightingFrac: the effect was spawned without R_GetAverageLightingAtPoint.");
    // DIAGNOSTIC (T6_FX_TRACE_MATERIAL=<name substring>): once a second, a published sprite of a matching material:
    // its quad, normal, colour, the camera, and a world trace from the camera to its centre (behind a wall?).
    readonly string? traceMaterial = Environment.GetEnvironmentVariable("T6_FX_TRACE_MATERIAL") is { Length: > 0 } name ? name : null;
    int lastTraceTime = int.MinValue / 2;
    int lastAdmitTraceTime = int.MinValue / 2;
    readonly HashSet<string> tracedPrograms = [];
    void TraceDraw(uint primitiveMaterial, ReadOnlySpan<T6FxGeometry.Vertex> v, T6FxRuntime.ElementFrame frame, ViewInputs inputs, int time)
    {
        var material = Material(primitiveMaterial);
        if (material is null || !material.Name.Contains(traceMaterial!, StringComparison.OrdinalIgnoreCase) || time - lastTraceTime < 1000) return;
        lastTraceTime = time;
        Vector3 center = (v[0].Position + v[1].Position + v[2].Position + v[3].Position) * .25f;
        Vector3 toCamera = inputs.Camera.Origin - center;
        var trace = collision.Trace(new(inputs.Camera.Origin, center, Vector3.Zero, Vector3.Zero, 1));
        log($"T6 FX trace '{material.Name}' effect {frame.Effect} element {frame.Definition}: origin {frame.Origin} centre {center} " +
            $"normal {v[0].Normal} facing {Vector3.Dot(Vector3.Normalize(toCamera), v[0].Normal):F3} colour 0x{v[0].Color:x8} " +
            $"quad [{v[0].Position}] [{v[1].Position}] [{v[2].Position}] [{v[3].Position}] camera {inputs.Camera.Origin} forward {inputs.Camera.Forward} " +
            $"distance {toCamera.Length():F1} trace fraction {trace.Fraction:F3} startSolid {trace.StartSolid}");
    }
    const int VertexStride = 36;
    Span<byte> VertexBuffer(int vertexCount)
    {
        int length = checked(vertexCount * VertexStride);
        if (vertexBytes.Length < length) vertexBytes = new byte[Math.Max(length, vertexBytes.Length * 2)];
        return vertexBytes.AsSpan(0, length);
    }
    static void WriteVertex(Span<byte> bytes, int index, Vector3 position, uint color, Vector2 texture, Vector3 normal)
    {
        var vertex = bytes.Slice(index * VertexStride, VertexStride);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[0..], position.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[4..], position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[8..], position.Z);
        BinaryPrimitives.WriteUInt32LittleEndian(vertex[12..], color);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[16..], texture.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[20..], texture.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[24..], normal.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[28..], normal.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[32..], normal.Z);
    }
    void DrawQuad(uint header, ReadOnlySpan<T6FxGeometry.Vertex> vertices, bool foreground, ViewInputs inputs)
    {
        using var profile = T6Profile.Scope(T6ProfileScopes.FxDrawPackAndPublish);
        var material = Material(header); if (material is null) return;
        var bytes = VertexBuffer(vertices.Length);
        for (int i = 0; i < vertices.Length; ++i)
            WriteVertex(bytes, i, vertices[i].Position, vertices[i].Color, vertices[i].Texture, vertices[i].Normal);
        PublishDraw(material, vertices.Length, T6FxGeometry.SpriteIndices, foreground, inputs);
    }
    void DrawTrail(uint header, ReadOnlySpan<T6FxTrailGeometry.Vertex> vertices, ReadOnlyMemory<uint> indices, bool foreground, ViewInputs inputs)
    {
        if (vertices.IsEmpty || indices.IsEmpty) return;
        using var profile = T6Profile.Scope(T6ProfileScopes.FxDrawPackAndPublish);
        var material = Material(header); if (material is null) return;
        var bytes = VertexBuffer(vertices.Length);
        for (int i = 0; i < vertices.Length; ++i)
            WriteVertex(bytes, i, vertices[i].Position, vertices[i].Color, vertices[i].UV, vertices[i].Normal);
        PublishDraw(material, vertices.Length, indices, foreground, inputs);
    }
    // Publishes the vertices packed into vertexBytes through every pass of the material.
    void PublishDraw(T6FxMaterials.Material material, int vertexCount, ReadOnlyMemory<uint> indices, bool foreground, ViewInputs inputs)
    {
        var vertices = vertexBytes.AsMemory(0, vertexCount * VertexStride);
        foreach (var pass in material.Passes)
        {
            using var publishProfile = T6Profile.Scope(T6ProfileScopes.FxDrawCreate);
            var captured = publisher.Capture(material, pass, inputs.Constants, VertexStride, Attributes, inputs.DepthProfile);
            if (traceMaterial is not null && material.Name.Contains(traceMaterial, StringComparison.OrdinalIgnoreCase) && tracedPrograms.Add(material.Name))
                log($"T6 FX trace program '{material.Name}' external={publisher.LastProgramExternal} floatZ={captured.FloatZBinding} loadBits 0x{pass.LoadBits0:x8}/0x{pass.LoadBits1:x} vertices {vertexCount} indices {indices.Length} foreground {foreground}");
            var description = T6FxSceneMaterials.Draw(captured, vertices, indices,
                foreground ? WorldIndexedComposition.Foreground : WorldIndexedComposition.WorldTransparency, inputs.FloatZ);
            if (drawCursor < draws.Count) draws[drawCursor].Update(description);
            else draws.Add(world.AddIndexedDraw(description));
            ++drawCursor;
        }
    }
    void Report(Exception error) { if (rejected.Add(error.Message)) log("T6 FX blocked: " + error.Message); }
    void RetireDraws() => RetireDrawsFrom(0);
    // Retires the handles from index `keep` on; the first `keep` stay published.
    void RetireDrawsFrom(int keep)
    {
        if (draws.Count <= keep) return;
        using var profile = T6Profile.Scope(T6ProfileScopes.FxDrawRetire);
        while (draws.Count > keep) { draws[^1].Dispose(); draws.RemoveAt(draws.Count - 1); }
    }
    void Reset()
    {
        scriptFx?.Clear();
        RetireDraws(); models.Clear(); runtime.Clear(); motion.Clear(); fired.Clear(); foreground.Clear(); admission.Clear();
        admissionRows.Clear(); admissionRow = null;
        effectOcclusion.Clear(); Marks.Reset(); ClearMarkMaterials(); CloudPackets = [];
        lights.Update(new(0, [], []), []);
        SwapVisState?.Invoke();
        SmokeGrenades.ResetRegistration();
        counters.Right = counters.Left = 0; lastTime = int.MinValue;
    }
    public void Dispose()
    {
        if (disposed) return; retiring = true;
        scriptFx?.Unbind(); scriptFx = null;
        RetireDraws(); ClearMarkMaterials(); floatZProducer.Dispose(); models.Dispose(); lights.Dispose(); publisher.Dispose(); runtime.Clear(); motion.Clear(); motion.TraceSource = null; collision.Dispose();
        events.Fired -= OnFire; events.ResetOccurred -= Reset; fired.Clear(); foreground.Clear(); disposed = true;
    }
}
