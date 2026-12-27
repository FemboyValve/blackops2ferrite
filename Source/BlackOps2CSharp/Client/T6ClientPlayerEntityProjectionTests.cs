using System.Text.Json;

namespace T6.Game;

internal static class T6ClientPlayerEntityProjectionTests
{
    [HudSuite("client-player-entity-projection")]
    static void RetailProjection(T6HudRig rig)
    {
        // Retail BG_GetWeaponDef masks the index and dereferences variant[0] even
        // for weaponData == 0. Boot the real zone-backed default weapon owner,
        // just as G_InitGame does; skipping this lookup would change the port.
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
        rig.Check(rig.Game.WeaponDefs.Def(0).inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY,
            "zone-backed default weapon supplies retail inventory type at index zero");
        string? directory = AppContext.BaseDirectory;
        string? fixture = null;
        while (directory is not null)
        {
            string candidate = Path.Combine(directory, "Tests", "ViewOracle", "Data", "client_player_entity_projection.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
            directory = Directory.GetParent(directory)?.FullName;
        }
        if (fixture is null) throw new FileNotFoundException("Paired client player/entity projection fixture not found.");
        using var document = JsonDocument.Parse(File.ReadAllText(fixture));
        int index = 0;
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            byte[] ps = Convert.FromHexString(item.GetProperty("playerState").GetString()!);
            byte[] prior = Convert.FromHexString(item.GetProperty("previous").GetString()!);
            byte[] retained = prior.ToArray();
            byte[] result = T6ClientPlayerEntityProjection.Project(ps, prior, rig.Game.WeaponDefs);
            byte[] expected = Convert.FromHexString(item.GetProperty("entity").GetString()!);
            int difference = Enumerable.Range(0, result.Length).FirstOrDefault(i => result[i] != expected[i], -1);
            rig.Check(difference == -1, $"retail projection {index} matches every entity byte (first difference {difference:x})");
            rig.Check(prior.SequenceEqual(retained), $"projection {index} preserves previous centity image");
            rig.Check(ps.SequenceEqual(Convert.FromHexString(item.GetProperty("postPlayerState").GetString()!)),
                $"projection {index} matches native event bookkeeping in owned PS");
            ++index;
        }
        rig.Check(index == 72, "all paired projection transactions consumed");
    }
}
