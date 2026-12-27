namespace T6.Content.Loader;

public sealed partial class XAssetDatabase
{
    internal int SourceDynEntSweepCount { get; private set; }
    internal int LastSourceDynEntChecked { get; private set; }

    void ValidateSourceDynEntPhysicsBoundary()
    {
        // Offline operations have no physics lifetime owner. Check the actual loaded
        // clipmap client arrays before releasing any reference or source generation.
        foreach (var map in AssetsOfType(XAssetType.ClipMapPvs))
        {
            if (map.IsDefault) continue;
            int count = Memory.U16(map.Header + L.clipMap_t.dynEntCount);
            uint clients = Memory.U32(map.Header + L.clipMap_t.dynEntClientList);
            for (int i = 0; i < count; ++i)
                if (Memory.U32(clients + (uint)i * L.DynEntityClient.Size + L.DynEntityClient.physObjId) != 0)
                    throw new InvalidOperationException("GUMP source operations cannot retire a clipmap with live DynEnt physics");
        }
    }

    /// <summary>t6zm 006d1380 DynEntCl_UpdateBounds over the category-0 placed DynEnts (DB_PostLoadXZone after a GUMP):
    /// a DynEnt whose current model (the destroyed model while the definition has health and the client none, else the
    /// model) is a default asset gets flag 0x20 and, when linked (flag 1), DynEnt_UnlinkEntity / R_UnlinkDynEnt; one whose
    /// model resolved again loses 0x20 and is relinked (00606e80). Placed DynEnts are never linked in this port
    /// (DynEntCl_InitEntities is not ported, like DynEntSv_InitEntities): the flag transitions run, and a link or relink,
    /// which needs the collision and renderer link owners, is refused.</summary>
    internal void UpdateRuntimeDynEntBounds()
    {
        foreach (var map in AssetsOfType(XAssetType.ClipMapPvs))
        {
            if (map.IsDefault) continue;
            int count = Memory.U16(map.Header + L.clipMap_t.dynEntCount);
            uint defs = Memory.U32(map.Header + L.clipMap_t.dynEntDefList);
            uint clients = Memory.U32(map.Header + L.clipMap_t.dynEntClientList);
            for (int i = 0; i < count; ++i)
            {
                uint def = defs + (uint)i * L.DynEntityDef.Size;
                if (Memory.U32(def + L.DynEntityDef.type) == 0) continue;
                uint client = clients + (uint)i * L.DynEntityClient.Size;
                uint model = Memory.U32(def + L.DynEntityDef.destroyedxModel);
                if (model == 0 || Memory.I32(def + L.DynEntityDef.health) <= 0 || Memory.I32(client + L.DynEntityClient.health) > 0)
                    model = Memory.U32(def + L.DynEntityDef.xModel);
                ushort flags = Memory.U16(client + L.DynEntityClient.flags);
                // Each refusal precedes that DynEnt's flag write.
                if (IsDefault(XAssetType.XModel, Memory.CString(Memory.U32(model + L.XModel.name))))
                {
                    if ((flags & 1) != 0)
                        throw new InvalidOperationException($"DynEntCl_UpdateBounds: placed DynEnt {i} is linked; its unlink needs the DynEnt collision and renderer owners");
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(Memory.Span(client + L.DynEntityClient.flags, 2), (ushort)(flags | 0x20));
                }
                else if ((flags & 0x20) != 0)
                    throw new InvalidOperationException($"DynEntCl_UpdateBounds: placed DynEnt {i} relinks (00606e80); the DynEnt collision and renderer link owners are not ported");
            }
        }
    }

    void CheckSourceDynEnts()
    {
        int checkedCount = 0;
        // Resolve current registry headers after DB relinking/resource retirement; never
        // retain a model or a retired clipmap's source pointer across replacement.
        foreach (var map in AssetsOfType(XAssetType.ClipMapPvs))
            if (!map.IsDefault)
                checkedCount += T6DynEntRetirement.Check(Memory, map.Header,
                    model => IsDefault(XAssetType.XModel, Memory.CString(Memory.U32(model + L.XModel.name))), null);
        LastSourceDynEntChecked = checkedCount;
        ++SourceDynEntSweepCount;
    }
}
