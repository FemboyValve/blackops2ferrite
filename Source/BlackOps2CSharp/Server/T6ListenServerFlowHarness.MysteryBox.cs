using System.Globalization;

namespace T6.Game;

// ============================================================================
// DIAGNOSTIC probes of the flow harness for the Zombies mystery box's move (T6ExecutionPlan C.5 Z-04b,
// Tests/Flow/zm_town_box_move.txt, Docs/Status/Z-04b.md). Nothing here changes game state; every probe reads the GSC VM.
// _zm_magicbox array_randomize's level.chests at treasure_chest_init and again in default_box_move_logic, so the shown chest
// is level.chests[level.chest_index], not a fixed index; these probes resolve that index first.
//   box:<suffix>           the GSC value at level.chests[level.chest_index]<suffix> (T6GscProbe, spaces as underscores, as gsc:),
//                          e.g. box:.script_noteworthy, box:.zbarrier.state; "none" while level.chest_index is not an int.
//   boxdefined:<suffix>    "yes" while that path holds a value, "no" while it is undefined.
//   boxuseat               "X Y Z": 20 units above the current chest's origin (the struct the unitrigger_box_use stub is made
//                          from; the existing box flows face (x, y, z + 20)), "none" while that chest is hidden: the target of a
//                          fight step that works the use key on the box (a person pressing F at the box until it moves).
//   boxmodel               the model of the current chest's zbarrier.weapon_model (the weapon, or level.chest_joker_model
//                          "zombie_teddybear" after the joker roll), "none" without one in use (deleted after the fly-away).
//   boxmodelrise           that model's origin z above the chest's origin, whole units (treasure_chest_weapon_spawn floats the
//                          weapon 40 up; the teddy's fly-away is moveto(origin + up * 500, 4, 3)); boxmodelrise>=N "yes" once
//                          it is at least N.
//   boxoffer               "yes" once the current chest offers a weapon: zbarrier.weapon_string holds the server's pick
//                          (treasure_chest_chooseweightedrandomweapon) and zbarrier.weapon_model carries that same weapon
//                          (spawn_weapon_model -> useweaponmodel sets s.weapon); remembers it (logged) for weapon=boxoffer;
//                          "no" before (no pick yet, or the model not yet the pick's), so a flow need not name the RNG's roll.
//   weapon=boxoffer        "yes" while the player's current weapon (ps.weapon) is the weapon boxoffer remembered.
// (F-FLOWS2, Status/F-FLOWS2.md: the box roll is the server GSC RNG, which moved when G-B6c split the client seed off.)
// ============================================================================
public static partial class T6ListenServerFlowHarness
{
    static string? boxOffered;

    static string? ProbeMysteryBox(T6ServerGame game, int slot, string key)
    {
        if (key == "boxoffer")
        {
            if (CurrentChestPath(game) is not { } chest ||
                T6GscProbe.Read(game.inst, chest + ".zbarrier.weapon_string") is not { } pick ||
                !pick.StartsWith("string \"", StringComparison.Ordinal) || !pick.EndsWith('"') ||
                ScriptEntityModel(game, chest + ".zbarrier.weapon_model") is not { } model ||
                model[(model.IndexOf('/') + 1)..] != pick[8..^1])
                return "no";
            if (boxOffered != pick[8..^1])
                Console.WriteLine($"flow: the box offers {pick[8..^1]} (weapon_model {model})");
            boxOffered = pick[8..^1];
            return "yes";
        }
        if (key == "weapon=boxoffer")
        {
            uint weapon = game.mem.U32(T6GameMemory.Client(slot) + GL.playerState_s.weapon);
            return boxOffered != null && weapon != 0 && T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, weapon) == boxOffered ? "yes" : "no";
        }
        if (key.StartsWith("box:", StringComparison.Ordinal))
            return CurrentChestPath(game) is { } chest ? T6GscProbe.Read(game.inst, chest + key[4..]).Replace(' ', '_') : "none";
        if (key.StartsWith("boxdefined:", StringComparison.Ordinal))
            return CurrentChestPath(game) is { } chest
                ? T6GscProbe.Read(game.inst, chest + key[11..]).StartsWith("undefined", StringComparison.Ordinal) ? "no" : "yes"
                : "none";
        if (key == "boxuseat")
        {
            if (CurrentChestPath(game) is not { } chest || T6GscProbe.Read(game.inst, chest + ".hidden") != "int 0")
                return "none";
            string origin = T6GscProbe.Read(game.inst, chest + ".origin");
            if (!origin.StartsWith("vector (", StringComparison.Ordinal))
                return "none";
            string[] c = origin[8..^1].Split(", ");
            return string.Create(CultureInfo.InvariantCulture,
                $"{float.Parse(c[0], CultureInfo.InvariantCulture):F1} {float.Parse(c[1], CultureInfo.InvariantCulture):F1} {float.Parse(c[2], CultureInfo.InvariantCulture) + 20f:F1}");
        }
        if (key is "boxmodel" or "boxmodelrise")
        {
            if (CurrentChestPath(game) is not { } chest ||
                T6GscProbe.Read(game.inst, chest + ".zbarrier.weapon_model") is not { } value ||
                !value.StartsWith("entity ", StringComparison.Ordinal) || !value.EndsWith(" class 0", StringComparison.Ordinal))
                return "none";
            uint ent = T6GameMemory.Ent(int.Parse(value[7..^8], CultureInfo.InvariantCulture));
            if (game.mem.U8(ent + GE.r_inuse) == 0)
                return "none";
            if (key == "boxmodel")
                return ScriptEntityModel(game, chest + ".zbarrier.weapon_model") is { } model ? model[..model.IndexOf('/')] : "none";
            string origin = T6GscProbe.Read(game.inst, chest + ".origin");
            if (!origin.StartsWith("vector (", StringComparison.Ordinal))
                return "none";
            float chestZ = float.Parse(origin[8..^1].Split(", ")[2], CultureInfo.InvariantCulture);
            return ((int)MathF.Floor(game.mem.F32(ent + GE.r_currentOrigin + 8) - chestZ)).ToString(CultureInfo.InvariantCulture);
        }
        if (key.StartsWith("boxmodelrise>=", StringComparison.Ordinal))
            return ProbeMysteryBox(game, slot, "boxmodelrise") is { } rise && rise != "none" &&
                int.Parse(rise, CultureInfo.InvariantCulture) >= int.Parse(key[14..], CultureInfo.InvariantCulture) ? "yes" : "no";
        return null;
    }

    // "level.chests[<level.chest_index>]", null while level.chest_index holds no int.
    static string? CurrentChestPath(T6ServerGame game) =>
        T6GscProbe.Read(game.inst, "level.chest_index") is var index && index.StartsWith("int ", StringComparison.Ordinal)
            ? $"level.chests[{index[4..]}]" : null;
}
