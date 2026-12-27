using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// A managed XAnim_s identity owns the authored tree, rather than pretending a
// leaf-playback object or an ATR header is a native XAnim_s pointer.
internal sealed class T6PlayerAnimTreeIdentity(T6AnimTree tree, T6AnimTreeNode?[] entries)
{
    internal T6AnimTree Tree { get; } = tree;
    internal T6AnimTreeNode?[] Entries { get; } = entries;
}

internal sealed partial class T6ServerGame
{
    readonly T6PlayerAnimTreeIdentity?[] playerAnimTrees_ = new T6PlayerAnimTreeIdentity?[128];
    T6PlayerAnimTreeIdentity? playerAnimTree_;

    // CScr_RetrieveAnimTree (t6mp 0076efc0)'s lookup: the client does not build an animtree the server built; it takes the
    // server's XAnim_s of the same name (gGScrXAnimTreesForClient, user 1 first, then user 0; strcmp of the name), so a
    // node index the server replicates (a script mover's entityState un2 animId) names the same node on the client.
    // Null when this server built no tree of that name (see T6ClientScriptWorld.LoadAnimationTrees).
    internal T6AnimTreeNode?[]? ServerAnimTreeEntriesForClient(string name)
    {
        foreach (var identity in playerAnimTrees_)
        {
            if (identity == null) continue;
            string built = identity.Tree.Name.EndsWith(T6AnimTree.AtrExtension, StringComparison.Ordinal)
                ? identity.Tree.Name[..^T6AnimTree.AtrExtension.Length] : identity.Tree.Name;
            if (string.Equals(built, name, StringComparison.Ordinal)) return identity.Entries;
        }
        return null;
    }

    // BG_LoadAnim/BG_FindAnimTrees: multiplayer is registered through the same
    // Scr_UsingTree user-1 namespace as the script linker. These identities own
    // immutable authored topology; full XAnim blend scheduling remains separate.
    void LoadPlayerAnimationTree()
    {
        // Every BG_LoadAnim parses the player script, including cached-data
        // managed reloads. Retail resets both mutable rate arrays at that point.
        T6EntityAnimRates.For(Database).Reset();
        if ((env_.SessionModeState() & 0x10) != 0)
        {
            LoadZombieAnimationTrees();
            return;
        }
        GscAnimTree.Scr_UsingTree(inst, "multiplayer"u8, 0);
        uint index = inst.gScrAnimPub.animTreeIndex;
        if (index == 0 || index >= playerAnimTrees_.Length)
            throw Trap(0x004bbca0, "BG_LoadAnim: multiplayer tree has no server-user index");
        var entry = Database.Find(XAssetType.RawFile, T6ZoneAnimScript.TreeFile)
            ?? throw new InvalidDataException("Missing authored multiplayer animation tree");
        var z = Database.Memory;
        int length = z.I32(entry.Header + L.RawFile.len);
        uint buffer = z.U32(entry.Header + L.RawFile.buffer);
        var tree = T6AnimTree.Parse(T6AnimTree.DecodeAtr(z.Span(buffer, length)), "multiplayer.atr");
        var references = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        uint names = inst.gScrAnimPub.animTreeNames;
        for (uint child = inst.gScrVarGlob.objectVariableChildren[names].firstChild; child != 0;
            child = inst.gScrVarGlob.childVariableValue[child].nextSibling)
        {
            uint name = inst.gScrVarGlob.childVariableValue[child].name;
            if (name < 0x10000) references.Add(S(sl.SL_ConvertToString(name)), child);
        }
        var data = T6AnimScriptFactory.Data(Database, WeaponRegistry, references.Keys, inst.gScrAnimGlob.bAnimCheck != 0);
        playerAnimTree_ = new(tree, T6PlayerAnimEntries.Entries(data));
        playerAnimTrees_[index] = playerAnimTree_;
        // ConnectScriptToAnim resolves each real script bytecode patch chain,
        // then clears it. No fabricated animation values enter the VM.
        for (int animation = 0; animation < playerAnimTree_.Entries.Length; ++animation)
        {
            var node = playerAnimTree_.Entries[animation];
            string name = animation == 0 ? "root" : node!.Name;
            if (!references.TryGetValue(name, out uint child)) continue;
            ref var reference = ref inst.gScrVarGlob.childVariableValue[child];
            if (reference.u == 0) throw new InvalidDataException($"duplicate animation '{name}' in multiplayer.atr");
            var memory = inst.scriptMemory ?? throw Trap(0x004bbca0, "Player tree script references require bytecode memory");
            uint patch = reference.u;
            while (patch != 0)
            {
                uint next = memory.U32(patch);
                memory.W32(patch, (index << 16) | (uint)animation);
                patch = next;
            }
            reference.u = 0;
        }
        foreach (var reference in references)
            if (inst.gScrVarGlob.childVariableValue[reference.Value].u != 0)
                throw new InvalidDataException($"animation '{reference.Key}' not defined in multiplayer.atr");
        // Resolve player animation-script data now, at BG_LoadAnim's source
        // initialization boundary, instead of waiting for the first pmove.

    }

    static uint PackCorpseAnimation(ushort state, T6PlayerAnimTreeIdentity identity,
        IReadOnlyList<T6PlayerAnimTreeIdentity?> lookup, uint count)
    {
        uint index = count;
        while (index != 0 && !ReferenceEquals(lookup[(int)index], identity)) --index;
        return ((index << 16) | state) & 0xfffffbffu;
    }

    // Actual client builtin005c4590; recovered server005e7290.
    void GScr_GetCorpseAnim(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.I16(ent + GE.s_eType) != 2)
        {
            GscVm.Scr_Error(inst, "Only valid on player corpses", false);
            return;
        }
        var corpse = playerCorpses.FirstOrDefault(c => c.Entity == mem.I32(ent + GE.s_number)) ?? playerCorpses[0];
        var tree = corpse.Tree ?? throw Trap(0x005c4590, "getcorpseanim: corpse has no initialized player animation tree");
        uint animation = PackCorpseAnimation(mem.U16(ent + GL.entityState_s.un2), tree,
            playerAnimTrees_, inst.gScrAnimPub.xanim_num[1]);
        GscVm.Scr_AddAnim(inst, animation);
    }
}
