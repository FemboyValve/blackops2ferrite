using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The perk methods: setperk(name) 008293b0, unsetperk(name) 00829630, hasperk(name) 00829480 and clearperks() 008296f0. A perk is
// one of the 63 specialty_* names (bg_perkNames, BgPerks.cs: BG_GetPerkIndexForName 00412b30); its bit lives in ps.perks (client +
// 0x548, two dwords) and in the copy the clients see, clientState.perks (client + 0x5594). The CEG tamper-check calls the retail
// handlers make (009a1790, 009a17b0, 0045f210) change no game state and are not modelled.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>bg_perkNames count: a name that matches none is index 0x3f ("Unknown perk: %s\n").</summary>
    const int PerkCount = BgPerks.PERK_COUNT;

    /// <summary>clientState.perks (t6mp client + 0x5594): the perk bits the other clients see.</summary>
    const uint ClientStatePerks = (uint)(GC.sess_cs + GL.clientState_s.perks);

    void RegisterPerkMethods()
    {
        Method(0x008293b0, (g, e) => g.SetPerkBit(g.PlayerClientOfEntref(e), g.PerkIndexParam(), true));
        Method(0x00829630, (g, e) => g.SetPerkBit(g.PlayerClientOfEntref(e), g.PerkIndexParam(), false));
        // 00829480 hasperk(name): BG_HasPerk (the ps bit, else the weapon in hand).
        Method(0x00829480, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            AddBool(g.inst, g.PlayerHasPerk(client, g.PerkIndexParam()));
        });
        // 008296f0 clearperks(): both perk dwords of the playerState and of the clientState.
        Method(0x008296f0, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            g.mem.U32(client + GL.playerState_s.perks) = 0;
            g.mem.U32(client + GL.playerState_s.perks + 4) = 0;
            g.mem.U32(client + ClientStatePerks) = 0;
            g.mem.U32(client + ClientStatePerks + 4) = 0;
        });
    }

    // The perk name of parameter 0 as its index; an unknown one is the script error "Unknown perk: %s\n". (The name is read after the
    // player prologue, as the handlers do.)
    int PerkIndexParam()
    {
        string name = ParamString(0);
        BgPerks.Perks_CalculateStringHashes();
        int index = BgPerks.BG_GetPerkIndexForName(Encoding.Latin1.GetBytes(name));
        if (index == PerkCount)
            GscVm.Scr_Error(inst, $"Unknown perk: {name}\n", false);
        return index;
    }

    void SetPerkBit(uint client, int perk, bool set)
    {
        uint offset = (uint)(perk >> 5) * 4;
        uint bit = 1u << (perk & 0x1f);
        foreach (uint address in new[] { client + GL.playerState_s.perks + offset, client + ClientStatePerks + offset })
        {
            if (set)
                mem.U32(address) |= bit;
            else
                mem.U32(address) &= ~bit;
        }
    }
}
