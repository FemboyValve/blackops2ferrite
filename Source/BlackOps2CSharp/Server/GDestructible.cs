using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Destructibles, the part a destructible entity's model update and release use: the instance table (64 slots of 0x70 bytes,
// t6mp 02bbb630), the per-piece state each instance owns (24 bytes per piece, from the 0x12000-byte pool at 02bcfab0), the
// enabled-label list (02bb81d0 / count 02be1abc), and the three functions that run when an entity with a destructible def
// (eFlags & 0x20000) gets its model:
//
//   G_InitDestructibles        005f5140  every slot free (entity number 0x3ff), the slot's tail cleared, +0x28 = 1.
//   Destructible_Alloc         005277b0  the first free slot; "Ran out of destructibles Max is 64" when there is none.
//   Destructible_Free          0067f2c0  the entity's slot released (G_FreeEntity 0069a77f).
//   Destructible_ModelUpdate   005d0fe0  G_DObjUpdate's call (004bd7bf): the def is found through the entity's configstring
//                                         0xaa2 + index, an instance is made, each piece's state starts at the piece's health,
//                                         the base piece's model replaces the model list's first model (the pristine model
//                                         for an instance with flag 4), the first stage's loop sound is the entity's.
//   Destructible_HiddenParts   0057a490  the DObj's hidden part bits (entity state partBits): every piece's hideBones OR'd in,
//                                         the current stage's showBone of every piece cleared.
//   Destructible_StageIndex    00556360  the stage a piece is in for its health.
//
// The instance (0x70): +0 entity number, +4 the piece states, +0xc a byte, +0x10 the piece count, +0x14 the def (a zone
// address), +0x18 flags (2: the piece states are initialised, 4: the pristine model is shown), +0x1c..+0x6c cleared on release.
// The piece state (0x18): +0 health (short, -1: the piece's enable label is on), +4 the burn effect handle, +0xc, +0x10, +0x14.
//
// Not ported (loud traps at their t6mp address): a piece state with a burn effect handle (only damage sets one, and the damage
// of a destructible traps), the label-enabling script function (005d22de -> 00548150).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint DestructibleLabels = 0x02bb81d0;             // int[] of enabled labels
    const int DestructibleLabelsSize = 0x3460;              // up to the instance table (02bbb630)
    const uint DestructibleTable = 0x02bbb630;
    const int DestructibleSlots = 0x40;
    const int DestructibleSlotSize = 0x70;
    const uint DestructiblePoolBuffer = 0x02bcfab0;
    const int DestructiblePoolSize = 0x12000;
    const uint DestructiblePoolHandle = 0x02be1ab0;         // non-zero once the pool is created (005d112b)
    const uint DestructibleCount = 0x02be1ab8;              // instances in use
    const uint DestructibleLabelCount = 0x02be1abc;
    const int DestructiblePieceStateSize = 0x18;
    const int DestructibleStagesPerPiece = 5;
    const uint DestructibleEntFlag = 0x20000;               // eFlags: the entity has a destructible def

    // ===== t6mp 005f5140: G_InitDestructibles =====
    void G_InitDestructibles()
    {
        for (int i = 0; i < DestructibleSlots; ++i)
        {
            uint slot = DestructibleTable + (uint)(i * DestructibleSlotSize);
            mem.I32(slot) = 0x3ff;                                                              // 005f514e
            mem.Clear(slot + 0x1c, 0x50);                                                       // 005f5155 memset
            mem.I32(slot + 0x28) = 1;                                                           // 005f515a
        }
    }

    // ===== t6mp 005277b0: Destructible_Alloc() =====
    uint Destructible_Alloc()
    {
        for (int i = 0; i < DestructibleSlots; ++i)
        {
            uint slot = DestructibleTable + (uint)(i * DestructibleSlotSize);
            if (mem.I32(slot) != 0x3ff)
                continue;
            ++mem.U32(DestructibleCount);                                                       // 005277e8
            mem.U32(slot + 8) = 0;
            mem.U8(slot + 0xc) = 0;
            return slot;
        }
        throw Com_Error(1, $"Ran out of destructibles Max is {DestructibleSlots}");             // 005277d4 004ecfd0
    }

    // ===== t6mp 0067f2c0: Destructible_Free(inst) =====
    void Destructible_Free(uint inst)
    {
        if (mem.I32(inst) == 0x3ff)
            return;
        int pieces = mem.I32(inst + 0x10);
        for (int i = 0; i < pieces; ++i)
        {
            if (mem.U32(mem.U32(inst + 4) + (uint)(i * DestructiblePieceStateSize) + 4) != 0)
                throw Trap(0x0059b310, "Destructible_Free: a piece's burn effect handle is not ported (only destructible damage sets one)");
        }
        DestructiblePool_Free(mem.U32(inst + 4));                                               // 0067f304 0068d100
        mem.U32(inst + 4) = 0;
        --mem.U32(DestructibleCount);                                                           // 0067f311
        mem.I32(inst) = 0x3ff;
        mem.U32(inst + 0x14) = 0;
        mem.U32(inst + 8) = 0;
        mem.U32(inst + 0x18) = 0;
        mem.Clear(inst + 0x1c, 0x50);
        mem.U8(inst + 0xc) = 0;
    }

    // ===== the destructible pieces' pool: created on first use (005d112b..005d1150), allocated from / freed to (GDestructiblePool.cs) =====
    // The handle (02be1ab0) is the pool's address: 0040f160 returns the pool it initialised (the buffer at 02bcfab0).
    uint DestructiblePool()
    {
        if (mem.U32(DestructiblePoolHandle) == 0)
            mem.U32(DestructiblePoolHandle) = T6PiecePool.Create(mem.Space, DestructiblePoolBuffer, DestructiblePoolSize, 2, 0, 0x00c0d194, 0);   // 005d1148 0040f160
        return mem.U32(DestructiblePoolHandle);
    }

    uint DestructiblePool_Alloc(int size)
    {
        uint block = T6PiecePool.Alloc(mem.Space, DestructiblePool(), size, 4);                // 005d1166 005ce710
        if (block == 0)
            throw Trap(0x005d118c, $"the destructible pieces' pool has no {size}-byte block left (retail clears NULL)");
        return block;
    }

    void DestructiblePool_Free(uint block) => T6PiecePool.Free(mem.Space, mem.U32(DestructiblePoolHandle), block);   // 0067f304 0068d100

    // ===== t6mp 006da3d0: the label is in the enabled-label list =====
    bool Destructible_LabelEnabled(ushort label)
    {
        if (label == 0)
            return false;
        int count = mem.I32(DestructibleLabelCount);
        for (int i = 0; i < count; ++i)
        {
            if (mem.U32(DestructibleLabels + (uint)(i * 4)) == label)
                return true;
        }
        return false;
    }

    // ===== t6mp 00556360: Destructible_StageIndex(def, piece, health) =====
    // The first stage whose break health (a fraction of the piece's health) the health reaches; 5 when it reaches the last
    // stage's break health or the stage has no bone to show.
    internal static int Destructible_StageIndex(XMemory z, uint def, int piece, int health)
    {
        uint pieceBase = z.U32(def + (uint)L.DestructibleDef.pieces) + (uint)(piece * L.DestructiblePiece.Size);
        float healthF = health;
        float pieceHealthF = z.I32(pieceBase + (uint)L.DestructiblePiece.health);
        for (int i = 0; i < DestructibleStagesPerPiece; ++i)
        {
            uint stage = pieceBase + (uint)(i * L.DestructibleStage.Size);
            float threshold = pieceHealthF * z.F32(stage + (uint)L.DestructibleStage.breakHealth);
            if (healthF >= threshold)
                return z.U16(stage + (uint)L.DestructibleStage.showBone) == 0 ? 5 : i;         // 005563c1
            if (z.U16(stage + (uint)L.DestructibleStage.showBone) == 0)
                return piece != 0 || i <= 0 ? 5 : i - 1;                                        // 005563d6
        }
        return 5;
    }

    // ===== t6mp 0057a490: Destructible_HiddenParts(inst, partBits) =====
    // z: the zone's memory (the def, its model); g: the game's (the instance, its piece states, the entity state's partBits). Bone
    // indices are bytes: a model with more than 160 bones writes past the five partBits words, as retail does.
    internal static void Destructible_HiddenParts(XMemory z, XMemory g, uint inst, uint partBits)
    {
        uint def = g.U32(inst + 0x14);
        int numPieces = z.I32(def + (uint)L.DestructibleDef.numPieces);
        uint pieces = z.U32(def + (uint)L.DestructibleDef.pieces);
        for (int i = 0; i < numPieces && i < 0x100; ++i)
        {
            uint hide = pieces + (uint)(i * L.DestructiblePiece.Size) + (uint)L.DestructiblePiece.hideBones;
            for (int k = 0; k < 5; ++k)
                g.W32(partBits + (uint)(k * 4), g.U32(partBits + (uint)(k * 4)) | z.U32(hide + (uint)(k * 4)));   // 0057a4d6..0057a529
        }
        uint model = z.U32(def + (uint)L.DestructibleDef.model);
        for (int i = 0; i < numPieces && i < 0x100; ++i)
        {
            uint state = g.U32(inst + 4) + (uint)(i * DestructiblePieceStateSize);
            uint pieceBase = pieces + (uint)(i * L.DestructiblePiece.Size);
            int stage = Destructible_StageIndex(z, def, i, g.I16(state));                       // 0057a5a3..0057a5d8
            uint bone;
            if (stage != 5)
                bone = z.U16(pieceBase + (uint)(stage * L.DestructibleStage.Size));            // 0057a5dd
            else
            {
                // 0057a60d: the stage before the first one without a bone (5, one past the array, when that is the first; 0057a6a9),
                // stage 0 when every stage has one (0057a627); a burning piece (a handle) whose stage has a physics preset shows
                // that stage's bone.
                int c = 0;
                while (c < DestructibleStagesPerPiece && z.U16(pieceBase + (uint)(c * L.DestructibleStage.Size)) != 0)
                    ++c;
                c = c == DestructibleStagesPerPiece ? 0 : c == 0 ? 5 : c - 1;
                bone = 0;
                if (z.U32(pieceBase + (uint)(c * L.DestructibleStage.Size) + (uint)L.DestructibleStage.physPreset) != 0 &&
                    g.U32(state + 4) != 0)
                    bone = z.U16(pieceBase + (uint)(c * L.DestructibleStage.Size));             // 0057a63f
            }
            if (bone == 0)
                continue;
            // 0057a65c 00440a10: the model's bone with the script string, its index.
            if (!XModelBoneIndex(z, model, bone, out int boneIndex))
                continue;
            uint word = partBits + (uint)((boneIndex >> 5) * 4);
            g.W32(word, g.U32(word) & ~(0x80000000u >> (boneIndex & 31)));                      // 0057a679..0057a685
        }
    }

    // ===== t6mp 00440a10: the index of the bone with the script string among the model's bone names (XModel +8, numBones +4) =====
    internal static bool XModelBoneIndex(XMemory z, uint model, uint name, out int index)
    {
        int numBones = z.U8(model + (uint)L.XModel.numBones);
        uint names = z.U32(model + 8);
        for (int i = 0; i < numBones; ++i)
        {
            if (z.U16(names + (uint)(i * 2)) == name)
            {
                index = (byte)i;
                return true;
            }
        }
        index = 0;
        return false;
    }

    // ===== t6mp 00654b90: the sound alias hash =====
    // NULL and "" are 0; else h = 0x1505, h = h * 0x1003f + tolower(c); 0 becomes 1.
    static uint SoundAliasHash(string name)
    {
        if (name.Length == 0)
            return 0;
        uint h = 0x1505;
        foreach (char c in name)
            h = h * 0x1003f + (uint)(sbyte)char.ToLowerInvariant(c);
        return h == 0 ? 1 : h;
    }

    // ===== t6mp 005d0fe0: Destructible_ModelUpdate(ent, models, count) (server 005f3400) =====
    // models[0] is the model list's first model (the zone address of an XModel) and is replaced by the destructible's.
    internal void Destructible_ModelUpdate(uint ent, uint[] models)
    {
        if ((mem.U32(ent + GE.s_eFlags) & DestructibleEntFlag) == 0)
            return;
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType is 1 or 2 || mem.U32(ent + GE.client) != 0 || eType is 0x10 or 0x12)
            return;
        XMemory z = Database.Memory;
        uint inst = mem.U32(ent + (uint)GL.gentity_t.destructible);
        uint def = inst != 0 ? mem.U32(inst + 0x14) : 0;
        if (def == 0)
        {
            byte index = mem.U8(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un1));
            def = DestructibleDefPrecache_FastFile(SV_GetConfigstring(0xaa2 + index));         // 005d1063 0055a9a0, 005d106d 008e8fa0
            if (inst != 0)
            {
                mem.U32(inst + 0x14) = def;
                if (def == 0)
                    return;
                mem.I32(inst + 0x10) = z.I32(def + (uint)L.DestructibleDef.numPieces);
            }
        }
        if (def == 0)
            return;
        uint pieces = z.U32(def + (uint)L.DestructibleDef.pieces);
        int numPieces = z.I32(def + (uint)L.DestructibleDef.numPieces);
        if (mem.U32(ent + (uint)GL.gentity_t.destructible) == 0)
        {
            inst = Destructible_Alloc();                                                        // 005d10d2
            mem.U32(ent + (uint)GL.gentity_t.destructible) = inst;
            mem.U32(inst + 0x14) = def;
            mem.I32(ent + (uint)GL.gentity_t.health) = z.I32(pieces + (uint)L.DestructiblePiece.health);   // 005d10e3
            mem.I32(inst + 0x10) = numPieces;
        }
        inst = mem.U32(ent + (uint)GL.gentity_t.destructible);
        mem.I32(inst) = mem.I32(ent + GE.s_number);                                             // 005d1107
        if ((mem.U32(inst + 0x18) & 2) == 0)
        {
            int bytes = numPieces * DestructiblePieceStateSize;
            uint states = DestructiblePool_Alloc(bytes);                                        // 005d1166 005ce710
            mem.U32(inst + 4) = states;
            mem.Clear(states, bytes);                                                           // 005d118c memset
        }
        for (int piece = 0; piece < numPieces && piece < 0x100; ++piece)
        {
            uint pieceBase = pieces + (uint)(piece * L.DestructiblePiece.Size);
            uint state = mem.U32(inst + 4) + (uint)(piece * DestructiblePieceStateSize);
            if ((mem.U32(inst + 0x18) & 2) == 0)
            {
                mem.U16(state) = z.U16(pieceBase + (uint)L.DestructiblePiece.health);           // 005d11d0
                mem.U32(state + 0x10) = 0;
                mem.U32(state + 0xc) = 0;
                mem.U32(state + 0x14) = 0;
            }
            if (Destructible_LabelEnabled(z.U16(pieceBase + (uint)L.DestructiblePiece.enableLabel)))   // 005d1211 006da3d0
            {
                mem.I16(state) = -1;                                                            // 005d122d
                continue;
            }
            if (piece != 0)
                continue;
            models[0] = (mem.U32(inst + 0x18) & 4) != 0
                ? z.U32(def + (uint)L.DestructibleDef.pristineModel)
                : z.U32(def + (uint)L.DestructibleDef.model);                                   // 005d124c / 005d125a
            if (level_initializing != 0)
                G_SetModel(ent, ZoneString(z.U32(models[0])));                                  // 005d127b 004a8b40
            if ((mem.U32(inst + 0x18) & 2) == 0)
            {
                int stage = Destructible_StageIndex(z, def, 0, mem.I16(mem.U32(inst + 4)));     // 005d1298 00556360
                uint loopSound = z.U32(pieces + (uint)(stage * L.DestructibleStage.Size) + (uint)L.DestructibleStage.loopSound);
                if (loopSound != 0)
                {
                    mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundId)) = SoundAliasHash(ZoneString(loopSound));   // 005d12b1 00651f20
                    mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundFade)) = 1000;                                  // 005d12c4
                }
            }
        }
        inst = mem.U32(ent + (uint)GL.gentity_t.destructible);
        if (inst != 0)
        {
            mem.U8(ent + (uint)GL.gentity_t.takedamage) = 1;                                    // 005d12ec
            mem.U32(inst + 0x18) |= 2;
            Destructible_HiddenParts(z, mem.Space, inst, ent + (uint)(GL.gentity_t.s + GL.entityState_s.partBits));   // 005d1305 0057a490
        }
    }
}
