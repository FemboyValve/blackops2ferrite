using T6.Content.Gsc;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole paired ZM0069d3f0. The signed path-presence predicate is >0.
    bool Actor_IsAtScriptGoal(uint actor)
    {
        uint goal = actor + (mem.U16(actor + 0xb88) != 0 ? 0xb34u : 0xb60u);
        uint entity = mem.U32(actor + 4);
        if (!Actor_PointAtGoal(entity + GE.r_currentOrigin, goal)) return false;
        return mem.I16(actor + 0x8c0) <= 0 || Actor_PointAtGoal(actor + 0x8d0, goal);
    }

    // Whole paired ZM008fb430; the lower yaw comparison keeps x87 precision,
    // while the upper comparison uses its actual FST dword copy.
    bool Actor_CheckGoalNotify(uint actor)
    {
        if (!Actor_IsAtScriptGoal(actor)) return false;
        if (mem.I32(actor + 0x1c4) != 0 || mem.I32(actor + 0x1b4) != 6) return true;
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);
        if (node == 0) return true;
        var zone = Database.Memory;
        if (((1u << (zone.I32(node) & 31)) & 0x83dfc) != 0 || (zone.U32(node + 4) & 0x8000) == 0) return true;
        double yaw = Actor_GoalYawSubtract(zone.F32(node + 0x24), mem.F32(mem.U32(actor + 4) + 0x144));
        return yaw >= -20.0 && (float)yaw <= 20f;
    }

    // Paired child00520870: FST float turns, floor of unrounded x87 turns+0.5.
    static double Actor_GoalYawSubtract(float nodeYaw, float entityYaw)
    {
        double turns = ((double)nodeYaw - entityYaw) * (double)T6Angles.Inv360;
        return ((double)(float)turns - Math.Floor(turns + 0.5)) * 360.0;
    }

    // Whole paired ZM008fb4d0. Invocation belongs after genuine movement and
    // relink/touch processing; assignment of a goal never invokes this routine.
    void Actor_CheckNotify(uint actor)
    {
        bool goal = Actor_CheckGoalNotify(actor);
        ushort goalEvent = goal ? scr_const["goal"] : (ushort)0;
        // Resolve the notification owner before any run-to flag can be cleared.
        ushort runToEvent = mem.I32(actor + 0x2b0) != 0 ? scr_const["runto_arrived"] : (ushort)0;
        uint entity = mem.U32(actor + 4);
        if (goal) GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, goalEvent, 0);
        if (mem.I32(actor + 0x2b0) == 0) return;
        float z = mem.F32(entity + 0x13c) - mem.F32(actor + 0x2bc);
        if (z * z > 6400f) return; // JA admits unordered.
        float x = mem.F32(actor + 0x2b4) - mem.F32(entity + 0x134);
        float y = mem.F32(actor + 0x2b8) - mem.F32(entity + 0x138);
        if (!(y * y + x * x <= 4f)) return; // reversed COMISS/JB rejects unordered.
        GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, runToEvent, 0);
        mem.I32(actor + 0x2b0) = 0;
    }
}
