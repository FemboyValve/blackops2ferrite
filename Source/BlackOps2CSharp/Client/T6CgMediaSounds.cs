using System.Text;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// cgMedia's sound aliases as CG_RegisterSounds (t6mp via recovered 004551a0) fills them: alias hashes, by name. The
// surface tables are 32 entries "<prefix>_<surface>" (CG_RegisterSurfaceTypeSounds, recovered 00454fd0: the name of
// infoParms[type - 1] for types 1..31, "default" for type 0). Retail keeps the hashes; they are computed here on use.
internal static class T6CgMediaSounds
{
    internal const string GrenadeExplode = "wpn_grenade_explode", RifleGrenade = "wpn_rifle_grenade",
        RocketExplode = "wpn_rocket_explode", TankShell = "wpn_tank_shell", MortarShell = "wpn_mortar_shell",
        BulletHitSmall = "prj_bullet_impact_small", BulletHitLarge = "prj_bullet_impact_large",
        BulletHitAP = "prj_bullet_impact_ap", BulletHitXTreme = "prj_bullet_impact_xtreme",
        ShotgunHit = "prj_bulletspray_small", BoltHit = "prj_bolt_impact", BladeHit = "prj_blade_impact",
        BulletExitSmall = "prj_bullet_impact_small_exit", BulletExitLarge = "prj_bullet_impact_large_exit",
        BulletExitAP = "prj_bullet_impact_ap_exit", BulletExitXTreme = "prj_bullet_impact_xtreme_exit",
        ShotgunExit = "prj_bulletspray_impact_small_exit", BoltExit = "prj_bolt_impact_exit",
        Headshot = "prj_bullet_impact_headshot_helmet_nodie_2d";

    // The single aliases of the melee cases.
    internal const string MeleeHit = "wpn_melee_hit", MeleeHitOther = "wpn_melee_hit_other",
        MeleeKnifeHit = "wpn_melee_knife_hit_body", MeleeKnifeHitOther = "wpn_melee_knife_hit_other",
        MeleeDogHit = "chr_melee_dog_hit", MeleeDogHitOther = "chr_melee_dog_hit_other",
        MeleeKnifeHitShield = "fly_riotshield_impact_knife";

    // Movement, dive-to-prone, slide, whizby, night-vision and charge-shot aliases (cg_main_mp.cpp CG_RegisterSounds).
    internal const string Mantle = "chr_launch_exert_npc", MantlePlayer = "chr_launch_exert_plr",
        DtpLaunch = "fly_dtp_launch_npc", DtpLaunchPlayer = "fly_dtp_launch_plr",
        DtpCollide = "fly_dtp_collide_npc", DtpCollidePlayer = "fly_dtp_collide_plr",
        PlayerSprintGasp = "fly_sprint_gasp",
        BulletWhizby = "prj_whizby", UnderwaterWhizby = "prj_whizbyuw", BulletCrack = "prj_crack",
        NightVisionOn = "fly_nightvision_on", NightVisionOff = "fly_nightvision_off",
        ChargeShotCharging = "wpn_metalstormsnp_charge_loop",
        ChargeShotDischarge = "wpn_metalstormsnp_power_down",
        PlayerHeartBeat = "wpn_sniper_heartbeat",
        PlayerBreathIn = "wpn_sniper_breathin",
        PlayerBreathOut = "wpn_sniper_breathout",
        PlayerBreathGasp = "wpn_sniper_breathgasp";

    // Dtp_SurfaceTypeNames (retail 0x00bc574c, 9 entries).
    internal static readonly string[] DtpSurfaceTypeNames =
    [
        "default", "metal", "concrete", "wood", "snow", "dirt", "gravel", "grass", "mud"
    ];

    internal static uint DtpLandSound(int surface, bool playerView) =>
        (uint)surface < (uint)DtpSurfaceTypeNames.Length
            ? Hash((playerView ? "fly_dtp_land_plr_" : "fly_dtp_land_npc_") + DtpSurfaceTypeNames[surface])
            : 0;

    internal static uint DtpSlideLoopSound(int surface, bool playerView) =>
        (uint)surface < (uint)DtpSurfaceTypeNames.Length
            ? Hash((playerView ? "fly_dtp_slide_loop_plr_" : "fly_dtp_slide_loop_npc_") + DtpSurfaceTypeNames[surface])
            : 0;

    internal static uint DtpSlideStopSound(int surface, bool playerView) =>
        (uint)surface < (uint)DtpSurfaceTypeNames.Length
            ? Hash((playerView ? "fly_dtp_slide_stop_plr_" : "fly_dtp_slide_stop_npc_") + DtpSurfaceTypeNames[surface])
            : 0;

    internal static uint PlayerSlideStartSound(int surface, bool playerView) =>
        (uint)surface < (uint)DtpSurfaceTypeNames.Length
            ? Hash((playerView ? "fly_pslide_loop_plr_" : "fly_pslide_loop_npc_") + DtpSurfaceTypeNames[surface])
            : 0;

    internal static uint PlayerSlideStopSound(int surface, bool playerView) =>
        (uint)surface < (uint)DtpSurfaceTypeNames.Length
            ? Hash((playerView ? "fly_pslide_stop_plr_" : "fly_pslide_stop_npc_") + DtpSurfaceTypeNames[surface])
            : 0;

    internal static uint ChargeShotBulletQueue(int index) =>
        (uint)index < 5 ? Hash($"wpn_metalstormsnp_charge_plr_{index + 1}") : 0;

    internal static uint Hash(string? name) =>
        string.IsNullOrEmpty(name) ? 0 : T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(name));

    /// <summary>cgMedia.&lt;table&gt;[surfType]. The tables hold 32 entries; a surface type past them is outside the
    /// table in retail too (it reads the neighbouring table), and has no alias here.</summary>
    internal static uint SurfaceSound(string prefix, int surfType) =>
        (uint)surfType >= 32 ? 0 : Hash(prefix + "_" + (surfType is >= 1 and <= 31 ? T6SurfaceTypes.InfoParms[surfType - 1].Name : "default"));

    /// <summary>SND_HashName(weapDef->bounceSound[surfType]): the weapon's own 32 alias names by surface type; 0
    /// without the table.</summary>
    internal static uint BounceSound(XMemory memory, T6WeaponDef def, int surfType)
    {
        if (def.bounceSound == 0 || (uint)surfType >= 32) return 0;
        uint name = memory.U32(def.bounceSound + (uint)surfType * 4);
        return name == 0 ? 0 : Hash(memory.CString(name));
    }

    // ===== CG_ImpactEffectForWeapon (recovered 004c37c0), its sound =====
    // impactFlags: 4 the exit side of a surface, 8 a small bullet impact whatever the weapon. Flags 0x10 / 0x20 (a
    // vehicle's armor / tread; armor tested first) replace the alias with cgMedia.weaponImpactsTankArmorSound /
    // TreadSound[impact type] when that entry is non-zero (cg_weapons.cpp 2901-2910); an impact type outside 1..15 takes
    // the switch's default arm, which returns before the override. vehicleOverride reports the 0x30 flags.
    // The effect half indexes cgMedia.fx, the impact effect table.
    internal static uint ImpactSound(XMemory memory, T6WeaponDef def, int surfType, int impactFlags, out bool vehicleOverride)
    {
        vehicleOverride = (impactFlags & 0x30) != 0;
        int type = (impactFlags & 8) != 0 ? T6ImpactType.IMPACT_TYPE_BULLET_SMALL : def.impactType;
        uint alias = SurfaceImpactSound(memory, def, surfType, impactFlags, type);
        if (vehicleOverride && type is >= 1 and <= 15)
        {
            uint replacement = VehicleImpactSound((impactFlags & 0x10) != 0 ? VehicleArmorImpactPrefix : VehicleTreadImpactPrefix, type);
            if (replacement != 0) alias = replacement;
        }
        return alias;
    }

    // CG_RegisterImpactTypeSounds (recovered 004550d0), cg_main_mp.cpp 2825-2826: cgMedia.weaponImpactsTankArmorSound /
    // TreadSound[i] = SND_HashName("<prefix>_<impactTypeNames[i - 1]>"), entry 0 "<prefix>_default".
    internal const string VehicleArmorImpactPrefix = "prj_impact_veh_armor";
    internal const string VehicleTreadImpactPrefix = "prj_impact_veh_locomotion";

    // impactTypeNames (00bb4908, 15 entries: impact types 1..15).
    static readonly string[] ImpactTypeNames =
    [
        "bullet_small", "bullet_large", "bullet_ap", "bullet_xtreme", "shotgun", "grenade_bounce", "grenade_explode",
        "rifle_grenade", "rocket_explode", "rocket_explode_xtreme", "projectile_dud", "mortar_shell", "tank_shell", "bolt",
        "blade",
    ];

    internal static uint VehicleImpactSound(string prefix, int impactType) =>
        (uint)impactType >= 16 ? 0 : Hash(prefix + "_" + (impactType >= 1 ? ImpactTypeNames[impactType - 1] : "default"));

    static uint SurfaceImpactSound(XMemory memory, T6WeaponDef def, int surfType, int impactFlags, int type)
    {
        bool exit = (impactFlags & 4) != 0;
        return type switch
        {
            T6ImpactType.IMPACT_TYPE_BULLET_SMALL => SurfaceSound(exit ? BulletExitSmall : BulletHitSmall, surfType),
            T6ImpactType.IMPACT_TYPE_BULLET_LARGE => SurfaceSound(exit ? BulletExitLarge : BulletHitLarge, surfType),
            T6ImpactType.IMPACT_TYPE_BULLET_AP => SurfaceSound(exit ? BulletExitAP : BulletHitAP, surfType),
            T6ImpactType.IMPACT_TYPE_BULLET_XTREME => SurfaceSound(exit ? BulletExitXTreme : BulletHitXTreme, surfType),
            T6ImpactType.IMPACT_TYPE_SHOTGUN => SurfaceSound(exit ? ShotgunExit : ShotgunHit, surfType),
            T6ImpactType.IMPACT_TYPE_BOLT => SurfaceSound(exit ? BoltExit : BoltHit, surfType),
            _ => ImpactSound(memory, def, surfType),
        };
    }

    /// <summary>The impact sound for impactFlags 0 (the explosion events).</summary>
    internal static uint ImpactSound(XMemory memory, T6WeaponDef def, int surfType) => def.impactType switch
    {
        T6ImpactType.IMPACT_TYPE_BULLET_SMALL => SurfaceSound(BulletHitSmall, surfType),
        T6ImpactType.IMPACT_TYPE_BULLET_LARGE => SurfaceSound(BulletHitLarge, surfType),
        T6ImpactType.IMPACT_TYPE_BULLET_AP => SurfaceSound(BulletHitAP, surfType),
        T6ImpactType.IMPACT_TYPE_BULLET_XTREME => SurfaceSound(BulletHitXTreme, surfType),
        T6ImpactType.IMPACT_TYPE_SHOTGUN => SurfaceSound(ShotgunHit, surfType),
        T6ImpactType.IMPACT_TYPE_GRENADE_BOUNCE => BounceSound(memory, def, surfType),
        T6ImpactType.IMPACT_TYPE_GRENADE_EXPLODE => SurfaceSound(GrenadeExplode, surfType),
        T6ImpactType.IMPACT_TYPE_RIFLE_GRENADE => SurfaceSound(RifleGrenade, surfType),
        T6ImpactType.IMPACT_TYPE_ROCKET_EXPLODE or T6ImpactType.IMPACT_TYPE_ROCKET_EXPLODE_XTREME => SurfaceSound(RocketExplode, surfType),
        T6ImpactType.IMPACT_TYPE_PROJECTILE_DUD => Hash(def.projDudSound),
        // A null name takes the surface table; an empty one hashes to no alias.
        T6ImpactType.IMPACT_TYPE_MORTAR_SHELL => def.mortarShellSound != null ? Hash(def.mortarShellSound) : SurfaceSound(MortarShell, surfType),
        T6ImpactType.IMPACT_TYPE_TANK_SHELL => def.tankShellSound != null ? Hash(def.tankShellSound) : SurfaceSound(TankShell, surfType),
        T6ImpactType.IMPACT_TYPE_BOLT => SurfaceSound(BoltHit, surfType),
        T6ImpactType.IMPACT_TYPE_BLADE => SurfaceSound(BladeHit, surfType),
        _ => 0,
    };
}
