namespace T6.Game;

// The actors' lag compensation: actors_rewind_context_t (actors standing on movers moved to a shot's time, every actor
// relinked afterwards) and the actor antilag archive (level.actorAntilagFrames: twenty frames of every actor's origin and
// angles, one a server frame, which G_AntiLag_RewindActorPos interpolates back to a shot's time).
//
// actorAntilagFrame (0x344): origins[32] +0, angles[32] +0x180, useCount[32] +0x300 (the entity's low byte), inUse[32]
// +0x320, time +0x340.
internal sealed partial class T6ServerGame
{
    const int ActorAntilagFrameCount = 20;
    const uint ActorAntilagFrameSize = 0x344;

    /// <summary>actors_rewind_context_t: each actor's origin (+0) and angles (+0x180) before the rewind, active (+0x300).</summary>
    internal sealed class ActorRewindContext
    {
        public readonly float[] Origins = new float[GameObjectCount * 3], Angles = new float[GameObjectCount * 3];
        public bool Active;
    }

    /// <summary>antilagActorStore_t: the rewound actors' current origin (+0) / angles (+0x180) and which moved (+0x300).</summary>
    internal sealed class ActorAntilagStore
    {
        public readonly float[] Origins = new float[GameObjectCount * 3], Angles = new float[GameObjectCount * 3];
        public readonly bool[] Active = new bool[GameObjectCount];
    }

    // level.actors (0 in a session that never allocated the actor pool: no actor is in use).
    uint GameObjectSlot(int index) => LevelU32(GL.level_locals_t.actors) is uint pool && pool != 0 ? pool + (uint)index * ActorSize : 0;
    bool ActorSlotInUse(uint actor) => actor != 0 && (mem.U8(actor) & 1) != 0;

    void Actor_SaveOriginAngles(uint ent, float[] origins, float[] angles, int index)
    {
        for (int k = 0; k < 3; ++k)
        {
            origins[index * 3 + k] = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);
            angles[index * 3 + k] = mem.F32(ent + GE.r_currentAngles + (uint)k * 4);
        }
    }

    void Actor_LoadOriginAngles(uint ent, float[] origins, float[] angles, int index)
    {
        for (int k = 0; k < 3; ++k)
        {
            mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = origins[index * 3 + k];
            mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = angles[index * 3 + k];
        }
    }

    // ===== t6zm 005fbf70: actors_rewind_context_t::rewind(levelTime, gameTime, moverNum) (ECX this) =====
    // Every actor's pose saved; an actor that is itself a mover (s.lerp.eFlags2 0x80000000) takes its mover_info pose, one
    // standing on an entity (moverNum 0x3ff: its groundEntityNum) is carried with it (BG_AdjustPositionForMover); those are
    // relinked. Every caller passes moverNum 0x3ff.
    internal void Actor_RewindContextRewind(ActorRewindContext context, int levelTime, int gameTime)
    {
        for (int i = 0; i < GameObjectCount; ++i)
        {
            uint actor = GameObjectSlot(i);
            if (!ActorSlotInUse(actor))
                continue;
            uint ent = mem.U32(actor + 4);
            Actor_SaveOriginAngles(ent, context.Origins, context.Angles, i);
            if ((mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x80000000) != 0)
            {
                // 005fbff2..: the actor's own mover_info pose at gameTime (get_position 004fd430) when it has a record.
                if (SvGetMoverInfo(ent) is { } info)
                {
                    Span<float> o = stackalloc float[3], a = stackalloc float[3];
                    for (int k = 0; k < 3; ++k)
                    {
                        o[k] = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);
                        a[k] = mem.F32(ent + GE.r_currentAngles + (uint)k * 4);
                    }
                    info.GetPosition(gameTime, o, a);
                    for (int k = 0; k < 3; ++k)
                    {
                        mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = o[k];
                        mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = a[k];
                    }
                }
                SV_LinkEntity(ent);
                continue;
            }
            int moverNum = mem.I16(ent + GE.s_groundEntityNum);
            if (moverNum is 0x3ff or 0x3fe)
                continue;
            BG_AdjustPositionForMover(moverNum, levelTime, gameTime, ent + GE.r_currentOrigin, 0);  // 005fc05b..005fc071 00655d90 (GMoverAdjust.cs)
            SV_LinkEntity(ent);                                                                 // 005fc079..005fc07c 005b8300
        }
        context.Active = true;
    }

    // ===== t6zm 0049f7b0: actors_rewind_context_t::restore (ECX this) =====
    // An active context puts every actor in use back to its saved pose and relinks it.
    internal void Actor_RewindContextRestore(ActorRewindContext context)
    {
        if (!context.Active)
            return;
        for (int i = 0; i < GameObjectCount; ++i)
        {
            uint actor = GameObjectSlot(i);
            if (!ActorSlotInUse(actor))
                continue;
            uint ent = mem.U32(actor + 4);
            Actor_LoadOriginAngles(ent, context.Origins, context.Angles, i);
            SV_LinkEntity(ent);                                                                 // 0049f81f 005b8300
        }
        context.Active = false;
    }

    uint ActorAntilagFrame(int index) =>
        T6GameMemory.Level(GL.level_locals_t.actorAntilagFrames) + (uint)(index % ActorAntilagFrameCount) * ActorAntilagFrameSize;

    // ===== t6zm 00485c50: G_ArchiveActorAntilagFrame =====
    void G_ArchiveActorAntilagFrame()
    {
        int next = LevelI32(GL.level_locals_t.nextActorAntilagFrame);
        uint frame = ActorAntilagFrame(next);
        LevelI32(GL.level_locals_t.nextActorAntilagFrame) = next + 1;
        mem.I32(frame + 0x340) = level_time;
        for (int i = 0; i < GameObjectCount; ++i)
        {
            uint actor = GameObjectSlot(i);
            byte inUse = ActorSlotInUse(actor) ? (byte)1 : (byte)0;
            mem.U8(frame + 0x320 + (uint)i) = inUse;
            if (inUse == 0)
                continue;
            uint ent = mem.U32(actor + 4);
            for (uint k = 0; k < 3; ++k)
            {
                mem.F32(frame + (uint)i * 12 + k * 4) = mem.F32(ent + GE.r_currentOrigin + k * 4);
                mem.F32(frame + 0x180 + (uint)i * 12 + k * 4) = mem.F32(ent + GE.r_currentAngles + k * 4);
            }
            mem.U8(frame + 0x300 + (uint)i) = mem.U8(ent + 0x78);                              // s.lerp.useCount
        }
    }

    // ===== t6zm 008684d0: the archived frame `delta` ms back (delta @EDI, updated to the frame's actual age) =====
    uint G_AntiLag_ActorFrameAt(ref int delta)
    {
        if (delta <= 0)
            return 0;
        int count = LevelI32(GL.level_locals_t.nextActorAntilagFrame);
        int index = count - delta / 50 - 1;
        if (index < count - ActorAntilagFrameCount)
        {
            index = count - ActorAntilagFrameCount;
            delta = (count - index) * 50;
        }
        if (index < 0)
        {
            index = 0;
            delta = count * 50;
        }
        if (index < count)
            return ActorAntilagFrame(index);
        delta = 0;
        return 0;
    }

    // ===== t6zm 00868570: the frame's usable actors (origins @EAX, angles @EDX, frame, valid) =====
    // In use now and in the frame, the same entity use (the frame's byte against s.lerp.useCount), and not standing on a
    // mover (entity_is_a_mover of its physics ground entity).
    void G_AntiLag_ActorFrameValid(uint frame, bool[] valid)
    {
        for (int i = 0; i < GameObjectCount; ++i)
        {
            uint actor = GameObjectSlot(i);
            if (!ActorSlotInUse(actor) || mem.U8(frame + 0x320 + (uint)i) == 0 ||
                mem.U8(frame + 0x300 + (uint)i) != mem.U16(mem.U32(actor + 4) + 0x78))
            {
                valid[i] = false;
                continue;
            }
            valid[i] = !EntityIsAMover(mem.U16(actor + 0x1ba8));                                // 008685d9 006d8ba0
        }
    }

    // ===== t6zm 00868600: G_AntiLag_GetActorFrames(time, origins, angles, valid) =====
    // The archived frames bracketing the time (the older `q + 50` ms back, the newer `q`, q = age rounded down to 50 ms; the
    // same frame counts once); a pose valid in both is interpolated (B - A) * f + A with f = (ageA - age) / (ageA - ageB),
    // one valid in a single frame is copied. False when neither frame exists.
    bool G_AntiLag_GetActorFrames(int time, float[] origins, float[] angles, bool[] valid)
    {
        int age = level_time - time;
        int newer = age / 50 * 50;
        int deltaA = newer + 50, deltaB = newer;
        uint a = G_AntiLag_ActorFrameAt(ref deltaA);
        uint b = G_AntiLag_ActorFrameAt(ref deltaB);
        if (a == b)
            a = 0;
        if (a == 0 && b == 0)
            return false;
        bool[] validA = new bool[GameObjectCount], validB = new bool[GameObjectCount];
        if (a != 0)
            G_AntiLag_ActorFrameValid(a, validA);
        if (b != 0)
            G_AntiLag_ActorFrameValid(b, validB);
        float f = a != 0 && b != 0 ? (float)(deltaA - age) / (float)(deltaA - deltaB) : 0f;
        for (int i = 0; i < GameObjectCount; ++i)
        {
            if (!validA[i] && !validB[i])
                continue;
            valid[i] = true;
            for (uint k = 0; k < 3; ++k)
            {
                uint originOffset = (uint)i * 12 + k * 4, angleOffset = 0x180 + originOffset;
                if (validA[i] && validB[i])
                {
                    float oa = mem.F32(a + originOffset), ob = mem.F32(b + originOffset);
                    float aa = mem.F32(a + angleOffset), ab = mem.F32(b + angleOffset);
                    origins[i * 3 + (int)k] = (ob - oa) * f + oa;
                    angles[i * 3 + (int)k] = (ab - aa) * f + aa;
                }
                else
                {
                    uint frame = validA[i] ? a : b;
                    origins[i * 3 + (int)k] = mem.F32(frame + originOffset);
                    angles[i * 3 + (int)k] = mem.F32(frame + angleOffset);
                }
            }
        }
        return true;
    }

    // ===== t6zm 005bd9f0: G_AntiLag_RewindActorPos(time, store) =====
    // At most 1000 ms back; nothing for a shot within 50 ms. Each actor with an archived pose is moved there (its current
    // pose kept in the store) and relinked.
    internal void G_AntiLag_RewindActorPos(int time, ActorAntilagStore store)
    {
        Array.Clear(store.Origins);
        Array.Clear(store.Angles);
        Array.Clear(store.Active);
        if (level_time - time > 1000)
            time = level_time - 1000;
        if (level_time - time <= 0x32)
            return;
        float[] origins = new float[GameObjectCount * 3], angles = new float[GameObjectCount * 3];
        bool[] valid = new bool[GameObjectCount];
        if (!G_AntiLag_GetActorFrames(time, origins, angles, valid))                            // 005bda66 00868600
            return;
        // 005bda80: a debug dvar (0233c9e4) is read and ignored.
        for (int i = 0; i < GameObjectCount; ++i)
        {
            if (!valid[i])
            {
                store.Active[i] = false;
                continue;
            }
            uint ent = mem.U32(GameObjectSlot(i) + 4);
            Actor_SaveOriginAngles(ent, store.Origins, store.Angles, i);
            Actor_LoadOriginAngles(ent, origins, angles, i);
            SV_LinkEntity(ent);                                                                 // 005bdb2d 005b8300
            store.Active[i] = true;
        }
    }

    // ===== t6zm 00568f20: G_AntiLag_RestoreActorPos(store) =====
    internal void G_AntiLag_RestoreActorPos(ActorAntilagStore store)
    {
        for (int i = 0; i < GameObjectCount; ++i)
        {
            if (!store.Active[i])
                continue;
            uint ent = mem.U32(GameObjectSlot(i) + 4);
            Actor_LoadOriginAngles(ent, store.Origins, store.Angles, i);
            SV_LinkEntity(ent);                                                                 // 00568f8d 005b8300
            store.Active[i] = false;
        }
    }
}
