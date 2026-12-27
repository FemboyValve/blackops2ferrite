using System.Numerics;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// The actor corpses: Actor_BecomeCorpse (an actor whose death think finished is replaced by an ET_ACTOR_CORPSE entity in
// one of eight reserved slots, 0x36..0x3d), the corpse records g_scr_data.actorCorpseInfo (t6zm 02402fd8, 0x820 a record:
// tree +0, entnum +4, time +8, falling +818), their choice, release and count (G_UpdateActorCorpses).
internal sealed partial class T6ServerGame
{
    sealed class ActorCorpse
    {
        public int Entity = -1, Time;
        public bool Falling;
        public T6XAnimTree? Tree;
    }
    const int ActorCorpseRecords = 8;
    readonly ActorCorpse[] actorCorpses = [new(), new(), new(), new(), new(), new(), new(), new()];

    /// <summary>g_skinErrorFlags (t6zm 03a1af78): the renderer's skinned-vertex cache overflow flags (1: hold the corpse
    /// count, 2: remove the corpses). Only the retail renderer's skinning writes them; no ported renderer does.</summary>
    readonly uint g_skinErrorFlags = 0;

    // ===== t6zm 0082ef40 (the actor corpse half): every record free; the Zombies guard 00915920 keeps the trees
    //       unallocated until a corpse needs one =====
    void G_InitActorCorpses()
    {
        foreach (var corpse in actorCorpses)
            corpse.Entity = -1;
    }

    // ===== t6zm 0082eff0 (the actor corpse half): every allocated corpse tree freed (00915920 -> 00515ed0) =====
    void G_FreeActorCorpseTrees()
    {
        foreach (var corpse in actorCorpses)
        {
            if (corpse.Tree == null)
                continue;
            corpse.Tree.XAnimFreeTree();
            corpse.Tree = null;
        }
    }

    // ===== t6zm 005d6ac0: ActorCorpse_Free(ent) =====
    // The record holding the entity is released; when none holds it, retail's index stays 0 and record 0 is released.
    void ActorCorpse_Free(uint ent)
    {
        int number = mem.I32(ent + GE.s_number);
        int index = Array.FindIndex(actorCorpses, corpse => corpse.Entity == number);
        actorCorpses[index < 0 ? 0 : index].Entity = -1;
    }

    // ===== t6zm 00587970: G_UpdateActorCorpses =====
    void G_UpdateActorCorpses()
    {
        if ((g_skinErrorFlags & 2) != 0)
            G_RemoveAllActorCorpses();                                                          // 00587979 0053ffd0
        if ((g_skinErrorFlags & 1) != 0)
            return;
        int count = DvarInt("ai_corpseCount");                                                  // 0058798e 006a74c0
        // 00587998 0058f7b0 (the splitscreen test) answers false in this executable: no division by 00683ed0.
        if (LevelI32(GL.level_locals_t.actorCorpseCount) != count)
            G_RemoveActorCorpses(count);                                                        // 005879b8 0050aaa0
    }

    // ===== t6zm 0053ffd0: G_RemoveAllActorCorpses =====
    void G_RemoveAllActorCorpses()
    {
        for (int i = 0; i < LevelI32(GL.level_locals_t.actorCorpseCount); ++i)
        {
            if (Actor_CorpseRecord(i).Entity >= 0)
                G_FreeEntity(T6GameMemory.Ent(Actor_CorpseRecord(i).Entity));                   // 0053fff4 005b8b20
        }
    }

    // ===== t6zm 0050aaa0: G_RemoveActorCorpses(count) =====
    // The records at or past the new count lose their entities; the count is stored.
    void G_RemoveActorCorpses(int count)
    {
        for (int i = count; i < LevelI32(GL.level_locals_t.actorCorpseCount); ++i)
        {
            if (Actor_CorpseRecord(i).Entity >= 0)
                G_FreeEntity(T6GameMemory.Ent(Actor_CorpseRecord(i).Entity));                   // 0050aad3 005b8b20
        }
        LevelI32(GL.level_locals_t.actorCorpseCount) = count;
    }

    ActorCorpse Actor_CorpseRecord(int index) =>
        (uint)index < ActorCorpseRecords ? actorCorpses[index]
            : throw Trap(0x02402fd8, $"g_scr_data.actorCorpseInfo[{index}] is outside the eight records");

    // ===== t6zm 005c7ca0: G_GetFreeActorCorpseIndex(reuseFree) =====
    // With reuseFree, the first free record. Otherwise (or with none free) a record's entity is released: the farthest
    // behind the player's eye, else the farthest within 45 degrees of its view's side (dist^2 / 2 >= dot^2), else the
    // farthest. No record in use: -1.
    int G_GetFreeActorCorpseIndex(bool reuseFree)
    {
        float behind = -1f, side = -1f, any = -1f;                                              // c4770c
        int behindIndex = 0, sideIndex = 0, anyIndex = 0;
        Vector3 eye, forward;
        bool flat = true;
        uint player = G_FindClassname(0, scr_const["player"]);                                  // 005c7cdd 0065f370
        if (player == 0)
        {
            eye = Vector3.Zero;
            forward = new(0f, 1f, 0f);
        }
        else
        {
            float[] e = Sentient_GetEye(mem.U32(player + GL.gentity_t.sentient));               // 005c7cf9 00495110
            eye = new(e[0], e[1], e[2]);
            Vector3 view = G_GetPlayerViewForward(player);                                      // 005c7d06 00647540
            float length = MathF.Sqrt(view.Y * view.Y + view.X * view.X);
            float inverse = 1f / (-length < 0f ? length : 1f);
            forward = new(view.X * inverse, view.Y * inverse, inverse * 0f);
            if (length == 0f)
            {
                forward = G_GetPlayerViewForward(player);                                       // 005c7d8f 00647540
                flat = false;
            }
        }
        bool used = false;
        int count = LevelI32(GL.level_locals_t.actorCorpseCount);
        for (int i = 0; i < count; ++i)
        {
            ActorCorpse corpse = Actor_CorpseRecord(i);
            if (corpse.Entity == -1)
            {
                if (reuseFree)
                    return i;
                continue;
            }
            uint origin = T6GameMemory.Ent(corpse.Entity) + GE.r_currentOrigin;
            float dx = mem.F32(origin) - eye.X, dy = mem.F32(origin + 4) - eye.Y, dz = mem.F32(origin + 8) - eye.Z;
            used = true;
            if (flat)
                dz = 0f;
            float distance = dy * dy + dx * dx;
            float dot = dy * forward.Y + dx * forward.X;
            dot += dz * forward.Z;
            distance += dz * dz;
            if (0f > dot && distance > behind)
            {
                behind = distance;
                behindIndex = i;
            }
            if (distance * 0.5f >= dot * dot && distance > side)
            {
                side = distance;
                sideIndex = i;
            }
            if (distance > any)
            {
                any = distance;
                anyIndex = i;
            }
        }
        if (!used)
            return -1;
        int chosen = behind != -1f ? behindIndex : side != -1f ? sideIndex : anyIndex;
        G_FreeEntity(T6GameMemory.Ent(Actor_CorpseRecord(chosen).Entity));                     // 005c7f4b 005b8b20
        actorCorpses[chosen].Entity = -1;
        return chosen;
    }

    // ===== t6zm 004f3640: G_SpawnActorClone =====
    // The reserved ring of eight entities from 0x36 (level.currentActorClone); a slot still in use is freed first. The
    // toggle bit 2 of s.eFlags flips across reuses.
    uint G_SpawnActorClone()
    {
        int index = LevelI32(GL.level_locals_t.currentActorClone);
        uint ent = T6GameMemory.Ent(index + 0x36);
        LevelI32(GL.level_locals_t.currentActorClone) = (index + 1) & 7;
        uint toggle = ~mem.U32(ent + GE.s_eFlags) & 2;
        if (mem.U8(ent + GE.r_inuse) != 0)
            G_FreeEntity(ent);                                                                  // 004f367a 005b8b20
        G_InitGentity(ent);                                                                     // 004f3683 005d7a30
        mem.U32(ent + GE.s_eFlags) = toggle;
        return ent;
    }

    // ===== t6zm 005c3510: Actor_BecomeCorpse(self) =====
    // The dead actor's entity hands its pose, bounds and model to a clone (ET_ACTOR_CORPSE, handler 3, think in 300 ms)
    // whose corpse record gets a copy of the actor's animation tree; the actor is freed, its entity notified "death" and
    // released from script. Retail returns 0: the caller frees the actor's entity.
    bool Actor_BecomeCorpse(uint self)
    {
        uint actor = mem.U32(self + GL.gentity_t.actor);
        _ = Actor_MotionIsProne(actor);                                                         // 005c3531 0050d060: its expiry stores
        int selfNumber = mem.I32(self + GE.s_number);
        Actor_EventListener_RemoveEntity(selfNumber);                                           // 005c3539 0042fc90
        uint ent = G_SpawnActorClone();                                                         // 005c353e 004f3640
        mem.U16(ent + 0x78) = unchecked((ushort)(mem.U16(ent + GE.useCount) + 1));              // s.lerp.useCount
        mem.U32(ent + GE.s_eFlags) = (mem.U32(self + GE.s_eFlags) & 0xfffffffd) | (mem.U32(ent + GE.s_eFlags) & 2) | 0x40010;
        G_SetOrigin(ent, ReadVec(self + GE.r_currentOrigin));                                   // 005c3571 005bb170
        G_SetAngle(ent, ReadVec(self + GE.r_currentAngles));                                    // 005c357e 005ecfc0
        mem.U8(ent + 0xc) = 6;                                                                  // s.lerp.pos.trType TR_GRAVITY
        mem.I32(ent + 0x10) = level_time;                                                       // trTime
        mem.F32(ent + 0x24) = mem.F32(self + 0x24);                                             // trDelta
        mem.F32(ent + 0x28) = mem.F32(self + 0x28);
        mem.F32(ent + 0x2c) = mem.F32(self + 0x2c);
        mem.U8(ent + GL.gentity_t.physicsObject) = 1;
        mem.U16(ent + GE.s_eType) = 0x12;                                                       // ET_ACTOR_CORPSE
        T6ServerDObj dobj = Com_GetServerDObj(selfNumber)                                       // 005c35b8 0053fab0
            ?? throw Trap(0x005c35be, "Actor_BecomeCorpse: the actor has no server DObj (retail reads its tree through null)");
        T6XAnimTree source = dobj.ActorAnimationTree
            ?? throw Trap(0x005c35be, "Actor_BecomeCorpse: the actor's server DObj has no animation tree");   // 00b058e0
        const float maxDrift = 80f;                                                             // c7b9d8
        if (mem.F32(ent + 0x24) > maxDrift)
            mem.F32(ent + 0x24) = maxDrift;
        if (mem.F32(ent + 0x28) > maxDrift)
            mem.F32(ent + 0x28) = maxDrift;
        mem.I32(ent + GL.gentity_t.field36_0x22c) = level_time;
        int index = G_GetFreeActorCorpseIndex(true);                                            // 005c35ff 005c7ca0
        ActorCorpse corpse = Actor_CorpseRecord(index);
        corpse.Entity = mem.I32(ent + GE.s_number);
        corpse.Time = level_time;
        corpse.Falling = true;
        // 005c3629 00915920: the Zombies guard answers true: the record's tree is (re)made for the actor type's anims.
        T6XAnims anims = ResolveActorAnimTree((byte)mem.U16(self + 0x6a));                     // 005c3633 005fcfb0
        if (corpse.Tree == null || !ReferenceEquals(corpse.Tree.Anims, anims))
        {
            corpse.Tree?.XAnimFreeTree();                                                       // 005c365d 00515ed0
            corpse.Tree = new T6XAnimTree(anims, ActorAnimationPool);                           // 005c366a 00473d70
        }
        T6XAnimTree.XAnimCloneAnimTree(source, corpse.Tree);                                    // 005c367e 0068d610
        mem.U8(ent + GE.r_svFlags) = 2;
        mem.U16(ent + GE.s_groundEntityNum) = 0x3ff;
        mem.Bytes(self + GE.r_mins, 24).CopyTo(mem.Bytes(ent + GE.r_mins, 24));                // r.mins, r.maxs
        mem.Bytes(self + 0x11c, 24).CopyTo(mem.Bytes(ent + 0x11c, 24));                         // r.absmin, r.absmax
        mem.Bytes(self + 0x90, 16).CopyTo(mem.Bytes(ent + 0x90, 16));                           // s.un2
        mem.U32(ent + GE.clipmask) = 0x10001;
        mem.U32(ent + GE.r_contents) = 0x4004000;
        mem.U8(ent + GE.handler) = 3;
        mem.I32(ent + GE.nextthink) = level_time + 300;
        mem.U16(ent + GE.model) = mem.U16(self + GE.model);
        mem.U16(ent + 0xe2) = mem.U16(self + 0xe2);
        mem.U32(ent + 0x54) = mem.U32(self + 0x54);
        mem.U32(ent + 0x5c) = mem.U32(self + 0x5c);
        mem.U16(ent + 0x6a) = mem.U16(self + 0x6a);
        mem.U16(ent + 0x7a) = mem.U16(self + 0x7a);
        mem.U8(self + GL.gentity_t.physicsObject) = 1;
        byte trType = mem.U8(self + 0xc);
        G_SetOrigin(ent, ReadVec(self + GE.r_currentOrigin));                                   // 005c37d0 / 005c37e6 005bb170
        mem.U8(ent + 0xc) = trType is >= 0xc and <= 0xe ? trType : (byte)0;                     // a ragdoll keeps its type
        Actor_Free(actor);                                                                      // 005c37f3 00663fd0
        GscVm.Scr_NotifyNum(inst, selfNumber, 0, scr_const["death"], 0);                       // 005c3803 0069f070
        GscVariable.Scr_FreeEntityNum(inst, selfNumber, 0);                                     // 005c380f 004e4110
        G_DObjUpdate(ent);                                                                      // 005c3815 00684b50
        SV_LinkEntity(ent);                                                                     // 005c381b 005b8300
        return false;
    }
}
