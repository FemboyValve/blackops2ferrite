using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The touch-test script methods: istouching, istouchingswept, istouchingvolume. Each builds a world-space box and asks
// SV_EntityContact (GTouch.cs) whether it touches the trigger entity; the boxes are made at least as tall as they are wide
// (t6mp 00466c90) first.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const byte TouchTriggerSvFlags = 0x60;                                                      // cylinder (0x20) / box (0x40) entities

    void RegisterTouchMethods()
    {
        Method(0x00849840, (g, e) => g.ScriptEnt_IsTouching(e));
        Method(0x00849a70, (g, e) => g.ScriptEnt_IsTouchingSwept(e));
        Method(0x00849c00, (g, e) => g.ScriptEnt_IsTouchingVolume(e));
    }

    bool IsBrushOrCylinder(uint ent) =>
        mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) != 0 || (mem.U8(ent + GE.r_svFlags) & TouchTriggerSvFlags) != 0;

    /// <summary>The box entity and the trigger entity of istouching / istouchingswept: the method's entity is the box unless it is
    /// a brush or cylinder entity, in which case it is the trigger and the parameter entity is the box (both brush or cylinder:
    /// the script error naming the method).</summary>
    (uint box, uint trigger) TouchPair(uint self, string method)
    {
        if (!IsBrushOrCylinder(self))
            return (self, SpawnScrGetEntity(0));                                                // 00849874 00443170
        uint other = SpawnScrGetEntity(0);
        if (IsBrushOrCylinder(other))
            GscVm.Scr_Error(inst, $"{method} cannot be called on 2 brush/cylinder entities", false);
        return (other, self);
    }

    // ===== t6mp 00466c90: the box is made at least as tall as its widest side, grown evenly down and up =====
    static void MakeBoxTallEnough(Span<float> mins, Span<float> maxs)
    {
        float dx = maxs[0] - mins[0], dy = maxs[1] - mins[1], dz = maxs[2] - mins[2];
        float wide = dx - dy >= 0.0f ? dx : dy;                                                 // 00466cb7..00466cc4
        if (wide > dz)
        {
            float extra = (wide - dz) * 0.5f;                                                   // 00466cd5, 0.5 at bd2234
            mins[2] -= extra;
            maxs[2] = extra + maxs[2];
        }
    }

    // ===== t6mp 00849840: istouching(entity [, margin]) =====
    // The box entity's absolute bounds (its origin plus its mins / maxs), grown by the margin vector on every side, against
    // the trigger entity. A client box entity standing on a mover with eFlags bit 31 first has its origin moved with that
    // mover (4713c0): not ported, it traps.
    void ScriptEnt_IsTouching(scr_entref_t entref)
    {
        uint self = EntityOfEntref(entref);
        (uint box, uint trigger) = TouchPair(self, "istouching");
        float px = mem.F32(box + GE.r_currentOrigin), py = mem.F32(box + GE.r_currentOrigin + 4), pz = mem.F32(box + GE.r_currentOrigin + 8);
        uint client = mem.U32(box + GE.client);
        if (client != 0)
        {
            // 005e2df0: the entity a client stands on (ps.moverEntityNum); 006fce70: it exists (below level.num_entities) and
            // has eFlags bit 31 set, whose motion then moves the box (4713c0).
            int mover = mem.I32(client + GL.playerState_s.moverEntityNum);
            bool hasSkeleton = mover >= 0 && mover < level_num_entities
                && (mem.U32(T6GameMemory.Ent(mover) + GE.s_eFlags) & 0x80000000u) != 0;
            if (hasSkeleton)
                throw Trap(0x004713c0, "istouching: the box of a client standing on a flagged mover is not ported");
        }
        Span<float> mins = [px + mem.F32(box + GE.r_mins), py + mem.F32(box + GE.r_mins + 4), pz + mem.F32(box + GE.r_mins + 8)];
        Span<float> maxs = [mem.F32(box + GE.r_maxs) + px, mem.F32(box + GE.r_maxs + 4) + py, mem.F32(box + GE.r_maxs + 8) + pz];
        Span<float> margin = [0f, 0f, 0f];
        if (GscVm.Scr_GetNumParam(inst) > 1)
            GscVm.Scr_GetVector(inst, 1, margin);                                               // 00849a? 006be970
        for (int i = 0; i < 3; ++i)
        {
            mins[i] -= margin[i];
            maxs[i] = margin[i] + maxs[i];
        }
        MakeBoxTallEnough(mins, maxs);
        GscVm.Scr_AddInt(inst, SV_EntityContact(mins, maxs, trigger) ? 1 : 0);                  // 00849a4d 004d8fc0
    }

    // ===== t6mp 00849a70: istouchingswept(entity [, lowZ [, highZ]]) =====
    // The box entity's absolute bounds, its lower z reaching down to lowZ (when lowZ is below it) and its upper z up to
    // highZ (when highZ is above it).
    void ScriptEnt_IsTouchingSwept(scr_entref_t entref)
    {
        uint self = EntityOfEntref(entref);
        (uint box, uint trigger) = TouchPair(self, "istouchingswept");
        Span<float> mins = [mem.F32(box + GE.r_currentOrigin) + mem.F32(box + GE.r_mins), mem.F32(box + GE.r_mins + 4) + mem.F32(box + GE.r_currentOrigin + 4),
            mem.F32(box + GE.r_mins + 8) + mem.F32(box + GE.r_currentOrigin + 8)];
        Span<float> maxs = [mem.F32(box + GE.r_maxs) + mem.F32(box + GE.r_currentOrigin), mem.F32(box + GE.r_maxs + 4) + mem.F32(box + GE.r_currentOrigin + 4),
            mem.F32(box + GE.r_maxs + 8) + mem.F32(box + GE.r_currentOrigin + 8)];
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count > 1)
        {
            float low = (float)GscVm.Scr_GetFloat(inst, 1);                                     // 00849b6d
            if (!((double)mins[2] - (double)low < 0.0))                                         // fsubr / fcompi / jb
                mins[2] = low;
        }
        if (count > 2)
        {
            float high = (float)GscVm.Scr_GetFloat(inst, 2);                                    // 00849ba6
            if (!((double)high - (double)maxs[2] < 0.0))
                maxs[2] = high;
        }
        MakeBoxTallEnough(mins, maxs);
        GscVm.Scr_AddInt(inst, SV_EntityContact(mins, maxs, trigger) ? 1 : 0);                  // 00849bea 004d8fc0
    }

    // ===== t6mp 00849c00: istouchingvolume(origin, mins, maxs) =====
    // This (trigger) entity against the box origin + mins .. origin + maxs.
    void ScriptEnt_IsTouchingVolume(scr_entref_t entref)
    {
        uint self = EntityOfEntref(entref);
        Span<float> origin = stackalloc float[3], mins = stackalloc float[3], maxs = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 00849c1e 006be970
        GscVm.Scr_GetVector(inst, 1, mins);
        GscVm.Scr_GetVector(inst, 2, maxs);
        for (int i = 0; i < 3; ++i)
        {
            mins[i] += origin[i];
            maxs[i] += origin[i];
        }
        MakeBoxTallEnough(mins, maxs);
        GscVm.Scr_AddInt(inst, SV_EntityContact(mins, maxs, self) ? 1 : 0);                     // 00849cc5 004d8fc0
    }
}
