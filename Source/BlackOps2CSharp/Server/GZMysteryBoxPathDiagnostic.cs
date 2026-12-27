using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: keeps Town's zombies from spawning, so that a scripted solo player lives long enough at the
// mystery box to reach the teddy bear (T6ExecutionPlan C.5 Z-04b, Docs/Status/Z-04b.md, Tests/Flow/zm_town_box_move.txt and
// zm_town_box_firesale.txt). The box itself (treasure_chest_think, treasure_chest_weapon_spawn, treasure_chest_move,
// hide_chest / show_chest, default_box_move_logic) runs unmodified on the port's VM; this command only clears a level flag.
//
// Why it is needed. Retail Town Survival's box CAN move (all in the shipped GSC, build/t6-Z-04b-20261011/dump1.log, dump3.log,
// dump4.log): zm_transit_standard_town::town_treasure_chest_init puts town_chest and town_chest_2 in level.chests, so
// _zm_magicbox::treasure_chest_init sets the flag moving_chest_enabled and never sets no_fly_away; _zm::init_dvars sets
// magic_chest_movable "1" on every level but zombie_cod5_prototype. treasure_chest_weapon_spawn then rolls the teddy bear
// (randomint(100) against chance_of_joker) only once level.chest_accessed reaches chest_min_move_usage (4): 15 % per pull at
// 4..7 accesses, 100 % at 8 while chest_moves is 0. That is 5 to 9 pulls of 950 points. The most points a lobby gives is
// STARTING ROUND 20's 10000 (player_starting_points = round_number * 500), and a solo player standing at the box is downed
// about 13 s after reaching it, after two pulls, at round 20 (e5.log: death_throe_zm at level.time 32300) as at round 5
// (Status/Z-04a.md: killed at the box at about 32000). Retail's developer paths for this (_zm_devgui) are in dev blocks.
//
// t6diag_zombie_hold_spawning -> common_scripts/utility::flag_clear("spawn_zombies")
//   _zm::round_spawning flag_wait's "spawn_zombies" before each spawn (dump5.log +0x021d), so with the flag clear no zombie
//   spawns; the round, the score and every box path are unchanged. Run it before the round's first spawn.
//
// Reachable only through the client command below, and only while the environment variable is "1": the listen server asks
// MysteryBoxPathClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to
// ClientCommand like any unknown command, which ignores it.
//     set T6_DIAG_ZOMBIE_BOX_PATHS=1                    (before launch)
//     cmd t6diag_zombie_hold_spawning                   (console; a flow: `cmd cmd t6diag_zombie_hold_spawning`)
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>NOT RETAIL: the environment variable that enables the mystery box path commands ("1").</summary>
    internal const string MysteryBoxPathSwitch = "T6_DIAG_ZOMBIE_BOX_PATHS";

    /// <summary>NOT RETAIL: the diagnostic client command.</summary>
    internal const string HoldSpawningCommand = "t6diag_zombie_hold_spawning";

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is the diagnostic command and the switch is on: the command is consumed
    /// (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    internal bool MysteryBoxPathClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], HoldSpawningCommand, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Environment.GetEnvironmentVariable(MysteryBoxPathSwitch) != "1")
            return false;
        string? refused = HoldZombieSpawning();
        Com_Printf(0, refused is null
            ? $"NOT RETAIL {args[0]}: ran common_scripts/utility::flag_clear(\"spawn_zombies\") as a level thread (client {clientNum})\n"
            : $"NOT RETAIL {args[0]}: {refused}\n");
        return true;
    }

    /// <summary>
    /// NOT RETAIL. Runs flag_clear("spawn_zombies") of the loaded common_scripts/utility as a level thread (Scr_AddString,
    /// Scr_ExecThread with one parameter, Scr_FreeThread). Null when the thread ran; else why it did not.
    /// </summary>
    internal string? HoldZombieSpawning()
    {
        if (!g_loadScripts)
            return "the scripts are not loaded (g_loadScripts 0)";
        if (T6GscProbe.Read(inst, "level.flag[spawn_zombies]").StartsWith("undefined", StringComparison.Ordinal))
            return "level.flag[\"spawn_zombies\"] is not initialised (not a Zombies level)";
        uint handle = GscObjCompiler.Scr_GetFunctionHandle(inst, "common_scripts/utility", "flag_clear", out _, true);
        if (handle == 0)
            return "common_scripts/utility::flag_clear is not loaded";
        GscVm.Scr_AddString(inst, Z("spawn_zombies"));
        Scripts.ExecThreadAndFree(this, handle, 1);
        return null;
    }
}
