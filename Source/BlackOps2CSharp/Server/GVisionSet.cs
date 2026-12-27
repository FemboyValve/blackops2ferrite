using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The vision-set builtins (g_scr_main_mp): visionsetnaked / visionsetnight / visionsetlaststand set a configstring to
// "<name>" <ms> for the clients' renderer; visionsetlerpratio sets a client's blend between the naked and night sets.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The configstrings of the vision sets (CS_VISIONSET_NAKED / NIGHT / LASTSTAND).</summary>
    const int CS_VISIONSET_NAKED = 0x424, CS_VISIONSET_NIGHT = 0x425, CS_VISIONSET_LASTSTAND = 0xaf2;

    void RegisterVisionSets()
    {
        Fn(0x00851f60, g => g.GScr_VisionSet(CS_VISIONSET_NAKED));                                // visionsetnaked
        Fn(0x00851fe0, g => g.GScr_VisionSet(CS_VISIONSET_NIGHT));                                // visionsetnight
        Fn(0x00852060, g => g.GScr_VisionSet(CS_VISIONSET_LASTSTAND));                            // visionsetlaststand
        Method(0x0084ff70, (g, entref) => g.PlayerCmd_VisionSetLerpRatio(entref));                // visionsetlerpratio
    }

    // ===== t6mp 00851f60 / 00851fe0 / 00852060: visionset{naked,night,laststand}(name [, time]) =====
    // One parameter: 1000 ms; two: (int)(time * 1000 + 0.5) (x87: the product rounded to float, plus 0.5 as a double, fistp to
    // nearest); any other count does nothing. The configstring is "<name>" <ms>.
    void GScr_VisionSet(int configstring)
    {
        uint count = inst.gScrVmPub.outparamcount;                                              // 006bc560
        if (count != 1 && count != 2)
            return;
        int ms = 1000;
        if (count == 2)
        {
            float product = (float)(GscVm.Scr_GetFloat(inst, 1) * 1000.0);                      // 00581e50, fmul 00c163dc
            ms = (int)Math.Round((double)product + 0.5, MidpointRounding.ToEven);               // fadd 00c085f8, fistp
        }
        SV_SetConfigstring(configstring, "\"" + ParamString(0) + "\"" + " " + ms);              // 00539660 "\"%s\" %i", 00705200
    }

    // ===== t6mp 0084ff70: PlayerCmd_VisionSetLerpRatio(ratio) =====
    // client->visionSetLerpRatio (visionSetLerpRatio, +0x5dc) = the ratio clamped to 0..1 (non-positive: 0). Not a client: the script error
    // "USAGE: Must be called on a client".
    void PlayerCmd_VisionSetLerpRatio(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                  // 0057df30
        if (mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "USAGE: Must be called on a client\n", false);
            return;
        }
        float ratio = (float)GscVm.Scr_GetFloat(inst, 0);                                       // 00581e50, fst dword
        float clamped = (ratio - 1.0f) < 0f ? ratio : 1.0f;                                     // 0084ffc0 fcompi
        uint client = mem.U32(ent + GE.client);
        mem.F32(client + (uint)GL.playerState_s.visionSetLerpRatio) = -ratio < 0f ? clamped : 0f;                                   // 0084ffdd comiss
    }
}
