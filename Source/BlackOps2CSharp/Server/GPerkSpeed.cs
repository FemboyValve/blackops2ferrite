using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // t6mp 00490710 / recovered server 00574b70: public online sessions use
    // the retail 1.07 constant; private/offline/system-link sessions read the dvar.
    internal float Perk_GetSpeedMultiplier() => PerkSpeedMultiplier(SessionModeStateForPmove, Dvar("perk_speedMultiplier"));

    internal static float PerkSpeedMultiplier(uint sessionMode, Dvar? speedMultiplier) =>
        (sessionMode & 4) != 0 && (sessionMode & 8) == 0
            ? 1.07f
            : T6.Content.LuiCod.Dvars.Dvar_GetFloat(speedMultiplier);
}

internal static class GPerkSpeedTests
{
    [HudSuite("perk-speed")]
    static void Run(T6HudRig rig)
    {
        var vars = new Dvars();
        var value = vars.Dvar_RegisterFloat("speed_float"u8, 1.25f, 0, 5, 0, "");
        var integer = vars.Dvar_RegisterInt("speed_int"u8, 2, 0, 5, 0, "");
        var text = vars.Dvar_RegisterString("speed_string"u8, " 1.5tail"u8, 0, "");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(4, value), 1.07f, "public online ignores configured multiplier");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(4, null), 1.07f, "public online constant does not need registered dvar");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(12, value), 1.25f, "private online reads float dvar");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(8, value), 1.25f, "private flag alone is not public online");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(2, integer), 2f, "system link converts integer dvar");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(0, text), 1.5f, "offline uses native atof prefix conversion");
        rig.CheckEqual(T6ServerGame.PerkSpeedMultiplier(0, null), 0f, "missing offline dvar returns retail zero");

        var g = rig.Game;
        int previousMode = rig.ClientEngine.sessionModeState;
        var speed = g.Dvars.Dvar_RegisterFloat("perk_speedMultiplier"u8, 1.07f, 0, 5, 0x80, "");
        float previousValue = speed.Current.Value;
        try
        {
            speed.Current.Value = 1.25f;
            rig.ClientEngine.sessionModeState = 12;
            rig.CheckEqual(g.Perk_GetSpeedMultiplier(), 1.25f, "live server helper uses shared lobby session and registered dvar");
            rig.ClientEngine.sessionModeState = 4;
            rig.CheckEqual(T6PmoveMath.Cvttss2si(190 * g.Perk_GetSpeedMultiplier()), 203, "clientthink speed conversion truncates public online product");
        }
        finally
        {
            speed.Current.Value = previousValue;
            rig.ClientEngine.sessionModeState = previousMode;
        }
    }
}
