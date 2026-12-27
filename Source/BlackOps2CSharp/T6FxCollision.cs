using System.Numerics;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Actual client 00819e80/00819c50/00819880. Product collision masks and authored
// response stay here; the query owner must execute source CM model0/nprims0 bounds semantics.
internal static class T6FxCollision
{
    internal readonly record struct Trace(float Fraction, Vector3 Normal, bool StartSolid, bool AllSolid);
    internal readonly record struct Query(Vector3 Start, Vector3 End, Vector3 Mins, Vector3 Maxs,
        uint ContentsMask, uint ContextMask = 0x811);
    internal readonly record struct Impact(uint Effect, int Time, Vector3 Position, Vector3 Normal);
    internal readonly record struct Result(Vector3 Position, bool Remove, int Time);
    internal sealed class State(Vector3 local, int time)
    {
        internal Vector3 Local = local, BaseVelocity;
        internal int Time = time, AtRestFraction = 255;
        internal bool OnGround;
        // Retention bookkeeping of the owning T6FxMotion (zero/false for a state built stand-alone): the particle identity the state
        // was registered under, its slot in the motion's handle table, the Retain epoch that last saw it, and whether it has left
        // the table. Lets an element update, a published frame and Retain reach the state without a keyed lookup.
        internal int Effect, Definition, Begin, Handle, Mark;
        internal byte Sequence;
        internal bool Retired;
        /// <summary>Makes a retired state the state of a new particle (the constructor's initial values, retention fields cleared).</summary>
        internal void Reset(Vector3 local, int time)
        {
            Local = local; BaseVelocity = default; Time = time; AtRestFraction = 255; OnGround = false;
            Effect = Definition = Begin = Handle = Mark = 0; Sequence = 0; Retired = false;
        }
    }

    internal static Result Update(T6FxGraph.Element definition, State state, Orientation orientation,
        int seed, int elementBegin, int elementEnd, int life, int now,
        Func<Query, Trace> traceSource, Action<Impact>? impact)
    {
        if (now < state.Time) throw new InvalidOperationException("FX collision time moved backwards.");
        Vector3 world = orientation.Transform(state.Local);
        if (state.AtRestFraction != 255 || now == state.Time || life <= 0)
        { state.Time = now; return new(world, false, now); }
        int begin = state.Time;
        while (unchecked(begin + 50) < now)
        {
            var result = Step(definition, state, orientation, seed, elementBegin, elementEnd, life,
                begin, begin + 50, ref world, traceSource, impact);
            if (result.Remove) { state.Time = result.Time; return result; }
            begin += 50;
        }
        var final = Step(definition, state, orientation, seed, elementBegin, elementEnd, life,
            begin, now, ref world, traceSource, impact);
        state.Time = final.Remove ? final.Time : now;
        return final;
    }

    static Result Step(T6FxGraph.Element definition, State state, Orientation orientation, int seed,
        int elementBegin, int elementEnd, int life, int begin, int end, ref Vector3 oldWorld,
        Func<Query, Trace> traceSource, Action<Impact>? impact)
    {
        Vector3 world;
        do
        {
            state.OnGround = false;
            var local = state.Local;
            float reciprocal = 1 / (float)life;
            world = Integrate(definition.Velocities, definition.VelocityIntervals, definition.Flags,
                orientation, seed, life, (begin - elementBegin) * reciprocal,
                (end - elementBegin) * reciprocal, ref local);
            float seconds = (end - begin) * .001f;
            world = new(state.BaseVelocity.X * seconds + world.X,
                state.BaseVelocity.Y * seconds + world.Y, state.BaseVelocity.Z * seconds + world.Z);
            float gravity = definition.Gravity.Sample(T6FxRandom.Float(seed + 15)) * 800 * seconds;
            state.BaseVelocity.Z -= gravity;
            world.Z -= gravity * seconds * .5f;
            var trace = traceSource(new(oldWorld, world, definition.CollisionMins, definition.CollisionMaxs,
                (definition.Flags & 0x4000) != 0 ? 0x2c11u : 0x2811u));
            if (!float.IsFinite(trace.Fraction) || trace.Fraction < 0 || trace.Fraction > 1 ||
                !float.IsFinite(trace.Normal.X) || !float.IsFinite(trace.Normal.Y) || !float.IsFinite(trace.Normal.Z))
                throw new InvalidDataException("FX source CM query returned an invalid trace.");
            if (trace.StartSolid || trace.AllSolid || trace.Fraction == 1) break;
            state.OnGround = trace.Normal.Z > .7f;
            begin = Respond(definition, state, orientation, seed, elementBegin, elementEnd, life,
                trace, begin, end, ref world, ref oldWorld, impact);
            if ((definition.Flags & 0x400) != 0) return new(world, true, begin);
        } while (begin != end);
        state.Local = T6FxMotion.ToLocal(orientation, world);
        oldWorld = world;
        return new(world, false, end);
    }

    internal static int Respond(T6FxGraph.Element definition, State state, Orientation orientation,
        int seed, int elementBegin, int elementEnd, int life, Trace trace, int begin, int end,
        ref Vector3 world, ref Vector3 oldWorld, Action<Impact>? impact)
    {
        world = new((world.X - oldWorld.X) * trace.Fraction + oldWorld.X,
            (world.Y - oldWorld.Y) * trace.Fraction + oldWorld.Y,
            (world.Z - oldWorld.Z) * trace.Fraction + oldWorld.Z);
        int time = begin + (int)MathF.Floor((end - begin) * trace.Fraction);
        void SpawnImpact(Vector3 position)
        {
            if (definition.OnImpact == 0) return;
            (impact ?? throw new InvalidOperationException("FX impact child requires its owned scheduler."))(
                new(definition.OnImpact, time, position, trace.Normal));
        }
        if ((definition.Flags & 0x400) != 0 || time == elementEnd)
        { SpawnImpact(world); return time; }
        state.BaseVelocity.Z += definition.Gravity.Sample(T6FxRandom.Float(seed + 15)) * .8f * (end - time);
        var velocity = Velocity(definition.Velocities, definition.VelocityIntervals, definition.Flags,
            orientation, seed, life, (float)(time - elementBegin), state.BaseVelocity);
        float reflection = definition.Reflection.Sample(T6FxRandom.Float(seed + 16));
        var reflected = velocity * reflection;
        if (definition.OnImpact != 0 && velocity.Y * velocity.Y + velocity.X * velocity.X + velocity.Z * velocity.Z > 1)
            SpawnImpact(world);
        if (time == begin)
        {
            ++time;
            if (reflected.Y * reflected.Y + reflected.X * reflected.X + reflected.Z * reflected.Z <= 1 && trace.Normal.Z > .7f)
            {
                state.AtRestFraction = (int)MathF.Ceiling((time - (float)elementBegin) * 255 / life - .25f);
                if (state.BaseVelocity.X * state.BaseVelocity.X + state.BaseVelocity.Y * state.BaseVelocity.Y < 1)
                    state.BaseVelocity = Vector3.Zero;
                return end;
            }
        }
        float dot = (trace.Normal.Y * reflected.Y + trace.Normal.X * reflected.X + trace.Normal.Z * reflected.Z) * -2;
        state.BaseVelocity = new(state.BaseVelocity.X + (trace.Normal.X * dot + reflected.X - velocity.X),
            state.BaseVelocity.Y + (trace.Normal.Y * dot + reflected.Y - velocity.Y),
            state.BaseVelocity.Z + (trace.Normal.Z * dot + reflected.Z - velocity.Z));
        state.Local = T6FxMotion.ToLocal(orientation, world);
        oldWorld = world;
        return time;
    }
}
