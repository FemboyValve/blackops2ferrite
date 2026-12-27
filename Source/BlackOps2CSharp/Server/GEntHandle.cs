namespace T6.Game;

// ============================================================================
// EntHandle (t6mp 004b6280 setEnt, 0081cae0 / 0081cb50 the per-entity handle list, 0081ca90 clear all): a handle is a 4-byte
// member {ushort number = entity number + 1 (0: none), ushort info index}. Retail threads every live handle of an entity on that
// entity's list so that freeing the entity clears them all (G_FreeEntity: setEnt(0) of its own handles, then 004e31f0 -> 0081ca90).
// The list nodes are a retail pool; here each entity number owns the set of handle addresses registered to it, which has the same
// observable behaviour (the info index word is not used by the port and stays 0).
// ============================================================================

internal sealed partial class T6ServerGame
{
    readonly Dictionary<int, HashSet<uint>> entHandleLists_ = new();

    // ===== t6mp 004b6280: EntHandle::setEnt(handle, ent) =====
    // The same entity is a no-op; a different one (or none) leaves the old entity's list; none zeroes the handle word; an entity stores
    // number = entnum + 1 and joins that entity's list.
    internal void EntHandle_SetEnt(uint handle, uint ent)
    {
        ushort number = mem.U16(handle);
        if (number != 0)
        {
            if (ent == T6GameMemory.Ent(number - 1))
                return;                                                                         // 004b629f
            if (entHandleLists_.TryGetValue(number - 1, out var old))
                old.Remove(handle);                                                             // 004b62c6 0081cae0
            if (ent == 0)
            {
                mem.U32(handle) = 0;                                                            // 004b62d3
                return;
            }
        }
        else if (ent == 0)
            return;                                                                             // 004b62db
        int entNum = T6GameMemory.EntNum(ent);                                                  // 004b62dd: (ent - g_entities) / 0x31c, not s.number
        if (!entHandleLists_.TryGetValue(entNum, out var list))
            entHandleLists_[entNum] = list = new HashSet<uint>();
        list.Add(handle);                                                                       // 004b62fc 0081cb50
        mem.U16(handle + 2) = 0;
        mem.U16(handle) = (ushort)(entNum + 1);                                                 // 004b6309
    }

    // ===== t6mp 004e31f0 -> 0081ca90: every handle registered to the entity is zeroed and the list emptied =====
    // A handle word that no longer names the entity (its owner rewrote the memory without setEnt) is left alone.
    void EntHandle_ClearAll(uint ent)
    {
        int entNum = mem.I32(ent + GE.s_number);
        if (!entHandleLists_.Remove(entNum, out var list))
            return;
        foreach (uint handle in list)
        {
            if (mem.U16(handle) == entNum + 1)
                mem.U32(handle) = 0;                                                            // 0081caa7
        }
    }
}
