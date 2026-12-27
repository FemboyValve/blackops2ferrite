using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The weapon registry of a client that has no server memory (task G2 B6): CG_Init's registry reset and CG_SetupWeaponDef (recovered
// Game/Client/src/CGame/cg_weapons.cpp 004c51d0 / cg_main_mp.cpp CG_Init 713..765; the recomp carries the same code in its shared sources).
//
// The host's client SHARES the server's registry (the shared process globals; weaponInfoSource == 1 after G_SetupWeaponDef, so CG_Init
// leaves it alone). A remote client builds its own, in this order:
//   CG_Init (cg_main_mp.cpp, 0045..): when nothing was parsed (bg_lastParsedWeaponIndex == 0) or weaponInfoSource != 1:
//                         BG_ShutdownWeaponDefFiles (005b8930); weaponInfoSource = 2; BG_ClearWeaponDef (00707820: the default weapon at 0).
//   CG_SetupWeaponDef 004c51d0: BG_GetWeaponForName("defaultweapon_mp", NULL); unless G_ExitAfterConnectPaths: BG_LoadWeaponTable(
//                         sSessionModeState & 0x10 ? "_zm" : "_mp", NULL); then CG_SetupWeaponConfigString(i) for i = 0..0xff.
//   CG_SetupWeaponConfigString 004c5070: configstring 0x92a + i (written by the server's SaveRegisteredWeapons, "%i %s" or "%i %s %i")
//                         is parsed (Com_Parse): the weapon index (& 0xff), the internal name and the variant count; the name is loaded
//                         with BG_GetWeaponForName(name, NULL) and MUST come out at the stated index ("Weapon index mismatch for '%s'",
//                         Com_Error ERR_DROP) and with the stated variant count ("Weapon variant count mismatch for '%s'"; "Invalid
//                         weapon config variant count" when it is negative; "Invalid weapon config string index / name" when a token
//                         is missing). The table load registers in the same order as the server's did, and the configstrings list
//                         the remaining registered weapons in index order, so the loads reproduce the host's indices.
// Not ported: CG_SetBaseWeaponForStats (004c5... the per-weapon stats base index, a HUD/stats concern with no reader in the port).
// ============================================================================

internal static class T6ClientWeaponRegistry
{
    /// <summary>The first weapon configstring (CS_WEAPONFILES) and their number (SaveRegisteredWeapons: 0x100).</summary>
    public const int FirstConfigstring = 0x92a, ConfigstringCount = 0x100;

    /// <summary>
    /// The weapon table suffix the HOST registers with. t6mp's G_SetupWeaponDef (T6ServerGameWeapons.cs) always passes "_mp"; retail's
    /// CG_SetupWeaponDef (004c51d0) picks "_zm" when sSessionModeState has bit 0x10. A remote client must load what the host loaded or the
    /// indices differ, so this is the host's rule, kept in one place (T6ServerGame.G_SetupWeaponDef reads it too).
    /// </summary>
    public static string WeaponTableSuffix(uint sessionModeState) => "_mp";

    /// <summary>The Com_Error ERR_DROP of the configstring checks.</summary>
    internal sealed class WeaponConfigException(string message) : Exception(message);

    /// <summary>
    /// CG_Init's reset (when the registry is not the server's) and CG_SetupWeaponDef. <paramref name="defs"/> reads the variants of
    /// <paramref name="registry"/> (T6ZoneWeaponDefs over the same zone memory). Returns the number of weapons the configstrings named.
    /// </summary>
    public static int CG_SetupWeaponDef(BgWeapons registry, IT6WeaponDefs defs, IReadOnlyList<string> configstrings, uint sessionModeState,
        bool exitAfterConnectPaths)
    {
        if (registry.bg_numWeapons == 0 || registry.weaponInfoSource != 1)
        {
            registry.BG_ShutdownWeaponDefFiles();
            registry.weaponInfoSource = 2;
            registry.BG_ClearWeaponDef();
        }
        registry.BG_GetWeaponForName("defaultweapon_mp"u8, null);
        if (exitAfterConnectPaths)
            return 0;
        registry.BG_LoadWeaponTable(WeaponTableSuffix(sessionModeState), null, exitAfterConnectPaths);
        int named = 0;
        for (int i = 0; i < ConfigstringCount; ++i)
            if (CG_SetupWeaponConfigString(registry, defs, i, FirstConfigstring + i < configstrings.Count ? configstrings[FirstConfigstring + i] ?? "" : ""))
                ++named;
        return named;
    }

    // ===== 004c5070: CG_SetupWeaponConfigString(index) =====
    static bool CG_SetupWeaponConfigString(BgWeapons registry, IT6WeaponDefs defs, int index, string text)
    {
        if (text.Length == 0)
            return false;
        string[] token = text.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (token.Length < 1)
            throw new WeaponConfigException("CG_SetupWeaponConfigString: Invalid weapon config string index");
        uint stated = (uint)T6InfoString.Atoi(token[0]) & 0xff;
        if (token.Length < 2)
            throw new WeaponConfigException("CG_SetupWeaponConfigString: Invalid weapon config string name");
        string name = token[1];
        uint got = registry.BG_GetWeaponForName(Encoding.Latin1.GetBytes(name), null) & 0xff;
        if (got != stated)
            throw new WeaponConfigException($"Weapon index mismatch for '{name}' (configstring {FirstConfigstring + index}: the server says {stated}, the client's registry says {got})");
        var variant = defs.Variant(stated);
        int count = 0;
        if (token.Length >= 3)
        {
            count = T6InfoString.Atoi(token[2]);
            if (count < 0)
                throw new WeaponConfigException("CG_SetupWeaponConfigString: Invalid weapon config variant count");
        }
        if (variant.iVariantCount != count)
            throw new WeaponConfigException($"Weapon variant count mismatch for '{variant.szInternalName}' (server {count}, client {variant.iVariantCount})");
        return true;
    }

    /// <summary>
    /// The test's comparison: every registry slot 0..bg_numWeapons of <paramref name="host"/> against <paramref name="client"/> (index, internal
    /// name, variant count), plus the two counts. Empty when the registries are identical.
    /// </summary>
    public static List<string> Compare(BgWeapons host, IT6WeaponDefs hostDefs, BgWeapons client, IT6WeaponDefs clientDefs)
    {
        var diff = new List<string>();
        if (host.bg_numWeapons != client.bg_numWeapons)
            diff.Add($"bg_numWeapons: host {host.bg_numWeapons}, client {client.bg_numWeapons}");
        int n = Math.Max(host.bg_numWeapons, client.bg_numWeapons);
        for (uint w = 1; w <= n && w < BgWeapons.MAX_WEAPONS; ++w)
        {
            var h = host.bg_weaponVariantDefs[w] != 0 ? hostDefs.Variant(w) : null;
            var c = client.bg_weaponVariantDefs[w] != 0 ? clientDefs.Variant(w) : null;
            string hn = h?.szInternalName ?? "<none>", cn = c?.szInternalName ?? "<none>";
            int hc = h?.iVariantCount ?? 0, cc = c?.iVariantCount ?? 0;
            if (hn != cn || hc != cc)
                diff.Add($"weapon {w}: host '{hn}' variants {hc}, client '{cn}' variants {cc}");
        }
        return diff;
    }
}
