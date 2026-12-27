using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientMotionBuiltins
{
    internal static void Register() => GscNatives.Register(0x007ca990,
        (GscBuiltinMethod)((instance, reference) =>
        {
            var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
                throw new GscTrapException(0x007ca990, "getvelocity has no admitted cgame owner");
            world.RequireGameplayPhase();
            if (reference.classnum != 0 || reference.client != 0)
            {
                GscVm.Scr_Error(instance, "not an entity", false); return;
            }
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007ca990, "getvelocity has no cgame state");
            byte[] image = reference.entnum == world.ClientNum ? world.PredictedEntityImage ??
                throw new GscTrapException(0x007ca990, "getvelocity has no predicted centity image") :
                world.RequireEntity(reference.entnum).Image;
            int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
            if (type is 14 or 12 or 13 or 15)
            {
                AddVehicleVelocity(world, instance, reference.entnum, image);
                return;
            }
            // Actual routine has no return value before two snapshots, not a zero vector.
            if (cg.snap == null || cg.nextSnap == null) return;
            bool predicted = world.LocalClientUiActive && (cg.nextSnap.ps.otherFlags & 6) != 0 &&
                cg.nextSnap.ps.clientNum == reference.entnum;
            System.Numerics.Vector3 value;
            if (predicted) value = world.Motion.PredictedVelocity;
            else
            {
                if (reference.entnum == world.ClientNum)
                    throw new GscTrapException(0x007ca990,
                        "getvelocity noncontrolled local centity needs authenticated predicted prevState trajectory ownership");
                value = world.Motion.PacketVelocity(reference.entnum, cg.snap.serverTime, cg.nextSnap.serverTime, name =>
                {
                    var dvar = Dvars.Current.Dvar_FindVar(name) ??
                        throw new GscTrapException(0x007ca990, $"getvelocity trajectory has no {name} dvar owner");
                    return Dvars.Dvar_GetFloat(dvar);
                });
            }
            GscVm.Scr_AddVector(instance, new float[] { value.X, value.Y, value.Z });
        }));

    // ===== t6mp 007ca990, the vehicle arm (007caa11..007caa3a -> 007cab98; t6zm 007c9f10, instruction-identical) =====
    // A helicopter / plane / vehicle / (eType 15) centity: with a client NitrousVehicle (cent +0x2f4) its rigid body's
    // velocity less the ground velocity (0043e980); without one, the interpolated trDelta below. The AnglesToAxis
    // (cent->pose.angles) call (004d01f0) that follows writes only a dead local, so it is not modelled. No snapshot check
    // on this arm.
    static void AddVehicleVelocity(T6ClientScriptWorld world, GscInstance instance, int number, byte[] image)
    {
        var value = VehicleLerpVelocity(world, number, image, 0x007ca990, "getvelocity");
        GscVm.Scr_AddVector(instance, new float[] { value.X, value.Y, value.Z });
    }

    /// <summary>The vehicle arms of getvelocity (007cabe5) and getspeed (007c2e1a): prevState.pos.trDelta (cent +0x180)
    /// lerped to nextState.lerp.pos.trDelta (+0x200) by cg.frameInterpolation (+0x48084), SSE single precision
    /// (next - prev) * f + prev per component.</summary>
    internal static System.Numerics.Vector3 VehicleLerpVelocity(T6ClientScriptWorld world, int number, byte[] image, uint routine,
        string name)
    {
        if (number == world.ClientNum)
            throw new GscTrapException(routine, $"{name} on the predicted player centity as a vehicle: its prevState owner is not modelled");
        // Client NitrousVehicle rigid-body physics is not ported; fall through to the snapshot trDelta lerp for all
        // vehicles (including Nitrous defs such as the RC-XD), using Vector3.Zero when no prior snapshot exists yet.
        const int trDelta = GL.LerpEntityState.pos + GL.trajectory_t.trDelta;
        if (!world.Motion.TryCentPreviousVector(number, trDelta, out var previous))
            previous = System.Numerics.Vector3.Zero;
        var next = T6ClientMotion.ReadVector(image, GL.entityState_s.lerp + trDelta);
        float f = world.FrameInterpolation();
        return new((next.X - previous.X) * f + previous.X, (next.Y - previous.Y) * f + previous.Y,
            (next.Z - previous.Z) * f + previous.Z);
    }
}
