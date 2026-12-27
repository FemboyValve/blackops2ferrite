using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual client00848070; recovered server005ce350.
    void GScr_AnimHasNotetrack()
    {
        uint anim = GscVm.Scr_GetAnim(inst, 0);
        uint note = GscVm.Scr_GetConstString(inst, 1);
        int treeIndex = (int)(anim >> 16), animationIndex = (int)(anim & 0xffff);
        var tree = (uint)treeIndex < playerAnimTrees_.Length ? playerAnimTrees_[treeIndex] : null;
        if (tree == null) throw Trap(0x00848070, "animhasnotetrack: animation tree is not loaded");
        var entries = tree.Entries;
        if ((uint)animationIndex >= entries.Length || entries[animationIndex] is not { IsLeaf: true } node)
            throw Trap(0x00848070, "animhasnotetrack: animation value does not select XAnimParts");
        var parts = Database.Find(XAssetType.XAnimParts, node.Name)
            ?? throw new InvalidDataException($"Missing XAnimParts '{node.Name}' for animhasnotetrack");
        if (parts.IsDefault) throw new InvalidDataException($"Default XAnimParts for '{node.Name}' cannot answer authored notetracks");
        var z = Database.Memory;
        uint notifies = z.U32(parts.Header + L.XAnimParts.notify);
        bool found = false;
        // The loaded zone's script-string namespace and the VM's namespace own
        // separate handles; canonical text equality preserves the source comparison.
        string name = S(sl.SL_ConvertToString(note));
        if (notifies != 0)
            for (int i = 0; i < z.U8(parts.Header + L.XAnimParts.notifyCount); ++i)
                if (Database.ScriptString(z.U16(notifies + (uint)i * L.XAnimNotifyInfo.Size + L.XAnimNotifyInfo.name)) == name)
                { found = true; break; }
        GscVm.Scr_AddInt(inst, found ? 1 : 0);
    }
}
