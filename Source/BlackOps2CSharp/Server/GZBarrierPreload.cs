using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed record ZBarrierBoardPreload(int BoardModel, int AlternateModel, int UpgradedModel, T6XAnimTree Tree);
    sealed record ZBarrierTypePreload(string Name, uint Definition, string DefiningZone, byte ServerIndex,
        ZBarrierBoardPreload[] Boards);

    // Hunk file-data type 3 is shared per barrier name, independently of the
    // one-based level type array. These are preload owners, not spawned barriers.
    readonly Dictionary<string, ZBarrierTypePreload> zBarrierTypes_ = new(StringComparer.OrdinalIgnoreCase);
    readonly List<ZBarrierTypePreload> levelZBarrierTypes_ = [];
    readonly Dictionary<string, uint> zBarrierAnimStrings_ = new(StringComparer.Ordinal);
    T6XAnimInfoPool? zBarrierAnimPool_;

    internal IReadOnlyList<object> DiagnosticZBarrierPreloads => levelZBarrierTypes_.Select(type => (object)new
    {
        type.Name, type.DefiningZone, type.ServerIndex,
        definition = type.Definition,
        boards = type.Boards.Select((board, index) => new
        {
            index, board.BoardModel, board.AlternateModel, board.UpgradedModel,
            tearAnimation = board.Tree.Anims.Entries[1].Parts?.Name,
            repairAnimation = board.Tree.Anims.Entries[2].Parts?.Name,
            logicalEntries = board.Tree.Anims.Size,
            storageEntries = board.Tree.Anims.Entries.Length,
            rootChildren = board.Tree.Anims.Entries[0].Children,
            rootChildCount = board.Tree.Anims.Entries[0].NumAnims,
            treeChildren = board.Tree.Children, treeInstance = board.Tree.Inst,
        }).ToArray(),
        runtimePoseVerified = false,
    }).ToArray();

    uint ZBarrierAnimString(string name)
    {
        if (zBarrierAnimStrings_.TryGetValue(name, out uint handle)) return handle;
        handle = sl.SL_GetString(Z(name), 0, 6);
        zBarrierAnimStrings_.Add(name, handle);
        return handle;
    }

    // Paired t6zm 00845e90, non-save arm: optional model variants, then root,
    // tear leaf 1 and repair leaf 2, then an empty server-instance XAnimTree.
    void PreloadZBarrierType(string name)
    {
        if (zBarrierTypes_.TryGetValue(name, out var existing))
        {
            if (!levelZBarrierTypes_.Contains(existing)) levelZBarrierTypes_.Add(existing);
            return;
        }
        if (levelZBarrierTypes_.Count == 255) throw Com_Error(1, "ZBarrier type index overflow");
        var asset = Database.Find(XAssetType.ZBarrier, name);
        if (asset == null || Database.IsDefault(XAssetType.ZBarrier, name))
            throw new InvalidDataException($"Required ZBarrier '{name}' has no real mounted definition.");
        Database.FindXAssetHeader(XAssetType.ZBarrier, name); // retain DB in-use ownership
        var memory = Database.Memory;
        uint definition = asset.Header;
        int count = memory.I32(definition + L.ZBarrierDef.numBoardsInBarrier);
        if (count is < 0 or > 6) throw new InvalidDataException($"ZBarrier '{name}' declares invalid board count {count}.");
        string treeName = memory.CString(memory.U32(definition + L.ZBarrierDef.name));
        var boards = new ZBarrierBoardPreload[count];
        zBarrierAnimPool_ ??= new T6XAnimInfoPool();
        for (int i = 0; i < count; ++i)
        {
            uint board = definition + L.ZBarrierDef.boards + (uint)(i * L.ZBarrierBoard.Size);
            int Model(int field)
            {
                uint model = memory.U32(board + (uint)field);
                if (model == 0) return 0;
                string modelName = memory.CString(memory.U32(model + L.XModel.name));
                if (Database.Find(XAssetType.XModel, modelName) == null ||
                    Database.IsDefault(XAssetType.XModel, modelName))
                    throw new InvalidDataException($"ZBarrier '{name}' board {i} model '{modelName}' is not a real winning mounted owner.");
                return G_ModelIndex(modelName);
            }
            int standard = Model(L.ZBarrierBoard.pBoardModel);
            int alternate = Model(L.ZBarrierBoard.pAlternateBoardModel);
            int upgraded = Model(L.ZBarrierBoard.pUpgradedBoardModel);
            // Retail allocates 3*16+20=68 bytes, with next allocation start
            // aligned to 32 (+96). Blend(0,root,1,3,0) writes parent at +76,
            // inside that gap. Slot 3 is scratch, never an authored animation.
            // Preserve the exact root count. Pose traversal needs separate
            // retail verification before this owner is used by live barriers.
            var anims = new T6XAnims(treeName, 3, storageEntries: 4);
            anims.Blend(0, "root", 1, 3, 0);
            void Leaf(uint index, int field)
            {
                uint pointer = memory.U32(board + (uint)field);
                if (pointer == 0) return;
                string animation = memory.CString(pointer);
                if (animation.Length == 0) return;
                var parts = Database.Find(XAssetType.XAnimParts, animation);
                if (parts == null || Database.IsDefault(XAssetType.XAnimParts, animation))
                    throw new InvalidDataException($"ZBarrier '{name}' board {i} requires real animation '{animation}'.");
                Database.FindXAssetHeader(XAssetType.XAnimParts, animation);
                var zone = Database.Zone(parts.DefiningZone)
                    ?? throw new InvalidDataException($"ZBarrier animation '{animation}' defining zone is retired.");
                anims.Create(index, T6XAnimZoneParts.Create(zone, parts.Header, ZBarrierAnimString, false));
            }
            Leaf(1, L.ZBarrierBoard.pTearAnim);
            Leaf(2, L.ZBarrierBoard.pBoardAnim);
            boards[i] = new(standard, alternate, upgraded, new T6XAnimTree(anims, zBarrierAnimPool_));
        }
        var type = new ZBarrierTypePreload(name, definition, asset.DefiningZone,
            (byte)(levelZBarrierTypes_.Count + 1), boards);
        zBarrierTypes_.Add(name, type);
        levelZBarrierTypes_.Add(type);
    }

    void RetireZBarrierPreloads()
    {
        RetireZBarrierEntities();
        foreach (var type in zBarrierTypes_.Values)
            foreach (var board in type.Boards) board.Tree.XAnimFreeTree();
        levelZBarrierTypes_.Clear();
        zBarrierTypes_.Clear();
        foreach (uint handle in zBarrierAnimStrings_.Values) sl.SL_RemoveRefToString(handle);
        zBarrierAnimStrings_.Clear();
        zBarrierAnimPool_ = null;
    }
}
