using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== t6mp 005efba0: the entity field "health" setter =====
    // health = the script's integer; a client's ps.stats[0] follows it, any other entity's maxHealth is set to it too.
    void EntField_Health(uint ent, int offset)
    {
        int value = GscVm.Scr_GetInt(inst, 0);                                                  // 005efba4 004e5920
        mem.I32(ent + GE.health) = value;
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
            mem.I32(client + GL.playerState_s.stats) = value;
        else
            mem.I32(ent + GE.maxHealth) = value;
    }
}
