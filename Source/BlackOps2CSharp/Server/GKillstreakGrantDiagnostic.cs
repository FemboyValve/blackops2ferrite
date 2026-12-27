using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// NOT RETAIL. DIAGNOSTIC: gives a player a killstreak without earning it, for live checks of the streak entities
// (Docs/T6VehiclePort.md "Live checks").
//
// Retail has no working way to do this: the scripts register a dev dvar per streak
// (maps/mp/killstreaks/_killstreaks::registerkillstreakdevdvar) and maps/mp/gametypes/_dev::updatehardpoints gives the
// streak, but that call sits in a dev block, which the shipped VM skips (OP_DevblockBegin jumps).
//
// What runs is the script's own give function, as a thread on the player entity:
//     player maps/mp/killstreaks/_killstreaks::givekillstreak( killstreaktype [, streak] )
// The compiled script (mp zones, maps/mp/killstreaks/_killstreaks.gsc) has givekillstreak( killstreaktype, streak,
// suppressnotification, noxp ) (export, 4 parameters; the names are its local variable names). Its callers:
//   * the earn: _globallogic_player::playerkilled_kill -> givekillstreakforstreak() -> givekillstreakifstreakcountmatches(
//     index, killstreak, streakcount ) -> self givekillstreak( getkillstreakbymenuname( killstreak ), streakcount )
//     (2 arguments, a method call; import record at code offset 0x2ce9);
//   * without earning: _supplydrop::givecratekillstreak, _wager::applypowerup, _globallogic_utils::testhps and the dev
//     block of _dev::updatehardpoints, each self givekillstreak( killstreaktype ) (1 argument).
// The command passes 1 argument like the crate and the dev block, or 2 like the earn when a streak count is given.
// givekillstreak -> givekillstreakinternal appends the type to self.pers["killstreaks"] and gives the streak's weapon
// (givekillstreakweapon: giveweapon, and setinventoryweapon under level.usingmomentum); addkillstreaktoqueue sends the
// "killstreak_received" LUI notify.
//
// Reachable only through the client command below, and only while the environment variable is "1": the listen server
// asks KillstreakGrantClientCommand ahead of ClientCommand (T6LocalClientLink.CL_AddReliableCommand). Otherwise the command goes to
// ClientCommand like any unknown command, which ignores it.
//     set T6_DIAG_GIVEKILLSTREAK=1        (before launch)
//     cmd t6diag_givekillstreak <killstreaktype> [streak]        (console; e.g. autoturret_mp)
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>NOT RETAIL: the environment variable that enables <see cref="KillstreakGrantCommand"/> ("1").</summary>
    internal const string KillstreakGrantSwitch = "T6_DIAG_GIVEKILLSTREAK";

    /// <summary>NOT RETAIL: the diagnostic client command.</summary>
    internal const string KillstreakGrantCommand = "t6diag_givekillstreak";

    const string KillstreakScript = "maps/mp/killstreaks/_killstreaks", KillstreakGiveLabel = "givekillstreak";

    /// <summary>
    /// NOT RETAIL. True when <paramref name="args"/> is the diagnostic grant and the switch is on: the command is consumed
    /// (run, or refused with a print). False for every other command and whenever the switch is off.
    /// </summary>
    internal bool KillstreakGrantClientCommand(int clientNum, string[] args)
    {
        if (args.Length < 1 || !string.Equals(args[0], KillstreakGrantCommand, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Environment.GetEnvironmentVariable(KillstreakGrantSwitch) != "1")
            return false;
        if (args.Length is < 2 or > 3 || (args.Length == 3 && !int.TryParse(args[2], out _)))
        {
            Com_Printf(0, $"NOT RETAIL {KillstreakGrantCommand}: usage: {KillstreakGrantCommand} <killstreaktype> [streak]\n");
            return true;
        }
        string? refused = GiveKillstreakDiagnostic(clientNum, args[1], args.Length == 3 ? int.Parse(args[2]) : null);
        Com_Printf(0, refused is null
            ? $"NOT RETAIL {KillstreakGrantCommand}: ran {KillstreakScript}::{KillstreakGiveLabel}(\"{args[1]}\"{(args.Length == 3 ? ", " + args[2] : "")}) on client {clientNum}\n"
            : $"NOT RETAIL {KillstreakGrantCommand}: {refused}\n");
        return true;
    }

    /// <summary>
    /// NOT RETAIL. Runs givekillstreak( killstreaktype [, streak] ) of the loaded killstreak script as a thread on the
    /// player (Scr_ExecEntThreadNum, like the code callbacks). Null when the thread ran; else why it did not.
    /// </summary>
    internal string? GiveKillstreakDiagnostic(int clientNum, string killstreakType, int? streak)
    {
        if ((uint)clientNum >= (uint)level_maxclients)
            return $"client {clientNum} is not a client slot";
        uint ent = T6GameMemory.Ent(clientNum);
        if (mem.U8(ent + GE.r_inuse) == 0 || mem.U32(ent + GE.client) == 0 || mem.I32(mem.U32(ent + GE.client) + GC.sess_connected) != 2)
            return $"client {clientNum} is not connected";
        if (!g_loadScripts)
            return "the scripts are not loaded (g_loadScripts 0)";
        uint handle = GscObjCompiler.Scr_GetFunctionHandle(inst, KillstreakScript, KillstreakGiveLabel, out _, true);
        if (handle == 0)
            return $"{KillstreakScript}::{KillstreakGiveLabel} is not loaded";
        uint paramcount = 1;
        if (streak is { } count)
        {
            GscVm.Scr_AddInt(inst, count);                                                      // parameter 1: streak
            paramcount = 2;
        }
        GscVm.Scr_AddString(inst, Z(killstreakType));                                           // parameter 0: killstreaktype
        Scripts.ExecEntThreadAndFree(this, clientNum, handle, paramcount);
        return null;
    }
}
