using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: runs one authored Zombies script function as a level thread, to reach the power-up paths a scripted
// solo player cannot reach in Town (T6ExecutionPlan C.5 Z-05b, Docs/Status/Z-05b.md). The functions are the shipped scripts'
// own, run unmodified on the port's VM; what this adds is only the call.
//
// t6diag_zombie_open_all_zbarriers -> maps/mp/zombies/_zm_blockers::open_all_zbarriers()   (Tests/Flow/zm_town_carpenter.txt)
//   Retail's carpenter: the drop cycle skips "carpenter" while func_should_drop_carpenter is false, get_num_window_destroyed()
//   < 5 (level.exterior_goals whose _zm_utility all_chunks_destroyed holds: every zbarrier piece "opening" or "open"). Town's
//   zombies mostly rise from the ground: a scripted solo player at round 5 saw one window torn down over the whole power-up
//   flow (build/t6-Z-05b-20261011/p1.log) and dies long before five are. open_all_zbarriers sets every piece of every
//   exterior goal's zbarrier "opening", then disable_trigger + connectpaths on its clip (or blocker_connect_paths): the window
//   state a zombie's teardown leaves. The drop (carpenter, the first valid entry of this run's cycle), the repair
//   (start_carpenter_new: replace_chunk near the players, repair_far_boards elsewhere), its sounds and its 200 points are
//   the retail script's.
//
// t6diag_zombie_start_fire_sale -> maps/mp/zombies/_zm_powerups::start_fire_sale()           (Tests/Flow/zm_town_firesale.txt)
//   Retail Town never has a fire sale: zm_transit include_powerups (every zm_transit location: Town, Farm, Bus Depot,
//   TranZit) includes nuke, insta_kill, double_points, full_ammo, insta_kill_ug, carpenter (not zgrief), minigun (encounters
//   outside zgrief) and teller_withdrawl, never "fire_sale"; so add_zombie_powerup("fire_sale") returns before creating its
//   struct and it is in neither level.zombie_powerups nor the drop cycle (dump1.log / dump2.log). The maps whose scripts
//   include it are DLC zones the port cannot start (no entitlement owner). The command runs the effect a fire-sale grab
//   threads (powerup_grab: level thread start_fire_sale(self); the item parameter is unused): zombie_powerup_fire_sale_on 1
//   for 30 s, toggle_fire_sale_on (every valid chest costs 10, hidden chests are shown with show_chest and marked was_temp),
//   then fire_sale_off (remove_temp_chest, old costs back). It exercises on Town's two chests the box paths a DLC map's
//   fire sale runs; it is not a Town behaviour.
//
// Reachable only through the client commands below, and only while the environment variable is "1": the listen server asks
// PowerupPathClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to ClientCommand
// like any unknown command, which ignores it.
//     set T6_DIAG_ZOMBIE_POWERUP_PATHS=1                (before launch)
//     cmd t6diag_zombie_open_all_zbarriers              (console; a flow: `cmd cmd t6diag_zombie_open_all_zbarriers`)
//     cmd t6diag_zombie_start_fire_sale
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>NOT RETAIL: the environment variable that enables the power-up path commands ("1").</summary>
    internal const string PowerupPathSwitch = "T6_DIAG_ZOMBIE_POWERUP_PATHS";

    /// <summary>NOT RETAIL: the diagnostic client commands and the authored level functions they thread.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Script, string Label)> PowerupPathCommands =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["t6diag_zombie_open_all_zbarriers"] = ("maps/mp/zombies/_zm_blockers", "open_all_zbarriers"),
            ["t6diag_zombie_start_fire_sale"] = ("maps/mp/zombies/_zm_powerups", "start_fire_sale"),
        };

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is one of the diagnostic commands and the switch is on: the command is
    /// consumed (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    internal bool PowerupPathClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !PowerupPathCommands.TryGetValue(args[0], out var target))
            return false;
        if (Environment.GetEnvironmentVariable(PowerupPathSwitch) != "1")
            return false;
        string? refused = PowerupPathDiagnostic(target.Script, target.Label);
        Com_Printf(0, refused is null
            ? $"NOT RETAIL {args[0]}: ran {target.Script}::{target.Label}() as a level thread (client {clientNum})\n"
            : $"NOT RETAIL {args[0]}: {refused}\n");
        return true;
    }

    /// <summary>
    /// NOT RETAIL. Runs <paramref name="label"/>() of the loaded <paramref name="script"/> as a level thread (Scr_ExecThread
    /// without parameters, then Scr_FreeThread). Null when the thread ran; else why it did not (no scripts, not a Zombies level).
    /// </summary>
    internal string? PowerupPathDiagnostic(string script, string label)
    {
        if (!g_loadScripts)
            return "the scripts are not loaded (g_loadScripts 0)";
        uint handle = GscObjCompiler.Scr_GetFunctionHandle(inst, script, label, out _, true);
        if (handle == 0)
            return $"{script}::{label} is not loaded (not a Zombies level)";
        Scripts.ExecThreadAndFree(this, handle);
        return null;
    }
}
