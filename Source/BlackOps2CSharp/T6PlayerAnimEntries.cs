using System.Runtime.CompilerServices;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// Scr_CreateAllAnimTreeData0076ef40 / Scr_CreateAnimationTree0076e520:
// root0, consecutive direct-child slots, then descendants, with additive groups
// visited after ordinary children. A script animation value indexes this table.
internal static class T6PlayerAnimEntries
{
    sealed record Compiled(T6AnimTreeNode?[] Entries);
    static readonly ConditionalWeakTable<T6AnimScriptData, Compiled> compiled_ = new();
    internal static T6AnimTreeNode?[] Entries(T6AnimScriptData data) => compiled_.GetValue(data,
        _ => throw new InvalidOperationException("Player data has not been finalized")).Entries;

    internal static T6AnimTreeNode?[] Build(T6AnimTree tree, IReadOnlySet<string>? requested = null, bool checkAll = true)
    {
        var entries = new List<T6AnimTreeNode?> { null };
        void Children(IReadOnlyList<T6AnimTreeNode> children)
        {
            var ordered = children.Where(n => n.IsLeaf || (n.Flags & T6AnimNodeFlags.Additive) == 0)
                .Concat(children.Where(n => !n.IsLeaf && (n.Flags & T6AnimNodeFlags.Additive) != 0)).ToArray();
            int start = entries.Count;
            entries.AddRange(Enumerable.Repeat<T6AnimTreeNode?>(null, ordered.Length));
            for (int i = 0; i < ordered.Length; ++i)
            {
                entries[start + i] = ordered[i];
                if (!ordered[i].IsLeaf) Children(ordered[i].Children);
            }
        }
        T6AnimTreeNode? Admit(T6AnimTreeNode node, bool completeParent, bool loopParent)
        {
            bool required = checkAll || completeParent || requested?.Contains(node.Name) == true;
            if (node.IsLeaf) return required ? node : null;
            bool complete = completeParent || (required && (node.Flags & T6AnimNodeFlags.Complete) != 0);
            var children = node.Children.Select(c => Admit(c, complete, (node.Flags & T6AnimNodeFlags.LoopSyncTime) != 0))
                .Where(c => c != null).Cast<T6AnimTreeNode>().ToArray();
            if (children.Length == 0 && !required) return null;
            var admitted = new T6AnimTreeNode(node.Name, node.Flags, node.Line);
            foreach (var option in node.OperatorOptions) admitted.OperatorOptions.Add(option.Key, option.Value);
            admitted.Children.AddRange(children);
            // ParseNode's empty referenced group inserts a void child but skips
            // marker0x800001=1. Actual008f07d0 consequently treats its name as a
            // leaf and ignores those internal children (native oracle fixture).
            if (children.Length == 0) admitted.IsLeaf = true;
            return admitted;
        }
        var roots = tree.Roots.Select(n => Admit(n, false, false)).Where(n => n != null).Cast<T6AnimTreeNode>().ToArray();
        if (roots.Length == 0) roots = [new T6AnimTreeNode("void", T6AnimNodeFlags.None, 0) { IsLeaf = true }];
        Children(roots);
        return entries.ToArray();
    }

    internal static T6AnimScriptData Finalize(T6AnimScriptData data, T6AnimTree tree, IEnumerable<string>? scriptNames = null, bool checkAll = false)
    {
        var old = data.Animations.ToArray();
        var requested = old.Select(a => a.Name).Concat(new[] { "main", "torso", "legs" }).Concat(scriptNames ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = Build(tree, requested, checkAll);
        var indices = entries.Select((node, index) => (node, index)).Where(x => x.node != null && requested.Contains(x.node.Name))
            .ToDictionary(x => x.node!.Name, x => x.index, StringComparer.OrdinalIgnoreCase);
        int[] remap = old.Select(entry => entry.Name.Equals("root", StringComparison.OrdinalIgnoreCase) ? 0 : indices.TryGetValue(entry.Name, out int index)
            ? index : throw new InvalidDataException($"Player animation '{entry.Name}' missing authored tree entry")).ToArray();
        IEnumerable<T6AnimScript> scripts = data.ScriptAnims.SelectMany(x => x)
            .Concat(data.ScriptCannedAnims.SelectMany(x => x)).Concat(data.ScriptStateChange.SelectMany(x => x)).Concat(data.ScriptEvents);
        foreach (var command in scripts.SelectMany(s => s.Items).SelectMany(i => i.Commands).Distinct())
            for (int part = 0; part < 2; ++part)
                if (command.BodyPart[part] != 0) command.AnimIndex[part] = checked((short)remap[command.AnimIndex[part]]);
        var byName = old.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        data.Animations.Clear();
        data.Animations.Add(new("root") { Flags = 0x2001 });
        foreach (var node in entries.Skip(1))
        {
            if (byName.TryGetValue(node!.Name, out var entry))
            {
                if (!node.IsLeaf) entry.Flags |= 1;
                data.Animations.Add(entry);
            }
            else data.Animations.Add(new("unused") { Flags = 0x2000 });
        }
        compiled_.Add(data, new(entries));
        return data;
    }

    internal static T6AnimTree Load(XAssetDatabase database)
    {
        string treeFile = T6ZoneAnimScript.PlayerTreeFile(database);
        var entry = database.Find(XAssetType.RawFile, treeFile)
            ?? throw new InvalidDataException($"Missing authored player ATR {treeFile}");
        var z = database.Memory;
        return T6AnimTree.Parse(T6AnimTree.DecodeAtr(z.Span(z.U32(entry.Header + L.RawFile.buffer),
            z.I32(entry.Header + L.RawFile.len))), Path.GetFileName(treeFile));
    }
}
