using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Authenticated t6zm.exe 008582a0..008593d0; canonical MP registration keys.
    // Receipts: build/t6-transit-next/barrier-methods/retail5.txt and retail6.txt.
    void RegisterZBarrierMethods()
    {
        Fn(0x00841fe0, g => g.Scr_GetZBarrierArray());
        Method(0x00859500, (g, e) => GscVm.Scr_AddInt(g.inst, g.mem.U16(g.EntityOfEntref(e) + GE.s_eType) == 20 ? 1 : 0));
        Method(0x00859530, (g, e) => GscVm.Scr_AddInt(g.inst, g.ZBarrierType(g.ZBarrierOfEntref(e)).Boards.Length));
        Method(0x008595a0, (g, e) => g.ScriptZBarrier_GetState(e));
        Method(0x00859700, (g, e) => g.ScriptZBarrier_SetState(e));
        Method(0x00859860, (g, e) => g.ScriptZBarrier_IsState(e, true));
        Method(0x00859910, (g, e) => g.ScriptZBarrier_IsState(e, false));
        Method(0x008599c0, (g, e) => g.ScriptZBarrier_ColModel(e));
        Method(0x00859a80, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xff, 8));
        Method(0x00859b30, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xf7, 0));
        Method(0x00859be0, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xfc, 0));
        Method(0x00859c90, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xfc, 1));
        Method(0x00859d40, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xff, 0x10));
        Method(0x00859df0, (g, e) => g.ScriptZBarrier_PieceFlags(e, 0xfc, 2));
        Method(0x00859ea0, (g, e) => g.ScriptZBarrier_PieceDefinition(e, L.ZBarrierBoard.numRepsToPullProBoard, false));
        Method(0x00859f70, (g, e) => g.ScriptZBarrier_Indices(e));
        Method(0x0085a080, (g, e) => g.ScriptZBarrier_AnimLength(e));
        Method(0x0085a240, (g, e) => g.ScriptZBarrier_PieceDefinition(e, L.ZBarrierBoard.zombieBoardTearStateName, true));
        Method(0x0085a310, (g, e) => g.ScriptZBarrier_PieceDefinition(e, L.ZBarrierBoard.zombieBoardTearSubStateName, true));
        Method(0x0085a3e0, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.taunts, 1));
        Method(0x0085a460, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.reachThroughAttacks, 1));
        Method(0x0085a4e0, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.zombieTauntAnimState, 2));
        Method(0x0085a550, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.zombieReachThroughAnimState, 2));
        Method(0x0085a5c0, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.numAttackSlots, 0));
        Method(0x0085a630, (g, e) => g.ScriptZBarrier_Definition(e, L.ZBarrierDef.attackSpotHorzOffset, 3));
    }

    // Shipped ZM 00840370..008403cd: live level entities, in-use and ET_ZBARRIER, in slot order.
    void Scr_GetZBarrierArray()
    {
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = mem.U32(T6GameMemory.Level(GL.level_locals_t.gentities)) + (uint)(i * T6GameMemory.GENTITY_SIZE);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.U16(ent + GE.s_eType) != 20)
                continue;
            Scr_AddEntity(ent);
            GscVm.Scr_AddArray(inst);
        }
    }

    uint ZBarrierOfEntref(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U16(ent + GE.s_eType) != 20)
            GscVm.Scr_ObjectError(inst, $"entity {entref.entnum} is not a zbarrier");
        return ent;
    }

    int ZBarrierPieceIndex(uint ent)
    {
        int piece = GscVm.Scr_GetInt(inst, 0);
        int count = ZBarrierType(ent).Boards.Length;
        if (piece < 0 || piece >= count)
            GscVm.Scr_ParamError(inst, 0, $"This ZBarrier type has pieces in the range 0 to {count - 1} - {piece} is out of range.\n");
        return piece;
    }

    int ZBarrierStateParam(uint index)
    {
        string state = ScriptStringText(GscVm.Scr_GetConstLowercaseString(inst, index)) ?? "";
        int result = state switch { "closed" => 0, "opening" => 1, "open" => 2, "closing" => 3, "targetted_by_zombie" => 4, _ => -1 };
        if (result < 0) GscVm.Scr_ParamError(inst, index, "Unknown state for ZBarrier piece.");
        return result;
    }

    void ScriptZBarrier_GetState(scr_entref_t entref)
    {
        uint ent = ZBarrierOfEntref(entref);
        int piece = ZBarrierPieceIndex(ent);
        string name = mem.U8(ent + 0x22c + (uint)piece * 8) switch
        { 0 => "closed", 1 => "opening", 2 => "open", 3 => "closing", 4 => "targetted_by_zombie", _ => "_" };
        GscVm.Scr_AddConstString(inst, scr_const[name]);
    }

    void ScriptZBarrier_SetState(scr_entref_t entref)
    {
        uint ent = ZBarrierOfEntref(entref);
        int piece = ZBarrierPieceIndex(ent), state = ZBarrierStateParam(1);
        float scalar = GscVm.Scr_GetNumParam(inst) == 3 ? (float)GscVm.Scr_GetFloat(inst, 2) : 1f;
        ZBarrier_SetPieceState(ent, piece, state, scalar);
    }

    void ScriptZBarrier_IsState(scr_entref_t entref, bool open)
    {
        uint ent = ZBarrierOfEntref(entref);
        int result = 1;
        for (int i = 0; i < ZBarrierType(ent).Boards.Length; ++i)
        {
            byte state = mem.U8(ent + 0x22c + (uint)i * 8);
            if (open ? state != 2 : state is not (0 or 4)) { result = 0; break; }
        }
        GscVm.Scr_AddInt(inst, result);
    }

    void ScriptZBarrier_PieceFlags(scr_entref_t entref, byte mask, byte bits)
    {
        uint ent = ZBarrierOfEntref(entref);
        uint packed = ent + 0x58 + (uint)ZBarrierPieceIndex(ent) * 2;
        mem.U8(packed) = (byte)((mem.U8(packed) & mask) | bits);
    }

    void ScriptZBarrier_Indices(scr_entref_t entref)
    {
        uint ent = ZBarrierOfEntref(entref);
        int state = ZBarrierStateParam(0), count = ZBarrierType(ent).Boards.Length;
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < count; ++i)
            if (mem.U8(ent + 0x22c + (uint)i * 8) == state)
            { GscVm.Scr_AddInt(inst, i); GscVm.Scr_AddArray(inst); }
    }

    void ScriptZBarrier_AddAssetString(uint address)
    {
        ushort handle = Database.Memory.U16(address);
        // Retail shares the asset and VM string table; the port has distinct owners.
        if (handle == 0) GscVm.Scr_AddConstString(inst, 0);
        else GscVm.Scr_AddString(inst, Z(Database.ScriptString(handle)));
    }

    void ScriptZBarrier_PieceDefinition(scr_entref_t entref, int offset, bool text)
    {
        uint ent = ZBarrierOfEntref(entref);
        int piece = ZBarrierPieceIndex(ent);
        uint address = ZBarrierType(ent).Definition + L.ZBarrierDef.boards + (uint)(piece * L.ZBarrierBoard.Size + offset);
        if (text) ScriptZBarrier_AddAssetString(address);
        else GscVm.Scr_AddInt(inst, Database.Memory.I32(address));
    }

    void ScriptZBarrier_Definition(scr_entref_t entref, int offset, int kind)
    {
        uint address = ZBarrierType(ZBarrierOfEntref(entref)).Definition + (uint)offset;
        if (kind == 2) ScriptZBarrier_AddAssetString(address);
        else if (kind == 3) GscVm.Scr_AddFloat(inst, Database.Memory.F32(address));
        else GscVm.Scr_AddInt(inst, kind == 1 ? (Database.Memory.I32(address) == 1 ? 1 : 0) : Database.Memory.I32(address));
    }

    void ScriptZBarrier_AnimLength(scr_entref_t entref)
    {
        uint ent = ZBarrierOfEntref(entref);
        int piece = ZBarrierPieceIndex(ent), state = ZBarrierStateParam(1);
        if (state == 4) GscVm.Scr_ParamError(inst, 1, "Unknown state for ZBarrier piece.");
        int animation = state is 1 or 2 ? 1 : 2;
        float scalar = 1f;
        if (GscVm.Scr_GetNumParam(inst) == 3)
        {
            float value = (float)GscVm.Scr_GetFloat(inst, 2);
            float upper = value - 2f < 0 ? value : 2f;
            scalar = 0.1f - value < 0 ? upper : 0.1f;
        }
        var parts = ZBarrierType(ent).Boards[piece].Tree.Anims.Entries[animation].Parts
            ?? throw new InvalidDataException("Required barrier animation owner is absent.");
        var asset = Database.Find(XAssetType.XAnimParts, parts.Name)
            ?? throw new InvalidDataException($"Required barrier animation '{parts.Name}' was retired.");
        float length = Database.Memory.U16(asset.Header + L.XAnimParts.numframes) /
            Database.Memory.F32(asset.Header + L.XAnimParts.framerate);
        GscVm.Scr_AddFloat(inst, length * scalar);
    }

    void ScriptZBarrier_ColModel(scr_entref_t entref)
    {
        uint ent = ZBarrierOfEntref(entref);
        G_SetModel(ent, ParamString(0));
        G_DObjUpdate(ent);
        mem.U8(ent + GE.r_svFlags) |= 4;
        mem.U32(ent + GE.r_contents) = 8320;
        G_AddDObjContentsAndBounds(ent);
        SV_LinkEntity(ent);
    }
}
