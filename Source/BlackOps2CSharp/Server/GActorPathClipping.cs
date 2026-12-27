using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole ZM00566f00. Both COMISS comparisons admit unordered inputs.
    bool Actor_PointAtGoal(uint point, uint goal)
    {
        float z = mem.F32(point + 8) - mem.F32(goal + 8), height = mem.F32(goal + 0x1c);
        if (z * z > height * height) return false;
        float y = mem.F32(goal + 4) - mem.F32(point + 4);
        float x = mem.F32(goal) - mem.F32(point), radius = mem.F32(goal + 0x18);
        if (y * y + x * x > radius * radius) return false;
        uint volume = mem.U32(goal + 0x24);
        if (volume == 0) return true;
        float[] origin = ReadVec(point);
        return SV_EntityContact(origin, origin, volume);
    }

    // Whole ZM008ff330. Remove goal-side points from the reverse ordered path,
    // retaining the current partial segment and retiring its real node reference.
    void Path_TrimLastNodes(uint path, int count, bool maintainGoalPosition)
    {
        if (count == 0) return;
        short length = unchecked((short)(mem.I16(path + 0x380) - count));
        short original = unchecked((short)(mem.I16(path + 0x382) - count));
        int negotiation = mem.I16(path + 0x386);
        uint retireNode = 0;
        if (negotiation - count <= 0 && negotiation > 0)
        {
            if (negotiation >= 32)
                throw Trap(0x008ff330, "Path_TrimLastNodes: negotiation point exceeds the native path owner");
            int nodeIndex = mem.I32(path + (uint)(negotiation * 28) + 24);
            if ((uint)nodeIndex >= (uint)PathStaticNodeCount)
                throw Trap(0x008ff330, "Path_TrimLastNodes: negotiation reference has no loaded map node");
            retireNode = PathNodeAt(PathNodes, nodeIndex);
        }
        if (length > 1 && (count < 0 || original < 0 || count + original > 32))
            throw Trap(0x008ff330, "Path_TrimLastNodes: moved points exceed the native path owner");

        mem.I16(path + 0x380) = length;
        mem.I16(path + 0x382) = original;
        short dodge = mem.I16(path + 0x384);
        if (dodge >= 0)
        {
            dodge = unchecked((short)(dodge - count));
            mem.I16(path + 0x384) = dodge < 0 ? (short)0 : dodge;
        }
        short next = unchecked((short)(mem.I16(path + 0x388) - count));
        mem.I16(path + 0x388) = next;
        if (next < 0)
        {
            mem.I16(path + 0x388) = 0;
            mem.F32(path + 0x3c8) = 0;
        }
        if (retireNode != 0)
        {
            var zone = Database.Memory;
            BitConverter.TryWriteBytes(zone.Span(retireNode + 0x6e, 2), unchecked((short)(zone.I16(retireNode + 0x6e) - 1)));
        }
        mem.I16(path + 0x386) = negotiation - count > 0 ? unchecked((short)(negotiation - count)) : (short)0;
        if (length <= 1)
        {
            Actor_CopyPathX87Vector(path + 0x3e4, path);
            mem.I16(path + 0x382) = 1;
            mem.F32(path + 0x3e0) = 0;
            mem.I32(path + 24) = -1;
            mem.F32(path + 20) = mem.F32(path + 12) = mem.F32(path + 16) = 0;
        }
        else mem.Bytes(path + (uint)(count * 28), original * 28).CopyTo(mem.Bytes(path, original * 28));
        if (!maintainGoalPosition) Actor_CopyPathX87Vector(path, path + 0x390);
        mem.U32(path + 0x3d0) &= 0xfffffffb;
        mem.I32(path + 0x3f0) = 0;
    }

    // Original FLD m32 / FSTP m32 at 008ff3fa and 008ff445 preserves
    // finite bits and quiets signaling NaNs. A raw memmove does not do this.
    // Bit handling also avoids depending on the managed JIT's NaN choices.
    void Actor_CopyPathX87Vector(uint source, uint destination)
    {
        for (uint axis = 0; axis < 12; axis += 4)
        {
            uint value = mem.U32(source + axis);
            if ((value & 0x7f800000) == 0x7f800000 && (value & 0x007fffff) != 0)
                value |= 0x00400000;
            mem.U32(destination + axis) = value;
        }
    }

    // Whole ZM00546440: the raw WORD entry test precedes signed indexing.
    bool Path_ClipToGoal(uint path, uint goal)
    {
        if (mem.U16(path + 0x380) == 0) return true;
        if (!Actor_PointAtGoal(path + 0x3e4, goal)) return false;
        int index = mem.I16(path + 0x380) - 2;
        if (index >= 32)
            throw Trap(0x00546440, "Path_ClipToGoal: path length exceeds its native point owner");
        while (index >= 0)
        {
            if (!Actor_PointAtGoal(path + (uint)(index * 28), goal))
            {
                Path_TrimLastNodes(path, index + 1, false);
                break;
            }
            --index;
        }
        return true;
    }

    // Whole ZM006c4540: rejected current position retires the actual path.
    void Actor_ClipPathToGoal(uint actor)
    {
        if (!Path_ClipToGoal(actor + 0x540, actor + 0xb34)) Actor_ClearPath(actor);
    }
}
