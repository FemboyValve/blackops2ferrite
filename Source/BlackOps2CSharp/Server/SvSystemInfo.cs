using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The server's replicated dvar strings (task G2 B6): the serverinfo configstring 0, the codinfo configstrings 0x17.. and the
// systeminfo string of the gamestate. Addresses are the recomp's function labels [recomp]; the t6mp client image has the
// same dvar.obj / sv_init_mp.obj code at other addresses.
//
//   dvar flag 4     DVAR_SERVERINFO: in Dvar_InfoString(4) = configstring 0 (CS_SERVERINFO).
//   dvar flag 8     DVAR_SYSTEMINFO: in Dvar_InfoString_Big() = configstring 1 (CS_SYSTEMINFO), written live into every gamestate by
//                   SV_WriteConfigStrings (00686d30; the table slot of configstring 1 is never stored in sv.configstrings).
//   dvar flag 0x100 DVAR_CODINFO: SV_SetConfig(0x17, 0x96, 0x100): configstrings 0x17..0xac carry the NAMES and 0xad..0x142 the VALUES
//                   (SV_SetConfigValueForKey 0068dbd0: key at start+i, value at start+max+i). The task text's "0x17..0x96" is the
//                   start and the count (0x96 = 150 pairs), not the last index.
//
// Retail order (SV_SpawnServer 0068e340 tail and SV_SaveSystemInfo 0068e2f0, which a fast map_restart calls):
//   modifiedFlags &= ~8; SV_SetConfigstring(0, Dvar_InfoString(4)); modifiedFlags &= ~4; SV_SetConfig(); modifiedFlags &= ~0x100;
//   sv.state = SS_GAME; sv.restarting = 0.
// and every server frame (SV_ServerThread 00693e30, before SV_RunFrame): flag 4 modified -> SV_SetConfigstring(0, Dvar_InfoString(4)),
// flag 0x100 modified -> SV_SetConfig(), each flag cleared.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>DVAR_SERVERINFO / DVAR_SYSTEMINFO / DVAR_CODINFO (dvar_t.flags; Dvar_InfoString 0066f740 tests `bit &amp; flags`).</summary>
    internal const uint DVAR_SERVERINFO = 0x4, DVAR_SYSTEMINFO = 0x8, DVAR_CODINFO = 0x100;

    /// <summary>SV_SetConfig's arguments (LTCG-propagated into the retail body, 0066f6d0): the first configstring and the pair count.</summary>
    internal const int CodInfoStart = 0x17, CodInfoCount = 0x96;

    /// <summary>I_strnicmp (00706bc0) order of the dvar names: ASCII fold to lower case, then byte order.</summary>
    sealed class DvarNameOrder : IComparer<Dvar>
    {
        public static readonly DvarNameOrder Instance = new();

        public int Compare(Dvar? a, Dvar? b)
        {
            byte[] x = a!.Name, y = b!.Name;
            for (int i = 0; ; ++i)
            {
                int ca = i < x.Length ? x[i] : 0, cb = i < y.Length ? y[i] : 0;
                if (ca != cb)
                {
                    if (ca >= 'A' && ca <= 'Z') ca += 0x20;
                    if (cb >= 'A' && cb <= 'Z') cb += 0x20;
                    if (ca != cb) return ca < cb ? -1 : 1;
                }
                if (ca == 0) return 0;
            }
        }
    }

    /// <summary>Dvar_Sort (006fee90): s_sortedDvars, the registered dvars ordered by name (names are unique, so the order is total).</summary>
    List<Dvar> Dvar_SortedByName()
    {
        var sorted = new List<Dvar>(Dvars.All);
        sorted.Sort(DvarNameOrder.Instance);
        return sorted;
    }

    static string UntilNul(byte[] text)
    {
        int n = Array.IndexOf(text, (byte)0);
        return Encoding.Latin1.GetString(text, 0, n < 0 ? text.Length : n);
    }

    // ===== recomp 0066f740: Dvar_InfoString(localClientNum, bit) (the dvar loop; t6mp 0042... the same obj) =====
    // info1 = "": every dvar of the sorted list whose flags have a bit of `bit` goes through Info_SetValueForKey with its current value
    // text (Dvar_ValueToString). The bit 2 tail (the userinfo: name, clanAbbrev, xuid, rank, prestige, steamid...) is the local player's
    // profile and not a server value: NOT PORTED (the port's userinfo is built by the connect code, Net/T6NetConnect.cs).
    internal string Dvar_InfoString(uint bit)
    {
        string info = "";
        foreach (Dvar dvar in Dvar_SortedByName())
            if ((bit & dvar.Flags) != 0)
                info = T6InfoString.SetValueForKey(info, dvar.NameText, UntilNul(T6.Content.LuiCod.Dvars.Dvar_ValueToString(dvar, dvar.Current)),
                    1024, text => Com_Printf(10, text));
        return info;
    }

    // ===== recomp 0066fbe0: Dvar_InfoString_Big() (bit 8 propagated) =====
    // The same loop through Info_SetValueForKey_Big (limit 20480): the systeminfo (configstring 1 of the gamestate).
    internal string Dvar_InfoString_Big()
    {
        string info = "";
        foreach (Dvar dvar in Dvar_SortedByName())
            if ((DVAR_SYSTEMINFO & dvar.Flags) != 0)
                info = T6InfoString.SetValueForKey(info, dvar.NameText, UntilNul(T6.Content.LuiCod.Dvars.Dvar_ValueToString(dvar, dvar.Current)),
                    20480, text => Com_Printf(10, text));
        return info;
    }

    // ===== t6mp 006cf5e0 (as noted in GMain.cs): SV_GetServerinfo(buffer) =====
    // Dvar_InfoString(primaryLocalClient, 4) copied into the buffer (0x400 bytes).
    internal string SV_GetServerinfo()
    {
        string info = Dvar_InfoString(DVAR_SERVERINFO);
        return info.Length >= 0x400 ? info[..0x3ff] : info;
    }

    // ===== recomp 0068dbd0: SV_SetConfigValueForKey(start, max, key, value) =====
    // The key is looked up among configstrings start..start+max-1 (SL_FindStringOfSize for index < 0x3f1: an exact, case-sensitive match;
    // SL_FindLowercaseString from 0x3f1); the first slot still holding sv.emptyConfigString takes the key (SV_SetConfigstring), an
    // existing equal key is reused; no slot left: "Overflow at config string start value of %i: key values printed below\n", each
    // slot "%i: %i ( %s )\n", then Com_Error(ERR_DROP, "SV_SetConfigValueForKey: overflow"). The value goes to start + max + slot.
    void SV_SetConfigValueForKey(int start, int max, string key, string value)
    {
        int slot = 0;
        bool exact = start < 0x3f1;
        for (; slot < max; ++slot)
        {
            ushort current = sv_configstrings[start + slot];
            if (current == sv_emptyConfigString)
            {
                SV_SetConfigstring(slot + start, key);
                break;
            }
            string existing = SV_GetConfigstring(start + slot);
            if (exact ? string.Equals(existing, key, StringComparison.Ordinal) : string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
                break;
        }
        if (slot == max)
        {
            Com_Printf(0x1a, $"Overflow at config string start value of {start}: key values printed below\n");
            for (int i = 0; i < max; ++i)
                Com_Printf(0x1a, $"{i + start}: {sv_configstrings[start + i]} ( {SV_GetConfigstring(start + i)} )\n");
            throw Com_Error(1, "\u0015SV_SetConfigValueForKey: overflow");
        }
        SV_SetConfigstring(slot + start + max, value);
    }

    // ===== recomp 0066f6d0: SV_SetConfig(0x17, 0x96, 0x100) =====
    // Dvar_Sort, then every dvar whose flags have 0x100 (DVAR_CODINFO): SV_SetConfigValueForKey(0x17, 0x96, name, Dvar_ValueToString(current)).
    internal void SV_SetConfig()
    {
        foreach (Dvar dvar in Dvar_SortedByName())
            if ((dvar.Flags & DVAR_CODINFO) != 0)
                SV_SetConfigValueForKey(CodInfoStart, CodInfoCount, dvar.NameText,
                    UntilNul(T6.Content.LuiCod.Dvars.Dvar_ValueToString(dvar, dvar.Current)));
    }

    // ===== recomp 0068e2f0: SV_SaveSystemInfo() =====
    // g_dvar_modifiedFlags &= ~8; configstring 0 = Dvar_InfoString(4); &= ~4; SV_SetConfig(); &= ~0x100; sv.state = SS_GAME; sv.restarting = 0.
    // The same statements end SV_SpawnServer (0068e340, t6mp 004a1b23..004a1b71).
    internal void SV_SaveSystemInfo()
    {
        Dvars.g_dvar_modifiedFlags &= ~DVAR_SYSTEMINFO;
        SV_SetConfigstring(0, Dvar_InfoString(DVAR_SERVERINFO));
        Dvars.g_dvar_modifiedFlags &= ~DVAR_SERVERINFO;
        SV_SetConfig();
        Dvars.g_dvar_modifiedFlags &= ~DVAR_CODINFO;
        sv_state = serverState_t.SS_GAME;
        sv_restarting = 0;
    }

    // ===== recomp 00693e30: SV_ServerThread, the modified-flag check before SV_RunFrame =====
    internal void SV_UpdateReplicatedDvars()
    {
        uint flags = Dvars.g_dvar_modifiedFlags;
        if ((flags & DVAR_SERVERINFO) != 0)
        {
            SV_SetConfigstring(0, Dvar_InfoString(DVAR_SERVERINFO));
            Dvars.g_dvar_modifiedFlags &= ~DVAR_SERVERINFO;
        }
        if ((flags & DVAR_CODINFO) != 0)
        {
            SV_SetConfig();
            Dvars.g_dvar_modifiedFlags &= ~DVAR_CODINFO;
        }
    }

    // ===== recomp 00686d30: SV_WriteConfigStrings, the gamestate's table =====
    // Configstring 1 is not read from sv.configstrings: it is Dvar_InfoString_Big() at the moment the gamestate is written. (The delta
    // coding against configStrings_<map>.csv and the empty-run coding are the wire's, NOT RETAIL: Net/T6SnapshotWire.AppendGamestate
    // writes a plain index/string list.)
    internal string[] SV_BuildGamestateConfigstrings()
    {
        var table = new string[sv_configstrings.Length];
        for (int i = 0; i < table.Length; ++i)
            table[i] = SV_GetConfigstring(i);
        table[1] = Dvar_InfoString_Big();
        return table;
    }
}
