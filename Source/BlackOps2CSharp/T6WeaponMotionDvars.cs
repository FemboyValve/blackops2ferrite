using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6WeaponMotionDvars
{
    internal static T6WeaponMotionDvars Read(Dvars dvars)
    {
        Dvar? D(string n)=>dvars.Dvar_FindVar(n);
        float F(string n)=>Dvars.Dvar_GetFloat(D(n));
        bool B(string n)=>Dvars.Dvar_GetBool(D(n));
        int I(string n)=>Dvars.Dvar_GetInt(D(n));
        Vector2 V(string n){var v=Dvars.Dvar_GetVec2(D(n));return new(v.X,v.Y);}
        return new()
        {
            DisableWeaponsOnVehicle=B("player_disableWeaponsOnVehicle"),UseClientDamageKick=B("bg_useClientDamageKick"),
            DelayDamageKickForPing=B("bg_serverDelayDamageKickForPing"),SprintRecoveryMultiplier=F("perk_sprintRecoveryMultiplier"),
            View=new()
            {
                BgAqs=B("bg_aqs"),BgAqsStyle=I("bg_aqsStyle"),BgBobMax=F("bg_bobMax"),
                BgViewBobAmplitudeSprinting=V("bg_viewBobAmplitudeSprinting"),BgViewBobAmplitudeDtp=V("bg_viewBobAmplitudeDtp"),
                BgViewBobAmplitudeSwimming=V("bg_viewBobAmplitudeSwimming"),BgViewBobAmplitudeStanding=V("bg_viewBobAmplitudeStanding"),
                BgViewBobAmplitudeStandingAds=V("bg_viewBobAmplitudeStandingAds"),BgViewBobAmplitudeDucked=V("bg_viewBobAmplitudeDucked"),
                BgViewBobAmplitudeDuckedAds=V("bg_viewBobAmplitudeDuckedAds"),BgViewBobAmplitudeProne=V("bg_viewBobAmplitudeProne"),
                BgWeaponBobLag=F("bg_weaponBobLag"),BgWeaponBobAmplitudeBaseLaser=F("bg_weaponBobAmplitudeBaseLaser"),
                BgWeaponBobAmplitudeRoll=F("bg_weaponBobAmplitudeRoll"),BgWeaponBobAmplitudeRollLaser=F("bg_weaponBobAmplitudeRollLaser"),
                BgWeaponBobMax=F("bg_weaponBobMax"),BgWeaponBobAmplitudeSwimming=V("bg_weaponBobAmplitudeSwimming"),
                BgWeaponBobAmplitudeDtp=V("bg_weaponBobAmplitudeDtp"),BgWeaponBobAmplitudeProne=V("bg_weaponBobAmplitudeProne"),
                BgWeaponBobAmplitudeDucked=V("bg_weaponBobAmplitudeDucked"),BgWeaponBobAmplitudeStanding=V("bg_weaponBobAmplitudeStanding"),
                BgWeaponBobAmplitudeSprinting=V("bg_weaponBobAmplitudeSprinting"),
            },
        };
    }
}
