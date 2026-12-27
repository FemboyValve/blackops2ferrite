namespace T6.Content.Loader;

/// <summary>
/// g_languages (server 0x00bca3f0, stringed_hooks.obj): {pszName, pszNameAbbr, bPresent} x 16. SEH_GetLanguageNameAbbr
/// (server 0x006a1b30) returns pszNameAbbr, the prefix of localized zones (DB_LoadXAssets) and of the language
/// packs IPak_AddPackfilesForZone registers.
/// </summary>
public static class T6Languages
{
    static readonly (string Name, string Abbr)[] Languages =
    [
        ("english", "en_"), ("french", "fr_"), ("frenchcan", "fc_"), ("german", "ge_"), ("austrian", "as_"),
        ("italian", "it_"), ("spanish", "sp_"), ("british", "br_"), ("russian", "ru_"), ("polish", "po_"),
        ("korean", "ko_"), ("japanese", "ja_"), ("czech", "cz_"), ("fulljap", "fj_"), ("portuguese", "bp_"),
        ("mexicanspanish", "ms_"),
    ];

    /// <summary>The g_languages index of a retail language name (SEH_GetCurrentLanguage's value; case-insensitive).</summary>
    public static int Index(string language)
    {
        for (int i = 0; i < Languages.Length; ++i)
        {
            if (string.Equals(Languages[i].Name, language, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        throw new ArgumentException($"'{language}' is not a retail T6 language (g_languages)", nameof(language));
    }

    /// <summary>g_languages[index].pszName (the language name localization_mp.txt names; SEH_GetLanguageName).</summary>
    public static string Name(int index) => Languages[index].Name;

    /// <summary>The zone/pack prefix of a retail language name (case-insensitive).</summary>
    public static string Abbr(string language)
    {
        foreach (var (name, abbr) in Languages)
        {
            if (string.Equals(name, language, StringComparison.OrdinalIgnoreCase))
                return abbr;
        }
        throw new ArgumentException($"'{language}' is not a retail T6 language (g_languages)", nameof(language));
    }
}
