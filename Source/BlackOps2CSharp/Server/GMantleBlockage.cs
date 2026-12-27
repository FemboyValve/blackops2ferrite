using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // source_part57.cpp G_AddPlayerMantleBlockage (server 00573ac0; client call 00432890).
    // Reserve the landing hull during the mantle, owned by the player so their own traces ignore it.
    void G_AddPlayerMantleBlockage(T6Pmove pm)
    {
        uint player = T6GameMemory.Ent(pm.Ps.ClientNum);
        uint ent = G_Spawn();
        EntHandle_SetEnt(ent + (uint)GL.gentity_t.parent, player);
        EntHandle_SetEnt(ent + GE.r_ownerNum, player);
        mem.U8(ent + GE.r_svFlags) = 0x21;
        mem.U8(ent + GE.handler) = 0x18;
        mem.U32(ent + GE.r_contents) = 0x10000;
        mem.U32(ent + GE.clipmask) = 0x10000;
        mem.I16(ent + GE.s_eType) = 5;
        for (uint axis = 0; axis < 3; ++axis)
        {
            mem.F32(ent + GE.r_mins + axis * 4) = mem.F32(player + GE.r_mins + axis * 4);
            mem.F32(ent + GE.r_maxs + axis * 4) = mem.F32(player + GE.r_maxs + axis * 4);
        }
        G_SetOrigin(ent, [pm.MantleEndPos.X, pm.MantleEndPos.Y, pm.MantleEndPos.Z]);
        SV_LinkEntity(ent);
        mem.I32(ent + GE.nextthink) = level_time + pm.MantleDuration + DvarInt("g_mantleBlockTimeBuffer");
    }
}
