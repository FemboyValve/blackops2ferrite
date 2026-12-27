using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_perks as the unlockables read it: the perk-name hash table (Perks_CalculateStringHashes) and
// BG_GetPerkIndexForName. Transcribed from the decrypted t6mp image; names from the engine's recovered bg_perks.obj
// (Game/Shared/Modules/bg_perks.obj_f05fe0f1, a different build).
//
// Boot position: the table is built by Perks_CalculateStringHashes (005ca120), the tail of Perks_RegisterDvars
// (00650c10), which the client reaches through CL_RegisterCommands -> CG_RegisterDvars -> CG_RegisterDvars_Project
// -> BG_RegisterDvars (engine reference cl_main.obj / cg_main_mp.obj / bg_misc.obj); t6mp holds no direct reference
// to 00650c10 (the call is obfuscated in the decrypted image). That runs in Com_Init before the unlockables are
// built. BG_GetPerkIndexForName before the table exists is a port boot-order error: a loud trap (retail would
// compare against zeros).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>bg_perkNameHashes (t6mp 0325faf0, 63).</summary>
    public readonly int[] bg_perkNameHashes = new int[BgPerks.PERK_COUNT];

    /// <summary>The "hashes built" flag (t6mp 0325fc90).</summary>
    public bool bg_perkNameHashesBuilt;
}

internal static class BgPerks
{
    public const int PERK_COUNT = 0x3f;

    /// <summary>bg_perkNames (t6mp 01049660).</summary>
    public static readonly byte[][] bg_perkNames =
    [
        "specialty_additionalprimaryweapon"u8.ToArray(), "specialty_armorpiercing"u8.ToArray(), "specialty_armorvest"u8.ToArray(),
        "specialty_bulletaccuracy"u8.ToArray(), "specialty_bulletdamage"u8.ToArray(), "specialty_bulletflinch"u8.ToArray(),
        "specialty_bulletpenetration"u8.ToArray(), "specialty_deadshot"u8.ToArray(), "specialty_delayexplosive"u8.ToArray(),
        "specialty_detectexplosive"u8.ToArray(), "specialty_disarmexplosive"u8.ToArray(), "specialty_earnmoremomentum"u8.ToArray(),
        "specialty_explosivedamage"u8.ToArray(), "specialty_extraammo"u8.ToArray(), "specialty_fallheight"u8.ToArray(),
        "specialty_fastads"u8.ToArray(), "specialty_fastequipmentuse"u8.ToArray(), "specialty_fastladderclimb"u8.ToArray(),
        "specialty_fastmantle"u8.ToArray(), "specialty_fastmeleerecovery"u8.ToArray(), "specialty_fastreload"u8.ToArray(),
        "specialty_fasttoss"u8.ToArray(), "specialty_fastweaponswitch"u8.ToArray(), "specialty_finalstand"u8.ToArray(),
        "specialty_fireproof"u8.ToArray(), "specialty_flakjacket"u8.ToArray(), "specialty_flashprotection"u8.ToArray(),
        "specialty_gpsjammer"u8.ToArray(), "specialty_grenadepulldeath"u8.ToArray(), "specialty_healthregen"u8.ToArray(),
        "specialty_holdbreath"u8.ToArray(), "specialty_immunecounteruav"u8.ToArray(), "specialty_immuneemp"u8.ToArray(),
        "specialty_immunemms"u8.ToArray(), "specialty_immunenvthermal"u8.ToArray(), "specialty_immunerangefinder"u8.ToArray(),
        "specialty_killstreak"u8.ToArray(), "specialty_longersprint"u8.ToArray(), "specialty_loudenemies"u8.ToArray(),
        "specialty_marksman"u8.ToArray(), "specialty_movefaster"u8.ToArray(), "specialty_nomotionsensor"u8.ToArray(),
        "specialty_noname"u8.ToArray(), "specialty_nottargetedbyairsupport"u8.ToArray(), "specialty_nokillstreakreticle"u8.ToArray(),
        "specialty_nottargettedbysentry"u8.ToArray(), "specialty_pin_back"u8.ToArray(), "specialty_pistoldeath"u8.ToArray(),
        "specialty_proximityprotection"u8.ToArray(), "specialty_quickrevive"u8.ToArray(), "specialty_quieter"u8.ToArray(),
        "specialty_reconnaissance"u8.ToArray(), "specialty_rof"u8.ToArray(), "specialty_scavenger"u8.ToArray(),
        "specialty_showenemyequipment"u8.ToArray(), "specialty_stunprotection"u8.ToArray(), "specialty_shellshock"u8.ToArray(),
        "specialty_sprintrecovery"u8.ToArray(), "specialty_showonradar"u8.ToArray(), "specialty_stalker"u8.ToArray(),
        "specialty_twogrenades"u8.ToArray(), "specialty_twoprimaries"u8.ToArray(), "specialty_unlimitedsprint"u8.ToArray(),
    ];

    static LuiCodEngine E => LuiCodEngine.Current;

    // t6mp 005ca120: Perks_CalculateStringHashes: once (0325fc90): bg_perkNameHashes[i] = BG_StringHashValue(
    // bg_perkNames[i]) for the 63 perks.
    public static void Perks_CalculateStringHashes()
    {
        var e = E;
        if (e.bg_perkNameHashesBuilt)
            return;
        for (int i = 0; i < PERK_COUNT; ++i)
            e.bg_perkNameHashes[i] = BG_StringHashValue(bg_perkNames[i]);
        e.bg_perkNameHashesBuilt = true;
    }

    // t6mp 004e45e0: BG_StringHashValue(name): the sum of (signed char)tolower(c_i) * (0x77 + i) over the name's
    // characters (tolower 00a73d5d on the sign-extended char; the low byte is sign-extended again); -1 becomes 0.
    public static int BG_StringHashValue(ReadOnlySpan<byte> name)
    {
        int hash = 0;
        for (int i = 0; i < name.Length && name[i] != 0; ++i)
            hash = unchecked(hash + (sbyte)(byte)BgParse.CrtToLower((sbyte)name[i]) * (0x77 + i));
        return hash == -1 ? 0 : hash;
    }

    // t6mp 00412b30: BG_GetPerkIndexForName(name): the bg_perkNameHashes index of BG_StringHashValue(name) (searched
    // three at a time), else 0x3f. (A NULL name is 0x3f; the callers pass strtok tokens, never NULL.)
    public static int BG_GetPerkIndexForName(ReadOnlySpan<byte> name)
    {
        var e = E;
        if (!e.bg_perkNameHashesBuilt)
            throw new HksTrapException(0x00412b50,
                "BG_GetPerkIndexForName before Perks_CalculateStringHashes (005ca120, run from Perks_RegisterDvars 00650c10 in CG_RegisterDvars at boot)");
        int hash = BG_StringHashValue(name);
        for (int i = 0; i < PERK_COUNT; ++i)
        {
            if (e.bg_perkNameHashes[i] == hash)
                return i;
        }
        return PERK_COUNT;
    }
}
