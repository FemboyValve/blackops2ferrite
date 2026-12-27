using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: makes the next zombie kill drop the next power-up of the retail cycle, for the power-up flow
// (Tests/Flow/zm_town_powerups.txt, T6ExecutionPlan C.5 Z-05a, Docs/Status/Z-05a.md).
//
// Retail's drop decision (_zm_powerups.gsc, run unmodified on the port's VM):
//   * watch_for_drop sets level.zombie_vars["zombie_drop_item"] = 1 each time the players' summed score_total passes
//     score_to_drop (start: players * zombie_score_start_<n>p + zombie_powerup_drop_increment 2000; then the increment grows
//     x1.14 and score_to_drop is the total plus it);
//   * a player's zombie kill (_zm_spawner zombie_death_points -> zombie_delay_powerup_drop) runs powerup_drop: with
//     randomint(100) > 2 it drops only while zombie_drop_item is 1; powerup_setup takes get_valid_powerup, the next entry of
//     level.zombie_powerup_array (array_randomize'd at init, skipped while its func_should_drop_with_regular_powerups is
//     false: carpenter below 5 destroyed windows, never-drop entries), and the drop clears zombie_drop_item.
// The cycle order is retail's; the score is not reachable by a scripted solo player at round 5 (2280, 2599, 2963 points
// between the second, third and fourth drops). The developer path that retail's scripts carry for this (_zm_devgui
// zombie_devgui "next_<name>", and get_valid_powerup's level.zombie_devgui_power arm) sits in dev blocks, which the
// shipped VM jumps over (OP_DevblockBegin), so it is not available either.
//
// This command does only the threshold's store: level.zombie_vars["zombie_drop_item"] = 1, as watch_for_drop does when the
// score passes. Which power-up drops, where (the killed zombie's ground trace), its setup, FX, grab and effect are all the
// retail script's.
//
// Reachable only through the client command below, and only while the environment variable is "1": the listen server
// asks PowerupDropItemClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to
// ClientCommand like any unknown command, which ignores it.
//     set T6_DIAG_ZOMBIE_DROP_ITEM=1                 (before launch)
//     cmd t6diag_zombie_drop_item                    (console; a flow: `cmd cmd t6diag_zombie_drop_item`)
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>NOT RETAIL: the environment variable that enables <see cref="PowerupDropItemCommand"/> ("1").</summary>
    internal const string PowerupDropItemSwitch = "T6_DIAG_ZOMBIE_DROP_ITEM";

    /// <summary>NOT RETAIL: the diagnostic client command.</summary>
    internal const string PowerupDropItemCommand = "t6diag_zombie_drop_item";

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is the diagnostic command and the switch is on: the command is consumed
    /// (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    internal bool PowerupDropItemClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], PowerupDropItemCommand, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Environment.GetEnvironmentVariable(PowerupDropItemSwitch) != "1")
            return false;
        string? refused = SetPowerupDropItemDiagnostic();
        Com_Printf(0, refused is null
            ? $"NOT RETAIL {PowerupDropItemCommand}: level.zombie_vars[\"zombie_drop_item\"] = 1 (client {clientNum})\n"
            : $"NOT RETAIL {PowerupDropItemCommand}: {refused}\n");
        return true;
    }

    /// <summary>
    /// NOT RETAIL. Stores the integer 1 in the existing level.zombie_vars["zombie_drop_item"] (_zm_powerups init's set_zombie_var
    /// creates it). Null when stored; else why not (no scripts, not a Zombies level, the entry missing or not an integer).
    /// </summary>
    internal string? SetPowerupDropItemDiagnostic()
    {
        if (!g_loadScripts)
            return "the scripts are not loaded (g_loadScripts 0)";
        uint vars = 0;
        var canonical = inst.canonicalStrings;
        for (uint k = 1; canonical != null && k < canonical.gCanonicalStringTableCount; ++k)
            if (string.Equals(canonical.gCanonicalStringTable[k], "zombie_vars", StringComparison.OrdinalIgnoreCase))
                vars = GscVariable.FindVariable(inst, inst.gScrVarPub.levelId, k);
        if (vars == 0 || (inst.gScrVarGlob.childVariableValue[vars].type & (int)VAR_MASK) != VAR_POINTER)
            return "level.zombie_vars is not defined (not a Zombies level)";
        uint key = inst.sl.SL_FindString(Encoding.Latin1.GetBytes("zombie_drop_item\0"));
        uint entry = key == 0 ? 0 : GscVariable.FindVariable(inst, inst.gScrVarGlob.childVariableValue[vars].u, key);
        if (entry == 0 || (inst.gScrVarGlob.childVariableValue[entry].type & (int)VAR_MASK) != VAR_INTEGER)
            return "level.zombie_vars[\"zombie_drop_item\"] is not an integer (_zm_powerups not initialised)";
        GscVariable.SetVariableValue(inst, entry, new VariableValue(VAR_INTEGER, 1));
        return null;
    }
}
