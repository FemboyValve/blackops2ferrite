using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Entity contact: g_active G_DoTouchTriggers / G_TouchEnts, sv_game SV_EntityContact, bg BG_PlayerTouchesItem, the
// entityHandlers touch column, g_trigger G_Trigger with the per-frame pending-trigger passes G_RunFrame runs, and the
// touch functions the ported entities carry (Touch_Multi, hurt_touch).
//
// Ledger: Docs/T6SpawnSystem.md "Entity contact". The touch callbacks of the handlers whose entities are not ported
// trap loudly with the retail address (EntityTouchHandlers is the whole retail column, so adding a handler is one case).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>
    /// entityHandlers[handler].touch (the table at t6mp 00d4d300, stride 0x30, touch at +0xc), one address per handler 0..32.
    /// 1 / 2: the actor handlers (004790c0), 4: Touch_Multi, 6: hurt_touch, 10 / 19 / 20 / 21: 005eb780, 25 / 26: 006debe0,
    /// 29: 004643b0, 30: 00543920; the others have no touch.
    /// </summary>
    static readonly uint[] EntityTouchHandlers =
    [
        0, 0x004790c0, 0x004790c0, 0, 0x006b07c0, 0, 0x0085d6d0, 0, 0, 0, 0x005eb780,
        0, 0, 0, 0, 0, 0, 0, 0, 0x005eb780, 0x005eb780,
        0x005eb780, 0, 0, 0, 0x006debe0, 0x006debe0, 0, 0, 0x004643b0, 0x00543920, 0, 0,
    ];

    const uint TouchMultiAddress = 0x006b07c0, HurtTouchAddress = 0x0085d6d0;

    /// <summary>TEST SEAM: replaces the touch callbacks (the oracle records which fire, in which order).</summary>
    internal Action<uint, uint, uint>? TouchTestHook { get; set; }

    static uint EntityTouch(byte handler) =>
        handler < EntityTouchHandlers.Length ? EntityTouchHandlers[handler]
            : throw Trap(0x00d4d300, $"entityHandlers[{handler}]: no such handler");

    /// <summary>entityHandlers[ent->handler].touch (self, other, 1).</summary>
    void EntityTouchCall(uint touch, uint self, uint other, bool touched = true)
    {
        if (TouchTestHook is { } hook)
        {
            hook(touch, self, other);
            return;
        }
        switch (touch)
        {
            case TouchMultiAddress:
                Touch_Multi(self, other);
                break;
            case HurtTouchAddress:
                Hurt_Touch(self, other);
                break;
            case 0x005eb780:
                Touch_Item(self, other, touched);
                break;
            case 0x006debe0:
                Scr_Vehicle_Touch(self, other);                                                 // entityHandlers[25 / 26].touch (GVehicleThink.cs)
                break;
            case 0x004790c0 when (env_.SessionModeState() & 0x10) != 0:
                Actor_Touch(self, other);                                                       // entityHandlers[1 / 2].touch: t6zm 0049e7f0
                break;
            case 0x004643b0:
                // entityHandlers[29].touch (trigger_ik_playerclip_terrain): a client or an actor inside it is flagged for the
                // frame (s.eFlags2 bit 16) and stamped with level.time at +0x314.
                if (mem.U32(other + GE.client) != 0 || mem.U32(other + (uint)GL.gentity_t.actor) != 0)
                {
                    mem.U32(other + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x10000;         // 004643c6
                    mem.I32(other + 0x314) = level_time;                                        // 004643d3
                }
                break;
            case 0x00543920:
                // entityHandlers[30].touch: as 29, with s.eFlags2 bit 20 and the stamp at +0x318.
                if (mem.U32(other + GE.client) != 0 || mem.U32(other + (uint)GL.gentity_t.actor) != 0)
                {
                    mem.U32(other + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x100000;        // 00543936
                    mem.I32(other + 0x318) = level_time;                                        // 00543943
                }
                break;
            default:
                throw Trap(touch, $"entityHandlers touch {touch:x8} is not ported (self {mem.I32(self + GE.s_number)}, other {mem.I32(other + GE.s_number)})");
        }
    }

    // ===== t6mp 004b4240: Scr_IsSystemActive(inst) =====
    // The time array exists and no script error is pending.
    bool Scr_IsSystemActive() => inst.gScrVarPub.timeArrayId != 0 && inst.gScrVarPub.error_message == null;

    /// <summary>TEST SEAM: receives the "trigger" notifies (entity number, other's number) instead of the script VM.</summary>
    internal Action<int, int>? TriggerNotifyHook { get; set; }

    void NotifyTrigger(uint self, uint other)
    {
        int entNum = mem.I32(self + GE.s_number);
        if (TriggerNotifyHook is { } hook)
        {
            hook(entNum, mem.I32(other + GE.s_number));
            return;
        }
        Scr_AddEntity(other);                                                                   // 006a4790
        GscVm.Scr_NotifyNum(inst, entNum, 0, scr_const["trigger"], 1);                          // 00415b40
    }

    // ===== t6mp 0049c9f0 (server 005fe280): G_Trigger(self, other) =====
    // The "trigger" notify of a touched trigger_multiple & co. is queued (one pass of G_RunFrame notifies each trigger once);
    // a full queue (0x100) notifies at once.
    internal void G_Trigger(uint self, uint other)
    {
        if (!Scr_IsSystemActive())
            return;
        int size = LevelI32(GL.level_locals_t.pendingTriggerListSize);
        if (size == 0x100)
        {
            NotifyTrigger(self, other);                                                         // 0049ca15 0049ca2e
            return;
        }
        LevelI32(GL.level_locals_t.pendingTriggerListSize) = size + 1;
        uint entry = T6GameMemory.Level(GL.level_locals_t.pendingTriggerList) + (uint)(size * TriggerInfoSize);
        mem.U16(entry + TI_entnum) = (ushort)mem.I32(self + GE.s_number);
        mem.U16(entry + TI_otherEntnum) = (ushort)mem.I32(other + GE.s_number);
        mem.I32(entry + TI_useCount) = mem.I32(self + GE.useCount);
        mem.I32(entry + TI_otherUseCount) = mem.I32(other + GE.useCount);
    }

    // trigger_info_t (0xc bytes): entnum, otherEntnum (ushort), useCount, otherUseCount.
    const int TriggerInfoSize = 12, TI_entnum = 0, TI_otherEntnum = 2, TI_useCount = 4, TI_otherUseCount = 8;

    // ===== t6mp 00647338..00647468 (G_RunFrame): the trigger passes =====
    // The pending list becomes the current one; each pass notifies "trigger" once per triggered entity (the entry is
    // then spent), keeps the entries of entities already notified in this pass (a second trigger of the same entity), drops
    // the stale ones (an entity that was freed and reused: its useCount moved on), runs the threads the notifies woke, and
    // goes again while entries were kept.
    internal void G_RunTriggerPasses()
    {
        Span<byte> notified = stackalloc byte[0x400];                                           // 0064733a memset(.., 0, 0x400)
        byte pass = 0;
        uint current = T6GameMemory.Level(GL.level_locals_t.currentTriggerList);
        uint pending = T6GameMemory.Level(GL.level_locals_t.pendingTriggerList);
        int pendingSize = LevelI32(GL.level_locals_t.pendingTriggerListSize);
        mem.Bytes(pending, pendingSize * TriggerInfoSize).CopyTo(mem.Bytes(current, pendingSize * TriggerInfoSize));    // 00647366 memcpy
        LevelI32(GL.level_locals_t.currentTriggerListSize) = pendingSize;                       // 00647374
        LevelI32(GL.level_locals_t.pendingTriggerListSize) = 0;                                 // 0064737a
        bool kept;
        do
        {
            ++pass;                                                                             // 00647388
            kept = false;
            int size = LevelI32(GL.level_locals_t.currentTriggerListSize);
            int index = 0;
            uint slot = current;
            while (index < size)                                                                // 00647453
            {
                int entNum = mem.U16(slot + TI_entnum);
                uint ent = T6GameMemory.Ent(entNum);
                uint other = T6GameMemory.Ent(mem.U16(slot + TI_otherEntnum));
                bool spent = true;
                if (mem.I32(ent + GE.useCount) == mem.I32(slot + TI_useCount) &&
                    mem.I32(other + GE.useCount) == mem.I32(slot + TI_otherUseCount))          // 006473b2 006473ce
                {
                    if (notified[entNum] == pass)
                    {
                        kept = true;                                                            // 006473e6
                        spent = false;
                    }
                    else
                    {
                        notified[entNum] = pass;                                                // 006473f3
                        NotifyTrigger(ent, other);                                              // 006473f6 00647406
                        size = LevelI32(GL.level_locals_t.currentTriggerListSize);              // 0064740b
                    }
                }
                if (spent)
                {
                    // 00647414..00647442: the last entry fills the slot; the slot is looked at again.
                    --index;
                    --size;
                    LevelI32(GL.level_locals_t.currentTriggerListSize) = size;
                    mem.Bytes(current + (uint)(size * TriggerInfoSize), TriggerInfoSize).CopyTo(mem.Bytes(slot, TriggerInfoSize));
                    slot -= TriggerInfoSize;
                    size = LevelI32(GL.level_locals_t.currentTriggerListSize);
                }
                ++index;
                slot += TriggerInfoSize;
            }
            GscVm.Scr_RunCurrentThreads(inst);                                                  // 0064745c 0066d0d0
        } while (kept);
    }

    // ===== t6mp 006b07c0 (server 005fe400): Touch_Multi(self, other, touched) =====
    void Touch_Multi(uint self, uint other)
    {
        G_Trigger(self, other);
        if ((mem.U32(self + GE.spawnflags) & 0x40) != 0)
        {
            // 0069eb20: Scr_ExecEntThread(self, g_scr_data.delete_, 0) and the thread's release.
            Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.delete_);
        }
    }

    // ===== t6mp 0085d6d0 (server 005feda0): hurt_touch(self, other, touched) =====
    // A trigger_hurt hurts what it touches every 50 ms (1 s with spawnflag 0x10, 'SLOW').
    void Hurt_Touch(uint self, uint other)
    {
        if (mem.U8(other + GE.takedamage) == 0)
            return;
        const int timestamp = GL.gentity_t.field36_0x22c + 8;                                   // trigger.timestamp (+0x234)
        if (mem.I32(self + timestamp) > level_time)                                             // 0085d6ef
            return;
        G_Trigger(self, other);                                                                 // 0085d6f9
        mem.I32(self + timestamp) = level_time + ((mem.U32(self + GE.spawnflags) & 0x10) != 0 ? 1000 : 0x32);
        // 0085d74a G_Damage(other, self, self, 0, 0, self->damage, 0, MOD_TRIGGER_HURT, 0xff, ...) -- then, with spawnflag 0x20
        // (the single-shot 'ONCE'), the trigger's handler goes to 5.
        G_Damage(other, self, self, null, null, mem.I32(self + (uint)GL.gentity_t.damage), 0, Mod.TriggerHurt, 0xff, 0, 0, 0, 0, 0);
        if ((mem.U32(self + GE.spawnflags) & 0x20) != 0)
            mem.U8(self + GE.handler) = 5;                                                      // 0085d75b
    }

    // ===== t6mp 00516800 (server): BG_PlayerTouchesItem(ps, es, time) =====
    // The item's position (its trajectory evaluated at 'time' unless it rests: trTypes 0 / 1 / 10 / 14) within the player's
    // pickup box: +-36 around, +18 above to 88 below.
    internal bool BG_PlayerTouchesItem(uint ps, uint es, int time)
    {
        uint pos = es + 0xc;                                                                    // 00516807 es->lerp.pos
        byte trType = mem.U8(pos);
        float x, y, z;
        if (trType is 0 or 1 or 0xe or 0xa)
        {
            x = mem.F32(pos + 0xc);                                                             // trBase
            y = mem.F32(pos + 0x10);
            z = mem.F32(pos + 0x14);
        }
        else
        {
            Span<float> p = stackalloc float[3];
            BG_EvaluateTrajectory(pos, time, p);                                                // 0051682  0047f7a0
            x = p[0];
            y = p[1];
            z = p[2];
        }
        float dx = mem.F32(ps + GL.playerState_s.origin) - x;
        float dy = mem.F32(ps + GL.playerState_s.origin + 4) - y;
        float dz = mem.F32(ps + GL.playerState_s.origin + 8) - z;
        return !(dx > 36.0f || -36.0f > dx || dy > 36.0f || -36.0f > dy || dz > 18.0f || -88.0f > dz);
    }

    // ===== t6mp 004d8fc0 (server 0068c420): SV_EntityContact(mins, maxs, gEnt) =====
    // Whether a box (the toucher's) touches the entity: an actor / vehicle (svFlags 0x40 / 0x20) as a cylinder, a trigger_box
    // as an oriented box (separating axes), anything else by its collision model (the box test of GCmBoxTest.cs).
    internal bool SV_EntityContact(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, uint gEnt)
    {
        byte svFlags = mem.U8(gEnt + GE.r_svFlags);                                             // 004d8fd0
        float curX = mem.F32(gEnt + GE.r_currentOrigin), curY = mem.F32(gEnt + GE.r_currentOrigin + 4),
            curZ = mem.F32(gEnt + GE.r_currentOrigin + 8);
        float entMaxX = mem.F32(gEnt + GE.r_maxs), entMaxZ = mem.F32(gEnt + GE.r_maxs + 8);
        if ((svFlags & 0x60) != 0)
        {
            float cy = (mins[1] + maxs[1]) * 0.5f - curY;
            float cx = (maxs[0] + mins[0]) * 0.5f;
            float dx = cx - curX;
            float radius = maxs[0] - cx;
            if ((svFlags & 0x20) != 0)
            {
                // 004d8ff4..004d9078: z overlap, then the xy distance against the box's reach plus the entity's radius.
                if (curZ >= maxs[2])
                    return false;
                if (mins[2] >= entMaxZ + curZ)
                    return false;
                radius += entMaxX;
                return radius * radius > cy * cy + dx * dx;
            }
            // 004d9082..004d90ea: the actor eye-offset cylinder (ACTOR_EYE_OFFSET 64 at 00bee5d8 taken off its radius).
            radius = radius + entMaxX - 64.0f;
            return !(cy * cy + dx * dx < radius * radius);
        }
        if (mem.U16(gEnt + GE.classname) != scr_const["trigger_box"])                           // 004d90f4
        {
            uint model = SV_ClipHandleForEntity(gEnt);                                          // 004d94fa 0060c480
            Span<float> origin = [curX, curY, curZ];
            Span<float> angles = [mem.F32(gEnt + GE.r_currentAngles), mem.F32(gEnt + GE.r_currentAngles + 4), mem.F32(gEnt + GE.r_currentAngles + 8)];
            return CM_TransformedBoxTraceExternal(mins, maxs, model, origin, angles);           // 004d952a 006e99e0
        }

        // trigger_box: the toucher's box shrunk to a cube of half the x extent, as the segment between its two corners,
        // against the trigger's box grown by the same half; both in the trigger's axes.
        float h = (maxs[0] - mins[0]) * 0.5f;                                                   // 004d9116
        Span<float> a = [mins[0] + h, mins[1] + h, mins[2] + h];                                // 004d9129
        Span<float> b = [maxs[0] - h, maxs[1] - h, maxs[2] - h];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([mem.F32(gEnt + GE.r_currentAngles), mem.F32(gEnt + GE.r_currentAngles + 4), mem.F32(gEnt + GE.r_currentAngles + 8)], axis);   // 004d9187 004d01f0
        Span<float> ra = stackalloc float[3], rb = stackalloc float[3];
        AxisTransformPoint(a, axis, curX, curY, curZ, ra);                                      // 004d91ce 005e2100
        AxisTransformPoint(b, axis, curX, curY, curZ, rb);                                      // 004d91e2
        float emnX = mem.F32(gEnt + GE.r_mins) - h, emnY = mem.F32(gEnt + GE.r_mins + 4) - h, emnZ = mem.F32(gEnt + GE.r_mins + 8) - h;
        float emxX = mem.F32(gEnt + GE.r_maxs) + h, emxY = mem.F32(gEnt + GE.r_maxs + 4) + h, emxZ = mem.F32(gEnt + GE.r_maxs + 8) + h;
        // the corner pair's bounds (comiss b, a; jbe -> b)
        float loX = rb[0] > ra[0] ? ra[0] : rb[0], loY = rb[1] > ra[1] ? ra[1] : rb[1], loZ = rb[2] > ra[2] ? ra[2] : rb[2];
        float hiX = ra[0] > rb[0] ? ra[0] : rb[0], hiY = ra[1] > rb[1] ? ra[1] : rb[1], hiZ = ra[2] > rb[2] ? ra[2] : rb[2];
        if (emxX < loX || emxY < loY || emxZ < loZ || hiX < emnX || hiY < emnY || hiZ < emnZ)  // 004d92f2..004d9342
            return false;
        float dx2 = rb[0] - ra[0], dy2 = rb[1] - ra[1], dz2 = rb[2] - ra[2];                   // 004d9348
        float ex = (emxX - emnX) * 0.5f, cxe = (emnX + emxX) * 0.5f;
        float ey = (emxY - emnY) * 0.5f, cye = (emnY + emxY) * 0.5f;
        float ez = (emxZ - emnZ) * 0.5f, cze = (emnZ + emxZ) * 0.5f;
        float rx = ra[0] - cxe, ry = ra[1] - cye, rz = ra[2] - cze;
        float adx = MathF.Abs(dx2), ady = MathF.Abs(dy2), adz = MathF.Abs(dz2);
        float a1 = adx * ey + ady * ex - MathF.Abs(rx * dy2 - ry * dx2);
        float a2 = ady * ez + adz * ey - MathF.Abs(ry * dz2 - rz * dy2);
        float a3 = adz * ex + adx * ez - MathF.Abs(rz * dx2 - rx * dz2);
        return !(a1 < 0f || a2 < 0f || a3 < 0f);                                                // 004d94ce..004d94e5
    }

    // ===== t6mp 005e2100: out = axis rows . (point - origin) =====
    // (the orientation_t transform; each row sums y, x, z in that order as the SSE chains do)
    static void AxisTransformPoint(ReadOnlySpan<float> p, ReadOnlySpan<float> axis, float ox, float oy, float oz, Span<float> o)
    {
        float x = p[0] - ox, y = p[1] - oy, z = p[2] - oz;
        o[0] = axis[1] * y + axis[0] * x + axis[2] * z;
        o[1] = axis[4] * y + axis[3] * x + axis[5] * z;
        o[2] = axis[7] * y + axis[6] * x + axis[8] * z;
    }

    // ===== t6mp 005a1460 (server 005699d0): G_DoTouchTriggers(ent) =====
    // What an entity (a client every frame; actors) touches: the entities whose boxes overlap its own (SV_AreaEntities of its
    // absolute bounds grown by 20), tested by SV_EntityContact (BG_PlayerTouchesItem for items), each contact notifying
    // "touch" on both and calling the touch handlers.
    internal void G_DoTouchTriggers(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
        {
            int pmType = mem.I32(client + GL.playerState_s.pm_type);                            // 005a1479
            if (pmType > 1 && pmType != 7 && pmType != 8 && pmType != 9)
                return;                                                                         // 005a1491
        }
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        Span<float> mins = [mem.F32(absmin) - 20.0f, mem.F32(absmin + 4) - 20.0f, mem.F32(absmin + 8) - 20.0f];   // 005a14a6 (00c713e0)
        Span<float> maxs = [mem.F32(absmax) + 20.0f, mem.F32(absmax + 4) + 20.0f, mem.F32(absmax + 8) + 20.0f];
        uint contentMask;
        uint sentient = mem.U32(ent + GL.gentity_t.sentient);
        if (mem.U32(ent + GL.gentity_t.vehicle) != 0)
            contentMask = 8;                                                                    // 005a1514
        else if (sentient == 0)
            contentMask = 0x400000;                                                             // 005a1524
        else
            contentMask = (client != 0 ? 0x3fe40000u : 0u) + 0x1c0000;                         // 005a152b
        // Every client runs this every frame: one list is kept (a touch handler that reaches G_DoTouchTriggers again, which no
        // ported handler does, gets its own).
        List<int> list = touchTriggerListBusy_ ? new List<int>() : touchTriggerList_;
        bool ownsShared = !touchTriggerListBusy_;
        touchTriggerListBusy_ = true;
        try
        {
            SV_AreaEntities(mins, maxs, (int)contentMask, list, 0x400);                         // 005a154f 005ea190
            G_DoTouchTriggersList(ent, client, list, mins, maxs);
        }
        finally
        {
            if (ownsShared)
                touchTriggerListBusy_ = false;
        }
    }

    readonly List<int> touchTriggerList_ = new(64);
    bool touchTriggerListBusy_;

    // 005a1552..005a1820: the rest of G_DoTouchTriggers over the entities found.
    void G_DoTouchTriggersList(uint ent, uint client, List<int> list, Span<float> mins, Span<float> maxs)
    {

        // The toucher's own box (a client: around its predicted origin), widened in z to a square footprint.
        if (client == 0)
        {
            for (int i = 0; i < 3; ++i)
            {
                float cur = mem.F32(ent + GE.r_currentOrigin + (uint)(i * 4));
                mins[i] = mem.F32(ent + GE.r_mins + (uint)(i * 4)) + cur;                       // 005a15da
                maxs[i] = mem.F32(ent + GE.r_maxs + (uint)(i * 4)) + cur;
            }
        }
        else
        {
            for (int i = 0; i < 3; ++i)
            {
                float origin = mem.F32(client + GL.playerState_s.origin + (uint)(i * 4));
                mins[i] = mem.F32(ent + GE.r_mins + (uint)(i * 4)) + origin;                    // 005a1566
                maxs[i] = origin + mem.F32(ent + GE.r_maxs + (uint)(i * 4));
            }
        }
        // 005a1663 00466c90: the longer of the x / y extents above the z extent grows the box both ways in z.
        {
            float ddx = maxs[0] - mins[0], ddy = maxs[1] - mins[1], ddz = maxs[2] - mins[2];
            float wide = ddx - ddy >= 0f ? ddx : ddy;
            if (wide > ddz)
            {
                float half = (wide - ddz) * 0.5f;
                mins[2] -= half;
                maxs[2] = half + maxs[2];
            }
        }

        uint ownTouch = EntityTouch(mem.U8(ent + GE.handler));                                  // 005a1675
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        for (int i = 0; i < list.Count; ++i)                                                    // 005a1688
        {
            uint gEnt = T6GameMemory.Ent(list[i]);
            uint touch = EntityTouch(mem.U8(gEnt + GE.handler));                                // 005a16bd
            if (touch == 0 && ownTouch == 0)
                continue;
            if (client != 0)
            {
                // 005a16db: the entity's clientMask bit of the toucher's client number (a client does not touch what is
                // hidden from it).
                int clientNum = mem.I32(client + GL.playerState_s.clientNum);
                uint maskWord = mem.U32(gEnt + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask) + (uint)((clientNum >> 5) * 4));
                if ((maskWord & (1u << (clientNum & 0x1f))) != 0)
                    continue;
            }
            if (actor != 0)
            {
                ushort classname = mem.U16(gEnt + GE.classname);
                if (classname == scr_const["trigger_use"] || classname == scr_const["trigger_use_touch"] ||
                    classname == scr_const["trigger_radius"] || classname == scr_const["trigger_box"] ||
                    classname == scr_const["trigger_radius_use"])
                {
                    // 005a173a: excludeTeam (trigger +0x23f): an excluded team does not touch it, else only its team does.
                    bool excludeTeam = mem.U8(gEnt + GL.gentity_t.field36_0x22c + 19) != 0;
                    uint eTeam = mem.U32(mem.U32(ent + GL.gentity_t.sentient) + 4);
                    uint team = mem.U8(gEnt + GL.gentity_t.team);
                    if (excludeTeam ? team == eTeam : team != eTeam)
                        continue;
                }
            }
            bool contact;
            if (mem.U16(gEnt + GL.gentity_t.s + GL.entityState_s.eType) == 3)                   // 005a1774 ET_ITEM
            {
                if (client == 0)
                    continue;
                contact = BG_PlayerTouchesItem(client, gEnt, level_time);                       // 005a178e 00516800
            }
            else
            {
                contact = SV_EntityContact(mins, maxs, gEnt);                                   // 005a17aa 004d8fc0
            }
            if (!contact)
                continue;
            if (Scr_IsSystemActive())                                                           // 005a17ba 004b4240
            {
                Scr_AddEntity(ent);                                                             // 005a17c9 006a4790
                GscVm.Scr_NotifyNum(inst, mem.I32(gEnt + GE.s_number), 0, scr_const["touch"], 1);   // 005a17d9
                Scr_AddEntity(gEnt);                                                            // 005a17e1
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["touch"], 1);    // 005a17f1
            }
            if (touch != 0)
                EntityTouchCall(touch, gEnt, ent);                                              // 005a1801
            if (actor != 0 && ownTouch != 0)
                EntityTouchCall(ownTouch, ent, gEnt);                                           // 005a181b
        }
    }

    // ===== t6mp 00478f40 (server 00569550): G_TouchEnts(ent, count, entnums) =====
    // The entities the player's movement touched (pmove touchents; each once): "touch" notified on both, then the touch
    // handlers of both.
    internal void G_TouchEnts(uint ent, int count, ReadOnlySpan<int> touchents)
    {
        for (int i = 0; i < count; ++i)                                                         // 00478f47
        {
            int first = 0;
            while (first < i && touchents[first] != touchents[i])                               // 00478f5a
                ++first;
            if (first != i)
                continue;
            uint other = T6GameMemory.Ent(touchents[i]);
            if (Scr_IsSystemActive())                                                           // 00478f89 004b4240
            {
                Scr_AddEntity(other);                                                           // 00478f98 006a4790
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["touch"], 1);    // 00478fa8 00415b40
                Scr_AddEntity(ent);                                                             // 00478fb0
                GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["touch"], 1);  // 00478fc0
            }
            uint entTouch = EntityTouch(mem.U8(ent + GE.handler));                              // 00478fc8
            if (entTouch != 0)
                EntityTouchCall(entTouch, ent, other);                                          // 00478fe3
            uint otherTouch = EntityTouch(mem.U8(other + GE.handler));                          // 00478fe8
            if (otherTouch != 0)
                EntityTouchCall(otherTouch, other, ent);                                        // 00479003
        }
    }
}
