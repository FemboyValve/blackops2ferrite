using T6.Content.LuiCod;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// precacheshellshock (t6mp 0084f470, server 005d8bd0): a shellshock name for the level's configstrings 0x7fb..0x809;
// the .shock file behind it is parsed into the bg_shock_* dvars and copied into bg_shellshockParms[index] (the plugin's
// BgShellShock: bg_misc, shared with the client's configstring handler).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>bg_shellshockParms (t6mp 0324d768): 16 shellshock_parms_t of 0x204 bytes, indexed by the shellshock
    /// configstring's offset from 0x7fa.</summary>
    readonly byte[][] bg_shellshockParms_ = Enumerable.Range(0, 16).Select(_ => new byte[BgShellShock.ParmsSize]).ToArray();
    internal byte[][] ShellShockParameters => bg_shellshockParms_;

    // ===== t6mp 0084f470: GScr_PrecacheShellShock =====
    // level.initializing (02366bc0) clear: Scr_Error "precacheShellShock must be called before any wait statements in the
    // gametype or level script\n". name = Scr_GetString(0); index = G_ShellShockIndex(name) (004b8740); the name's file
    // (BG_LoadShellShockDvars 00643bd0) failing: Com_Error(ERR_DROP, "\x15couldn't find shell shock '%s' -- see console\n")
    // (4ecfd0 level 1); then BG_SetShellShockParmsFromDvars(&bg_shellshockParms[index]) (64caf0 + 4b8a50). Index 0 (the
    // empty name) addresses entry 0 as retail does.
    void GScr_PrecacheShellShock()
    {
        PrecacheAllowed("precacheShellShock");
        string name = ParamString(0);
        int index = G_ShellShockIndex(name);
        if (!BgShellShock.BG_LoadShellShockDvars(Dvars, name, LoadRawFileText))
            throw Com_Error(1, $"\x15" + $"couldn't find shell shock '{name}' -- see console\n");
        BgShellShock.BG_SetShellShockParmsFromDvars(Dvars, bg_shellshockParms_[index]);
    }

    // ===== t6mp 004b8740: G_ShellShockIndex(name) =====
    // "" is 0; the name's lowercased index among configstrings 0x7fb..0x809 (15 slots, stopping at the empty one); a full
    // table is Com_Error(ERR_DROP, "G_FindConfigstringIndex: overflow (2042): '<name>'"); else the slot takes the name.
    int G_ShellShockIndex(string name)
    {
        if (name.Length == 0)
            return 0;
        uint s = sl.SL_FindLowercaseString(Z(name));
        int i = 1;
        for (; i < 0x10; ++i)
        {
            if (sv_configstrings[i + BgShellShock.ConfigstringBase] == scr_const["_"])
                break;
            if (sv_configstrings[i + BgShellShock.ConfigstringBase] == s)
                return i;
        }
        if (i == 0x10)
            throw Com_Error(1, $"\x15G_FindConfigstringIndex: overflow ({BgShellShock.ConfigstringBase}): '{name}'");
        SV_SetConfigstring(i + BgShellShock.ConfigstringBase, name);
        return i;
    }

    // 0088a370: DB_FindXAssetHeader(ASSET_TYPE_RAWFILE (0x29), name) and the rawfile's text (buffer +8), NUL-terminated;
    // none: null.
    byte[]? LoadRawFileText(string name)
    {
        uint header = Database.FindXAssetHeader(XAssetType.RawFile, name);
        if (header == 0)
            return null;
        XMemory m = Database.Memory;
        int len = m.I32(header + L.RawFile.len);
        uint buffer = m.U32(header + L.RawFile.buffer);
        byte[] bytes = new byte[len + 1];
        m.Span(buffer, len).CopyTo(bytes);
        return bytes;
    }
}
