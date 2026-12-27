using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

internal sealed class UiZombieStartLocation
{
    public byte[] Map = [];
    public byte[] Reference = [];
    public byte[] Name = [];
    public readonly List<(byte[] Reference, byte[] Name)> GameModes = [];
}

internal sealed partial class LuiCodEngine
{
    internal readonly List<UiZombieStartLocation> ZombieStartLocations = [];
    internal float LowRumble, HighRumble;
}

internal static partial class UiLists
{
    static byte[] ZombieTableString(byte[] value, int capacity)
    {
        int nul = Array.IndexOf(value, (byte)0);
        return value.AsSpan(0, Math.Min(nul < 0 ? value.Length : nul, capacity - 1)).ToArray();
    }
    // UI_LoadZombieGameMode: sharedUiInfo rows (server 006ac1d0; paired t6zm 00898c60
    // map/start-location compares documented in the recovered body). Counts and string limits stay retail.
    static void LoadZombieStartLocations()
    {
        var e = E;
        var table = e.Assets!.GetStringTable(e.ModeProfile.GametypesTable);
        int count = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "maxnum_startloc", 1)));
        int mappings = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "startloc_gamemode_map", 1)));
        if (count < 0 || count > 16 || mappings < 0)
            throw new InvalidOperationException("Zombie start-location table exceeds the retail owner capacity");
        e.ZombieStartLocations.Clear();
        for (int i = 0; i < count; ++i)
        {
            string key = Key(i);
            var location = new UiZombieStartLocation
            {
                Map = ZombieTableString(table.Lookup(0, "5", 1, key, 2), 0x18),
                Reference = ZombieTableString(table.Lookup(0, "5", 1, key, 3), 0xc),
                Name = ZombieTableString(table.Lookup(0, "5", 1, key, 4), 0x20),
            };
            int modes = LuiCodSeam.atoi(LuiCStr.Copy(table.Lookup(0, "5", 1, key, 7)));
            if (modes < 0 || modes > 16) throw new InvalidOperationException("Zombie gamemode table exceeds the retail owner capacity");
            for (int j = 0; j < mappings && location.GameModes.Count < modes; ++j)
            {
                string mapping = Key(j);
                byte[] map = table.Lookup(0, "6", 1, mapping, 2);
                byte[] start = table.Lookup(0, "6", 1, mapping, 3);
                if (!location.Map.AsSpan(0, Math.Min(4, location.Map.Length)).SequenceEqual(map.AsSpan(0, Math.Min(4, map.Length))) || !location.Reference.AsSpan(0, Math.Min(4, location.Reference.Length)).SequenceEqual(start.AsSpan(0, Math.Min(4, start.Length)))) continue;
                byte[] authoredReference = table.Lookup(0, "6", 1, mapping, 4);
                byte[] reference = ZombieTableString(authoredReference, 0xc);
                // Native lookup uses the original CSV pointer before the bounded copy.
                byte[] name = ZombieTableString(table.Lookup(0, "0", 1,
                    Encoding.Latin1.GetString(ZombieTableString(authoredReference, int.MaxValue)), 2), 0x20);
                location.GameModes.Add((reference, name));
            }
            // Retail reports the authored numGameModes even if the mapping has fewer matches; retain empty slots.
            while (location.GameModes.Count < modes) location.GameModes.Add(([], []));
            e.ZombieStartLocations.Add(location);
        }
    }
}

internal static partial class LuiCodFunctions
{
    // PC CL_LocalClient_IsSplitscreen is constant false (native 0042e800).
    [LuiCodFunction(0x0097a090)]
    public static int LUI_CoD_LuaCall_CanPauseZombiesGame(uint L)
    {
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // t6zm 0096e080, semantic MP registration 00971530: preserve global location index + 1.
    [LuiCodFunction(0x00971530)]
    public static int LUI_CoD_LuaCall_GetStartLocsZombie(uint L)
    {
        byte[] map = lui_t0_tostring(L, 1).Bytes.ToArray();
        if (map.Length == 0) return 0;
        hks_createtable(L, 0, 0);
        var locations = LuiCodEngine.Current.ZombieStartLocations;
        for (int i = 0; i < locations.Count; ++i)
        {
            var location = locations[i];
            if (!map.AsSpan().SequenceEqual(location.Map)) continue;
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            LUI_SetTableString("ref"u8, location.Reference, L);
            LUI_SetTableString("name"u8, location.Name, L);
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    // t6zm 0096e130: the first exact map/start-location match; no match returns no values.
    [LuiCodFunction(0x009715e0)]
    public static int LUI_CoD_LuaCall_GetGamemodesZombie(uint L)
    {
        byte[] map = lui_t0_tostring(L, 1).Bytes.ToArray(), start = lui_t0_tostring(L, 2).Bytes.ToArray();
        if (map.Length == 0 || start.Length == 0) return 0;
        var location = LuiCodEngine.Current.ZombieStartLocations.FirstOrDefault(location =>
            map.AsSpan().SequenceEqual(location.Map) && start.AsSpan().SequenceEqual(location.Reference));
        if (location == null) return 0;
        hks_createtable(L, 0, 0);
        for (int i = 0; i < location.GameModes.Count; ++i)
        {
            var mode = location.GameModes[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            LUI_SetTableString("ref"u8, mode.Reference, L);
            LUI_SetTableString("name"u8, mode.Name, L);
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    // t6zm 0096e260, byte-identical pack availability to t6mp 006545a0.
    [LuiCodFunction(0x00971710)]
    public static int LUI_CoD_LuaCall_HasDLCContent(uint L)
    {
        lui_t0_pushboolean(L, ((uint)lui_t0_tointeger(L, 1) <= 10 && LuiCodContent.Content_IsIndexedContentPackEnabled(lui_t0_tointeger(L, 1))) ? 1 : 0);
        return 1;
    }

    // t6zm 00973c20: unused table plus controller/low/high writes. This host has no gamepad output adapter.
    [LuiCodFunction(0x009770c0)]
    public static int LUI_CoD_LuaCall_PlayRumble(uint L)
    {
        hks_createtable(L, 0, 0);
        int controller = hks_isnumber_idx(L, 1) != 0 ? lui_t0_tointeger(L, 1) : Com_ControllerIndexes_GetPrimary();
        if (controller != 0) throw new InvalidOperationException("PC frontend has one controller");
        var e = LuiCodEngine.Current;
        e.LowRumble = hks_isnumber_idx(L, 2) != 0 ? (float)lui_t0_tonumber(L, 2) : 0;
        e.HighRumble = hks_isnumber_idx(L, 3) != 0 ? (float)lui_t0_tonumber(L, 3) : 0;
        return 0;
    }
}
