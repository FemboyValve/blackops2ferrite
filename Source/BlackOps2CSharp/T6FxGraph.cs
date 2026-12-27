using System.Numerics;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Own the decoded graph before any effect is started. A frame never dereferences
// mutable server memory or a zone allocation whose provider has already unloaded.
internal sealed class T6FxGraph
{
    internal sealed record Trail(int ScrollTime, int RepeatDistance, int SplitDistance,
        TrailVertex[] Vertices, ushort[] Indices);
    internal sealed record SpotLight(float FovInnerFraction, float StartRadius, float EndRadius);
    internal readonly record struct TrailVertex(Vector2 Position, Vector2 Normal, float TextureCoordinate);
    internal sealed record Element(int Index, uint Flags, byte Type, byte SortOrder, byte LightingFraction,
        IntRange Spawn, IntRange Delay, IntRange Life, FloatRange SpawnRange, FloatRange FadeIn, FloatRange FadeOut,
        FloatRange[] SpawnOrigin, FloatRange OffsetRadius, FloatRange OffsetHeight, FloatRange[] SpawnAngles,
        FloatRange[] AngularVelocity, FloatRange InitialRotation, uint RotationAxis, FloatRange Gravity,
        FloatRange Reflection, Atlas Atlas, float WindInfluence, byte VelocityIntervals, byte VisualIntervals,
        VelocitySample[] Velocities, VisualSample[] Visuals, uint[] AssetVisuals, FloatRange EmitDistance,
        FloatRange EmitVariance, uint OnImpact, uint OnDeath, uint Emitted, uint Attached,
        ushort AlphaFadeTime, ushort MaxWindStrength, ushort WindInterval, ushort WindLife,
        Vector2 Pivot, Vector2 BillboardWidths, string SpawnSound, Trail? Trail)
    {
        // Type10 visuals are alias C strings, not material/zone capabilities.
        internal string[] SoundVisuals { get; init; } = [];
        internal Vector3 CollisionMins { get; init; }
        internal Vector3 CollisionMaxs { get; init; }
        /// <summary>spawnFrustumCullRadius: FX_CullElemForSpawn's sphere for flags 4.</summary>
        internal float SpawnFrustumCullRadius { get; init; }
        /// <summary>Type9 extended FxSpotLightDef (fovInnerFraction, startRadius, endRadius).</summary>
        internal SpotLight? SpotLightDef { get; init; }
    }
    internal sealed record Effect(uint Header, string Name, ushort Flags, byte Priority, int LoopingCount,
        int OneShotCount, int EmissionCount, int LoopingLife, int NonLoopingLife,
        FloatRange OcclusionSize, int OcclusionFadeIn, int OcclusionFadeOut, Element[] Elements);

    readonly Dictionary<uint, Effect> effects = [];
    internal Effect this[uint header] => effects[header];
    internal IReadOnlyDictionary<uint, Effect> Effects => effects;

    // The captured graph never changes after Capture, so whether a definition can spawn an FX_ELEM_BLOCK_SIGHT element is a
    // property of the definition. Only the answer for a root (empty visited set) is exact, so only that is remembered.
    readonly Dictionary<uint, bool> affectsGameplay = [];
    /// <summary>The definition <paramref name="header"/>, or an effect it spawns (on death, impact, emission, runner), holds an
    /// FX_ELEM_BLOCK_SIGHT element (elemDef flags 0x2000): the producers of the FX visibility blockers (FX_AddVisBlocker).
    /// Remembered per definition; a definition outside the graph throws and is not remembered.</summary>
    internal bool AffectsGameplay(uint header)
    {
        if (affectsGameplay.TryGetValue(header, out bool known)) return known;
        bool result = AffectsGameplay(header, new HashSet<uint>());
        affectsGameplay.Add(header, result);
        return result;
    }
    bool AffectsGameplay(uint header, HashSet<uint> path)
    {
        if (!path.Add(header)) return false;
        foreach (var element in this[header].Elements)
        {
            if ((element.Flags & 0x2000) != 0) return true;
            if (element.OnDeath != 0 && AffectsGameplay(element.OnDeath, path)) return true;
            if (element.OnImpact != 0 && AffectsGameplay(element.OnImpact, path)) return true;
            if (element.Emitted != 0 && AffectsGameplay(element.Emitted, path)) return true;
            if (element.Type == 12)
                foreach (uint child in element.AssetVisuals)
                    if (child != 0 && AffectsGameplay(child, path)) return true;
        }
        return false;
    }

    internal static T6FxGraph Capture(XMemory memory, params uint[] roots)
    {
        var graph = new T6FxGraph();
        var visiting = new HashSet<uint>();
        FloatRange Range(uint p) => new(memory.F32(p), memory.F32(p + 4));
        IntRange Integer(uint p) => new(memory.I32(p), memory.I32(p + 4));
        Vector2 Vec2(uint p) => new(memory.F32(p), memory.F32(p + 4));
        Vector3 Vec3(uint p) => new(memory.F32(p), memory.F32(p + 4), memory.F32(p + 8));
        VectorRange VecRange(uint p) => new(Vec3(p), Vec3(p + 12));
        VelocityFrame VelFrame(uint p) => new(VecRange(p), VecRange(p + 24));
        Visual Vis(uint p) => new(memory.U32(p), memory.F32(p + 4), memory.F32(p + 8), Vec2(p + 12), memory.F32(p + 20));
        FloatRange[] Ranges(uint p) => [Range(p), Range(p + 8), Range(p + 16)];
        string Name(uint p) => p == 0 ? "" : memory.CString(memory.U32(p));
        void Read(uint header)
        {
            if (header == 0 || graph.effects.ContainsKey(header) || !visiting.Add(header)) return;
            int loops = memory.I16(header + L.FxEffectDef.elemDefCountLooping);
            int shots = memory.I16(header + L.FxEffectDef.elemDefCountOneShot);
            int emissions = memory.I16(header + L.FxEffectDef.elemDefCountEmission);
            int count = checked(loops + shots + emissions);
            if (loops < 0 || shots < 0 || emissions < 0 || count > 256)
                throw new InvalidDataException($"FX {Name(header)} has invalid 8-bit element indices.");
            uint first = memory.U32(header + L.FxEffectDef.field9_0x1c);
            if (count != 0 && first == 0) throw new InvalidDataException($"FX {Name(header)} is missing its element table.");
            var elements = new Element[count];
            for (int i = 0; i < count; ++i)
            {
                uint p = first + (uint)(i * L.FxElemDef.Size);
                byte type = memory.U8(p + L.FxElemDef.elemType);
                int visuals = memory.U8(p + L.FxElemDef.visualCount);
                uint visualBase = type != 11 && visuals < 2 ? p + L.FxElemDef.visuals : memory.U32(p + L.FxElemDef.visuals);
                var assets = new uint[type == 11 ? visuals * 2 : visuals];
                if (type != 8)
                    for (int v = 0; v < assets.Length; ++v) assets[v] = memory.U32(visualBase + (uint)(v * 4));
                byte velIntervals = memory.U8(p + L.FxElemDef.velIntervalCount);
                byte visIntervals = memory.U8(p + L.FxElemDef.visStateIntervalCount);
                uint velBase = memory.U32(p + L.FxElemDef.velSamples), visBase = memory.U32(p + L.FxElemDef.visSamples);
                var velocity = velBase == 0 ? [] : new VelocitySample[velIntervals + 1];
                var appearance = visBase == 0 ? [] : new VisualSample[visIntervals + 1];
                for (int v = 0; v < velocity.Length; ++v)
                    velocity[v] = new(VelFrame(velBase + (uint)(v * 96)), VelFrame(velBase + (uint)(v * 96 + 48)));
                for (int v = 0; v < appearance.Length; ++v)
                    appearance[v] = new(Vis(visBase + (uint)(v * 48)), Vis(visBase + (uint)(v * 48 + 24)));
                Trail? trail = null;
                if (type == 5)
                {
                    uint t = memory.U32(p + L.FxElemDef.extended);
                    if (t == 0) throw new InvalidDataException("Authored trail has no extended definition.");
                    int vertexCount = memory.I32(t + L.FxTrailDef.vertCount), indexCount = memory.I32(t + L.FxTrailDef.indCount);
                    if (vertexCount < 0 || vertexCount > ushort.MaxValue || indexCount < 0 || indexCount > 0x100000)
                        throw new InvalidDataException("Invalid authored trail topology.");
                    uint vp = memory.U32(t + L.FxTrailDef.field4_0x10), ip = memory.U32(t + L.FxTrailDef.field6_0x18);
                    var vertices = new TrailVertex[vertexCount]; var indices = new ushort[indexCount];
                    for (int v = 0; v < vertexCount; ++v)
                    {
                        uint q = vp + (uint)(v * L.FxTrailVertex.Size);
                        vertices[v] = new(Vec2(q), Vec2(q + 8), memory.F32(q + 16));
                    }
                    for (int v = 0; v < indexCount; ++v)
                    {
                        indices[v] = memory.U16(ip + (uint)(v * 2));
                        if (indices[v] >= vertexCount * 2) throw new InvalidDataException("Trail index exceeds the authored adjacent-ring topology.");
                    }
                    trail = new(memory.I32(t), memory.I32(t + 4), memory.I32(t + 8), vertices, indices);
                }
                SpotLight? spotLight = null;
                if (type == 9)
                {
                    uint s = memory.U32(p + L.FxElemDef.extended);
                    if (s != 0)
                        spotLight = new(memory.F32(s + L.FxSpotLightDef.fovInnerFraction),
                            memory.F32(s + L.FxSpotLightDef.startRadius),
                            memory.F32(s + L.FxSpotLightDef.endRadius));
                }
                uint a = p + L.FxElemDef.atlas;
                uint sound = memory.U32(p + L.FxElemDef.spawnSound);
                elements[i] = new(i, memory.U32(p), type, memory.U8(p + L.FxElemDef.sortOrder), memory.U8(p + L.FxElemDef.lightingFrac),
                    Integer(p + L.FxElemDef.spawn), Integer(p + L.FxElemDef.spawnDelayMsec), Integer(p + L.FxElemDef.lifeSpanMsec),
                    Range(p + L.FxElemDef.spawnRange), Range(p + L.FxElemDef.fadeInRange), Range(p + L.FxElemDef.fadeOutRange),
                    Ranges(p + L.FxElemDef.spawnOrigin), Range(p + L.FxElemDef.spawnOffsetRadius), Range(p + L.FxElemDef.spawnOffsetHeight),
                    Ranges(p + L.FxElemDef.spawnAngles), Ranges(p + L.FxElemDef.angularVelocity), Range(p + L.FxElemDef.initialRotation),
                    memory.U32(p + L.FxElemDef.rotationAxis), Range(p + L.FxElemDef.gravity), Range(p + L.FxElemDef.reflectionFactor),
                    new(memory.U8(a), memory.U8(a + 1), memory.U8(a + 2), memory.U8(a + 3), memory.U8(a + 4), memory.U8(a + 5), memory.U16(a + 6)),
                    memory.F32(p + L.FxElemDef.windInfluence), velIntervals, visIntervals, velocity, appearance, assets,
                    Range(p + L.FxElemDef.emitDist), Range(p + L.FxElemDef.emitDistVariance), memory.U32(p + L.FxElemDef.effectOnImpact),
                    memory.U32(p + L.FxElemDef.effectOnDeath), memory.U32(p + L.FxElemDef.effectEmitted), memory.U32(p + L.FxElemDef.effectAttached),
                    memory.U16(p + L.FxElemDef.alphaFadeTimeMsec), memory.U16(p + L.FxElemDef.maxWindStrength),
                    memory.U16(p + L.FxElemDef.spawnIntervalAtMaxWind), memory.U16(p + L.FxElemDef.lifespanAtMaxWind),
                    Vec2(p + L.FxElemDef.billboardPivot), Vec2(p + L.FxElemDef.u), sound == 0 ? "" : memory.CString(sound), trail)
                {
                    CollisionMins = Vec3(p + L.FxElemDef.collMins),
                    CollisionMaxs = Vec3(p + L.FxElemDef.collMaxs),
                    SpawnFrustumCullRadius = memory.F32(p + L.FxElemDef.spawnFrustumCullRadius),
                    SpotLightDef = spotLight,
                    SoundVisuals = type == 10 ? assets.Select(alias => alias == 0
                        ? throw new InvalidDataException("Sound FX visual has no authored alias string.")
                        : memory.CString(alias)).ToArray() : [],
                };
            }
            graph.effects.Add(header, new(header, Name(header), memory.U16(header + L.FxEffectDef.flags), memory.U8(header + L.FxEffectDef.efPriority),
                loops, shots, emissions, memory.I32(header + L.FxEffectDef.msecLoopingLife), memory.I32(header + L.FxEffectDef.msecNonLoopingLife),
                Range(header + L.FxEffectDef.occlusionQueryScaleRange), memory.I32(header + L.FxEffectDef.occlusionQueryFadeIn),
                memory.I32(header + L.FxEffectDef.occlusionQueryFadeOut), elements));
            visiting.Remove(header);
            foreach (var elem in elements)
            {
                Read(elem.OnImpact); Read(elem.OnDeath); Read(elem.Emitted); Read(elem.Attached);
                if (elem.Type == 12) foreach (uint child in elem.AssetVisuals) Read(child);
            }
        }
        foreach (uint root in roots) Read(root);
        return graph;
    }
}
