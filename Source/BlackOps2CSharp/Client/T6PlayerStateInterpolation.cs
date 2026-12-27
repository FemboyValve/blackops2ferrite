using System.Numerics;

namespace T6.Game;

// Actual client 007b93d0, frame fraction 00487e80. Inputs are owned PS copies.
internal static class T6PlayerStateInterpolation
{
    internal static float Fraction(int previousTime, int nextTime, int clientTime)
    {
        int duration = unchecked(nextTime - previousTime);
        return duration == 0 ? 0 : MathF.Max(0, (float)unchecked(clientTime - previousTime) / duration);
    }

    internal static float Angle(float previous, float next, float fraction)
    {
        float turns = (next - previous) * (1f / 360f);
        return previous + (turns - MathF.Floor(turns + .5f)) * 360f * fraction;
    }
    static Vector3 Angles(Vector3 previous, Vector3 next, float fraction) => new(
        Angle(previous.X, next.X, fraction), Angle(previous.Y, next.Y, fraction), Angle(previous.Z, next.Z, fraction));
    static float Lerp(float previous, float next, float fraction) => (next - previous) * fraction + previous;
    static Vector3 Lerp(Vector3 previous, Vector3 next, float fraction) => (next - previous) * fraction + previous;
    static Vector2 Lerp(Vector2 previous, Vector2 next, float fraction) => (next - previous) * fraction + previous;

    internal static void ViewClamp(T6PlayerState previous, T6PlayerState next, T6PlayerState output, float fraction,
        Func<int, bool>? vehicleShouldInterpolateViewClamp = null)
    {
        bool interpolate = previous.PmType == 1 || (previous.EFlags & 0x300) != 0 || (previous.LinkFlags & 4) != 0;
        if (!interpolate && (previous.EFlags & 0x4000) != 0)
        {
            interpolate = vehicleShouldInterpolateViewClamp is not null
                ? vehicleShouldInterpolateViewClamp(previous.VehicleStateEntity)
                : previous.VehicleStateEntity == next.VehicleStateEntity && previous.VehicleStateEntity != 1023;
        }
        if (interpolate)
        {
            output.ViewAngleClampBase = new(Angle(previous.ViewAngleClampBase.X, next.ViewAngleClampBase.X, fraction),
                Angle(previous.ViewAngleClampBase.Y, next.ViewAngleClampBase.Y, fraction));
            output.ViewAngleClampRange = Lerp(previous.ViewAngleClampRange, next.ViewAngleClampRange, fraction);
        }
    }

    internal static T6PlayerState Interpolate(T6PlayerState previous, T6PlayerState next,
        int previousTime, int nextTime, int clientTime, bool demoPlaying = false,
        Action<T6PlayerState>? updateViewAngles = null,
        Func<int, (Vector3 Origin, Vector3 Angles)?>? entityPose = null)
    {
        var output = next.Clone();
        updateViewAngles?.Invoke(output);
        if (previousTime >= nextTime || (demoPlaying && previous.PmType >= 10 && next.PmType <= 6)) return output;
        float f = Fraction(previousTime, nextTime, clientTime);
        int bob = next.BobCycle < previous.BobCycle ? next.BobCycle + 256 : next.BobCycle;
        output.BobCycle = T6PmoveMath.Cvttss2si((bob - previous.BobCycle) * f) + previous.BobCycle;
        output.AimSpreadScale = Lerp(previous.AimSpreadScale, next.AimSpreadScale, f);
        output.Origin = Lerp(previous.Origin, next.Origin, f);
        output.Velocity = Lerp(previous.Velocity, next.Velocity, f);
        if (updateViewAngles is null && (next.OtherFlags & 0x100) == 0)
        {
            output.ViewanglesPitch = Angle(previous.ViewanglesPitch, next.ViewanglesPitch, f);
            output.ViewanglesYaw = Angle(previous.ViewanglesYaw, next.ViewanglesYaw, f);
            output.ViewanglesRoll = Angle(previous.ViewanglesRoll, next.ViewanglesRoll, f);
            output.DeltaAnglesPitch = Angle(previous.DeltaAnglesPitch, next.DeltaAnglesPitch, f);
            output.DeltaAnglesYaw = Angle(previous.DeltaAnglesYaw, next.DeltaAnglesYaw, f);
            output.DeltaAnglesRoll = Angle(previous.DeltaAnglesRoll, next.DeltaAnglesRoll, f);
            if ((previous.LinkFlags & 4) != 0 || previous.PmType == 1)
                output.LinkAngles = Angles(previous.LinkAngles, next.LinkAngles, f);
        }
        output.ViewHeightCurrent = next.ViewHeightLerpTime == 0 ? next.ViewHeightCurrent : Lerp(previous.ViewHeightCurrent, next.ViewHeightCurrent, f);
        output.Leanf = Lerp(previous.Leanf, next.Leanf, f);
        if (((next.EFlags ^ previous.EFlags) & 0x4000) == 0)
            output.FWeaponPosFrac = Lerp(previous.FWeaponPosFrac, next.FWeaponPosFrac, f);
        if (next.CursorHint == 0) { output.CursorHintString = -1; output.CursorHintEntIndex = 1023; }
        ViewClamp(previous, next, output, f);
        if (next.VehicleStateEntity != 1023 && (next.VehicleStateFlags & 4) != 0)
        {
            if (previous.VehicleStateEntity == next.VehicleStateEntity)
            {
                output.VehicleStateOrigin = Lerp(previous.VehicleStateOrigin, next.VehicleStateOrigin, f);
                output.VehicleStateAngles = Angles(previous.VehicleStateAngles, next.VehicleStateAngles, f);
                output.VehicleStateAngVelocity = Lerp(previous.VehicleStateAngVelocity, next.VehicleStateAngVelocity, f);
                output.VehicleStateTiltVelocity = Lerp(previous.VehicleStateTiltVelocity, next.VehicleStateTiltVelocity, f);
                output.VehicleStateTilt = new(output.VehicleStateAngles.X, output.VehicleStateAngles.Y);
            }
            else
            {
                if (entityPose?.Invoke(next.VehicleStateEntity) is { } pose)
                {
                    output.VehicleStateOrigin = pose.Origin;
                    output.VehicleStateAngles = pose.Angles;
                }
                else
                {
                    output.VehicleStateOrigin = next.VehicleStateOrigin;
                    output.VehicleStateAngles = next.VehicleStateAngles;
                }
                output.VehicleStateFlags = 0;
                output.VehicleStateVelocity = output.VehicleStateAngVelocity = Vector3.Zero;
                output.VehicleStateTilt = output.VehicleStateTiltVelocity = Vector2.Zero;
            }
        }
        return output;
    }
}
