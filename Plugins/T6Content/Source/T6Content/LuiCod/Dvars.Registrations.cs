namespace T6.Content.LuiCod;

// ============================================================================
// The dvar handles other code of the port reads directly (retail keeps each as the global its registering function
// stores; DvarCatalog.g.cs assigns them where the retail boot registers them). Every registration of the retail boot
// is in the generated catalog (Tools/generate_dvar_catalog.py) and its hand-transcribed machine-dependent half
// (Dvars.Boot.cs); the boot registers nothing here (RegisterLuiDvars is the headless checks' subset of the catalog).
// ============================================================================
internal sealed partial class Dvars
{
    /// <summary>
    /// The front-end dvar set for headless checks that run no retail boot (no <see cref="IDvarBootHost"/>): the
    /// catalog's Com_InitDvars, CL_RegisterDvars and UI_RegisterDvars (DvarCatalog.g.cs), plus the registrations the LUI
    /// reads from R_RegisterDvars (t6mp 00717f5d r_fontResolution) and SEH_InitLanguage (t6mp 006fa821 loc_language),
    /// whose other statements need the machine facts / the install language. The catalog holds boot's values:
    /// <paramref name="sessionModeState"/> must be boot's 0 (Com_InitDvars' lui_checksum_enabled reads it).
    /// The retail boot (LuiCodHost.ComInit) never calls this.
    /// </summary>
    public void RegisterLuiDvars(int sessionModeState)
    {
        if (sessionModeState != 0)
            throw new ArgumentOutOfRangeException(nameof(sessionModeState), "the catalog registers boot's values (sSessionModeState 0)");
        Com_InitDvars();
        CL_RegisterDvars();
        r_fontResolution = Dvar_RegisterInt("r_fontResolution"u8, 720, 720, 1080, 0x40, "");
        loc_language = Dvar_RegisterInt("loc_language"u8, 0, 0, 15, 0x21, "");
        UI_RegisterDvars();
    }

    public Dvar? developer, lui_checksum_enabled, lui_error_report, lui_error_report_delay, lui_timescale, lui_disable_blur;
    public Dvar? ui_mapname, ui_gametype, ui_errorTitle, ui_errorMessage, ui_errorMessageDebug;
    public Dvar? r_fontResolution, loc_language, splitscreen_playerCount;
    public Dvar? ls_status, ls_gametype, ls_mapname, ls_maplocation, ls_demotitle;

    /// <summary>g_gametype (t6mp 02366ae0): the game server's handle (G_RegisterDvars); no code of the client boot
    /// stores it, so it stays NULL until a server port registers it (Com_GametypeSettings_SetGametype tests it).</summary>
    public Dvar? g_gametype;
}
