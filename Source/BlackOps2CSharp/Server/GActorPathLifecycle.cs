using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole unchanged ZM006f2850, native Actor_Exposed_GetReacquireNode.
    // The authored candidate stack is consumed last-in-first-out. A waiting
    // actor without a signed positive path discards its candidate count.
    uint Actor_ExposedGetReacquireNode(uint actor)
    {
        if (Actor_GetTargetEntity(actor) != 0 && mem.I32(actor + 0x10 + Actor_StateDepth(actor) * 4) == 1)
        {
            int count = mem.I32(actor + 0x36c);
            if (count == 0) return 0;
            if (Actor_HasPath(actor) || level_time >= mem.I32(actor + 0x96c))
            {
                if ((uint)(count - 1) >= 10)
                    throw Trap(0x006f2850, "Actor_Exposed_GetReacquireNode: candidate count exceeds its ten-slot native owner");
                mem.I32(actor + 0x36c) = --count;
                return mem.U32(actor + 0x344 + (uint)(count * 4));
            }
        }
        mem.I32(actor + 0x36c) = 0;
        return 0;
    }

    // Whole unchanged ZM0054b450. A zero WORD length bypasses every owner,
    // including the dodge-time store; signed path presence is a different test.
    void Actor_ClearPath(uint actor)
    {
        if (mem.U16(actor + 0x8c0) == 0) return;
        uint entity = mem.U32(actor + 4);
        T6BotPath.AddTrimmedAmount(mem.Bytes(actor + 0x540, 0x414),
            new Vector3(mem.F32(entity + GE.r_currentOrigin),
                mem.F32(entity + GE.r_currentOrigin + 4), mem.F32(entity + GE.r_currentOrigin + 8)));
        Path_Clear(actor + 0x540);
        mem.U32(actor + 0x970) = 0;
    }
}
