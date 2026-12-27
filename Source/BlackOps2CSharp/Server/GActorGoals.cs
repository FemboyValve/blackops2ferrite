namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Resolve the actual owner before any SetEnemy/dissociation publication.
    // Clearing useEnemyGoal always selects the script/entity branch.
    void Actor_PreflightGoalPosition(uint actor, bool clearEnemyGoal = false)
    {
        if (!clearEnemyGoal && mem.U8(actor + 0x9d8) != 0)
        {
            uint target = Actor_GetTargetSentient(actor);
            if (target == 0) throw Trap(0x0045fba0, "Actor_UpdateGoalPos: enemy goal has no target sentient");
            _ = Actor_SentientInfo(actor, target);
            return;
        }
        ushort handle = mem.U16(actor + 0xb88);
        if (handle != 0)
        {
            _ = mem.Bytes(T6GameMemory.Ent(handle - 1) + GE.r_currentOrigin, 12);
            return;
        }
        uint node = mem.U32(actor + 0xb80);
        if (DvarInt("enable_moving_paths") == 1 && node != 0)
            _ = Database.Memory.Span(node + 0x18, 12);
    }

    // Complete ZM0045fba0..0045fe25. Native COMISS/JBE clamps leave NaN
    // unchanged. UCOMISS position comparisons count unordered as changed.
    void Actor_UpdateGoalPos(uint actor)
    {
        Actor_PreflightGoalPosition(actor);
        float oldX = mem.F32(actor + 0xb34), oldY = mem.F32(actor + 0xb38), oldZ = mem.F32(actor + 0xb3c);
        if (mem.U8(actor + 0x9d8) != 0)
        {
            uint info = Actor_SentientInfo(actor, Actor_GetTargetSentient(actor));
            for (uint k = 0; k < 3; ++k) mem.U32(actor + 0xb34 + k * 4) = mem.U32(info + 0x1c + k * 4);
            mem.I32(actor + 0xb5c) = 2;
            mem.U32(actor + 0xb54) = mem.U32(actor + 0xb58) = 0;
            float radius = mem.F32(actor + 0x9d0);
            mem.F32(actor + 0xb4c) = radius < 4f ? 4f : radius;
            // Native enemy-goal branch retains angles and height.
        }
        else
        {
            ushort handle = mem.U16(actor + 0xb88);
            if (handle != 0)
            {
                uint entity = T6GameMemory.Ent(handle - 1);
                mem.U32(actor + 0xb54) = mem.U32(actor + 0xb58) = 0;
                for (uint k = 0; k < 3; ++k) mem.U32(actor + 0xb34 + k * 4) = mem.U32(entity + GE.r_currentOrigin + k * 4);
                mem.I32(actor + 0xb5c) = 1;
            }
            else
            {
                uint node = mem.U32(actor + 0xb80);
                if (DvarInt("enable_moving_paths") == 1 && node != 0)
                    for (uint k = 0; k < 3; ++k) mem.U32(actor + 0xb60 + k * 4) = Database.Memory.U32(node + 0x18 + k * 4);
                mem.Bytes(actor + 0xb60, 24).CopyTo(mem.Bytes(actor + 0xb34, 24));
                mem.U32(actor + 0xb54) = node;
                mem.U32(actor + 0xb58) = mem.U32(actor + 0xb84);
                mem.I32(actor + 0xb5c) = 0;
            }
            float radius = mem.F32(actor + 0xb78);
            uint sentient = mem.U32(actor + 8);
            if (sentient != 0 && mem.U8(sentient + 0x88) != 0 && radius > 64f) radius = 64f;
            mem.F32(actor + 0xb4c) = radius < 4f ? 4f : radius;
            float height = mem.F32(actor + 0xb7c);
            mem.F32(actor + 0xb50) = height < 80f ? 80f : height;
        }
        if (mem.I32(actor + 0x2b0) != 0 &&
            (mem.F32(actor + 0xb34) != oldX || mem.F32(actor + 0xb38) != oldY || mem.F32(actor + 0xb3c) != oldZ))
            mem.I32(actor + 0x2b0) = 0;
    }

    // ZM00404790 is this store followed by a tailcall to the complete owner.
    void Actor_ClearEnemyGoal(uint actor)
    {
        Actor_PreflightGoalPosition(actor, clearEnemyGoal: true);
        mem.U8(actor + 0x9d8) = 0;
        Actor_UpdateGoalPos(actor);
    }
}
