namespace T6.Content.Loader;

/// <summary>Original ZM CheckDynEnts 0062ec70 and DynEnt_DestroyPhysics 0062d510.
/// The database supplies real model default lookup; physics destruction needs its actual body owner.</summary>
internal static class T6DynEntRetirement
{
    internal static int Check(XMemory memory, uint clipMap, Func<uint, bool> modelIsDefault, Action<int>? destroyPhysics)
    {
        int count = memory.U16(clipMap + L.clipMap_t.dynEntCount);
        uint defs = memory.U32(clipMap + L.clipMap_t.dynEntDefList);
        uint clients = memory.U32(clipMap + L.clipMap_t.dynEntClientList);
        for (int i = 0; i < count; ++i)
        {
            uint def = defs + (uint)i * L.DynEntityDef.Size;
            uint client = clients + (uint)i * L.DynEntityClient.Size;
            uint model = memory.U32(def + L.DynEntityDef.xModel);
            bool missing = model != 0 && modelIsDefault(model);
            if (!missing)
            {
                model = memory.U32(def + L.DynEntityDef.destroyedxModel);
                missing = model != 0 && modelIsDefault(model);
            }
            if (missing && memory.I32(client + L.DynEntityClient.physObjId) != 0)
                DestroyPhysics(memory, clipMap, def, client, destroyPhysics);
        }
        return count;
    }

    internal static void DestroyPhysics(XMemory memory, uint clipMap, uint def, uint client, Action<int>? destroyPhysics)
    {
        int id = memory.I32(client + L.DynEntityClient.physObjId);
        // Managed admission precedes the original clear-before-destroy ordering. An absent
        // body owner must never turn a live physics handle into an apparently retired one.
        if (id != 0)
        {
            if (destroyPhysics is null)
                throw new InvalidOperationException("DynEnt retirement requires the live Phys_ObjDestroy owner (ZM 0057b6b0)");
            memory.W32(client + L.DynEntityClient.physObjId, 0);
            destroyPhysics(id);
        }
        uint constraints = memory.U32(clipMap + L.clipMap_t.constraints);
        for (uint i = 0; i < 4; ++i)
        {
            ushort index = memory.U16(def + L.DynEntityDef.physConstraints + i * 2);
            if (index != 0x1ff)
            {
                // The original sign-extends the short. Preserve the address arithmetic;
                // XMemory rejects any unsupported source address instead of clamping it.
                uint address = unchecked(constraints + (uint)((short)index * L.PhysConstraint.Size));
                memory.W32(address + L.PhysConstraint.constraintHandle, 0);
            }
        }
    }
}
