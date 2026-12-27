using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// `net-config [<install> [map ...]]` (task G2 B6): the replicated configuration a client gets from the gamestate.
//
// Without an install only the offline checks run (Info_SetValueForKey, the info string reader, the client's CL_SystemInfoChanged /
// CG_ParseServerInfo / CG_ParseCodInfo over a scratch dvar store). With one, per map (default mp_raid) a headless server game boots
// (T6HeadlessServerBoot) and:
//   * configstring 0 is the serverinfo (Dvar_InfoString(4)) and carries mapname / g_gametype / com_maxclients;
//   * configstrings 0x17..0xac / 0xad..0x142 are the codinfo (0x100) dvars' names and values, sorted by name, one pair per flagged dvar;
//   * the gamestate table's slot 1 is the systeminfo (Dvar_InfoString_Big);
//   * a flagged dvar that changes reaches configstring 0 / the codinfo pair at the next frame check (SV_UpdateReplicatedDvars);
//   * a scratch client dvar store given that table holds the server's value of every codinfo dvar and the serverinfo's mapname /
//     gametype / maxclients;
//   * a NEW weapon registry built from the table by CG_SetupWeaponDef has the SAME index, internal name and variant count in every slot
//     as the server's registry (T6ClientWeaponRegistry.Compare).
// Zombies: the same weapon check runs inside a zombies flow through the `probe weaponregistry` word (Tests/Flow/zm_town_config.txt).
//   BlackOps2CSharpTests net-config <install> mp_raid
// ============================================================================

public static class T6ConfigTests
{
    sealed class Rig
    {
        public int Checks, Failures;

        public void Check(bool ok, string what)
        {
            ++Checks;
            if (ok)
                return;
            ++Failures;
            Console.Error.WriteLine("FAIL: " + what);
        }
    }

    // ------------------------------------------------------------------ offline checks

    static void InfoStringChecks(Rig rig)
    {
        string s = T6InfoString.SetValueForKey("", "mapname", "mp_raid", 1024);
        rig.Check(s == "\\mapname\\mp_raid", "Info_SetValueForKey appends \\key\\value: " + s);
        s = T6InfoString.SetValueForKey(s, "g_gametype", "tdm", 1024);
        s = T6InfoString.SetValueForKey(s, "mapname", "mp_nuked", 1024);
        rig.Check(s == "\\g_gametype\\tdm\\mapname\\mp_nuked", "an existing key is removed, then the new pair is appended: " + s);
        s = T6InfoString.SetValueForKey(s, "g_gametype", "", 1024);
        rig.Check(s == "\\mapname\\mp_nuked", "an empty value removes the key: " + s);
        s = T6InfoString.SetValueForKey("", "k", "a\\b;c\"d", 1024);
        rig.Check(s == "\\k\\abcd", "backslash, semicolon and quote are dropped from a value: " + s);
        string refused = T6InfoString.SetValueForKey("\\a\\1", "bad;key", "v", 1024);
        rig.Check(refused == "\\a\\1", "a key with a semicolon is refused: " + refused);
        string big = "";
        for (int i = 0; i < 40; ++i)
            big = T6InfoString.SetValueForKey(big, "key" + i, new string('x', 30), 1024);
        rig.Check(big.Length <= 1024 && big.Contains("\\key0\\") && !big.Contains("\\key39\\"), $"a pair that would pass the 1024 limit is refused (length {big.Length})");
        var pairs = T6ClientGamestateConfig.Pairs("\\a\\1\\b\\\\c\\3").ToList();
        rig.Check(pairs.Count == 3 && pairs[1] == ("b", "") && pairs[2] == ("c", "3"), "CL_SystemInfoChanged's pair walk keeps an empty value: " + string.Join(",", pairs));
    }

    static Dvars ScratchClientDvars()
    {
        var dvars = new Dvars();
        dvars.Dvar_RegisterString("g_gametype"u8, "tdm"u8, 0, null);
        dvars.Dvar_RegisterInt("com_maxclients"u8, 1, 1, 18, 0, null);
        dvars.Dvar_RegisterString("mapname"u8, ""u8, 0, null);
        return dvars;
    }

    static void ClientApplyChecks(Rig rig)
    {
        var table = new string[0xaf6];
        table[0] = "\\sv_hostname\\CoDHost\\g_gametype\\dom\\com_maxclients\\12\\mapname\\mp_nuked\\sv_privateClientsForClients\\2";
        table[1] = "\\sv_example_system\\5";
        table[0x17] = "bg_sample";
        table[0x18] = "player_sample";
        table[0xad] = "0.5";
        table[0xae] = "abc";
        var remote = ScratchClientDvars();
        var info = T6ClientGamestateConfig.ApplyGamestate(remote, table, svRunning: false, sessionMode: 0);
        rig.Check(info.MapName == "mp_nuked" && info.Gametype == "dom" && info.MaxClients == 12 && info.HostName == "CoDHost" && info.PrivateClients == 2,
            $"CG_ParseServerInfo: {info}");
        rig.Check(Dvars.Dvar_GetInt(remote.Dvar_FindVar("com_maxclients")) == 12, "CG_ParseServerInfo sets the com_maxclients dvar");
        rig.Check(Encoding.Latin1.GetString(Dvars.Dvar_GetString(remote.Dvar_FindVar("g_gametype"))) == "dom", "a remote client's g_gametype follows the serverinfo");
        rig.Check(remote.Dvar_FindVar("sv_example_system") is { } sys && Encoding.Latin1.GetString(Dvars.Dvar_GetString(sys)) == "5",
            "CL_SystemInfoChanged registers an unknown system dvar as an External string dvar");
        rig.Check(remote.Dvar_FindVar("bg_sample") is { } a && Encoding.Latin1.GetString(Dvars.Dvar_GetString(a)) == "0.5" &&
                  remote.Dvar_FindVar("player_sample") is { } b && Encoding.Latin1.GetString(Dvars.Dvar_GetString(b)) == "abc",
            "CG_ParseCodInfo sets the codinfo dvars (names 0x17.., values 0xad..)");
        var host = ScratchClientDvars();
        var local = T6ClientGamestateConfig.ApplyGamestate(host, table, svRunning: true, sessionMode: 0);
        rig.Check(host.Dvar_FindVar("bg_sample") is null && host.Dvar_FindVar("sv_example_system") is null &&
                  Encoding.Latin1.GetString(Dvars.Dvar_GetString(host.Dvar_FindVar("g_gametype"))) == "tdm",
            "the listen host (com_sv_running) applies neither the systeminfo, the codinfo nor the gametype");
        rig.Check(local.MapName == "mp_nuked", "CG_ParseServerInfo still reads the cgs fields on the host");
    }

    // ------------------------------------------------------------------ with an install

    /// <summary>
    /// A NEW registry built the way a remote client builds it (CG_SetupWeaponDef over the table's weapon configstrings) compared with the
    /// server game's registry: every difference, empty when the indices, internal names and variant counts are identical.
    /// </summary>
    internal static List<string> WeaponRegistryDiff(T6ServerGame game, IReadOnlyList<string>? table = null)
    {
        table ??= game.SV_BuildGamestateConfigstrings();
        var client = new BgWeapons();
        var defs = new T6ZoneWeaponDefs(game.Database.Memory, client);
        bool exit = Dvars.Dvar_GetInt(game.Dvars.Dvar_FindVar("g_connectpaths")) >= 2;
        try
        {
            T6ClientWeaponRegistry.CG_SetupWeaponDef(client, defs, table, game.SessionModeStateForPmove, exit);
        }
        catch (T6ClientWeaponRegistry.WeaponConfigException e)
        {
            return ["Com_Error ERR_DROP: " + e.Message];
        }
        return T6ClientWeaponRegistry.Compare(game.WeaponRegistry, game.WeaponDefs, client, defs);
    }

    static string Text(ReadOnlySpan<byte> s) => Encoding.Latin1.GetString(s);

    static void MapChecks(Rig rig, string install, string map)
    {
        using var boot = T6HeadlessServerBoot.Boot(install, map, line => Console.WriteLine("  " + line));
        using (boot.Enter())
        {
            T6ServerGame game = boot.Game;
            var dvars = game.Dvars;
            string prefix = map + ": ";

            // serverinfo
            string serverinfo = game.SV_GetConfigstring(0);
            rig.Check(serverinfo.Length > 0 && serverinfo == game.Dvar_InfoString(T6ServerGame.DVAR_SERVERINFO),
                prefix + "configstring 0 is Dvar_InfoString(4) (" + serverinfo.Length + " bytes)");
            rig.Check(T6InfoString.Value(serverinfo, "mapname") == map || T6InfoString.Value(serverinfo, "mapname").Length == 0,
                prefix + "serverinfo mapname is '" + T6InfoString.Value(serverinfo, "mapname") + "'");
            Console.WriteLine($"net-config: {prefix}serverinfo {serverinfo.Length} bytes: {serverinfo}");
            var flagged4 = dvars.All.Where(d => (d.Flags & T6ServerGame.DVAR_SERVERINFO) != 0).Select(d => d.NameText).ToList();
            foreach (string need in new[] { "mapname", "g_gametype", "com_maxclients", "sv_hostname", "sv_privateClientsForClients" })
                if (!flagged4.Contains(need, StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine($"net-config: {prefix}NOTE the dvar '{need}' is not DVAR_SERVERINFO in the port's registration (CG_ParseServerInfo reads it)");

            // codinfo: names then values, sorted by name
            var flagged = dvars.All.Where(d => (d.Flags & T6ServerGame.DVAR_CODINFO) != 0).OrderBy(d => d.NameText.ToLowerInvariant(), StringComparer.Ordinal).ToList();   // I_strnicmp folds to lower case
            rig.Check(flagged.Count <= T6ServerGame.CodInfoCount, prefix + $"{flagged.Count} codinfo dvars fit the {T6ServerGame.CodInfoCount} slots");
            bool pairsOk = true;
            for (int i = 0; i < flagged.Count && pairsOk; ++i)
            {
                string key = game.SV_GetConfigstring(T6ServerGame.CodInfoStart + i);
                string value = game.SV_GetConfigstring(T6ServerGame.CodInfoStart + T6ServerGame.CodInfoCount + i);
                string want = Text(Dvars.Dvar_ValueToString(flagged[i], flagged[i].Current)).TrimEnd('\0');
                pairsOk = key == flagged[i].NameText && value == want;
                if (!pairsOk)
                    rig.Check(false, prefix + $"codinfo slot {i}: '{key}'='{value}', the dvar is '{flagged[i].NameText}'='{want}'");
            }
            rig.Check(pairsOk, prefix + $"configstrings 0x17.. / 0xad.. hold the {flagged.Count} codinfo dvars in name order");
            rig.Check(flagged.Count == 0 || game.SV_GetConfigstring(T6ServerGame.CodInfoStart + flagged.Count) == "",
                prefix + "the slot after the last codinfo name is empty (CG_ParseCodInfo stops there)");
            Console.WriteLine($"net-config: {prefix}{flagged.Count} codinfo dvars, {flagged4.Count} serverinfo dvars, " +
                $"{dvars.All.Count(d => (d.Flags & T6ServerGame.DVAR_SYSTEMINFO) != 0)} systeminfo dvars");
            int weaponDvarsNotCodinfo = 0;
            foreach (string name in T6WeaponDvars.Names)
                if (dvars.Dvar_FindVar(name) is { } d && (d.Flags & T6ServerGame.DVAR_CODINFO) == 0)
                    ++weaponDvarsNotCodinfo;
            Console.WriteLine($"net-config: {prefix}{T6WeaponDvars.Names.Length - weaponDvarsNotCodinfo} of {T6WeaponDvars.Names.Length} weapon dvars the predictor reads are replicated (flag 0x100); " +
                "the rest keep the client's own value");

            // systeminfo is the gamestate's slot 1, not a stored configstring
            var table = game.SV_BuildGamestateConfigstrings();
            rig.Check(table.Length == game.sv_configstrings.Length && table[1] == game.Dvar_InfoString_Big(), prefix + "the gamestate's slot 1 is Dvar_InfoString_Big()");
            rig.Check(game.SV_GetConfigstring(1) == "", prefix + "sv.configstrings[1] stays empty (retail writes the systeminfo live)");
            bool restTheSame = true;
            for (int i = 2; i < table.Length; ++i)
                restTheSame &= table[i] == game.SV_GetConfigstring(i);
            rig.Check(table[0] == serverinfo && restTheSame, prefix + "every other gamestate slot is the server's configstring");

            // a change reaches the configstrings at the next frame check
            var changing = flagged.FirstOrDefault(d => d.Type == DvarType.Bool && (d.Flags & (T6ServerGame.DVAR_SERVERINFO | 0x40 | 0x10 | 0x20)) == 0);
            if (changing is null)
                Console.WriteLine($"net-config: {prefix}no plain boolean codinfo dvar to flip: the update check was skipped");
            else
            {
                int slot = flagged.IndexOf(changing);
                bool was = Dvars.Dvar_GetBool(changing);
                dvars.Dvar_SetBoolFromSource(changing, !was, DvarSetSource.Internal);
                rig.Check((dvars.g_dvar_modifiedFlags & T6ServerGame.DVAR_CODINFO) != 0, prefix + "changing a codinfo dvar raises g_dvar_modifiedFlags & 0x100");
                game.SV_UpdateReplicatedDvars();
                string expected = !was ? "1" : "0";
                rig.Check(game.SV_GetConfigstring(T6ServerGame.CodInfoStart + T6ServerGame.CodInfoCount + slot) == expected &&
                          (dvars.g_dvar_modifiedFlags & T6ServerGame.DVAR_CODINFO) == 0,
                    prefix + $"'{changing.NameText}' flipped to {expected}: the value configstring follows and the flag is cleared");
                dvars.Dvar_SetBoolFromSource(changing, was, DvarSetSource.Internal);
                game.SV_UpdateReplicatedDvars();
            }

            // a client with no server: its own dvar store from the table
            var remote = new Dvars();
            var info = T6ClientGamestateConfig.ApplyGamestate(remote, table, svRunning: false, sessionMode: game.SessionModeStateForPmove);
            int mismatches = 0;
            foreach (var d in flagged)
            {
                var r = remote.Dvar_FindVar(d.Name);
                string theirs = r is null ? "<missing>" : Text(Dvars.Dvar_ValueToString(r, r.Current)).TrimEnd('\0');
                if (r is null || theirs != Text(Dvars.Dvar_ValueToString(d, d.Current)).TrimEnd('\0'))
                {
                    if (++mismatches <= 10)
                        Console.Error.WriteLine($"  {map}: client dvar '{d.NameText}' = '{theirs}', server '{Text(Dvars.Dvar_ValueToString(d, d.Current)).TrimEnd('\0')}'");
                }
            }
            rig.Check(mismatches == 0, prefix + $"a client with no server holds every codinfo dvar at the server's value ({mismatches} differ)");
            rig.Check(info.MapName.Length > 0 && info.Gametype == Text(game.sv_gametype).TrimEnd('\0') &&
                      info.MaxClients == Dvars.Dvar_GetInt(dvars.Dvar_FindVar("com_maxclients")),
                prefix + $"the client's serverinfo: map '{info.MapName}', gametype '{info.Gametype}', maxclients {info.MaxClients}");
            var live = T6ClientGamestateConfig.LiveWeaponDvars(remote);
            live.Refresh();
            rig.Check(live.Values is not null, prefix + "the predictor's weapon dvars read the client's own store");

            // the weapon registry both ways
            var diff = WeaponRegistryDiff(game, table);
            foreach (string line in diff.Take(20))
                Console.Error.WriteLine("  " + map + ": " + line);
            rig.Check(diff.Count == 0 && game.WeaponRegistry.bg_numWeapons > 1,
                prefix + $"the remote client's weapon registry (CG_SetupWeaponDef) equals the host's: {game.WeaponRegistry.bg_numWeapons} weapons, {diff.Count} differences");
        }
    }

    // ------------------------------------------------------------------ entry

    public static int Run(string[] args)
    {
        var rig = new Rig();
        foreach (var (name, run) in new (string, Action<Rig>)[] { ("info strings", InfoStringChecks), ("client apply", ClientApplyChecks) })
        {
            int before = rig.Failures;
            try { run(rig); }
            catch (Exception e) { rig.Check(false, name + ": exception " + e); }
            Console.WriteLine("net-config: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        if (args.Length == 0)
        {
            Console.WriteLine("net-config: no install given: the server-game checks were skipped (net-config <install> [map ...])");
        }
        else
        {
            string install = args[0];
            var maps = args.Length > 1 ? args[1..] : ["mp_raid"];
            foreach (string map in maps)
            {
                int before = rig.Failures;
                try { MapChecks(rig, install, map); }
                catch (Exception e) { rig.Check(false, map + ": exception " + e); }
                Console.WriteLine("net-config: " + map + ": " + (rig.Failures == before ? "ok" : "FAILED"));
            }
        }
        Console.WriteLine("net-config: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }
}
