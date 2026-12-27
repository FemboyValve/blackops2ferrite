using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// FX_GetOriginForElem, FX_GetOrientation and FX_UpdateElementPosition_Local.
// Persistent local coordinates are separate from the frame used by a renderer.
internal sealed class T6FxMotion(T6FxGraph graph)
{
    // FX definitions are captured immutable graph values. The radial evaluator
    // needs the same definition with only authored translation removed; cache
    // that value by object identity without retaining a retired graph forever.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<T6FxGraph.Element, T6FxGraph.Element> offsetDefinitions = new();
    static readonly FloatRange[] zeroSpawnOrigin = [default, default, default];
    // The per-particle key. Hashed by hand: the compiler-generated record hash goes through EqualityComparer<T>.Default per field,
    // and every live element is looked up several times per frame.
    readonly struct Identity(int effect, int definition, byte sequence, int begin) : IEquatable<Identity>
    {
        internal readonly int Effect = effect, Definition = definition, Begin = begin;
        internal readonly byte Sequence = sequence;
        public bool Equals(Identity other) =>
            Effect == other.Effect && Definition == other.Definition && Sequence == other.Sequence && Begin == other.Begin;
        public override bool Equals(object? other) => other is Identity identity && Equals(identity);
        public override int GetHashCode() =>
            HashCode.Combine(Effect, Definition, Sequence, Begin);
    }
    readonly Dictionary<Identity, T6FxCollision.State> states = [];
    readonly HashSet<int> retiredScratch = [];
    readonly List<Identity> removalScratch = [];
    internal Func<T6FxCollision.Query, T6FxCollision.Trace>? TraceSource;
    internal Action<T6FxRuntime.ElementFrame, T6FxCollision.Impact>? Impact;
    internal T6FxCollision.Result LastResult { get; private set; }
    // Handle table: slot -> state (slot 0 is "no handle"). A published ElementFrame carries its state's slot, so the readers of a
    // publication (Retain, AtRestFraction, DrawVelocity) reach the state by index; a frame without a handle, or whose slot now
    // holds another particle, falls back to the identity dictionary.
    T6FxCollision.State?[] byHandle = new T6FxCollision.State?[64];
    readonly Stack<int> freeHandles = [];
    int nextHandle = 1, epoch;

    internal int AtRestFraction(T6FxRuntime.ElementFrame frame) => Find(frame)?.AtRestFraction ?? 255;

    // Retired states are reused by the next particle (retail keeps its particles in fixed pools; a state is churned per particle).
    // Nothing may still hold a retired state as live: an element re-checks Matches (identity and Retired) before it trusts one.
    readonly Stack<T6FxCollision.State> statePool = [];

    /// <summary>The state is registered for exactly this particle and has not been retired.</summary>
    internal static bool Matches(T6FxCollision.State state, in T6FxRuntime.ElementFrame frame) =>
        !state.Retired && state.Effect == frame.Effect && state.Definition == frame.Definition &&
        state.Sequence == frame.Sequence && state.Begin == frame.Begin;

    T6FxCollision.State Create(in T6FxRuntime.ElementFrame frame, Vector3 local)
    {
        int handle = freeHandles.Count != 0 ? freeHandles.Pop() : nextHandle++;
        if (handle >= byHandle.Length) Array.Resize(ref byHandle, byHandle.Length * 2);
        T6FxCollision.State state;
        if (statePool.Count != 0)
        {
            state = statePool.Pop();
            state.Reset(local, frame.Begin);
        }
        else state = new T6FxCollision.State(local, frame.Begin);
        state.Effect = frame.Effect; state.Definition = frame.Definition; state.Sequence = frame.Sequence; state.Begin = frame.Begin;
        state.Handle = handle;
        byHandle[handle] = state;
        states.Add(new(frame.Effect, frame.Definition, frame.Sequence, frame.Begin), state);
        return state;
    }
    // The state is leaving the identity dictionary: it leaves the handle table and is marked, so an element that still references
    // it looks the particle up again instead of updating a state nothing retains.
    void Release(T6FxCollision.State state)
    {
        state.Retired = true;
        byHandle[state.Handle] = null;
        freeHandles.Push(state.Handle);
        statePool.Push(state);
    }

    internal void Clear()
    {
        foreach (var state in states.Values) Release(state);
        states.Clear(); retiredScratch.Clear(); removalScratch.Clear();
    }
    internal void ResetEffects(IReadOnlyCollection<int> effects)
    {
        retiredScratch.Clear(); removalScratch.Clear();
        foreach (int effect in effects) retiredScratch.Add(effect);
        foreach (var key in states.Keys)
            if (retiredScratch.Contains(key.Effect)) removalScratch.Add(key);
        RemoveStates();
        retiredScratch.Clear();
    }
    void RemoveStates()
    {
        foreach (var key in removalScratch)
        {
            Release(states[key]);
            states.Remove(key);
        }
        removalScratch.Clear();
    }
    // The states of exactly the particles of this publication survive: each published frame marks its state with the epoch of this
    // call, and a state nothing marked is retired. When every state was marked there is nothing to sweep.
    internal void Retain(T6FxRuntime.Publication publication)
    {
        using var profile = T6Profile.Scope(T6ProfileScopes.FxMotionRetain);
        ++epoch;
        int marked = 0;
        var elements = publication.ElementSpan;
        for (int i = 0; i < elements.Length; ++i)
        {
            var state = Find(elements[i]);
            if (state is not null && state.Mark != epoch) { state.Mark = epoch; ++marked; }
        }
        if (marked == states.Count) return;
        removalScratch.Clear();
        foreach (var entry in states)
            if (entry.Value.Mark != epoch) removalScratch.Add(entry.Key);
        RemoveStates();
    }

    internal static Vector3 ToLocal(Orientation orientation, Vector3 world)
    {
        Vector3 d = world - orientation.Origin;
        return new(orientation.Forward.Y * d.Y + orientation.Forward.X * d.X + orientation.Forward.Z * d.Z,
            orientation.Right.Y * d.Y + orientation.Right.X * d.X + orientation.Right.Z * d.Z,
            orientation.Up.Y * d.Y + orientation.Up.X * d.X + orientation.Up.Z * d.Z);
    }

    internal static Vector3 InitialLocal(T6FxGraph.Element definition, Frame effectSpawn, Frame played, int seed)
    {
        uint mode = definition.Flags & 0x1c0;
        if (mode is 0xc0 or 0x100) return Vector3.Zero;
        if (mode == 0x40) played = effectSpawn;
        Vector3 world = SpawnOrigin(definition, played, seed);
        return mode is 0x40 or 0x80 ? ToLocal(played.Orientation, world) : world;
    }

    internal static Orientation Orientation(T6FxGraph.Element definition, Frame effectSpawn, Frame current, int seed)
    {
        uint mode = definition.Flags & 0x1c0;
        if (mode == 0) return T6FxEvaluation.Orientation.Identity;
        if (mode == 0x40) return effectSpawn.Orientation;
        if (mode == 0x80) return current.Orientation;
        if (mode == 0xc0) current = effectSpawn;
        var frame = current.Orientation;
        // The axis follows only the radial/cylindrical offset, excluding the
        // authored spawnOrigin translation (FX_GetOrientation_RunRelativeToOffset).
        Vector3 authored = new(definition.SpawnOrigin[0].Sample(T6FxRandom.Float(seed + 6)),
            definition.SpawnOrigin[1].Sample(T6FxRandom.Float(seed + 7)),
            definition.SpawnOrigin[2].Sample(T6FxRandom.Float(seed + 8)));
        Vector3 origin = (definition.Flags & 2) == 0 ? current.Origin + authored : frame.Transform(authored);
        var offsetDefinition = offsetDefinitions.GetValue(definition, static source => source with { SpawnOrigin = zeroSpawnOrigin });
        Vector3 offset = SpawnOrigin(offsetDefinition, current with { Origin = Vector3.Zero }, seed);
        origin += offset;
        float length = MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z);
        float reciprocal = 1 / (0 <= -length ? 1 : length);
        Vector3 forward = offset * reciprocal;
        // Source DAT_00b0326c, captured initialized bytes 17 b7 d1 38.
        if (length <= BitConverter.UInt32BitsToSingle(0x38d1b717)) forward = Vector3.UnitX;
        Vector3 right, up;
        if ((definition.Flags & 0x30) == 0x10)
        {
            up = Perpendicular(forward);
            right = Vector3.Cross(up, forward);
        }
        else
        {
            Vector3 reference = MathF.Abs(Vector3.Dot(forward, frame.Forward)) >= BitConverter.UInt32BitsToSingle(0x3f7ff972)
                ? frame.Right : frame.Forward;
            right = T6FxGeometry.Normalize(Vector3.Cross(reference, forward));
            up = Vector3.Cross(forward, right);
        }
        return new(origin, forward, right, up);
    }

    internal static Vector3 Perpendicular(Vector3 direction)
    {
        Span<float> square = stackalloc float[3] { direction.X * direction.X, direction.Y * direction.Y, direction.Z * direction.Z };
        int lane = square[1] < square[0] ? 1 : 0;
        if (square[2] < square[lane]) lane = 2;
        float component = lane == 0 ? direction.X : lane == 1 ? direction.Y : direction.Z;
        Vector3 result = direction * -component;
        if (lane == 0) result.X += 1; else if (lane == 1) result.Y += 1; else result.Z += 1;
        return T6FxGeometry.Normalize(result);
    }

    internal Vector3 RetainedLocal(T6FxRuntime.ElementFrame frame) =>
        RetainedLocal(graph[frame.Header].Elements[frame.Definition], frame, Find(frame));

    /// <summary>The retained state of an element, null before its first <see cref="Position"/>. The runtime looks it up once per
    /// element update and passes it to the overloads below (the keyed lookup used to be repeated by each of them).</summary>
    internal T6FxCollision.State? Find(in T6FxRuntime.ElementFrame frame)
    {
        int handle = frame.MotionHandle;
        if ((uint)handle < (uint)byHandle.Length && byHandle[handle] is { } held && held.Effect == frame.Effect &&
            held.Definition == frame.Definition && held.Sequence == frame.Sequence && held.Begin == frame.Begin)
            return held;
        return states.TryGetValue(new(frame.Effect, frame.Definition, frame.Sequence, frame.Begin), out var state) ? state : null;
    }

    internal Vector3 RetainedLocal(T6FxGraph.Element definition, in T6FxRuntime.ElementFrame frame, T6FxCollision.State? state) =>
        state is not null ? state.Local : InitialLocal(definition, frame.EffectSpawnFrame, frame.PlayedFrame, frame.Seed);

    // FX_UpdateElement0081a790 persists the low byte, including wrap to zero.
    internal void FinishUpdate(T6FxRuntime.ElementFrame frame, Vector3 before, int end) =>
        FinishUpdate(graph[frame.Header].Elements[frame.Definition], frame, before, end, Find(frame));

    internal void FinishUpdate(T6FxGraph.Element definition, in T6FxRuntime.ElementFrame frame, Vector3 before, int end,
        T6FxCollision.State? state)
    {
        if (state is null) return;
        int fraction = state.AtRestFraction;
        if (fraction == 255 && state.Local == before && ((definition.Flags & 0x200) == 0 || state.OnGround))
            fraction = (int)MathF.Ceiling((end - (float)frame.Begin) * 255 / frame.Life - .25f);
        state.AtRestFraction = unchecked((byte)fraction);
    }

    internal Vector3 Position(T6FxRuntime.ElementFrame frame, int now)
    {
        var state = Find(frame);
        return Position(graph[frame.Header].Elements[frame.Definition], frame, now, ref state);
    }

    /// <summary>Stateless, thread-safe non-colliding particle integration matching <see cref="Position"/> bit-for-bit.
    /// Reads <paramref name="state"/> without mutating it or any shared instance field.</summary>
    internal static Vector3 IntegratePure(T6FxGraph.Element definition, in Frame effectSpawnFrame, in Frame currentFrame,
        int begin, int life, int seed, int now, T6FxCollision.State state, out Vector3 nextLocal, out Vector3 nextBaseVelocity)
    {
        if (definition.Type == 7 && (definition.Flags & 0x8000000) != 0)
            throw new NotSupportedException("Authored physics model FX requires its physics owner.");
        if (now < state.Time) throw new InvalidOperationException("FX motion time moved backwards.");
        nextLocal = state.Local;
        nextBaseVelocity = state.BaseVelocity;
        var orientation = Orientation(definition, effectSpawnFrame, currentFrame, seed);
        Vector3 resting = orientation.Transform(nextLocal);
        if (state.AtRestFraction != 255 || now == state.Time || life <= 0)
            return resting;
        float reciprocal = 1 / (float)life;
        Vector3 world = Integrate(definition.Velocities, definition.VelocityIntervals, definition.Flags,
            orientation, seed, life, (state.Time - begin) * reciprocal,
            (now - begin) * reciprocal, ref nextLocal);
        if ((definition.Flags & 0x6000000) != 0)
        {
            float seconds = (now - state.Time) * .001f;
            world = new(nextBaseVelocity.X * seconds + world.X, nextBaseVelocity.Y * seconds + world.Y,
                nextBaseVelocity.Z * seconds + world.Z);
            // The named shared retail constant is 800; gravity is an authored
            // multiplier, not an independently configured engine gravity.
            float gravity = definition.Gravity.Sample(T6FxRandom.Float(seed + 15)) * 800 * seconds;
            nextBaseVelocity.Z -= gravity;
            world.Z -= gravity * seconds * .5f;
            nextLocal = ToLocal(orientation, world);
        }
        return world;
    }

    /// <summary>Commits a non-colliding result computed by <see cref="IntegratePure"/> on the main thread.</summary>
    internal void CommitPure(T6FxCollision.State state, Vector3 world, Vector3 nextLocal, Vector3 nextBaseVelocity, int now)
    {
        state.Local = nextLocal;
        state.BaseVelocity = nextBaseVelocity;
        state.Time = now;
        LastResult = new(world, false, now);
    }

    /// <summary><see cref="Position(T6FxRuntime.ElementFrame,int)"/> for a caller that already holds the element definition and the
    /// result of <see cref="Find"/>; <paramref name="state"/> is created (and retained) on the element's first update.</summary>
    internal Vector3 Position(T6FxGraph.Element definition, in T6FxRuntime.ElementFrame frame, int now, ref T6FxCollision.State? state)
    {
        if (definition.Type == 7 && (definition.Flags & 0x8000000) != 0)
            throw new NotSupportedException("Authored physics model FX requires its physics owner.");
        state ??= Create(frame, InitialLocal(definition, frame.EffectSpawnFrame, frame.PlayedFrame, frame.Seed));
        if (now < state.Time) throw new InvalidOperationException("FX motion time moved backwards.");
        if ((definition.Flags & 0x200) != 0)
        {
            var orientation = Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
            LastResult = CollidingPosition(definition, state, orientation, frame, now);
            return LastResult.Position;
        }
        Vector3 world = IntegratePure(definition, frame.EffectSpawnFrame, frame.CurrentFrame,
            frame.Begin, frame.Life, frame.Seed, now, state, out Vector3 nextLocal, out Vector3 nextBaseVelocity);
        CommitPure(state, world, nextLocal, nextBaseVelocity, now);
        return world;
    }

    // The impact callback is invoked synchronously inside T6FxCollision.Update for the element being moved, so one cached
    // delegate reads the element from a field instead of closing over the 200-byte ElementFrame per colliding particle.
    T6FxRuntime.ElementFrame impactFrame;
    Action<T6FxCollision.Impact>? impactSink;
    T6FxCollision.Result CollidingPosition(T6FxGraph.Element definition, T6FxCollision.State state,
        Orientation orientation, T6FxRuntime.ElementFrame frame, int now)
    {
        var trace = TraceSource ?? throw new NotSupportedException("Authored colliding FX requires its actual source CM scene query.");
        impactFrame = frame;
        return T6FxCollision.Update(definition, state, orientation, frame.Seed, frame.Begin,
            unchecked(frame.Begin + frame.Life), frame.Life, now, trace,
            Impact is null ? null : impactSink ??= hit => Impact?.Invoke(impactFrame, hit));
    }
    internal Vector3 DrawVelocity(T6FxRuntime.ElementFrame frame, int now)
    {
        var definition = graph[frame.Header].Elements[frame.Definition];
        if (Find(frame) is not { } state || state.Time != now)
            throw new InvalidOperationException("FX draw velocity requires its evaluated motion owner at this time.");
        return T6FxEvaluation.Velocity(definition.Velocities, definition.VelocityIntervals, definition.Flags,
            Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed), frame.Seed,
            frame.Life, (float)(now - frame.Begin), state.BaseVelocity);
    }
}
