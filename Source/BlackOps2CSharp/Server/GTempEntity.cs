namespace T6.Game;

// ============================================================================
// Entity events: G_AddEvent (t6mp 005ce0f0) and G_TempEntity (t6mp 006e8150). The events a script builtin raises on an entity
// (stance changes, face events, fake fire) and the one-shot temp entities that carry an effect to the clients.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>ET_EVENTS (0x15): an event temp entity's eType is this plus its event number (G_TempEntity 006e8196).</summary>
    const int EventEntityTypeBase = 0x15;

    /// <summary>The ring of events every entity (and every playerState) keeps is four deep; its sequence wraps at 0x100.</summary>
    const int EventRingMask = 3, EventSequenceMask = 0xff;

    // ===== t6mp 005ce0f0: G_AddEvent(ent, event, parm) =====
    // A client's event goes into ps.unpredictableEvents (00413e90: event 0 is dropped, the ring of four events and parameters, the
    // sequence wrapping at 0x100); any other entity's into entityState.events (005731e0: the same ring over the byte array at
    // +0xc0, parameters at +0xc4, sequence at +0xf0). The entity's event times are level.time either way.
    public void G_AddEvent(uint ent, int ev, int parm)
    {
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
        {
            if (ev != 0)
            {
                int sequence = mem.I16(client + GL.playerState_s.unpredictableEventSequence);
                int slot = sequence & EventRingMask;
                mem.I32(client + GL.playerState_s.unpredictableEvents + (uint)slot * 4) = ev;
                mem.I32(client + GL.playerState_s.unpredictableEventParms + (uint)slot * 4) = parm;
                mem.I16(client + GL.playerState_s.unpredictableEventSequence) = (short)((sequence + 1) & EventSequenceMask);
            }
        }
        else if (ev != 0)
        {
            uint state = ent + GL.gentity_t.s;
            int sequence = mem.I16(state + GL.entityState_s.eventSequence);
            int slot = sequence & EventRingMask;
            mem.U8(state + GL.entityState_s.events + (uint)slot) = (byte)ev;
            mem.I32(state + GL.entityState_s.eventParms + (uint)slot * 4) = parm;
            mem.I16(state + GL.entityState_s.eventSequence) = (short)((sequence + 1) & EventSequenceMask);
        }
        mem.I32(ent + GE.eventTime) = level_time;
        mem.I32(ent + GL.gentity_t.r + (uint)GL.entityShared_t.eventTime) = level_time;
    }

    // ===== t6mp 006e8150: G_TempEntity(origin, event) =====
    // A fresh entity of eType ET_EVENTS + event, classname tempEntity, freed after its event (freeAfterEvent), its position the
    // origin truncated to whole units, linked. Event 0x58 uses the literal client admission branch
    // (006e815a..006e8188), including its negated dvar and preserved shared dummy image.
    public uint G_TempEntity(ReadOnlySpan<float> origin, int ev)
    {
        const int EventThrottled = 0x58;
        if (ev == EventThrottled)
        {
            int capacity = unchecked(-DvarInt("sv_maxPhysExplosionSpheres"));
            if (capacity > -1)
            {
                if (mem.I32(T6GameMemory.PhysicsSphereCountAddress) >= capacity)
                {
                    mem.U32(T6GameMemory.DudEntityAddress + (uint)GL.entityState_s.clientMask) = 0;
                    return T6GameMemory.DudEntityAddress;
                }
                mem.I32(T6GameMemory.PhysicsSphereCountAddress) =
                    unchecked(mem.I32(T6GameMemory.PhysicsSphereCountAddress) + 1);
            }
        }
        uint ent = G_Spawn();
        mem.U16(ent + GE.s_eType) = (ushort)(ev + EventEntityTypeBase);
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["tempEntity"]);
        mem.I32(ent + GE.eventTime) = level_time;
        mem.I32(ent + GL.gentity_t.r + (uint)GL.entityShared_t.eventTime) = level_time;
        mem.I32(ent + GE.freeAfterEvent) = 1;
        float x = (int)origin[0], y = (int)origin[1], z = (int)origin[2];
        uint trajectory = ent + GE.s_pos;
        mem.U8(trajectory + GL.trajectory_t.trType) = 0;
        mem.I32(trajectory + GL.trajectory_t.trTime) = 0;
        mem.I32(trajectory + GL.trajectory_t.trDuration) = 0;
        mem.F32(trajectory + GL.trajectory_t.trBase) = x;
        mem.F32(trajectory + GL.trajectory_t.trBase + 4) = y;
        mem.F32(trajectory + GL.trajectory_t.trBase + 8) = z;
        for (uint i = 0; i < 3; ++i)
            mem.F32(trajectory + GL.trajectory_t.trDelta + i * 4) = 0.0f;
        mem.F32(ent + GE.r_currentOrigin) = x;
        mem.F32(ent + GE.r_currentOrigin + 4) = y;
        mem.F32(ent + GE.r_currentOrigin + 8) = z;
        SV_LinkEntity(ent);
        return ent;
    }
}
