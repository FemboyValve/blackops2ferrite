using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    T6AnimTreeNode? AnimationQueryEntry(uint animation, uint address)
    {
        int treeIndex = (int)(animation >> 16), index = (int)(animation & 0xffff);
        var tree = (uint)treeIndex < playerAnimTrees_.Length ? playerAnimTrees_[treeIndex] : null;
        if (tree == null || (uint)index >= tree.Entries.Length)
            throw Trap(address, "animation query references an unloaded tree or invalid entry");
        return tree.Entries[index];
    }

    uint AnimationQueryParts(T6AnimTreeNode? entry, uint address)
    {
        if (entry is not { IsLeaf: true })
            throw Trap(address, "animation query does not select XAnimParts");
        var parts = Database.Find(XAssetType.XAnimParts, entry.Name)
            ?? throw new InvalidDataException($"Missing XAnimParts '{entry.Name}' for animation query");
        if (parts.IsDefault) throw new InvalidDataException($"Default XAnimParts '{entry.Name}' cannot answer authored animation query");
        return parts.Header;
    }

    // Actual client00848010; recovered GScr_GetAnimLength005ce2d0.
    void GScr_GetAnimLength()
    {
        uint animation = GscVm.Scr_GetAnim(inst, 0);
        var entry = AnimationQueryEntry(animation, 0x00848010);
        if (entry is not { IsLeaf: true })
        {
            inst.gScrVarPub.error_index = 1;
            GscVm.Scr_Error(inst, "non-primitive animation has no concept of length", false);
            return;
        }
        uint parts = AnimationQueryParts(entry, 0x00848010);
        var z = Database.Memory;
        // Source uses frame count / rate, including IEEE zero-rate behavior.
        GscVm.Scr_AddFloat(inst, z.U16(parts + L.XAnimParts.numframes) / z.F32(parts + L.XAnimParts.framerate));
    }

    // Actual client008480c0; recovered GScr_GetNotetrackTimes005ce3e0,
    // XAnimAddNotetrackTimesToScriptArray0071ce50: authored order and all matches.
    void GScr_GetNotetrackTimes()
    {
        uint animation = GscVm.Scr_GetAnim(inst, 0);
        uint name = GscVm.Scr_GetConstString(inst, 1);
        // Capture canonical text while the VM parameter still owns its string.
        // Scr_MakeArray clears out parameters, releasing that handle. Retail
        // compares the numeric handle directly; separate zone/VM namespaces
        // require this managed text capture before the same release boundary.
        string text = S(sl.SL_ConvertToString(name));
        GscVm.Scr_MakeArray(inst);
        uint parts = AnimationQueryParts(AnimationQueryEntry(animation, 0x008480c0), 0x008480c0);
        var z = Database.Memory;
        uint notify = z.U32(parts + L.XAnimParts.notify);
        if (notify == 0) return;
        for (int i = 0; i < z.U8(parts + L.XAnimParts.notifyCount); ++i)
        {
            uint at = notify + (uint)i * L.XAnimNotifyInfo.Size;
            if (Database.ScriptString(z.U16(at + L.XAnimNotifyInfo.name)) != text) continue;
            GscVm.Scr_AddFloat(inst, z.F32(at + L.XAnimNotifyInfo.time));
            GscVm.Scr_AddArray(inst);
        }
    }
}
