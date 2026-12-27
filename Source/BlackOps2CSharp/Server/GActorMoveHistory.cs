namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void Actor_PreflightMoveHistory(uint actor)
    {
        if ((uint)mem.I32(actor + 0xb9c) >= 10)
            throw Trap(0x005808f0, "Actor_UpdateMoveHistory: invalid ten-slot history index");
    }

    // Whole original ZM005808f0. Preserve the native cyclic weighting order,
    // ordered COMISS predicates, and the sole x87 copy's NaN quieting.
    void Actor_UpdateMoveHistory(uint actor)
    {
        Actor_PreflightMoveHistory(actor);
        int current = mem.I32(actor + 0xb9c);
        int previous = (current + 9) % 10, older = (current + 8) % 10;
        uint p = actor + 0xba4 + (uint)(previous * 8);
        uint o = actor + 0xba4 + (uint)(older * 8);
        uint c = actor + 0xba4 + (uint)(current * 8);
        float px = mem.F32(p), py = mem.F32(p + 4);
        float nx = BitConverter.Int32BitsToSingle(unchecked((int)(mem.U32(p) ^ 0x80000000)));
        float ox = mem.F32(o), oy = mem.F32(o + 4);
        float cx = mem.F32(c), cy = mem.F32(c + 4);
        mem.U8(actor + 0xba0) = (byte)(((mem.U32(actor + 0x910) & 0x400) != 0 &&
            cy * py + px * cx > BitConverter.Int32BitsToSingle(0x3f7c28f6)) ? 1 : 0);
        float crossProduct = (ox * py + oy * nx) * (cx * py + cy * nx);
        if (crossProduct <= 0f && py * cy + cx * px >= 0f && oy * py + ox * px >= 0f)
        {
            mem.U32(o) = mem.U32(c);
            Actor_CopyPathX87Scalar(c + 4, o + 4);
        }
        float weight = 1f;
        for (int n = 1; n < 10; ++n)
        {
            uint entry = actor + 0xba4 + (uint)(((current + n) % 10) * 8);
            float nextWeight = weight + 1f, factor = weight / nextWeight;
            mem.F32(entry) = mem.F32(entry) * factor;
            mem.F32(entry + 4) = mem.F32(entry + 4) * factor;
            weight = nextWeight;
        }
        mem.I32(actor + 0xb9c) = (current + 1) % 10;
    }

    // Whole original ZM005b5a20. The hit entity owns sentient/mover policy;
    // entity number1023 is the actual world slot, not an invented collision.
    int Actor_IsDodgeEntity(uint actor, int hitEntity)
    {
        if ((uint)hitEntity >= 1024)
            throw Trap(0x005b5a20, "Actor_IsDodgeEntity: hit entity exceeds actual entity storage");
        uint entity = LevelU32(GL.level_locals_t.gentities) + (uint)hitEntity * T6GameMemory.GENTITY_SIZE;
        if (mem.U32(entity + GL.gentity_t.sentient) != 0)
            return level_time < mem.I32(actor + 0x970) ? 1 : 0;
        if ((mem.U32(entity + GE.flags) & 0x4000000) != 0) return 0;
        return mem.I32(actor + 0x914) > mem.I32(entity + 0x300) ? 1 : 0;
    }
}
