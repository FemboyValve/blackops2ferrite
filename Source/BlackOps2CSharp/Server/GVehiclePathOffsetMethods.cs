using T6.Content.Gsc;
using VH = T6.Game.GL.vehicle_t;
using VN = T6.Game.GL.vehicle_node_t;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Canonical MP keys retain the normal name resolver. Actual ZM handlers and matching table constants are
    // authenticated in build/t6-transit-20261008-next/vehicle/retail-producers.txt and producer-table.txt.
    void RegisterVehiclePathOffsetMethods()
    {
        Method(0x006053d0, (g, e) => g.CMD_VEH_PathMove(e)); // ZM 006393f0
        Method(0x005af8e0, (g, e) => g.VehiclePathOffsetClear(e, 1)); // ZM 006d01e0
        Method(0x005a4920, (g, e) => // ZM 0050a8e0
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.I32(veh + VH.pathOffsetFlags) |= 2;
            g.ScrGetVectorInto(veh + VH.pathFixedOffset);
        });
        Method(0x00536530, (g, e) => g.VehiclePathOffsetClear(e, 2)); // ZM 0040c250
        Method(0x006807c0, (g, e) => g.CMD_VEH_PathVariableOffset(e)); // ZM 0056c360
        Method(0x004aba00, (g, e) => g.VehiclePathOffsetClear(e, 4)); // ZM 00451130
        Method(0x006f1bb0, (g, e) => g.VehiclePathOffsetGet(e, 2, VH.pathFixedOffset)); // ZM 00597130
        Method(0x0058e440, (g, e) => g.VehiclePathOffsetGet(e, 4, VH.pathVariableOffset)); // ZM 006a0190
    }

    void VehiclePathOffsetClear(scr_entref_t entref, int flag)
        => mem.I32(VehicleOf(ScriptVehicleOfEntref(entref)) + VH.pathOffsetFlags) &= ~flag;

    void VehiclePathOffsetGet(scr_entref_t entref, int flag, uint field)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if ((mem.I32(veh + VH.pathOffsetFlags) & flag) != 0)
            ScrAddVectorFrom(veh + field);
        else
            GscVm.Scr_AddVector(inst, [0.0f, 0.0f, 0.0f]);
    }

    void CMD_VEH_PathMove(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        short nodeIndex = VehicleNodeParam(0);
        Span<float> destination = stackalloc float[3], destinationAngles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, destination);
        GscVm.Scr_GetVector(inst, 2, destinationAngles);
        uint node = VP_GetNode(nodeIndex);
        mem.I32(veh + VH.pathOffsetFlags) |= 1;
        Span<float> source = stackalloc float[12], inverse = stackalloc float[12], target = stackalloc float[12], result = stackalloc float[12];
        Span<float> nodeAngles = [mem.F32(node + VN.angles), mem.F32(node + VN.angles + 4), mem.F32(node + VN.angles + 8)];
        GscBuiltinsCommon.AnglesToAxis(nodeAngles, source);
        for (uint i = 0; i < 3; ++i)
            source[9 + (int)i] = mem.F32(node + VN.origin + i * 4);
        // ZM MatrixInverseOrthogonal43 005333d0 transposes rotation and transforms the zero-minus-origin vector.
        for (int row = 0; row < 3; ++row)
            for (int column = 0; column < 3; ++column)
                inverse[row * 3 + column] = source[column * 3 + row];
        float x = 0.0f - source[9], y = 0.0f - source[10], z = 0.0f - source[11];
        inverse[9] = (inverse[3] * y + inverse[0] * x) + inverse[6] * z;
        inverse[10] = (inverse[4] * y + x * inverse[1]) + inverse[7] * z;
        inverse[11] = (inverse[2] * x + y * inverse[5]) + inverse[8] * z;
        GscBuiltinsCommon.AnglesToAxis(destinationAngles, target);
        destination.CopyTo(target[9..]);
        T6MissilePresentation.Multiply43(inverse, target, result);
        for (uint i = 0; i < 12; ++i)
            mem.F32(veh + VH.pathOffsetTransform + i * 4) = result[(int)i];
    }

    void CMD_VEH_PathVariableOffset(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        mem.I32(veh + VH.pathOffsetFlags) |= 4;
        ScrGetVectorInto(veh + VH.pathVariableOffset);
        float rate = mem.F32(veh + VH.pathVariableOffsetRate);
        float progress = rate != 0.0f ? mem.F32(veh + VH.pathVariableOffsetTime) / rate : 0.0f;
        float blend = ((float)Math.Cos(progress * 3.1415927f - 3.1415927f) + 1.0f) * 0.5f;
        for (uint i = 0; i < 3; ++i)
        {
            float previous = mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4);
            mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4) =
                (mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) - previous) * blend + previous;
        }
        // The old curve's CURRENT offset becomes the next curve's starting target before parameter1 is read.
        mem.F32(veh + VH.pathVariableOffsetRate) = (float)GscVm.Scr_GetFloat(inst, 1);
        mem.F32(veh + VH.pathVariableOffsetTime) = 0.0f;
        for (uint i = 0; i < 3; ++i)
        {
            float amplitude = mem.F32(veh + VH.pathVariableOffset + i * 4);
            mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) = (float)GscRandom.G_flrand(-amplitude, amplitude);
        }
    }
}
