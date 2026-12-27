namespace T6.Game;

// What the view model prefetch (T6ViewmodelPrefetch) reads from the game the client shares in a listen server: the weapons
// registered at level init outside the weapon table, and the loadout weapons of the classes a client can choose.
internal sealed partial class T6ServerGame
{
    /// <summary>
    /// The registered items (itemRegistered, CS_ITEMS) outside the weapon table [bg_firstWeaponTableIndex,
    /// bg_lastWeaponTableIndex]: what level init registered through precacheItem / G_GetWeaponForName (G_RegisterWeapon), in
    /// index order. Null while the level initializes (precaches are still accepted); fixed afterwards, since
    /// G_GetWeaponForName_Internal only finds registered weapons from then on.
    /// </summary>
    internal IReadOnlyList<uint>? RegisteredItemsOutsideWeaponTable()
    {
        if (level_initializing != 0) return null;
        var registry = WeaponRegistry;
        int first = registry.bg_numWeaponsLoadedFromTable_desc, last = registry.bg_lastTableWeapon_desc;
        var items = new List<uint>();
        for (int weapon = 1; weapon <= registry.bg_numWeapons && weapon < itemRegistered_.Length; ++weapon)
            if (itemRegistered_[weapon] != 0 && (first == 0 || weapon < first || weapon > last))
                items.Add((uint)weapon);
        return items;
    }

    /// <summary>
    /// The primary and secondary weapon (getloadoutweapon, t6mp 008546c0) of each custom class a client can choose
    /// (BG_UnlockablesGetCustomClassCount 004eae50: classes 0..count-1, the menu's "custom0".."custom4"), in class order; the
    /// classes' weapons as the server would give them from this client's CAC. Empty until the slot is a player entity.
    /// </summary>
    internal IReadOnlyList<uint> CustomClassLoadoutWeapons(int clientSlot, int controller)
    {
        uint ent = T6GameMemory.Ent(clientSlot);
        if (mem.U32(ent + GE.client) == 0) return [];
        int classes = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetCustomClassCount(controller);
        var weapons = new List<uint>();
        for (int cls = 0; cls < classes; ++cls)
            foreach (string slot in (ReadOnlySpan<string>)["primary", "secondary"])
            {
                uint weapon = G_GetWeaponForFullName(LoadoutWeaponName(ent, cls, slot));
                if ((weapon & 0xff) != 0 && !weapons.Contains(weapon)) weapons.Add(weapon);
            }
        return weapons;
    }
}
