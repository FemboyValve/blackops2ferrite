using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Client-owned scheduling state. This is deliberately independent of the game
// server and renderer: graph storage is captured before play and publication
// contains owned immutable values, never an FxElem or mutable zone pointer.
internal sealed class T6FxRuntime
{
    internal readonly record struct ElementFrame(int Effect, uint Header, int Definition, byte Sequence,
        int Begin, int Life, int Seed, Frame SpawnFrame, Frame EffectSpawnFrame, Frame CurrentFrame, Vector3 Origin)
    {
        // The emission frame must survive delayed spawns. Particle origin and
        // FX effect-frame origin are distinct source fields.
        internal Frame PlayedFrame { get; init; }
        /// <summary>FX_ElemSpawnVisBits' main-camera bit: the element was not culled for spawn against the camera
        /// of its spawn (<see cref="CullElemForSpawn"/>); the draw loops read it (a culled element lives, unseen).</summary>
        internal bool MainCameraVisible { get; init; } = true;
        /// <summary>The owning effect's effect->lightGridColor (rgb), fixed at FX_SpawnEffect; see
        /// <see cref="AverageLightingAtPoint"/>.</summary>
        internal Vector3? LightGridColor { get; init; }
        /// <summary>The slot of the element's retained motion state in its <see cref="T6FxMotion"/> (0: none yet). A cache of the
        /// identity (<see cref="Effect"/>, <see cref="Definition"/>, <see cref="Sequence"/>, <see cref="Begin"/>), never a part of it.</summary>
        internal int MotionHandle { get; init; }
    }
    internal readonly record struct TrailRing(byte Sequence, int Begin, int Life, int UpdateLife, int Seed,
        float Distance, Vector3 Origin, sbyte RX, sbyte RY, sbyte RZ, sbyte UX, sbyte UY, sbyte UZ);
    /// <summary>One trail of a <see cref="Publication"/>. Valid for the same period as the publication that
    /// returned it: an unchanged trail republishes the same instance, a changed one alternates between two
    /// per-trail ring buffers.</summary>
    internal sealed record TrailFrame(int Effect, uint Header, int Definition,
        T6FxGraph.Trail Topology, IReadOnlyList<TrailRing> Rings)
    {
        /// <summary>The owning effect's effect->lightGridColor (rgb), fixed at FX_SpawnEffect.</summary>
        internal Vector3? LightGridColor { get; init; }
    }
    /// <summary>The draw state of one <c>Update</c>. Publications are pooled so steady-state Update allocates
    /// nothing. A publication (its Time, Elements, Trails, every TrailFrame and ring list) is valid from the
    /// Update that returned it until the SECOND following Update call on the same runtime, counting nested
    /// Update calls made from callbacks: a consumer may hold the previous publication across one further
    /// Update, never longer. After that the storage is rewritten in place, so a consumer needing older data
    /// must copy it (Elements.ToArray(), Rings.ToArray()) first. A live publication is never modified and its
    /// lists must not be written. Storage is two element buffers, two trail arrays, two ring buffers per
    /// trail and two Publication objects, so the latest and the previous publication never alias a buffer
    /// that is being rewritten. Production consumers (motion retain, light and model scenes, scene publish,
    /// probes) read a publication only within the frame that produced it.</summary>
    internal sealed class Publication(int time, IReadOnlyList<ElementFrame> elements, IReadOnlyList<TrailFrame> trails)
    {
        internal int Time { get; private set; } = time;
        internal IReadOnlyList<ElementFrame> Elements { get; private set; } = elements;
        internal IReadOnlyList<TrailFrame> Trails { get; private set; } = trails;
        /// <summary><see cref="Elements"/> as a span: the per-frame readers walk thousands of 200-byte frames, and the list interface copies
        /// every frame out through a virtual indexer (or an iterator object). Valid exactly as long as the publication.</summary>
        internal ReadOnlySpan<ElementFrame> ElementSpan => Elements switch
        {
            FxList<ElementFrame> list => list.Span,
            List<ElementFrame> list => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list),
            ElementFrame[] array => array,
            var other => other.ToArray(),
        };
        internal void Set(int time, IReadOnlyList<ElementFrame> elements, IReadOnlyList<TrailFrame> trails)
        { Time = time; Elements = elements; Trails = trails; }
    }

    // Reusable read-only list: Set overwrites the contents in place.
    sealed class FxList<T> : IReadOnlyList<T>
    {
        T[] items = [];
        int count;
        public int Count => count;
        public T this[int index] => (uint)index < (uint)count ? items[index] : throw new ArgumentOutOfRangeException(nameof(index));
        internal ReadOnlySpan<T> Span => items.AsSpan(0, count);
        internal void Set(ReadOnlySpan<T> source)
        {
            if (items.Length < source.Length) items = new T[Math.Max(source.Length, items.Length * 2)];
            else if (count > source.Length) Array.Clear(items, source.Length, count - source.Length); // drop stale references
            source.CopyTo(items);
            count = source.Length;
        }
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < count; ++i) yield return items[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    // Two buffers written alternately, only when the content changed: the latest is never the one rewritten.
    sealed class FxStorage<T>
    {
        readonly FxList<T>[] buffers = [new(), new()];
        int index = 1;
        bool valid;
        internal FxList<T>? Latest => valid ? buffers[index] : null;
        internal FxList<T> Write(ReadOnlySpan<T> items)
        {
            index = 1 - index; buffers[index].Set(items); valid = true;
            return buffers[index];
        }
        internal void Invalidate() => valid = false;
    }

    sealed class Effect
    {
        internal required int Id, Owner, Begin, Last;
        internal required ushort Seed;
        internal required T6FxGraph.Effect Definition;
        internal required Frame Spawn, Current, Previous;
        internal Bolt Bolt;
        internal T6FxBoltLifecycle.Binding? Binding;
        internal bool CallerReferenceReleased, Detached;
        internal bool Terminal, RewindExcluded;
        internal float Distance;
        internal bool Emitting = true;
        /// <summary>effect->lightGridColor (rgb; retail's w is 1 here and 0 when unlit, never read for colour).</summary>
        internal Vector3? LightGridColor;
        internal readonly List<Element> Elements = [];
        internal readonly Dictionary<int, TrailState> Trails = [];
    }
    sealed class Element
    {
        internal required T6FxGraph.Element Definition;
        internal required int Begin, Life, Seed;
        internal required byte Sequence;
        internal required Frame Spawn;
        internal required Frame Played;
        internal int Attached;
        /// <summary>The element's retained motion state once its first update created it; trusted only while
        /// <see cref="T6FxMotion.Matches"/> says it is still registered for this particle.</summary>
        internal T6FxCollision.State? MotionState;
        internal bool MainCameraVisible = true;
        /// <summary>FX_ProcessEmitting (0055f1df..0055f5de): quantized residual distance byte [0..255] in units of maxEmitDist/256.</summary>
        internal byte EmitResidual;
        internal Vector3 LastOrigin;
        /// <summary>Per-update parallel motion precomputation tag; valid only for the matching batch id.</summary>
        internal int MotionBatchId;
        internal int MotionBatchSlot;
    }
    sealed class TrailState
    {
        internal required T6FxGraph.Element Definition;
        internal byte Sequence;
        internal readonly List<TrailRing> Rings = [];
        // Two published copies of Rings, written alternately and only when the
        // content changed, so an unchanged trail republishes the same TrailFrame.
        internal readonly FxList<TrailRing>[] RingBuffers = [new(), new()];
        internal readonly TrailFrame?[] Frames = new TrailFrame?[2];
        internal int Latest = -1;
    }
    readonly T6FxGraph graph;
    readonly Func<int> random;
    // Retail position/collision integration is supplied by its owner. A absent
    // collision implementation must not silently turn authored particles into
    // generic constant-velocity particles.
    readonly Func<ElementFrame, int, Vector3> position;
    readonly T6FxMotion? motion;
    readonly Dictionary<int, Effect> effects = [];
    struct MotionWorkItem
    {
        internal Element Element;
        internal T6FxGraph.Element Definition;
        internal Frame EffectSpawn;
        internal Frame Current;
        internal int Begin;
        internal int Life;
        internal int Seed;
        internal int StateTime;
        internal T6FxCollision.State State;
    }
    struct MotionWorkResult
    {
        internal Vector3 World;
        internal Vector3 NextLocal;
        internal Vector3 NextBaseVelocity;
    }
    sealed class MotionBatch
    {
        internal MotionWorkItem[] Work = [];
        internal MotionWorkResult[] Results = [];
        internal int Count;
        internal void Add(in MotionWorkItem item, int batchId)
        {
            int slot = Count++;
            if (slot >= Work.Length)
                Array.Resize(ref Work, Math.Max(slot + 1, Math.Max(64, Work.Length * 2)));
            Work[slot] = item;
            item.Element.MotionBatchId = batchId;
            item.Element.MotionBatchSlot = slot;
        }
        internal void Clear()
        {
            if (Count != 0)
            {
                Array.Clear(Work, 0, Count);
                Count = 0;
            }
        }
    }
    // Unpublished scratch is reused. Publication storage is double-buffered (see
    // Publication for the validity contract). A callback that re-enters Update
    // borrows a different scratch workspace.
    sealed class UpdateScratch
    {
        internal readonly List<Effect> Effects = [];
        internal readonly List<Element> Elements = [];
        internal readonly List<ElementFrame> Draws = [];
        internal readonly List<TrailFrame> Trails = [];
        internal readonly List<(uint Header, int Begin, Frame Frame, Bolt Bolt, int Owner, T6FxBoltLifecycle.Binding? Binding)> Children = [];
        internal readonly MotionBatch GlobalMotion = new();
        internal readonly MotionBatch EffectMotion = new();
        internal void Clear()
        { Effects.Clear(); Elements.Clear(); Draws.Clear(); Trails.Clear(); Children.Clear(); GlobalMotion.Clear(); EffectMotion.Clear(); }
    }
    int motionBatchSequence;
    internal int ParallelMotionThreshold { get; set; } = 64;
    readonly Stack<UpdateScratch> updateScratch = [];
    readonly List<Effect> collectionScratch = [];
    // Consumers read a publication within the frame that produced it; the
    // nested-Update case holds two at once. Two alternating buffers therefore
    // suffice: storage is reused while byte-identical to the latest publication,
    // and a changed frame overwrites the older buffer, never the latest.
    readonly FxStorage<ElementFrame> publishedElements = new();
    readonly FxStorage<TrailFrame> publishedTrails = new();
    readonly Publication[] publications = [new(0, [], []), new(0, [], [])];
    int publicationIndex;
    // Looping/split emit callbacks are cached once; their per-call operands are
    // set immediately before each Loop/SplitTrail call (neither can re-enter
    // Update, which is the only other writer).
    readonly Action<Spawn> emitElementSpawn, emitRingSpawn;
    Effect? emitEffect;
    T6FxGraph.Element? emitDefinition;
    TrailState? emitTrail;
    int nextId;
    internal readonly T6FxSoundActions SoundActions = new();
    /// <summary>FX_CreateImpactMarkInternal (00553b00 / fx_system.cpp:1816): invoked when a Type11 decal element spawns.</summary>
    internal Action<T6FxMarkProducer.Request>? SpawnMark { get; set; }
    // Returns the actual current bone/root frame and temporal bit. Unavailable
    // is a source lifecycle input, never permission to reuse yesterday's pose.
    internal Func<T6FxBoltLifecycle.Binding, int, T6FxBoltLifecycle.Sample>? ResolveBolt;
    // The integration owner must retire cached per-particle motion before a
    // surviving effect reuses the same identity/seed at an earlier timestamp.
    internal Action<IReadOnlyCollection<int>>? ResetMotionForRewind;
    internal float WindMagnitude;
    internal int ActiveEffects => effects.Count;

    /// <summary>NOT RETAIL, diagnostics (T6ClientStateHash): the live effects and the latest publication folded into one 64-bit
    /// word. Per-effect words are summed, so the dictionary's enumeration order does not matter; the published element frames
    /// are folded in publication order. Allocation free. <paramref name="elements"/> is the latest publication's element count.</summary>
    internal ulong StateHash(out int elements)
    {
        ulong sum = 0;
        foreach (var effect in effects.Values)
        {
            ulong x = T6ClientStateHash.Mix(0, effect.Id);
            x = T6ClientStateHash.Mix(x, (uint)effect.Seed);
            x = T6ClientStateHash.Mix(x, effect.Elements.Count);
            sum += T6ClientStateHash.Mix(x, effect.Trails.Count);
        }
        ulong h = T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, effects.Count), sum);
        var latest = publications[publicationIndex];
        var span = latest.ElementSpan;
        h = T6ClientStateHash.Mix(T6ClientStateHash.Mix(h, latest.Time), span.Length);
        foreach (ref readonly var frame in span)
        {
            h = T6ClientStateHash.Mix(h, frame.Effect);
            h = T6ClientStateHash.Mix(h, frame.Header);
            h = T6ClientStateHash.Mix(h, frame.Definition);
            h = T6ClientStateHash.Mix(h, (uint)frame.Sequence);
            h = T6ClientStateHash.Mix(h, frame.Begin);
            h = T6ClientStateHash.Mix(h, frame.Life);
            h = T6ClientStateHash.Mix(h, frame.Seed);
            h = T6ClientStateHash.Mix(h, frame.Origin);
        }
        elements = span.Length;
        return T6ClientStateHash.Mix(h, latest.Trails.Count);
    }
    internal bool LastElementStorageReused { get; private set; }
    internal bool LastTrailStorageReused { get; private set; }

    internal T6FxRuntime(T6FxGraph graph, Func<int> random, Func<ElementFrame, int, Vector3> position)
    {
        this.graph = graph; this.random = random; this.position = position;
        emitElementSpawn = spawn => SpawnElement(emitEffect!, emitDefinition!, spawn);
        emitRingSpawn = spawn => AddRing(emitEffect!, emitTrail!, spawn.Frame, spawn.Played, spawn.Distance);
        motion = position.Target as T6FxMotion;
        if (motion is not null)
        {
            var observer = motion.Impact;
            motion.Impact = (frame, hit) =>
            {
                if (!effects.TryGetValue(frame.Effect, out var parent))
                    throw new InvalidOperationException("Collision impact lost its owning effect.");
                Vector3 up = T6FxMotion.Perpendicular(hit.Normal);
                Vector3 right = Vector3.Cross(up, hit.Normal);
                AddPending((hit.Effect, hit.Time, new(hit.Position,
                    AxisRotation(new(hit.Position, hit.Normal, right, up))), Bolt.None, parent.Owner, null));
                observer?.Invoke(frame, hit);
            };
        }
    }

    // FX_ProcessEmitting (0055f1df..0055f5de, source_part56.cpp:1463-1564): emits child effects along
    // posBegin..posEnd according to emitDist + emitDistVariance and returns the quantized residual byte [0..255].
    byte ProcessEmitting(Effect effect, Element element, Vector3 posBegin, Vector3 posEnd, int updateBegin, int updateEnd)
    {
        var def = element.Definition;
        if (def.Type == 7 && (def.Flags & 0x8000000) != 0) return element.EmitResidual;
        Vector3 delta = posEnd - posBegin;
        float dist = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z);
        if (dist == 0f) return element.EmitResidual;
        float invLen = 1f / (0f <= -dist ? 1f : dist);
        Vector3 dir = new(delta.X * invLen, delta.Y * invLen, delta.Z * invLen);
        float baseDist = T6FxRandom.Float(element.Seed + 20) * def.EmitDistance.Amplitude
            + def.EmitDistance.Base + def.EmitVariance.Base;
        float maxDist = def.EmitVariance.Amplitude + baseDist;
        if (!(maxDist > 0f)) return element.EmitResidual;
        float lastEmit = T6FxGeometry.Negative((float)element.EmitResidual * maxDist * BitConverter.UInt32BitsToSingle(0x3b800000u));
        float nextEmit = (float)(random() & 0x7fff) * BitConverter.UInt32BitsToSingle(0x38000000u) * def.EmitVariance.Amplitude + baseDist + lastEmit;
        if (nextEmit <= dist)
        {
            float invDist = 1f / dist;
            Vector3 perp = T6FxMotion.Perpendicular(dir);
            Vector3 axis2 = Vector3.Cross(dir, perp);
            int emitted = 0;
            do
            {
                if (nextEmit < 0f) nextEmit = 0f;
                float frac = invDist * nextEmit;
                int emitTime = updateBegin + (int)MathF.Floor((updateEnd - updateBegin) * frac);
                Vector3 emitPos = new((posEnd.X - posBegin.X) * frac + posBegin.X,
                    (posEnd.Y - posBegin.Y) * frac + posBegin.Y,
                    (posEnd.Z - posBegin.Z) * frac + posBegin.Z);
                AddPending((def.Emitted, emitTime, new Frame(emitPos, AxisRotation(new(emitPos, dir, perp, axis2))),
                    Bolt.None, effect.Owner, null));
                lastEmit = nextEmit;
                float step = (float)(random() & 0x7fff) * BitConverter.UInt32BitsToSingle(0x38000000u) * def.EmitVariance.Amplitude + baseDist;
                if (!(step > 0f)) break;
                nextEmit += step;
            } while (nextEmit <= dist && ++emitted < 256);
        }
        float residual = ((dist - lastEmit) * 256f) / maxDist;
        return (byte)Math.Clamp((int)MathF.Floor(residual + 0.5f), 0, 255);
    }

    static Quaternion AxisRotation(Orientation orientation)
    {
        Span<float> axis = stackalloc float[9] { orientation.Forward.X, orientation.Forward.Y, orientation.Forward.Z,
            orientation.Right.X, orientation.Right.Y, orientation.Right.Z, orientation.Up.X, orientation.Up.Y, orientation.Up.Z };
        Span<float> result = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, result);
        return new(result[0], result[1], result[2], result[3]);
    }

    static Quaternion OrientationRotation(T6FxGraph.Element definition, Frame spawn, Frame current, Orientation orientation) =>
        (definition.Flags & 0x1c0) switch { 0 => Quaternion.Identity, 0x40 => spawn.Rotation,
            0x80 => current.Rotation, _ => AxisRotation(orientation) };

    internal int Play(uint header, int begin, Frame frame, Bolt bolt = default, int owner = 0, bool rewindExcluded = false,
        float primaryLightFraction = DefaultPrimaryLightFraction, int lightingOriginOffset = DefaultLightingOriginOffset)
    {
        if (bolt != default && bolt != Bolt.None)
            throw new InvalidOperationException("Bolted FX requires PlayBolted with an authored local offset and captured owner identity.");
        return PlayCore(header, begin, frame, Bolt.None, owner, null, rewindExcluded, primaryLightFraction, lightingOriginOffset);
    }

    /// <summary>FX_SpawnEffect's primaryLightFraction / lightingOriginOffset of every caller except the CSC playfx
    /// (FX_PlayOrientedEffectWithLightingParams, t6mp 00601680): DCONST 1.0f (t6mp 00c6bca8) and 0x40. All nine
    /// t6mp FX_SpawnEffect (005483c0) call sites push these two (004415f9, 00458140, 004a582a, 004ae7be, 0060031e,
    /// 0064a83a, 00656f48, 006cf582; 006016cf forwards its own two).</summary>
    internal const float DefaultPrimaryLightFraction = 1f;
    internal const int DefaultLightingOriginOffset = 0x40;

    /// <summary>R_GetAverageLightingAtPoint (client t6mp 0075b050, server 008c5160) of the level the effects play in:
    /// (point, primaryLightFraction) -> outColor. FX_SpawnEffect (t6mp 005483c0, server 00559b80) evaluates it once per
    /// effect, at spawn, for a definition with FxEffectDef flags 1. Null in a runtime that never draws (headless
    /// probes, unit fixtures): a lit definition's effects then carry no light-grid colour (null), and a drawing owner
    /// must bind it (T6ClientFxScene does).</summary>
    internal Func<Vector3, float, Vector3>? AverageLightingAtPoint { get; set; }

    /// <summary>FX_SpawnEffect (t6mp 005485c5..00548649, server 00559b80 lines "effect->lightGridColor"): a definition
    /// with flags 1 samples R_GetAverageLightingAtPoint at (origin.x, origin.y, (float)lightingOriginOffset + origin.z)
    /// with primaryLightFraction and stores (rgb, 1.0); any other definition stores 0. Never re-evaluated afterwards
    /// (no other writer of effect->lightGridColor: the effect keeps its spawn colour when it moves or is bolted).</summary>
    Vector3? SpawnLightGridColor(T6FxGraph.Effect definition, Frame frame, float primaryLightFraction, int lightingOriginOffset)
    {
        if ((definition.Flags & 1) == 0) return Vector3.Zero;
        if (AverageLightingAtPoint is not { } sample) return null;
        // 005485e7: cvtsi2ss xmm2, lightingOriginOffset; addss xmm2, origin.z.
        Vector3 point = new(frame.Origin.X, frame.Origin.Y, (float)lightingOriginOffset + frame.Origin.Z);
        return sample(point, primaryLightFraction);
    }

    internal int PlayBolted(uint header, int begin, T6FxBoltLifecycle.Binding binding, bool rewindExcluded = false)
    {
        var definition = graph[header];
        var resolver = ResolveBolt ?? throw new InvalidOperationException("Bolted FX has no DObj pose resolver.");
        bool dynEnt = binding.AttachmentKind == T6FxBoltLifecycle.Kind.DynEnt;
        if (dynEnt ? binding.Bolt.DObj != 0x7ff || binding.Bolt.Bone < 0 || binding.Bolt.Bone > ushort.MaxValue :
            binding.Bolt.DObj < 0 || binding.Bolt.DObj > 0x700 || binding.Bolt.Bone < 0 || binding.Bolt.Bone > 0x1ff)
            throw new ArgumentOutOfRangeException(nameof(binding));
        ArgumentNullException.ThrowIfNull(binding.OwnerIdentity);
        var initial = resolver(binding, begin);
        if (!initial.Available) return 0;
        if (dynEnt)
        {
            // Actual004ae720 emits flag40, DObj7ff, absolute id payload.
            // FX_SpawnEffect treats id1ff as the ordinary unattached sentinel.
            bool follow = T6FxBoltLifecycle.NeedsUpdate(definition) && binding.Bolt.Bone != 0x1ff;
            var retained = binding with { Offset = Frame.Identity, TemporalBit = 0 };
            int dynEntId = PlayCore(header, begin, initial.BoneFrame, follow ? retained.Bolt : Bolt.None,
                0, follow ? retained : null, rewindExcluded);
            ReleaseCallerReference(dynEntId);
            return dynEntId;
        }
        Frame frame = T6FxBoltLifecycle.Compose(binding.Offset, initial.BoneFrame);
        binding = binding with { TemporalBit = T6FxBoltLifecycle.TemporalBit(definition, binding.Bolt.DObj, initial.TemporalBit),
            Bolt = T6FxBoltLifecycle.NeedsUpdate(definition) ? binding.Bolt : binding.Bolt with { Bone = 0x1ff } };
        int id = PlayCore(header, begin, frame, binding.Bolt, 0, binding, rewindExcluded);
        ReleaseCallerReference(id); // FX_PlayBoltedEffectBoltRelative: status8000, DelRef once.
        return id;
    }

    internal bool ReleaseCallerReference(int id)
    {
        if (!effects.TryGetValue(id, out var effect) || effect.CallerReferenceReleased) return false;
        effect.CallerReferenceReleased = true;
        return true;
    }

    internal (Bolt Bolt, Frame Current, bool Emitting, bool Detached, bool CallerReleased)? Inspect(int id) =>
        effects.TryGetValue(id, out var effect) ? (effect.Bolt, effect.Current, effect.Emitting, effect.Detached, effect.CallerReferenceReleased) : null;

    int PlayCore(uint header, int begin, Frame frame, Bolt bolt, int owner, T6FxBoltLifecycle.Binding? binding,
        bool rewindExcluded = false, float primaryLightFraction = DefaultPrimaryLightFraction,
        int lightingOriginOffset = DefaultLightingOriginOffset)
    {
        if (!graph.Effects.TryGetValue(header, out var definition))
            throw new InvalidDataException($"FX graph {header:x8} was not captured before play.");
        if (effects.Count >= 1024) return 0; // retail active effect handle capacity
        int id = checked(++nextId);
        bool affectsGameplay = graph.AffectsGameplay(header);
        var effect = new Effect { Id = id, Owner = owner == 0 ? id : owner, Begin = begin, Last = begin,
            Seed = EffectSeed(begin, affectsGameplay, affectsGameplay ? 0 : random()), Definition = definition,
            Spawn = frame, Current = frame, Previous = frame, Bolt = bolt, Binding = binding,
            RewindExcluded = rewindExcluded, Emitting = definition.LoopingLife != 0,
            LightGridColor = SpawnLightGridColor(definition, frame, primaryLightFraction, lightingOriginOffset) };
        AddEffect(effect);
        BeginElements(effect, begin);
        return id;
    }

    // FX_BeginLooping followed by FX_TriggerOneShot. Rewind invokes these
    // against the original effect container; it never calls PlayCore again.
    void BeginElements(Effect effect, int target)
    {
        var definition = effect.Definition;
        int begin = effect.Begin;
        Frame frame = effect.Spawn;
        for (int i = 0; i < definition.LoopingCount; ++i)
        {
            var element = definition.Elements[i];
            if (element.Type == 5)
            {
                if (!effect.Trails.TryGetValue(i, out var trail))
                    effect.Trails.Add(i, trail = new TrailState { Definition = element });
                // FX_BeginLooping creates both the initial fixed ring and the
                // terminal ring; the latter follows frameNow while emitting.
                AddRing(effect, trail, frame, begin, 0);
                if (begin < target)
                    SplitTrail(element.Trail!.SplitDistance, 0, effect.Distance,
                        begin, target, frame, effect.Current,
                        spawn => AddRing(effect, trail, spawn.Frame, spawn.Played, spawn.Distance));
                AddRing(effect, trail, begin < target ? effect.Current : frame,
                    begin < target ? target : begin, 0);
            }
            else SpawnElement(effect, element, new(0, begin, frame));
        }
        for (int i = definition.LoopingCount; i < definition.LoopingCount + definition.OneShotCount; ++i)
        {
            var element = definition.Elements[i];
            if (element.Type == 5) continue;
            int count = OneShotCount(effect.Seed, element.Spawn);
            for (int sequence = 0; sequence < count; ++sequence)
                SpawnElement(effect, element, new(sequence, begin, frame));
        }
    }

    internal readonly record struct ReplayState(int Id, int Owner, int Begin, int Last, ushort Seed,
        Frame Spawn, Frame Current, Frame Previous, float Distance, bool Emitting,
        bool Terminal, bool Excluded, bool CallerReleased, int Elements, int Rings);
    internal ReplayState? InspectReplay(int id) => effects.TryGetValue(id, out var effect)
        ? new(effect.Id, effect.Owner, effect.Begin, effect.Last, effect.Seed,
            effect.Spawn, effect.Current, effect.Previous, effect.Distance, effect.Emitting,
            effect.Terminal, effect.RewindExcluded, effect.CallerReferenceReleased,
            effect.Elements.Count, RingCount(effect)) : null;
    static int RingCount(Effect effect)
    {
        int rings = 0;
        foreach (var trail in effect.Trails.Values) rings += trail.Rings.Count;
        return rings;
    }

    /// <summary>The effect is live (<see cref="InspectReplay"/> would not be null), without building the replay state.</summary>
    internal bool Contains(int id) => effects.ContainsKey(id);
    /// <summary>The owning effect id of a live effect (<see cref="ReplayState.Owner"/>), null once it is gone.</summary>
    internal int? OwnerOf(int id) => effects.TryGetValue(id, out var effect) ? effect.Owner : null;

    // The number of effects (other than the owner itself) and pending children whose Owner is a given effect id. FX_ThroughWith's
    // reference rule asks "does anything still belong to this effect?" once per effect per Update and again per effect per
    // collection pass; counting at the three places a child is created or retired makes that O(1) instead of a scan of every
    // live effect and every pending spawn (O(effects^2) per frame). All mutation goes through AddEffect/RemoveEffect and
    // AddPending/DrainPending/RemovePendingOwnedBy.
    readonly Dictionary<int, int> ownedReferences = [];
    void AddOwnedReference(int owner) =>
        ownedReferences[owner] = ownedReferences.TryGetValue(owner, out int count) ? count + 1 : 1;
    void ReleaseOwnedReference(int owner, int released = 1)
    {
        if (released == 0) return;
        int remaining = ownedReferences[owner] - released;
        if (remaining > 0) ownedReferences[owner] = remaining; else ownedReferences.Remove(owner);
    }
    void AddEffect(Effect effect)
    {
        effects.Add(effect.Id, effect);
        if (effect.Owner != effect.Id) AddOwnedReference(effect.Owner);
    }
    void RemoveEffect(Effect effect)
    {
        if (effects.Remove(effect.Id) && effect.Owner != effect.Id) ReleaseOwnedReference(effect.Owner);
    }
    // An effect leaves `effects` only once it has no element and no ring (HasReferences), and Update lists draws only for elements and
    // rings that remain in their effect, so an effect that has already drawn this Update can only disappear if its elements were cleared
    // behind Update's back: by RemoveAllElements (Kill, rewind) or by Clear. Update drops draws of vanished effects only then.
    int externalElementClears;
    void AddPending((uint Header, int Begin, Frame Frame, Bolt Bolt, int Owner, T6FxBoltLifecycle.Binding? Binding) child)
    {
        pending.Add(child); AddOwnedReference(child.Owner);
    }
    void RemovePendingOwnedBy(int owner) => ReleaseOwnedReference(owner, pending.RemoveAll(child => child.Owner == owner));
    /// <summary>Moves every pending spawn into <paramref name="destination"/>; they no longer reference their owner.</summary>
    void DrainPending(List<(uint Header, int Begin, Frame Frame, Bolt Bolt, int Owner, T6FxBoltLifecycle.Binding? Binding)> destination)
    {
        foreach (var child in pending) { destination.Add(child); ReleaseOwnedReference(child.Owner); }
        pending.Clear();
    }

    bool HasReferences(Effect effect)
    {
        if (!effect.CallerReferenceReleased || effect.Emitting || effect.Elements.Count != 0) return true;
        foreach (var trail in effect.Trails.Values)
            if (trail.Rings.Count != 0) return true;
        return ownedReferences.ContainsKey(effect.Id);
    }

    /// <summary>Test oracle: recounts the owned references with the scan the counters replace and compares.</summary>
    internal bool OwnedReferencesMatchScan()
    {
        var scan = new Dictionary<int, int>();
        foreach (var child in effects.Values)
            if (child.Owner != child.Id) scan[child.Owner] = scan.GetValueOrDefault(child.Owner) + 1;
        foreach (var child in pending) scan[child.Owner] = scan.GetValueOrDefault(child.Owner) + 1;
        return scan.Count == ownedReferences.Count && scan.All(entry => ownedReferences.TryGetValue(entry.Key, out int count) && count == entry.Value);
    }

    // FX_RemoveAllEffectElems keeps the effect/trail containers. Attached FX
    // becomes terminal via FX_FreeElem; removing particles emits no death FX.
    void RemoveAllElements(Effect effect)
    {
        Stop(effect.Id);
        foreach (var element in effect.Elements)
            if (element.Attached != 0 && effects.TryGetValue(element.Attached, out var attached))
                FreeAttachedEffect(attached.Id);
        effect.Elements.Clear(); ++externalElementClears;
        foreach (var trail in effect.Trails.Values) { trail.Rings.Clear(); trail.Sequence = 0; }
        RemovePendingOwnedBy(effect.Id);
    }

    // FX_ThroughWithEffect(system,effect,false): a looping effect becomes
    // rewind-excluded, Stop drops emission, and status8000/DelRef releases
    // the caller once. Through itself does not set terminal4000.
    internal void ThroughWithEffect(int id)
    {
        if (!effects.TryGetValue(id, out var effect)) return;
        if (effect.Emitting) effect.RewindExcluded = true;
        Stop(id);
        ReleaseCallerReference(id);
    }

    // FX_FreeElem marks its attached effect terminal before the Through call.
    // The caller reference here belongs to the element's attachment handle.
    internal void FreeAttachedEffect(int id)
    {
        if (!effects.TryGetValue(id, out var effect)) return;
        effect.Terminal = true;
        ThroughWithEffect(id);
    }

    // FX_RewindTo00414990: snapshot the active iteration before killing, keep
    // candidate roots alive across GC, then restart without changing identity.
    internal bool RewindTo(int target)
    {
        if (target >= time) return false;
        Effect[] active = effects.Values.Where(HasReferences).ToArray();
        var restart = new HashSet<int>();
        foreach (var effect in active)
        {
            if (effect.Begin >= target || effect.Owner != effect.Id || effect.RewindExcluded) continue;
            if (effect.Binding is { } binding && binding.Bolt.DObj != 0x7ff)
            {
                var resolver = ResolveBolt ?? throw new InvalidOperationException("FX rewind requires the captured bolt validity owner.");
                if (!resolver(binding, target).Available) continue;
            }
            restart.Add(effect.Id);
        }
        // Validate the rewind authority before mutating the clock or records.
        if (active.Any(effect => effect.Definition.Elements.Any(element => element.Type is not (5 or 10 or 12)))
            && ResetMotionForRewind is null)
            throw new InvalidOperationException("FX rewind requires the per-particle motion reset owner.");
        ResetMotionForRewind?.Invoke(Array.AsReadOnly(active.Select(effect => effect.Id).ToArray()));
        time = target;
        foreach (var effect in active) RemoveAllElements(effect);
        CollectUnreferenced(restart);
        foreach (var effect in active)
        {
            if (!restart.Contains(effect.Id)) continue;
            effect.Last = effect.Begin;
            if (effect.Terminal) continue;
            effect.Emitting = effect.Definition.LoopingLife != 0;
            BeginElements(effect, target);
        }
        CollectUnreferenced();
        return true;
    }

    void CollectUnreferenced(IReadOnlySet<int>? protectedEffects = null)
    {
        bool removed;
        do
        {
            removed = false;
            collectionScratch.Clear(); collectionScratch.AddRange(effects.Values);
            foreach (var effect in collectionScratch)
                if (!(protectedEffects?.Contains(effect.Id) ?? false) && !HasReferences(effect))
                { RemoveEffect(effect); removed = true; }
        } while (removed);
        collectionScratch.Clear();
    }

    internal void Move(int id, Frame frame)
    { if (effects.TryGetValue(id, out var effect)) effect.Current = frame; }

    internal void Stop(int id)
    {
        if (!effects.TryGetValue(id, out var effect)) return;
        // FX_StopEffect removes emission, retaining extant elements until their
        // own lifetime ends, and recursively stops the ownerEffect descendants.
        var visited = new HashSet<int>();
        void StopOwned(int current)
        {
            if (!visited.Add(current) || !effects.TryGetValue(current, out var child)) return;
            child.Emitting = false;
            foreach (var descendant in effects.Values.Where(e => e.Id != current && e.Owner == current).ToArray())
                StopOwned(descendant.Id);
        }
        StopOwned(id);
    }

    // FX_KillEffectDef walks the shared active pool, matching definition
    // identity, and invokes Kill without releasing the caller's reference.
    // Snapshot the iteration because Kill's cooperative collection may retire
    // children or another matching handle before its turn.
    internal void KillEffectDef(uint header)
    {
        foreach (int handle in effects.Values.Where(effect => effect.Definition.Header == header && HasReferences(effect))
            .Select(effect => effect.Id).ToArray()) Kill(handle);
    }
    internal bool HasActiveEffects
    {
        get
        {
            foreach (var effect in effects.Values)
                if (HasReferences(effect)) return true;
            return false;
        }
    }

    /// <summary>A live effect whose definition can spawn an FX_ELEM_BLOCK_SIGHT element (elemDef flags 0x2000): the
    /// producers of the FX visibility blockers FX_AddVisBlocker (00564640) adds while the elements draw.</summary>
    internal bool HasSightBlockingEffects
    {
        get
        {
            foreach (var effect in effects.Values)
                if (graph.AffectsGameplay(effect.Definition.Header)) return true;
            return false;
        }
    }

    internal void Kill(int id)
    {
        if (!effects.ContainsKey(id)) return;
        // RemoveAllEffectElems first recursively stops emission. Kill then
        // clears this effect and directly owned effects; no death FX is spawned.
        foreach (var effect in effects.Values.Where(e => e.Id == id || e.Owner == id).ToArray())
            RemoveAllElements(effect);
        CollectUnreferenced();
    }
    internal void Clear()
    {
        effects.Clear(); pending.Clear(); ownedReferences.Clear(); time = 0; ++externalElementClears;
        publishedElements.Invalidate(); LastElementStorageReused = false;
        publishedTrails.Invalidate(); LastTrailStorageReused = false;
    }

    float Wind(T6FxGraph.Element definition) => definition.MaxWindStrength == 0 ? 0
        : Math.Clamp(WindMagnitude / definition.MaxWindStrength, 0, 1);

    /// <summary>FX_CullElemForSpawn (00558f20) against the system's camera at spawn: true culls the element from
    /// the main camera (its spawn range and, with flags 4, its frustum sphere). Null: no camera, nothing culled.</summary>
    internal Func<uint, T6FxGraph.Element, Vector3, bool>? CullElemForSpawn { get; set; }
    void SpawnElement(Effect effect, T6FxGraph.Element definition, Spawn spawn)
    {
        int begin = Begin(effect.Seed, spawn.Sequence, spawn.Played, definition.Delay);
        int seed = Seed(effect.Seed, spawn.Sequence, begin);
        Vector3 origin = SpawnOrigin(definition, spawn.Frame, seed);
        if (definition.Type == 12)
        {
            if (definition.AssetVisuals.Length == 0) return;
            Frame child = spawn.Frame with { Origin = origin,
                Rotation = RunnerRotation(spawn.Frame, seed, (definition.Flags & 8) != 0) };
            if (definition.SpawnSound.Length != 0) SoundActions.Enqueue(definition.SpawnSound, origin);
            // FX_SpawnRunner preserves ownerEffect and the parent's bolt. Child
            // spawn is deferred to avoid recursion through cyclic authored graphs.
            // Bone1ff is the source mark-entity branch, not a root attachment
            // for the runner. ProcessCmd_SpawnEffect passes orIdentity offset.
            bool dynEnt = effect.Binding?.AttachmentKind == T6FxBoltLifecycle.Kind.DynEnt;
            // FX_SpawnRunner0055b920 explicitly drops packed mode2 ownership.
            Bolt runnerBolt = dynEnt ? Bolt.None : effect.Bolt.Bone == 0x1ff
                ? new(0x7ff, 0x1ff, effect.Bolt.DObj == 0x7ff ? 0x3ff : effect.Bolt.DObj) : effect.Bolt;
            AddPending((definition.AssetVisuals[VisualIndex(seed, definition.AssetVisuals.Length)], begin,
                child, runnerBolt, effect.Owner, runnerBolt.DObj != 0x7ff && effect.Binding is { } binding
                    ? binding with { Offset = Frame.Identity } : null));
            return;
        }
        if (definition.Type == 11)
        {
            // FX_SpawnElem (fx_system.cpp:1816-1833): Type11 decal fires once at spawn and never allocates an FxElem.
            if (T6FxMarkProducer.BloodAllowed(definition.Flags, true, true) &&
                definition.AssetVisuals.Length >= 2 && (definition.AssetVisuals.Length & 1) == 0 &&
                SpawnMark is { } spawnMark)
            {
                int markEntity = effect.Bolt.Bone == 0x1ff ? effect.Bolt.MarkEntity : 0x3ff;
                bool viewmodel = effect.Bolt.DObj >= 0x700 && effect.Bolt.DObj != 0x7ff;
                spawnMark(T6FxMarkProducer.Evaluate(definition, spawn.Frame with { Origin = origin }, seed, markEntity, viewmodel));
            }
            return;
        }
        if (definition.Type == 10)
        {
            // FX_SpawnSound returns before particle allocation. Its independent
            // bounded action survives effect retirement and is drained by audio.
            SoundActions.Spawn(definition, origin, seed);
            return;
        }
        float storedWind = (byte)(int)(Wind(definition) * 255 + .5f) / 255f;
        int life = Life(seed, definition.Life, definition.MaxWindStrength, definition.WindLife, storedWind);
        if (definition.OnImpact == 0 && definition.OnDeath == 0 && definition.Emitted == 0 && begin + life <= time) return;
        bool visible = CullElemForSpawn is null || !CullElemForSpawn(effect.Definition.Header, definition, origin);
        // FX_AllocElem: a removed particle's storage is the next particle's (the pool is only fed by the Update removal below).
        if (!elementPool.TryPop(out var element))
            element = new() { Definition = definition, Begin = begin, Life = life, Seed = seed, Sequence = (byte)spawn.Sequence,
                Spawn = spawn.Frame with { Origin = origin }, Played = spawn.Frame, LastOrigin = origin };
        else
        {
            element.Definition = definition; element.Begin = begin; element.Life = life; element.Seed = seed;
            element.Sequence = (byte)spawn.Sequence; element.Spawn = spawn.Frame with { Origin = origin }; element.Played = spawn.Frame;
            element.EmitResidual = 0; element.LastOrigin = origin;
        }
        element.MainCameraVisible = visible;
        effect.Elements.Add(element);
    }
    readonly List<(uint Header, int Begin, Frame Frame, Bolt Bolt, int Owner, T6FxBoltLifecycle.Binding? Binding)> pending = [];
    readonly Stack<Element> elementPool = [];
    int time;

    void AddRing(Effect effect, TrailState trail, Frame frame, int played, float distance)
    {
        int begin = Begin(effect.Seed, trail.Sequence, played, trail.Definition.Delay);
        int seed = Seed(effect.Seed, trail.Sequence, begin), life = Life(seed, trail.Definition.Life);
        if (trail.Definition.OnImpact == 0 && trail.Definition.OnDeath == 0 && trail.Definition.Emitted == 0 && begin + life <= time) return;
        var o = frame.Orientation;
        // FX_UpdateTrailElement passes sequence0 to SetupUpdate. Draw setup
        // uses the stored ring sequence; retain both lifespans intentionally.
        int updateLife = Life(Seed(effect.Seed, 0, begin), trail.Definition.Life);
        trail.Rings.Add(new(trail.Sequence++, begin, life, updateLife, seed, distance, SpawnOrigin(trail.Definition, frame, seed),
            CompressBasis(o.Right.X), CompressBasis(o.Right.Y), CompressBasis(o.Right.Z), CompressBasis(o.Up.X), CompressBasis(o.Up.Y), CompressBasis(o.Up.Z)));
    }

    internal Publication Update(int now)
    {
        if (now < time) throw new InvalidOperationException("FX_RewindTo must run before a backwards clock update.");
        using var profile = T6Profile.Scope(T6ProfileScopes.FxRuntimeUpdate);
        var scratch = updateScratch.Count == 0 ? new UpdateScratch() : updateScratch.Pop();
        try
        {
            time = now;
            int clearsBefore = externalElementClears;
            var draws = scratch.Draws; var trails = scratch.Trails;
            scratch.Effects.AddRange(effects.Values);
            int globalBatchId = PrepareParallelMotionGlobal(scratch, now);
            foreach (var effect in scratch.Effects)
            {
                if (!effects.ContainsKey(effect.Id)) continue;
                if (now < effect.Begin) continue;
                Frame previous = effect.Previous;
                if (effect.Binding is { } binding)
                {
                    var resolver = ResolveBolt ?? throw new InvalidOperationException("Bolted FX has no DObj pose resolver.");
                    var sample = resolver(binding, now);
                    switch (T6FxBoltLifecycle.Evaluate(effect.Definition, binding, sample))
                    {
                        case T6FxBoltLifecycle.Outcome.Follow:
                            effect.Current = binding.AttachmentKind == T6FxBoltLifecycle.Kind.DynEnt ? sample.BoneFrame :
                                T6FxBoltLifecycle.Compose(binding.Offset, sample.BoneFrame);
                            break;
                        case T6FxBoltLifecycle.Outcome.KillAndDetach:
                            Kill(effect.Id); continue;
                        case T6FxBoltLifecycle.Outcome.StopAndDetach:
                            Stop(effect.Id); effect.Bolt = Bolt.None; effect.Binding = null; effect.Detached = true;
                            break;
                    }
                }
                float distanceBegin = effect.Distance;
                effect.Distance += Vector3.Distance(previous.Origin, effect.Current.Origin);
                // FX_UpdateEffectPartial calls FX_ProcessLooping with the full
                // update end, then stops when loopingLife is strictly exceeded.
                int end = now;
                if (effect.Emitting && end > effect.Last)
                {
                    for (int i = 0; i < effect.Definition.LoopingCount; ++i)
                    {
                        var definition = effect.Definition.Elements[i];
                        if (definition.Type != 5)
                        {
                            emitEffect = effect; emitDefinition = definition;
                            Loop(definition.Spawn, effect.Begin, effect.Last, end, previous, effect.Current,
                                emitElementSpawn, definition.MaxWindStrength == 0 ? 0
                                : (int)((1 - Wind(definition)) * definition.Spawn.Base + definition.WindInterval * Wind(definition)));
                        }
                    }
                    foreach (var trail in effect.Trails.Values)
                    {
                        // FX_ProcessLooping appends split rings. The last ring is
                        // subsequently moved to frameNow by the partial update;
                        // prior rings retain their previous positions and sequences.
                        emitEffect = effect; emitTrail = trail;
                        SplitTrail(trail.Definition.Trail!.SplitDistance, distanceBegin, effect.Distance,
                            effect.Last, end, previous, effect.Current, emitRingSpawn);
                        if (trail.Rings.Count != 0)
                        {
                            var ring = trail.Rings[^1];
                            var basis = effect.Current.Orientation;
                            trail.Rings[^1] = ring with { Origin = SpawnOrigin(trail.Definition, effect.Current, ring.Seed), Distance = effect.Distance,
                                RX = CompressBasis(basis.Right.X), RY = CompressBasis(basis.Right.Y), RZ = CompressBasis(basis.Right.Z),
                                UX = CompressBasis(basis.Up.X), UY = CompressBasis(basis.Up.Y), UZ = CompressBasis(basis.Up.Z) };
                        }
                    }
                }
                if (effect.Definition.LoopingLife < now - effect.Begin) effect.Emitting = false;
                scratch.Elements.Clear(); scratch.Elements.AddRange(effect.Elements);
                MotionBatch activeBatch = scratch.GlobalMotion;
                int activeBatchId = globalBatchId;
                if (motion is not null && effect.Binding is not null && scratch.Elements.Count >= ParallelMotionThreshold)
                {
                    activeBatch = scratch.EffectMotion;
                    activeBatchId = PrepareParallelMotionEffect(scratch.EffectMotion, effect, scratch.Elements, now);
                }
                foreach (var element in scratch.Elements)
                {
                    if (element.Begin > now) continue;
                    var frame = new ElementFrame(effect.Id, effect.Definition.Header, element.Definition.Index,
                        element.Sequence, element.Begin, element.Life, element.Seed, element.Spawn, effect.Spawn, effect.Current, element.Spawn.Origin)
                        { PlayedFrame = element.Played, MainCameraVisible = element.MainCameraVisible, LightGridColor = effect.LightGridColor };
                    bool colliding = (element.Definition.Flags & 0x200) != 0;
                    if (colliding && motion is null)
                        throw new InvalidOperationException("Colliding FX requires the retained motion/lifecycle owner.");
                    int updateBegin = Math.Max(effect.Last, element.Begin);
                    int elemEnd = unchecked(element.Begin + element.Life);
                    int updateEnd = now;
                    bool remove = false;
                    // FX_UpdateElement<0> (005631f0): an emitting element truncates its final update to msecElemEnd
                    // so FX_ProcessEmitting emits along the remaining path before removal.
                    if (elemEnd <= updateEnd)
                    {
                        if (element.Definition.Emitted == 0) remove = true;
                        else
                        {
                            updateEnd = elemEnd;
                            if (elemEnd < updateBegin) updateBegin = elemEnd;
                        }
                    }
                    var motionState = element.MotionState;
                    if (motionState is null || !T6FxMotion.Matches(motionState, frame)) motionState = motion?.Find(frame);
                    Vector3 before = motion?.RetainedLocal(element.Definition, frame, motionState) ?? Vector3.Zero;
                    Vector3 origin = element.Spawn.Origin;
                    if (!remove)
                    {
                        if (motion is not null && activeBatchId != 0 && element.MotionBatchId == activeBatchId &&
                            motionState is not null && updateEnd == now &&
                            TryConsumeParallelMotion(activeBatch, element, motionState, effect.Current, out var precomputed))
                        {
                            motion.CommitPure(motionState, precomputed.World, precomputed.NextLocal, precomputed.NextBaseVelocity, updateEnd);
                            origin = precomputed.World;
                            element.MotionState = motionState;
                            remove = false;
                        }
                        else
                        {
                            origin = motion is not null ? motion.Position(element.Definition, frame, updateEnd, ref motionState) : position(frame, updateEnd);
                            element.MotionState = motionState;
                            remove = motion?.LastResult.Remove ?? false;
                        }
                        if (element.Definition.Emitted != 0)
                        {
                            Vector3 posBegin = motion is not null
                                ? T6FxMotion.Orientation(element.Definition, effect.Spawn, previous, element.Seed).Transform(before)
                                : element.LastOrigin;
                            element.EmitResidual = ProcessEmitting(effect, element, posBegin, origin, updateBegin, updateEnd);
                            element.LastOrigin = origin;
                            if (updateEnd == elemEnd) remove = true;
                        }
                        if (element.Attached == 0 && !remove && element.Definition.Attached != 0)
                        {
                            var orientation = T6FxMotion.Orientation(element.Definition, effect.Spawn, effect.Current, element.Seed);
                            var attachedFrame = new Frame(origin, OrientationRotation(element.Definition, effect.Spawn, effect.Current, orientation));
                            element.Attached = Play(element.Definition.Attached, updateBegin, attachedFrame);
                        }
                        else if (element.Attached != 0 && effects.TryGetValue(element.Attached, out var attached))
                            attached.Current = attached.Current with { Origin = origin };
                        if (updateBegin == element.Begin && element.Definition.SpawnSound.Length != 0)
                            SoundActions.Enqueue(element.Definition.SpawnSound, origin);
                        if (!remove) motion?.FinishUpdate(element.Definition, frame, before, updateEnd, motionState);
                    }
                    if (remove)
                    {
                        if (element.Definition.OnDeath != 0)
                        {
                            if (motion is null)
                                throw new InvalidOperationException("FX death requires its retained particle motion owner.");
                            var deathOrientation = T6FxMotion.Orientation(element.Definition, effect.Spawn, previous, element.Seed);
                            var deathFrame = new Frame(deathOrientation.Transform(motion.RetainedLocal(element.Definition, frame, motionState)),
                                AxisRotation(deathOrientation));
                            AddPending((element.Definition.OnDeath, updateBegin, deathFrame, Bolt.None, effect.Owner, null));
                        }
                        if (element.Attached != 0 && effects.TryGetValue(element.Attached, out var attached))
                            FreeAttachedEffect(attached.Id);
                        effect.Elements.Remove(element);
                        // Nothing reads the removed particle again: this loop has passed it, and the draws carry copies.
                        element.Attached = 0; element.MotionState = null; element.EmitResidual = 0; element.MotionBatchId = 0; elementPool.Push(element);
                        continue;
                    }
                    draws.Add(frame with { Origin = origin, MotionHandle = motionState?.Handle ?? 0 });
                }
                foreach (var trail in effect.Trails.Values)
                {
                    // FX_UpdateEffectPartialTrail retains the last expired ring
                    // preceding live rings so the adjacent-ring topology stays valid.
                    while (trail.Rings.Count > 1 && trail.Rings[1].Begin + trail.Rings[1].UpdateLife <= now)
                        trail.Rings.RemoveAt(0);
                    if (trail.Rings.Count == 1 && trail.Rings[0].Begin + trail.Rings[0].UpdateLife <= now) trail.Rings.Clear();
                    if (trail.Rings.Count > 1) trails.Add(PublishTrail(effect, trail));
                }
                effect.Last = now;
                effect.Previous = effect.Current;
                if (!HasReferences(effect)) RemoveEffect(effect);
            }
            DrainPending(scratch.Children);
            foreach (var child in scratch.Children)
            {
                var binding = child.Binding;
                if (binding is { } captured)
                {
                    var resolver = ResolveBolt ?? throw new InvalidOperationException("Bolted runner has no DObj pose resolver.");
                    var sample = resolver(captured, now);
                    binding = captured with { TemporalBit = T6FxBoltLifecycle.TemporalBit(graph[child.Header], captured.Bolt.DObj, sample.TemporalBit) };
                }
                int childId = PlayCore(child.Header, child.Begin, child.Frame, child.Bolt, child.Owner, binding);
                ReleaseCallerReference(childId);
            }
            CollectUnreferenced();
            if (externalElementClears != clearsBefore)
            {
                int liveDraws = 0;
                for (int i = 0; i < draws.Count; ++i)
                    if (effects.ContainsKey(draws[i].Effect)) draws[liveDraws++] = draws[i];
                draws.RemoveRange(liveDraws, draws.Count - liveDraws);
                int liveTrails = 0;
                for (int i = 0; i < trails.Count; ++i)
                    if (effects.ContainsKey(trails[i].Effect)) trails[liveTrails++] = trails[i];
                trails.RemoveRange(liveTrails, trails.Count - liveTrails);
            }
            // Simulation still runs for every timestamp and changed bolt pose.
            // Reuse only an identical immutable output, never mutable scratch.
            // Byte equality also distinguishes signed zero and NaN payloads.
            var drawSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(draws);
            var latestElements = publishedElements.Latest;
            LastElementStorageReused = latestElements is not null && System.Runtime.InteropServices.MemoryMarshal.AsBytes(drawSpan)
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(latestElements.Span));
            var elementView = LastElementStorageReused ? latestElements! : publishedElements.Write(drawSpan);
            var trailSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(trails);
            var latestTrails = publishedTrails.Latest;
            LastTrailStorageReused = latestTrails is not null && trailSpan.Length == latestTrails.Count;
            if (LastTrailStorageReused)
                for (int i = 0; i < trailSpan.Length; ++i)
                    if (!ReferenceEquals(trailSpan[i], latestTrails![i])) { LastTrailStorageReused = false; break; }
            var trailView = LastTrailStorageReused ? latestTrails! : publishedTrails.Write(trailSpan);
            publicationIndex = 1 - publicationIndex;
            var publication = publications[publicationIndex];
            publication.Set(now, elementView, trailView);
            return publication;
        }
        finally
        {
            scratch.Clear();
            updateScratch.Push(scratch);
        }
    }

    int PrepareParallelMotionGlobal(UpdateScratch scratch, int now)
    {
        if (motion is null || ParallelMotionThreshold == int.MaxValue) return 0;
        int batchId = ++motionBatchSequence;
        if (batchId == 0) batchId = ++motionBatchSequence;
        var batch = scratch.GlobalMotion;
        batch.Clear();
        foreach (var effect in scratch.Effects)
        {
            if (effect.Binding is not null || now < effect.Begin) continue;
            GatherEligibleMotionElements(batch, effect, effect.Elements, now, batchId);
        }
        return ExecuteParallelMotionBatch(batch, now, batchId);
    }

    int PrepareParallelMotionEffect(MotionBatch batch, Effect effect, List<Element> elements, int now)
    {
        if (motion is null || ParallelMotionThreshold == int.MaxValue) return 0;
        int batchId = ++motionBatchSequence;
        if (batchId == 0) batchId = ++motionBatchSequence;
        batch.Clear();
        GatherEligibleMotionElements(batch, effect, elements, now, batchId);
        return ExecuteParallelMotionBatch(batch, now, batchId);
    }

    static void GatherEligibleMotionElements(MotionBatch batch, Effect effect, List<Element> elements, int now, int batchId)
    {
        int count = elements.Count;
        for (int i = 0; i < count; ++i)
        {
            var element = elements[i];
            if (element.Begin > now) continue;
            var def = element.Definition;
            if ((def.Flags & 0x200) != 0 || def.Emitted != 0) continue;
            if (def.Type == 7 && (def.Flags & 0x8000000) != 0) continue;
            if (unchecked(element.Begin + element.Life) <= now) continue;
            var state = element.MotionState;
            if (state is null || state.Retired || state.Effect != effect.Id || state.Definition != def.Index ||
                state.Sequence != element.Sequence || state.Begin != element.Begin || now < state.Time)
                continue;
            batch.Add(new MotionWorkItem
            {
                Element = element,
                Definition = def,
                EffectSpawn = effect.Spawn,
                Current = effect.Current,
                Begin = element.Begin,
                Life = element.Life,
                Seed = element.Seed,
                StateTime = state.Time,
                State = state,
            }, batchId);
        }
    }

    int ExecuteParallelMotionBatch(MotionBatch batch, int now, int batchId)
    {
        int workCount = batch.Count;
        if (workCount < ParallelMotionThreshold)
        {
            batch.Clear();
            return 0;
        }
        if (batch.Results.Length < workCount)
            batch.Results = new MotionWorkResult[Math.Max(workCount, Math.Max(64, batch.Results.Length * 2))];
        var work = batch.Work;
        var results = batch.Results;
        Parallel.For(0, workCount, i =>
        {
            ref readonly var item = ref work[i];
            Vector3 world = T6FxMotion.IntegratePure(item.Definition, item.EffectSpawn, item.Current,
                item.Begin, item.Life, item.Seed, now, item.State, out Vector3 nextLocal, out Vector3 nextBaseVelocity);
            results[i] = new MotionWorkResult
            {
                World = world,
                NextLocal = nextLocal,
                NextBaseVelocity = nextBaseVelocity,
            };
        });
        return batchId;
    }

    static bool TryConsumeParallelMotion(MotionBatch batch, Element element, T6FxCollision.State motionState,
        in Frame currentFrame, out MotionWorkResult result)
    {
        int slot = element.MotionBatchSlot;
        if ((uint)slot < (uint)batch.Count)
        {
            ref readonly var item = ref batch.Work[slot];
            if (ReferenceEquals(item.Element, element) && ReferenceEquals(item.State, motionState) &&
                item.StateTime == motionState.Time && item.Current == currentFrame)
            {
                result = batch.Results[slot];
                return true;
            }
        }
        result = default;
        return false;
    }

    // An unchanged ring set republishes the previous frame object; a changed one
    // overwrites the older of the trail's two ring buffers (never the latest).
    static TrailFrame PublishTrail(Effect effect, TrailState trail)
    {
        var rings = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(trail.Rings);
        if (trail.Latest >= 0 && System.Runtime.InteropServices.MemoryMarshal.AsBytes(rings).SequenceEqual(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(trail.RingBuffers[trail.Latest].Span)))
            return trail.Frames[trail.Latest]!;
        int next = trail.Latest == 0 ? 1 : 0;
        trail.RingBuffers[next].Set(rings);
        trail.Latest = next;
        return trail.Frames[next] ??= new(effect.Id, effect.Definition.Header, trail.Definition.Index,
            trail.Definition.Trail!, trail.RingBuffers[next]) { LightGridColor = effect.LightGridColor };
    }
}
