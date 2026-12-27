using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired t6zm.exe: SP_ZBarrier 006a0a40, FinishSpawningAll 006b42a0,
    // RunZBarrier 00652110, Think 004b1850, SetPieceState 005ae630.
    // Entity union: type index +54, packed pieces +58, server piece state +22c.
    readonly Dictionary<uint, ushort> zBarrierEntityClassnames_ = [];
    int zBarrierEntitiesSpawned;

    internal int DiagnosticSpawnedZBarrierCount => zBarrierEntitiesSpawned;
    internal int DiagnosticLiveZBarrierCount => zBarrierEntityClassnames_.Count;
    /// <summary>DIAGNOSTIC (flow harness): the server piece states (+22c, stride 8) of a bound zbarrier, as getnumzbarrierpieces counts them.</summary>
    internal byte[] DiagnosticZBarrierPieceStates(uint ent) =>
        [.. Enumerable.Range(0, ZBarrierType(ent).Boards.Length).Select(i => mem.U8(ent + 0x22c + (uint)i * 8))];

    void SP_ZBarrier(uint ent)
    {
        mem.U32(ent + GE.flags) |= 0x1000;
        mem.I32(ent + GE.nextthink) = level_time + 50;
        mem.U8(ent + GE.handler) = 32;
        mem.U16(ent + GE.s_eType) = 20;
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.useCount) = (ushort)(mem.U16(ent + GE.useCount) + 1);
        G_SetOrigin(ent, ReadVec(ent + GE.r_currentOrigin));
        G_SetAngle(ent, ReadVec(ent + GE.r_currentAngles));
        G_DObjUpdate(ent);
        SV_LinkEntity(ent);
        ushort classname = mem.U16(ent + GE.classname);
        sl.SL_AddRefToString(classname);
        zBarrierEntityClassnames_.Add(ent, classname);
        mem.Clear(ent + 0x22c, 0x30);
        ++zBarrierEntitiesSpawned;
    }

    ZBarrierTypePreload ZBarrierType(uint ent)
    {
        int index = mem.I32(ent + 0x54);
        if (index < 1 || index > levelZBarrierTypes_.Count)
            throw new InvalidDataException($"ZBarrier entity {T6GameMemory.EntNum(ent)} has unbound type {index}.");
        return levelZBarrierTypes_[index - 1];
    }

    void G_ZBarrier_FinishSpawningAll()
    {
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.U16(ent + GE.s_eType) != 20) continue;
            string classname = S(sl.SL_ConvertToString(mem.U16(ent + GE.classname))).ToLowerInvariant();
            if (!classname.StartsWith("zbarrier_", StringComparison.Ordinal) ||
                !zBarrierTypes_.TryGetValue(classname[9..], out var type))
                throw new InvalidDataException($"Spawned ZBarrier '{classname}' has no authenticated preload owner.");
            mem.I32(ent + 0x54) = type.ServerIndex;
            for (int board = 0; board < type.Boards.Length; ++board)
            {
                uint state = ent + 0x22c + (uint)board * 8;
                mem.U8(state) = 0;
                mem.U8(state + 1) = 121; // x87 fistp(120.78947 + 2^-30), nearest-even.
                mem.I32(state + 4) = level_time;
                uint packed = ent + 0x58 + (uint)board * 2;
                mem.U8(packed) |= 4;
                mem.U8(packed + 1) = 255;
                ZBarrier_SetCollisionState(ent, board, true);
            }
        }
    }

    void ZBarrier_SetCollisionState(uint ent, int piece, bool enabled)
    {
        var dobj = Com_GetServerDObj(T6GameMemory.EntNum(ent));
        if (dobj == null) return;
        int bone = SV_DObjGetBoneIndex(ent, scr_const[$"tag_board_{piece + 1}"]);
        if (bone < 0) return;
        var bits = EntityPartBits(ent);
        uint mask = 0x80000000u >> (bone & 31);
        if (enabled) bits[bone >> 5] &= ~mask; else bits[bone >> 5] |= mask;
        DObjSetHidePartBits(dobj, bits);
        for (uint i = 0; i < 5; ++i) mem.U32(ent + 0xa4 + i * 4) = bits[i];
    }

    void ZBarrier_SetPieceState(uint ent, int piece, int state, float scalar)
    {
        var type = ZBarrierType(ent);
        uint server = ent + 0x22c + (uint)piece * 8;
        uint packed = ent + 0x58 + (uint)piece * 2;
        mem.U8(server) = (byte)state;
        float encoded = ((scalar - 0.1f) * 0.52631581f) * 255f;
        mem.U8(server + 1) = unchecked((byte)(int)Math.Round((double)encoded + 9.313225746154785e-10));
        mem.I32(server + 4) = level_time;
        switch (state)
        {
            case 0: case 4:
                mem.U8(packed) |= 4; mem.U8(packed + 1) = 255;
                ZBarrier_SetCollisionState(ent, piece, true); break;
            case 1:
                mem.U8(server + 2) = 2; mem.U8(packed) &= 0xfb; mem.U8(packed + 1) = 0;
                ZBarrier_SetCollisionState(ent, piece, false); break;
            case 2:
                mem.U8(packed) &= 0xfb; mem.U8(packed + 1) = 255;
                if (Database.Memory.I32(type.Definition + L.ZBarrierDef.autoHideOpenPieces) != 0) mem.U8(packed) |= 8;
                ZBarrier_SetCollisionState(ent, piece, false); break;
            case 3:
                mem.U8(server + 2) = 0; mem.U8(packed) |= 4; mem.U8(packed + 1) = 0;
                if (Database.Memory.I32(type.Definition + L.ZBarrierDef.autoHideOpenPieces) != 0) mem.U8(packed) &= 0xf7;
                break;
        }
    }

    void ZBarrier_Think(uint ent)
    {
        var type = ZBarrierType(ent);
        for (int piece = 0; piece < type.Boards.Length; ++piece)
        {
            uint server = ent + 0x22c + (uint)piece * 8;
            if (mem.U8(server) is not (1 or 3)) continue;
            uint packed = ent + 0x58 + (uint)piece * 2;
            int anim = (mem.U8(packed) & 4) != 0 ? 2 : 1;
            var parts = type.Boards[piece].Tree.Anims.Entries[anim].Parts
                ?? throw new InvalidDataException($"ZBarrier {type.Name} piece {piece} state requires animation {anim}.");
            var asset = Database.Find(XAssetType.XAnimParts, parts.Name)
                ?? throw new InvalidDataException($"ZBarrier animation {parts.Name} owner retired.");
            float length = Database.Memory.U16(asset.Header + L.XAnimParts.numframes) /
                Database.Memory.F32(asset.Header + L.XAnimParts.framerate) * 1000f;
            float scalar = ((mem.U8(server + 1) * 0.0039215689f) * 1.9f) + 0.1f;
            int duration = T6GrenadeMath.Cvttss2si(T6GrenadeMath.Cvttss2si(length) * scalar);
            float time = (float)(level_time - mem.I32(server + 4)) / duration;
            float clamped = time - 1f >= 0 ? 1f : time;
            if (-time >= 0) clamped = 0;
            mem.U8(packed + 1) = unchecked((byte)T6GrenadeMath.Cvttss2si(clamped * 255f));
            if (mem.U8(packed + 1) == 255) ZBarrier_SetPieceState(ent, piece, mem.U8(server + 2), 1f);
        }
        mem.I32(ent + GE.nextthink) = level_time + 50;
    }

    void G_RunZBarrier(uint ent)
    {
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0) G_GeneralLink(ent);
        G_RunThink(ent);
    }

    void RetireZBarrierEntity(uint ent)
    {
        if (zBarrierEntityClassnames_.Remove(ent, out ushort classname)) sl.SL_RemoveRefToString(classname);
    }

    void RetireZBarrierEntities()
    {
        foreach (ushort classname in zBarrierEntityClassnames_.Values) sl.SL_RemoveRefToString(classname);
        zBarrierEntityClassnames_.Clear();
    }
}
