using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// What a client takes from the gamestate's configstrings besides the entity stream (task G2 B6): the systeminfo (configstring 1), the
// serverinfo (configstring 0) and the replicated codinfo dvars (configstrings 0x17..0x142). A remote client applies them to ITS OWN dvar
// store; the listen host never does (it IS the server: retail skips them when com_sv_running / cgs.localServer, so the host's reads
// come from the shared dvars, unchanged).
//
//   CL_SystemInfoChanged  t6mp 004e7280 ([recomp] Game/Client/src/ClientCore/cl_parse.cpp, a client-only file):
//                         runs from CL_ParseGamestate (after CL_ServerIdChanged). Not under a demo: the pure / referenced-file strings
//                         (FS_PureServerSetLoadedIwds, FS_ServerSetReferencedIwds, FS_ServerSetReferencedFiles) and, when com_sv_running
//                         is false, every `\key\value` of configstring 1 becomes a dvar (an unknown key is registered as the string dvar
//                         "External Dvar", flags 0x4000; a known one is Dvar_SetFromStringFromSource(.., INTERNAL)).
//   CG_ParseServerInfo    004941a0-adjacent, recovered cg_servercmds_mp.cpp 00494000, runs from CG_Init (cg_main_mp.cpp) and the map
//                         restart (cl_cgame_mp.cpp): configstring 0 -> cgs.szHostName (sv_hostname, 256), cgs.gametype (g_gametype, 32;
//                         when !cgs.localServer the g_gametype dvar is set too), cgs.maxclients (com_maxclients, which also sets the
//                         com_maxclients dvar), cgs.mapname (mapname, 32) and cgs.privateClients (sv_privateClientsForClients).
//   CG_ParseCodInfo      004941a0: when !cgs.localServer, for i in 0..0x95: the key is configstring 0x17 + i (an empty key ends the walk),
//                         the value configstring 0xad + i; the dvar of that name is set (unknown: registered as an "External Dvar" string).
// ============================================================================

/// <summary>The cgs fields CG_ParseServerInfo fills (the serverinfo's contents as the client reads them).</summary>
internal sealed record T6ClientServerInfo(string HostName, string Gametype, int MaxClients, string MapName, int PrivateClients)
{
    /// <summary>The listen host's view: the shared dvars hold what the serverinfo would carry (the host never parses its own configstrings),
    /// so the values are exactly what the client half read from the dvars before this seam existed.</summary>
    public static T6ClientServerInfo FromSharedDvars(Dvars dvars, string mapName)
    {
        // Only a string (or enum) dvar is read as text: Dvar_GetString of another type is a retail trap, and sv_hostname may be unregistered.
        static string Text(Dvars d, string name) =>
            d.Dvar_FindVar(name) is { Type: DvarType.String or DvarType.Enum } dvar ? Encoding.Latin1.GetString(Dvars.Dvar_GetString(dvar)) : "";
        return new T6ClientServerInfo(Text(dvars, "sv_hostname"), Text(dvars, "g_gametype"), Dvars.Dvar_GetInt(dvars.Dvar_FindVar("com_maxclients")),
            mapName, Dvars.Dvar_GetInt(dvars.Dvar_FindVar("sv_privateClientsForClients")));
    }
}

internal static class T6ClientGamestateConfig
{
    /// <summary>The first and last configstring of the codinfo walk (CG_ParseCodInfo: names 0x17.., values 0xad..).</summary>
    public const int CodInfoNames = 0x17, CodInfoValues = 0xad, CodInfoCount = 0x96;

    /// <summary>The "External Dvar" registration of an unknown name (flags 0x4000 = DVAR_EXTERNAL).</summary>
    static void SetOrRegister(Dvars dvars, string name, string value)
    {
        var dvar = dvars.Dvar_FindVar(name);
        byte[] text = Encoding.Latin1.GetBytes(value);
        if (dvar is null)
            dvars.Dvar_RegisterString(Encoding.Latin1.GetBytes(name), text, 0x4000, "External Dvar");
        else
            dvars.Dvar_SetFromStringFromSource(dvar, text, DvarSetSource.Internal);
    }

    /// <summary>The `\key\value` pairs of an info string as CL_SystemInfoChanged's loop reads them: a key ends at the next backslash (a string
    /// that ends first stops the walk), a value at the next backslash or the end.</summary>
    internal static IEnumerable<(string Key, string Value)> Pairs(string info)
    {
        int i = info.Length > 0 && info[0] == '\\' ? 1 : 0;
        while (i < info.Length)
        {
            int keyEnd = info.IndexOf('\\', i);
            if (keyEnd < 0)
                yield break;
            string key = info[i..keyEnd];
            int valueEnd = info.IndexOf('\\', keyEnd + 1);
            if (valueEnd < 0)
                valueEnd = info.Length;
            string value = info[(keyEnd + 1)..valueEnd];
            if (key.Length == 0)
                yield break;
            yield return (key, value);
            i = valueEnd + 1;
        }
    }

    // ===== t6mp 004e7280: CL_SystemInfoChanged =====
    // Applies configstring 1 to the client's dvars unless the client is the host (com_sv_running). NOT PORTED: the pure-server file lists
    // (sv_iwds, sv_referencedIwds, sv_referencedFFNames ... feed the file system's server references: the port has no iwd/ff pure check), and
    // Dvar_SetCheatState (a connection below state 10 whose server runs sv_cheats 0 resets every cheat dvar to its default).
    public static int CL_SystemInfoChanged(Dvars dvars, string systemInfo, bool svRunning)
    {
        if (svRunning)
            return 0;
        int applied = 0;
        foreach (var (key, value) in Pairs(systemInfo))
        {
            SetOrRegister(dvars, key, value);
            ++applied;
        }
        return applied;
    }

    // ===== 00494000: CG_ParseServerInfo =====
    // `localServer` is cgs.localServer = com_sv_running; `sessionMode` is sSessionModeState. The offline-bot rule at the end (a system link
    // or private match with bots, ModeState bit 4 set and 8, 0x10 clear, bot_enemies > 0: maxclients = party_maxplayers) is kept.
    public static T6ClientServerInfo CG_ParseServerInfo(Dvars dvars, string serverInfo, bool localServer, uint sessionMode)
    {
        string hostName = T6InfoString.Value(serverInfo, "sv_hostname");
        if (hostName.Length > 0xff) hostName = hostName[..0xff];
        string gametype = T6InfoString.Value(serverInfo, "g_gametype");
        if (gametype.Length > 0x1f) gametype = gametype[..0x1f];
        if (!localServer)
            dvars.Dvar_SetStringFromSource(dvars.Dvar_FindVar("g_gametype"), Encoding.Latin1.GetBytes(gametype));
        int maxClients = T6InfoString.Atoi(T6InfoString.Value(serverInfo, "com_maxclients"));
        dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("com_maxclients"), maxClients, DvarSetSource.Internal);
        string mapName = T6InfoString.Value(serverInfo, "mapname");
        if (mapName.Length > 0x1f) mapName = mapName[..0x1f];
        if ((sessionMode & 0x10) == 0 && (sessionMode & 4) != 0 && (sessionMode & 8) == 0 &&
            Dvars.Dvar_GetInt(dvars.Dvar_FindVar("bot_enemies")) > 0)
            maxClients = Dvars.Dvar_GetInt(dvars.Dvar_FindVar("party_maxplayers"));
        int privateClients = T6InfoString.Atoi(T6InfoString.Value(serverInfo, "sv_privateClientsForClients"));
        return new T6ClientServerInfo(hostName, gametype, maxClients, mapName, privateClients);
    }

    // ===== 004941a0: CG_ParseCodInfo =====
    public static int CG_ParseCodInfo(Dvars dvars, IReadOnlyList<string> configstrings, bool localServer)
    {
        if (localServer)
            return 0;
        int applied = 0;
        for (int i = 0; i < CodInfoCount; ++i)
        {
            string name = CodInfoNames + i < configstrings.Count ? configstrings[CodInfoNames + i] ?? "" : "";
            if (name.Length == 0)
                break;
            string value = CodInfoValues + i < configstrings.Count ? configstrings[CodInfoValues + i] ?? "" : "";
            SetOrRegister(dvars, name, value);
            ++applied;
        }
        return applied;
    }

    /// <summary>
    /// A client's reads of the gamestate in retail's order (CL_ParseGamestate: CL_SystemInfoChanged; CG_Init: CG_ParseServerInfo then
    /// CG_ParseCodInfo). Returns the serverinfo the cgame reads. <paramref name="configstrings"/> is the gamestate's table as the wire
    /// delivers it (index = slot).
    /// </summary>
    public static T6ClientServerInfo ApplyGamestate(Dvars dvars, IReadOnlyList<string> configstrings, bool svRunning, uint sessionMode)
    {
        string At(int i) => i < configstrings.Count ? configstrings[i] ?? "" : "";
        CL_SystemInfoChanged(dvars, At(1), svRunning);
        var info = CG_ParseServerInfo(dvars, At(0), svRunning, sessionMode);
        CG_ParseCodInfo(dvars, configstrings, svRunning);
        return info;
    }

    /// <summary>
    /// The weapon dvars the pmove and the cgame read, over a client's own dvar store (a remote client: the replicated dvars of
    /// <see cref="CG_ParseCodInfo"/> land there). The same reader the host's <c>T6ServerGame.LiveWeaponDvars</c> uses (T6WeaponBuiltins.cs
    /// ReadWeaponDvar): each dvar by the type the weapon code registered it with; an unregistered one stays at its default.
    /// </summary>
    public static T6LiveWeaponDvars LiveWeaponDvars(Dvars dvars)
    {
        var records = new Dictionary<string, Dvar>(StringComparer.Ordinal);
        double? Read(string name, char kind)
        {
            if (!records.TryGetValue(name, out var dvar))
            {
                dvar = dvars.Dvar_FindVar(name);
                if (dvar is null)
                    return null;
                records.Add(name, dvar);
            }
            return kind switch
            {
                'b' => Dvars.Dvar_GetBool(dvar) ? 1.0 : 0.0,
                'i' => Dvars.Dvar_GetInt(dvar),
                'f' => Dvars.Dvar_GetFloat(dvar),
                _ => throw new InvalidOperationException($"weapon dvar {name}: unknown kind '{kind}'"),
            };
        }
        return new T6LiveWeaponDvars(Read, () => dvars.Version);
    }
}
