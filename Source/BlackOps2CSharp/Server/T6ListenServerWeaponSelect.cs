using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// The cgame of the listen server's local client as the weapon selection owner (T6WeaponSelectState) reads and writes
/// it: the HUD's cgame (cg.time, cg.nextSnap, the invalid command hint, the fade times, the weapon select notify), the
/// client's dvars and the owner of the key table.
/// </summary>
internal sealed class T6ListenWeaponSelectCgame(LuiCodEngine engine, LuiCodCgameHudState hud, int localClient,
    Func<bool> demoPlaying, Func<int> briefcaseAnimType, bool isZombies = false) : IT6WeaponSelectCgame
{
    LuiCodCgame Cg => engine.cgArray ?? throw new InvalidOperationException("The weapon selection has no cgame (cgArray is NULL).");

    static bool Bool(ReadOnlySpan<byte> name) => Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar(name) ??
        throw new InvalidOperationException(System.Text.Encoding.Latin1.GetString(name) + " is not registered"));

    public int Time => Cg.time;
    public bool DemoPlaying => demoPlaying();
    public uint? NextSnapOtherFlags => engine.cgArray?.nextSnap?.ps.otherFlags;
    public bool InKillCam => Cg.inKillCam != 0;
    public bool AlwaysSwitchAwayFromBriefcase => Bool("tu12_always_switch_away_from_briefcase"u8);
    public bool UseWeaponSwitchReloadCancel => Bool("cg_useWeaponSwitchReloadCancel"u8);
    public bool AltModeKillstreakFix => Bool("cg_alt_mode_killstreak_fix_tu6"u8);
    public bool IsZombies => isZombies;
    public bool ZombieAllowSwitchToDetonatorOnly =>
        Dvars.Current.Dvar_FindVar("tu12_zombie_allow_switch_to_detonator_only"u8) is { } v && Dvars.Dvar_GetBool(v);
    public int BriefcaseAnimType => briefcaseAnimType();
    public void SetInvalidCmdHint(int type) => Cg.CG_SetInvalidCmdHint(type);
    public int WeaponSelectTime { get => Cg.weaponSelectTime; set => Cg.weaponSelectTime = value; }
    public void StampAmmoFadeTime() { LuiCodCgame cg = Cg; cg.ammoFadeTime = cg.time; }
    public void MenuShowNotify(int type) => engine.MenuShowNotify(localClient, type);
    public void WeaponSelected(uint weapon, bool snapshotPlayerState) => hud.CG_WeaponSelected(localClient, weapon, snapshotPlayerState);
    public void ClearToggleAds() => engine.ClearToggleAds?.Invoke(localClient);
}
