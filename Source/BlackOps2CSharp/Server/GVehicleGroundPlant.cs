using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VC = T6.Game.GL.vehicle_cache_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM 0060bf80, wheel origin 0085c910. Receipts: build/t6-transit-progress/research-vehicle.
    // Managed layouts are the existing server layouts; the executable's raw ZM offsets are not used here.
    readonly Dictionary<uint, T6ProximityVisitor> vehicleGroundVisitors = new();
    T6CollisionMap? vehicleGroundCollision;

    Vector3 VEH_GetWheelOrigin(uint ent, int wheel)
    {
        uint veh = VehicleOf(ent);
        int bone = mem.I32(veh + VH.boneIndex + VT.wheel + (uint)wheel * 4);
        if (bone < 0)
            return GroundReadVector(ent + GE.r_mins);
        Vector3 origin = G_DObjGetLocalBoneIndexMatrix(ent, bone).Translation;
        return GroundClampWheel(origin, mem.F32(veh + VH.phys + VP.maxs), mem.I32(veh + VH.flags));
    }

    internal static Vector3 GroundClampWheel(Vector3 origin, float radius, int flags)
    {
        float square = (origin.X * origin.X + origin.Y * origin.Y) + origin.Z * origin.Z;
        if ((flags & 2) == 0 && square > radius * radius)
        {
            origin = GroundNormalize(origin);
            origin *= radius - 2.0f;
        }
        return origin;
    }

    Vector3 GroundReadVector(uint at) => new(mem.F32(at), mem.F32(at + 4), mem.F32(at + 8));
    void GroundWriteVector(uint at, Vector3 value)
    {
        mem.F32(at) = value.X; mem.F32(at + 4) = value.Y; mem.F32(at + 8) = value.Z;
    }

    internal static Vector3 GroundNormalize(Vector3 value)
    {
        float length = MathF.Sqrt((value.X * value.X + value.Y * value.Y) + value.Z * value.Z);
        if (!(-length < 0.0f)) length = 1.0f;
        return value * (1.0f / length);
    }

    void VEH_GroundPlant(uint ent, uint phys, int gravity)
    {
        // Existing vehicle suites may isolate the caller at the former pending seam. Natural startup has no hook.
        if (VehiclePendingTestHook is { } hook) { hook(0x006ea3f0, ent); return; }
        uint veh = VehicleOf(ent), def = VehDefOf(veh), cache = veh + VH.vehicle_cache;
        int wheels = VehDefType(def) == 0 ? 4 : 6;
        bool teamBit = (mem.U8(ent + VehUn2) & 1) != 0;
        int mask = teamBit ? 0x10211 : 0x211;
        vehicleGroundCollision ??= new T6CollisionMap(T6ClipMap.Parse(LevelCollision.ClipMapBlob));
        if (!vehicleGroundVisitors.TryGetValue(veh, out T6ProximityVisitor? proximity))
            vehicleGroundVisitors.Add(veh, proximity = new T6ProximityVisitor(vehicleGroundCollision));
        Span<float> axis = stackalloc float[9];
        Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        Vector3 basis = new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.prevOrigin + 8));
        Span<Vector3> start = stackalloc Vector3[6], end = stackalloc Vector3[6], contacts = stackalloc Vector3[6];
        Vector3 mn = new(float.MaxValue), mx = new(-float.MaxValue);
        for (int i = 0; i < wheels; ++i)
        {
            Vector3 local = VEH_GetWheelOrigin(ent, i);
            Vector3 world = new(
                ((axis[3] * local.Y + axis[0] * local.X) + axis[6] * local.Z) + basis.X,
                ((axis[4] * local.Y + axis[1] * local.X) + axis[7] * local.Z) + basis.Y,
                ((axis[5] * local.Y + axis[2] * local.X) + axis[8] * local.Z) + basis.Z);
            start[i] = world + new Vector3(0, 0, 64);
            end[i] = world - new Vector3(0, 0, 256);
            mn = Vector3.Min(mn, Vector3.Min(start[i], end[i]));
            mx = Vector3.Max(mx, Vector3.Max(start[i], end[i]));
        }
        proximity.Update(mn, mx, mask, new Vector3(30));
        for (int i = 0; i < wheels; ++i)
        {
            uint offset = (uint)i * 4;
            int oldHint = mem.I32(cache + VC.hit_indices + offset), hint = oldHint;
            T6VehiclePointTrace.Result trace = T6VehiclePointTrace.Trace(vehicleGroundCollision.Clip, proximity.Prims, start[i], end[i], ref hint);
            mem.I32(cache + VC.hit_indices + offset) = hint;
            int flags = trace.SurfaceFlags;
            if (hint > 0)
            {
                GroundWriteVector(cache + VC.hit_normals + (uint)i * 12, trace.Normal);
                if (oldHint == hint && oldHint >= 0)
                    flags = mem.I32(cache + VC.hit_sflags + offset);
                else
                    mem.I32(cache + VC.hit_sflags + offset) = flags;
            }
            Vector3 contact = trace.Fraction < 1.0f ? start[i] + (end[i] - start[i]) * trace.Fraction : end[i];
            mem.I32(phys + VP.wheelSurfType + offset) = trace.Fraction < 1.0f ? (flags >> 20) & 63 : 0;
            float z = mem.F32(phys + VP.wheelZPos + offset), velocity = mem.F32(phys + VP.wheelZVel + offset);
            GroundIntegrateWheel(gravity, contact.Z, ref z, ref velocity);
            mem.F32(phys + VP.wheelZPos + offset) = z;
            mem.F32(phys + VP.wheelZVel + offset) = velocity;
            contacts[i] = new(contact.X, contact.Y, z);
        }
        GroundFitPlane(contacts[..wheels], Database.Memory.F32(def + VD.suspensionTravel), out Vector3 n, out float d);
        Vector3 oldForward = new(axis[0], axis[1], axis[2]);
        Vector3 right = GroundNormalize(Vector3.Cross(n, oldForward));
        Vector3 forward = GroundNormalize(Vector3.Cross(right, n));
        axis[0] = forward.X; axis[1] = forward.Y; axis[2] = forward.Z;
        axis[3] = right.X; axis[4] = right.Y; axis[5] = right.Z;
        // Retail keeps the old third axis; AxisToAngles derives roll from it and the new second axis.
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        mem.F32(phys + VP.angles) = Math.Clamp(GroundDiffTrackAngle(angles[0], mem.F32(phys + VP.prevAngles), 6, 0.05f), -60, 60);
        mem.F32(phys + VP.angles + 8) = Math.Clamp(GroundDiffTrackAngle(angles[2], mem.F32(phys + VP.prevAngles + 8), 6, 0.05f), -60, 60);
        if (((mem.I32(veh + VH.flags) & 2) != 0 || !teamBit) && n.Z != 0.0f)
            mem.F32(phys + VP.origin + 8) = ((mem.F32(phys + VP.origin + 4) * n.Y + mem.F32(phys + VP.origin) * n.X) - d) * (-1.0f / n.Z);
        for (uint i = 0; i < 3; ++i)
        {
            float delta = (mem.F32(phys + VP.angles + i * 4) - mem.F32(phys + VP.prevAngles + i * 4)) * 0.0027777778f;
            mem.F32(phys + VP.rotVel + i * 4) = ((delta - MathF.Floor(delta + 0.5f)) * 360.0f) * 20.0f;
        }
    }

    internal static void GroundIntegrateWheel(int gravity, float contact, ref float z, ref float velocity)
    {
        if (gravity != 0)
        {
            velocity -= 40;
            z += velocity * 0.05f;
            if (contact <= z) return;
        }
        z = contact; velocity = 0;
    }

    internal static void GroundFitPlane(ReadOnlySpan<Vector3> wheel, float suspension, out Vector3 n, out float d)
    {
        Vector3 a = GroundNormalize((wheel[3] + wheel[1]) * 0.5f - (wheel[0] + wheel[2]) * 0.5f);
        Vector3 b = GroundNormalize((wheel[0] + wheel[1]) * 0.5f - (wheel[2] + wheel[3]) * 0.5f);
        n = Vector3.Cross(a, b);
        d = (wheel[0].X * n.X + wheel[0].Y * n.Y) + wheel[0].Z * n.Z;
        for (int i = 1; i < wheel.Length; ++i)
        {
            float dist = (wheel[i].Y * n.Y + wheel[i].X * n.X) + wheel[i].Z * n.Z;
            if (dist - d > suspension) d = dist - suspension;
        }
    }

    internal static float GroundDiffTrackAngle(float target, float current, float rate, float time)
    {
        while (target - current > 180) target -= 360;
        while (target - current < -180) target += 360;
        float delta = target - current, step = delta * rate * time;
        float result = MathF.Abs(delta) > 0.001f && !(MathF.Abs(step) > MathF.Abs(delta)) ? current + step : target;
        double scaled = (double)result * (double)0.0027777778f;
        return (float)(((double)(float)scaled - Math.Floor(scaled + 0.5)) * 360.0);
    }
}
