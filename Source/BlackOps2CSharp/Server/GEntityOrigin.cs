using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // t6mp 005e0350 (server Scr_SetOrigin 005ef4c0). The source setter resets
    // the entire position trajectory, and only relinks an already linked entity.
    // It does not teleport a client's playerState or recompute a tag-link offset.
    void EntField_Origin(uint ent, int offset)
    {
        float[] origin = new float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                      // 005e035d 006be970
        G_SetOrigin(ent, origin);                                                // 005e036c 006c4420
        if (mem.U8(ent + GE.r_linked) != 0)                                      // 005e0374
            SV_LinkEntity(ent);                                                 // 005e037e 004090a0
    }
}
