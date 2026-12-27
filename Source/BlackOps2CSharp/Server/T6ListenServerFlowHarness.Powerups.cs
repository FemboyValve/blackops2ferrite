using System.Globalization;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// DIAGNOSTIC probes of the flow harness for the Zombies power-ups (T6ExecutionPlan C.5 Z-05a, Tests/Flow/zm_town_powerups.txt).
// Nothing here changes game state; every probe reads the server's memory or the GSC VM.
//   powerupat              the origin ("X Y Z") of level.active_powerups[0] (the oldest live drop, _zm_powerups
//                          powerup_setup appends), "none" without one: a fight / walk target (the scripted player closes in
//                          on it the way a person walks onto a drop; powerup_grab takes it within 64 units).
//   ammo:<weapon>          "<clip>_<stock>" of a held weapon (BG_GetAmmoInClip / BG_GetAmmoNotInClip), "none" when not held.
//   gscmark:<path>         remembers the integer at the GSC path (T6GscProbe) and reads "yes" (a mark for gscdelta).
//   gscdelta:<path>        the integer at the path now minus its mark.
//   gscdefined:<path>      "yes" while the GSC path holds a value, "no" while it is undefined.
//   scorestep              the last non-zero change of the score seen between two reads of this probe (an until polls it
//                          every frame): one award of player_add_points (a lone hit's 10, x2 under double points 20).
//   scorestep>=N           "yes" once that last change is at least N (a knife stab worth a kill's points, not a hit's).
//   nukedalive             "<alive>/<n>" over the player's zombie_nuked (powerup_grab's arraysort of getaiarray at the nuke's
//                          grab, Z-05b): the entries still in use with health above 0; "none" before a nuke.
//   nukedkilled            the count of those entries killed (n - alive); nukedall "yes" once every one is.
//   hudshader:<material>   "alpha_<a>" of each live server hud elem drawing the material (setshader), '+'-joined, "none" without one:
//                          the nuke's white flash (nuke_flash: fadeovertime 0.2 to alpha 0.8, 0.5 s, fadeovertime 1 to 0, destroy).
//   windows                "<destroyed>:<torn windows>" over level.exterior_goals (Z-05b carpenter): the count
//                          get_num_window_destroyed answers, then each window with a board down "<i>:<down>/<pieces>@<x>_<y>".
//   windowsall             the windows probe listing every window (its board count down, maybe 0).
//   windowsdestroyed>=N    "yes" once that count is at least N (func_should_drop_carpenter's 5).
// ============================================================================
public static partial class T6ListenServerFlowHarness
{
    static readonly Dictionary<string, int> gscMarks = [];
    static int scoreStepLast = int.MinValue, scoreStep;

    static string? ProbePowerups(T6ServerGame game, int slot, string key)
    {
        var mem = game.mem;
        uint client = T6GameMemory.Client(slot);
        if (key == "powerupat")
        {
            string value = T6GscProbe.Read(game.inst, "level.active_powerups[0]");
            if (!value.StartsWith("entity ", StringComparison.Ordinal) || !value.EndsWith(" class 0", StringComparison.Ordinal))
                return "none";
            uint ent = T6GameMemory.Ent(int.Parse(value[7..^8], CultureInfo.InvariantCulture));
            return string.Create(CultureInfo.InvariantCulture,
                $"{mem.F32(ent + GE.r_currentOrigin):F1} {mem.F32(ent + GE.r_currentOrigin + 4):F1} {mem.F32(ent + GE.r_currentOrigin + 8):F1}");
        }
        if (key.StartsWith("ammo:", StringComparison.Ordinal))
        {
            uint weapon = game.G_GetWeaponForFullName(key[5..]);
            var ps = new T6PlayerState();
            T6PlayerStateBridge.Load(mem, client, ps);
            if (weapon == 0 || !T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
                return "none";
            return string.Create(CultureInfo.InvariantCulture,
                $"{T6BgWeaponsAmmo.GetAmmoInClip(game.WeaponDefs, ps, weapon)}_{T6BgWeaponsAmmo.GetAmmoNotInClip(game.WeaponDefs, ps, weapon)}");
        }
        if (key.StartsWith("gscmark:", StringComparison.Ordinal))
        {
            gscMarks[key[8..]] = GscInt(game, key[8..]);
            Console.WriteLine($"flow: {key[8..]} marked at {gscMarks[key[8..]]}");
            return "yes";
        }
        if (key.StartsWith("gscdelta:", StringComparison.Ordinal))
            return (GscInt(game, key[9..]) - gscMarks.GetValueOrDefault(key[9..])).ToString(CultureInfo.InvariantCulture);
        if (key.StartsWith("gscdefined:", StringComparison.Ordinal))
            return T6GscProbe.Read(game.inst, key[11..]).StartsWith("undefined", StringComparison.Ordinal) ? "no" : "yes";
        if (key == "scorestep" || key.StartsWith("scorestep>=", StringComparison.Ordinal))
        {
            int score = mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score);
            if (scoreStepLast != int.MinValue && score != scoreStepLast)
                scoreStep = score - scoreStepLast;
            scoreStepLast = score;
            return key.Length == 9 ? scoreStep.ToString(CultureInfo.InvariantCulture)
                : scoreStep >= int.Parse(key[11..], CultureInfo.InvariantCulture) ? "yes" : "no";
        }
        if (key is "nukedalive" or "nukedkilled" or "nukedall")
        {
            string size = T6GscProbe.Read(game.inst, $"level.players[{slot}].zombie_nuked");
            if (!size.StartsWith("array size ", StringComparison.Ordinal))
                return "none";
            int count = int.Parse(size[11..], CultureInfo.InvariantCulture), alive = 0;
            for (int i = 0; i < count; ++i)
                if (T6GscProbe.Read(game.inst, $"level.players[{slot}].zombie_nuked[{i}]") is var zombie &&
                    zombie.StartsWith("entity ", StringComparison.Ordinal) && zombie.EndsWith(" class 0", StringComparison.Ordinal) &&
                    T6GameMemory.Ent(int.Parse(zombie[7..^8], CultureInfo.InvariantCulture)) is var e &&
                    mem.U8(e + GE.r_inuse) != 0 && mem.I32(e + GE.health) > 0)
                    ++alive;
            return key == "nukedalive" ? $"{alive}/{count}" : key == "nukedkilled" ? (count - alive).ToString(CultureInfo.InvariantCulture)
                : count > 0 && alive == 0 ? "yes" : "no";
        }
        if (key.StartsWith("hudshader:", StringComparison.Ordinal))
            return HudShader(game, key[10..]);
        if (key is "windows" or "windowsall" ||key.StartsWith("windowsdestroyed>=", StringComparison.Ordinal))
        {
            var (destroyed, torn) = Windows(game, key == "windowsall");
            return !key.Contains(">=", StringComparison.Ordinal) ? $"{destroyed}:{string.Join(',', torn)}"
                : destroyed >= int.Parse(key[18..], CultureInfo.InvariantCulture) ? "yes" : "no";
        }
        return null;
    }

    // The windows of level.exterior_goals as _zm_powerups get_num_window_destroyed counts them: a window is destroyed when
    // _zm_utility all_chunks_destroyed holds (its zbarrier's pieces in state opening (1) or open (2) number getnumzbarrierpieces).
    // Each window with a piece down is listed "<index>:<down>/<pieces>@<x>_<y>"; a window without a zbarrier lists "<index>:nozb".
    static (int Destroyed, List<string> Torn) Windows(T6ServerGame game, bool all = false)
    {
        string size = T6GscProbe.Read(game.inst, "level.exterior_goals");
        int count = size.StartsWith("array size ", StringComparison.Ordinal) ? int.Parse(size[11..], CultureInfo.InvariantCulture) : 0;
        int destroyed = 0;
        var torn = new List<string>();
        for (int i = 0; i < count; ++i)
        {
            string zb = T6GscProbe.Read(game.inst, $"level.exterior_goals[{i}].zbarrier");
            if (!zb.StartsWith("entity ", StringComparison.Ordinal) || !zb.EndsWith(" class 0", StringComparison.Ordinal))
            {
                torn.Add($"{i}:nozb");
                continue;
            }
            uint ent = T6GameMemory.Ent(int.Parse(zb[7..^8], CultureInfo.InvariantCulture));
            byte[] states = game.DiagnosticZBarrierPieceStates(ent);
            int down = states.Count(s => s is 1 or 2);
            if (down == states.Length)
                ++destroyed;
            if (down > 0 || all)
                torn.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{i}:{down}/{states.Length}@{game.mem.F32(ent + GE.r_currentOrigin):F0}_{game.mem.F32(ent + GE.r_currentOrigin + 4):F0}"));
        }
        return (destroyed, torn);
    }

    // The live server hud elems (g_hudelems, type != 0, in slot order) whose materialIndex is the material's index (the
    // CS_MATERIALS configstrings G_MaterialIndex fills, looked up, never added): "alpha_<color alpha>" each (the target of a
    // fadeovertime), joined by '+'; "none" without one.
    static string HudShader(T6ServerGame game, string material)
    {
        uint name = game.sl.SL_FindLowercaseString(System.Text.Encoding.Latin1.GetBytes(material.ToLowerInvariant() + "\0"));
        int index = 0;
        for (int i = 1; name != 0 && i < 0x100 && index == 0; ++i)
            if (game.sv_configstrings[i + 0x82a] == name)
                index = i;
        if (index == 0)
            return "none";
        var live = new List<string>();
        for (int i = 0; i < T6ServerGame.HUDELEMS_BYTES / T6ServerGame.HUDELEM_SIZE; ++i)
        {
            uint he = game.HudElem(i);
            if (game.mem.U8(he + (uint)GL.hudelem_s.type) != 0 && game.mem.U8(he + (uint)GL.hudelem_s.materialIndex) == index)
                live.Add($"alpha_{game.mem.U32(he + (uint)GL.hudelem_s.color) >> 24}");
        }
        return live.Count == 0 ? "none" : string.Join('+', live);
    }

    // An integer script variable ("int N"), 0 when the path holds none.
    static int GscInt(T6ServerGame game, string path) =>
        T6GscProbe.Read(game.inst, path) is var v && v.StartsWith("int ", StringComparison.Ordinal)
            ? int.Parse(v[4..], CultureInfo.InvariantCulture) : 0;
}
