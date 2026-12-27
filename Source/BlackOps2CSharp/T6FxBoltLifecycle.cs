using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Client FX policy, not an engine attachment abstraction. OwnerIdentity is the
// captured DObj/model generation; a resolver must reject retired identities.
internal static class T6FxBoltLifecycle
{
    internal enum Kind { DObj, DynEnt }
    internal readonly record struct Binding(Bolt Bolt, Frame Offset, int TemporalBit, object OwnerIdentity,
        Kind AttachmentKind = Kind.DObj)
    {
        // FX_SpawnEffect mode2 stores the absolute DynEnt id in the21-bit
        // payload, rather than interpreting it as an ordinary nine-bit bone.
        internal static Binding DynEnt(int absoluteId, object incarnation) =>
            new(new(0x7ff, absoluteId, 0x3ff), Frame.Identity, 0, incarnation, Kind.DynEnt);
    }
    internal readonly record struct Sample(bool Available, int TemporalBit, Frame BoneFrame);
    internal enum Outcome { Follow, StopAndDetach, KillAndDetach }

    internal static bool NeedsUpdate(T6FxGraph.Effect definition) => definition.Elements
        .Take(definition.LoopingCount + definition.OneShotCount)
        .Any(element => element.Type == 5 || (element.Flags & 0x1c0) == 0x80);

    internal static bool CanKillImmediate(T6FxGraph.Effect definition) => definition.EmissionCount == 0
        && !definition.Elements.Take(definition.LoopingCount + definition.OneShotCount).Any(element => element.Type == 5);

    internal static int TemporalBit(T6FxGraph.Effect definition, int dobj, int bit) =>
        dobj >= 0x700 || (definition.Flags & 0x800) != 0 ? 0 : bit & 1;

    internal static Outcome Evaluate(T6FxGraph.Effect definition, Binding binding, Sample sample) =>
        binding.AttachmentKind == Kind.DynEnt ? sample.Available ? Outcome.Follow : Outcome.KillAndDetach :
        sample.Available && TemporalBit(definition, binding.Bolt.DObj, sample.TemporalBit) == binding.TemporalBit
            ? Outcome.Follow : CanKillImmediate(definition) ? Outcome.KillAndDetach : Outcome.StopAndDetach;

    // OrientationConcatenate00417410 + AxisToQuat005de290. Preserve local
    // authored rotation as well as translation when switching to root bone1ff.
    internal static Frame Compose(Frame offset, Frame bone)
    {
        var a = offset.Orientation; var b = bone.Orientation;
        Vector3 Rotate(Vector3 v) => new(
            b.Right.X * v.Y + b.Forward.X * v.X + b.Up.X * v.Z,
            b.Right.Y * v.Y + b.Forward.Y * v.X + b.Up.Y * v.Z,
            b.Right.Z * v.Y + b.Forward.Z * v.X + b.Up.Z * v.Z);
        var forward = Rotate(a.Forward); var right = Rotate(a.Right); var up = Rotate(a.Up);
        Span<float> axis = stackalloc float[9] { forward.X, forward.Y, forward.Z,
            right.X, right.Y, right.Z, up.X, up.Y, up.Z };
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        Vector3 v = a.Origin;
        return new(new(b.Forward.X * v.X + b.Origin.X + b.Right.X * v.Y + b.Up.X * v.Z,
            b.Forward.Y * v.X + b.Origin.Y + b.Right.Y * v.Y + b.Up.Y * v.Z,
            b.Forward.Z * v.X + b.Origin.Z + b.Right.Z * v.Y + b.Up.Z * v.Z),
            new(quat[0], quat[1], quat[2], quat[3]));
    }
}
