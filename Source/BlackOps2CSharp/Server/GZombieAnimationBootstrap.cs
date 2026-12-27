using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The server-user1 XAnim_s owners survive Scr_EndLoadAnimTrees's temporary
    // name-array teardown. Indices are the linker's real using_xanim_lookup indices.
    readonly Dictionary<uint, T6XAnims> zombieScriptAnims_ = [];
    readonly Dictionary<string, uint> zombieAnimStrings_ = new(StringComparer.Ordinal);
    readonly List<T6XAnims> zombieScriptModelAnimTrees = [];
    internal string[] DiagnosticZombieScriptModelAnimTrees => zombieScriptModelAnimTrees.Select(tree => tree.Name).ToArray();
    /// <summary>DIAGNOSTIC (flow probe entanim:): the node names of the 1-based script-model tree.</summary>
    internal string DiagnosticScriptModelTreeNames(int treeId) => treeId < 1 || treeId > zombieScriptModelAnimTrees.Count ? "none"
        : string.Join('.', zombieScriptModelAnimTrees[treeId - 1].AnimNames.Take(zombieScriptModelAnimTrees[treeId - 1].Size));

    // Actual ZM00857750 ->0042ae40 appends the selected user1 XAnim_s to
    // the bg script-model tree list in authored order, retaining duplicates.
    void GScr_ZombieScriptModelsUseAnimTree()
    {
        uint index = GscVm.Scr_GetAnimTreeIndex(inst, 0, 1, zombieScriptAnims_.ContainsKey);
        zombieScriptModelAnimTrees.Add(ZombieScriptAnims(index));
    }
    internal sealed record ZombieAnimationTreeReceipt(uint Index, string Name, int Nodes, int Parts, int DefaultParts);
    internal ZombieAnimationTreeReceipt[] ZombieAnimationTrees => zombieScriptAnims_.OrderBy(tree => tree.Key)
        .Select(tree => new ZombieAnimationTreeReceipt(tree.Key, tree.Value.Name, tree.Value.Size,
            tree.Value.Entries.Take(tree.Value.Size).Count(entry => entry.Parts != null),
            tree.Value.Entries.Take(tree.Value.Size).Count(entry => entry.Parts?.IsDefault == true))).ToArray();

    uint ZombieAnimationString(string text)
    {
        if (zombieAnimStrings_.TryGetValue(text, out uint handle)) return handle;
        // user0 owns an explicit reference per cached string. A user1 bit is
        // shared with script loading and cannot be released per cache entry.
        handle = sl.SL_GetString(Z(text), 0, 6);
        zombieAnimStrings_.Add(text, handle);
        return handle;
    }

    internal T6XAnims ZombieScriptAnims(uint index) => zombieScriptAnims_.TryGetValue(index, out var anims)
        ? anims : throw new InvalidDataException($"Server animation tree {index} is not loaded.");

    void RetireZombieAnimationTrees()
    {
        zombieScriptModelAnimTrees.Clear();
        foreach (uint index in zombieScriptAnims_.Keys) playerAnimTrees_[index] = null;
        zombieScriptAnims_.Clear();
        if ((env_.SessionModeState() & 0x10) != 0) playerAnimTree_ = null;
        foreach (uint handle in zombieAnimStrings_.Values) sl.SL_RemoveRefToString(handle);
        zombieAnimStrings_.Clear();
    }

    // t6zm G_InitGame0063e010 assigns anim_user1 at0063e1ae. BG_LoadAnim00603640
    // finds main/torso/legs in zombie_player, precaches all user1 indices at00603705,
    // then BG_FindAnimTrees0053dce0 retains that authored player tree.
    void LoadZombieAnimationTrees()
    {
        GscAnimTree.Scr_UsingTree(inst, "zombie_player"u8, 0);
        uint playerIndex = inst.gScrAnimPub.animTreeIndex;
        if (playerIndex == 0 || playerIndex >= playerAnimTrees_.Length)
            throw new InvalidDataException("zombie_player has no server-user1 animation tree index.");
        var zone = Database.LevelZone ?? throw new InvalidOperationException("Server animation precache requires the mounted level zone.");
        RetireZombieAnimationTrees();
        // Scr_UsingTree files a server-instance tree under user 1 only while a server runs; the client content shell of a remote client
        // (CScr_LoadServerSideScripts, no server) has them under user 0. Read the user the linker used for this instance.
        int treeUser = inst.com_sv_running?.Invoke() == true ? 1 : 0;
        for (uint index = 1; index <= inst.gScrAnimPub.xanim_num[treeUser]; ++index)
        {
            uint variable = inst.gScrAnimGlob.using_xanim_lookup[treeUser][index];
            ref var treeVariable = ref inst.gScrVarGlob.childVariableValue[variable];
            string name = S(sl.SL_ConvertToString(treeVariable.name));
            uint names = GscVariable.GetArray(inst, GscVariable.GetVariable(inst, treeVariable.u, 0));
            var references = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            for (uint child = inst.gScrVarGlob.objectVariableChildren[names].firstChild; child != 0;
                child = inst.gScrVarGlob.childVariableValue[child].nextSibling)
            {
                uint identifier = inst.gScrVarGlob.childVariableValue[child].name;
                if (identifier < 0x10000) references.Add(S(sl.SL_ConvertToString(identifier)), child);
            }
            var requested = references.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (index == playerIndex) requested.UnionWith(["main", "torso", "legs"]);
            var asset = Database.Find(XAssetType.RawFile, $"animtrees/{name}.atr")
                ?? throw new InvalidDataException($"Missing server animation tree '{name}'.");
            Database.FindXAssetHeader(XAssetType.RawFile, asset.Name);
            var memory = Database.Memory;
            var tree = T6AnimTree.Parse(T6AnimTree.DecodeAtr(memory.Span(memory.U32(asset.Header + L.RawFile.buffer),
                memory.I32(asset.Header + L.RawFile.len))), name);
            var entries = T6PlayerAnimEntries.Build(tree, requested, inst.gScrAnimGlob.bAnimCheck != 0);
            if (entries.Length > ushort.MaxValue) throw new InvalidDataException($"Server animation tree '{name}' exceeds the script index range.");
            var identity = new T6PlayerAnimTreeIdentity(tree, entries);
            var anims = CreateZombieScriptAnims(name, entries, zone);
            BindZombieAnimationReferences(index, name, entries, references);
            // These typed owners replace native pointers; no synthetic pointer or
            // unbound bytecode value is published into xanim_lookup.
            playerAnimTrees_[index] = identity;
            zombieScriptAnims_.Add(index, anims);
            if (index == playerIndex) playerAnimTree_ = identity;
        }
        inst.gScrAnimPub.animTreeIndex = playerIndex;
    }

    T6XAnims CreateZombieScriptAnims(string name, T6AnimTreeNode?[] entries, LoadedZone zone)
    {
        var slots = new Dictionary<T6AnimTreeNode, int>(ReferenceEqualityComparer.Instance);
        var children = new HashSet<T6AnimTreeNode>(ReferenceEqualityComparer.Instance);
        int parameterCount = 0;
        for (int i = 1; i < entries.Length; ++i)
        {
            var node = entries[i]!;
            slots.Add(node, i);
            if (!node.IsLeaf) { children.UnionWith(node.Children); parameterCount += node.OperatorOptions.Count; }
        }
        var anims = new T6XAnims(name, entries.Length, parameterCount);
        anims.Blend(0, "root", 1, (uint)(entries.Length - 1 - children.Count), 0);
        int parameter = 0;
        for (int i = 1; i < entries.Length; ++i)
        {
            var node = entries[i]!;
            if (node.IsLeaf)
            {
                var asset = Database.Find(XAssetType.XAnimParts, node.Name);
                bool missing = asset == null || Database.IsDefault(XAssetType.XAnimParts, node.Name);
                // DB_FindXAssetHeader's existing default asset is real zone data,
                // including loop/frequency/channel facts, never a fabricated clip.
                asset ??= Database.Find(XAssetType.XAnimParts, XAssetDatabase.DefaultAssetName(XAssetType.XAnimParts))
                    ?? throw new InvalidDataException($"Animation '{node.Name}' and the default XAnimParts are unavailable in '{name}'.");
                Database.FindXAssetHeader(XAssetType.XAnimParts, asset.Name);
                var definingZone = Database.Zone(asset.DefiningZone)
                    ?? throw new InvalidDataException($"Animation '{node.Name}' defining zone is retired.");
                var parts = T6XAnimZoneParts.Create(definingZone, asset.Header, ZombieAnimationString, missing);
                // XAnimGetAnimIndex compares the loaded parts' canonical name,
                // not the ATR token's spelling (paired ZM0057d140).
                anims.Create((uint)i, parts);
                continue;
            }
            anims.Blend((uint)i, node.Name, (uint)node.Children.Min(child => slots[child]), (uint)node.Children.Count, (uint)node.Flags);
            if (node.OperatorOptions.Count == 0) continue;
            anims.Entries[i].FirstParamIxPlusOne = checked((ushort)(parameter + 1));
            anims.Entries[i].ParamCount = checked((ushort)node.OperatorOptions.Count);
            foreach (var option in node.OperatorOptions) anims.Params[parameter++] = new(option.Key, option.Value);
        }
        anims.SetupSyncNodes();
        return anims;
    }

    void BindZombieAnimationReferences(uint index, string treeName, T6AnimTreeNode?[] entries, Dictionary<string, uint> references)
    {
        for (int animation = 0; animation < entries.Length; ++animation)
        {
            string name = animation == 0 ? "root" : entries[animation]!.Name;
            if (!references.TryGetValue(name, out uint child)) continue;
            ref var reference = ref inst.gScrVarGlob.childVariableValue[child];
            if (reference.u == 0) throw new InvalidDataException($"Duplicate animation '{name}' in '{treeName}'.");
            var code = inst.scriptMemory ?? throw new InvalidOperationException("Server animation references have no bytecode owner.");
            var visited = new HashSet<uint>();
            for (uint patch = reference.u; patch != 0;)
            {
                if (!visited.Add(patch)) throw new InvalidDataException($"Cyclic animation patch chain '{name}' in '{treeName}'.");
                uint next = code.U32(patch);
                code.W32(patch, index << 16 | (uint)animation);
                patch = next;
            }
            reference.u = 0;
        }
        foreach (var reference in references)
            if (inst.gScrVarGlob.childVariableValue[reference.Value].u != 0)
                throw new InvalidDataException($"Animation '{reference.Key}' is not defined in '{treeName}'.");
    }
}
