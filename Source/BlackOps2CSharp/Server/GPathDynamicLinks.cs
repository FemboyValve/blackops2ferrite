using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// pathnode.cpp: dynamic pathnode link-override map (g_pathnode_resized_links_map).
// Retail addresses:
//   - t6mp 004eef90 / server 007b4840: pathnode_resized_links_get
//   - t6mp 00664650 / server 007b49b0: pathnode_resized_links_add
//   - t6mp 005745c0 / server 007b4b00: pathnode_resized_links_remove
//   - t6mp 005d5c00 / server 007b4950: Path_AreNodesLinked
//   - server 007b47b0 / 007b4750: init_pathnode_resized_links / destroy_pathnode_resized_links
//
// Each node touched by linknodes / unlinknodes / nodesarelinked receives a pathnode_resized_links_t record that
// snapshots its authored Links pointer and totalLinkCount, allocates a mutable copy of its pathlink_s array in
// zone memory (clearing disconnectCount on the original links), and repoints node->constant.Links at the copy.
// Because pathnode_t.constant.Links, constant.totalLinkCount, and dynamic.wLinkCount are updated in place in
// Database.Memory, Path_FindPath, Path_DisconnectPathsForEntity, Path_ConnectPathsForEntity, and all other
// graph consumers observe the dynamic overrides directly.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint PathDynamicLinksRegion = 0xf100_0000u;
    const uint PathDynamicLinksRegionSize = 0x0020_0000u; // 2 MiB (131,072 pathlink_s entries)

    sealed class PathnodeResizedLinks
    {
        public uint Node;
        public uint OriginalLinks;
        public int OriginalLinkCount;
        public uint NewLinks;
        public int NewLinkCount;
    }

    sealed class PathDynamicLinksArena
    {
        public bool Mapped;
        public uint Cursor;
        public readonly Dictionary<uint, PathnodeResizedLinks> Map = new();
        public readonly Dictionary<int, Stack<uint>> FreeByCount = new();

        public uint Alloc(XMemory zone, int linkCount)
        {
            if (linkCount <= 0)
                return 0u;
            int bytes = linkCount * L.pathlink_s.Size;
            if (FreeByCount.TryGetValue(linkCount, out Stack<uint>? free) && free.Count > 0)
            {
                uint reused = free.Pop();
                zone.Span(reused, bytes).Clear();
                return reused;
            }
            if (!Mapped)
            {
                zone.Map(PathDynamicLinksRegion, PathDynamicLinksRegionSize, "pathnode resized links");
                Mapped = true;
            }
            uint byteCount = (uint)bytes;
            if ((ulong)Cursor + byteCount > PathDynamicLinksRegionSize)
                throw new InvalidOperationException($"pathnode resized links arena exhausted ({Cursor}+{byteCount} > {PathDynamicLinksRegionSize})");
            uint addr = PathDynamicLinksRegion + Cursor;
            Cursor += byteCount;
            return addr;
        }

        public void Free(uint addr, int linkCount)
        {
            if (addr == 0u || linkCount <= 0)
                return;
            if (!FreeByCount.TryGetValue(linkCount, out Stack<uint>? free))
            {
                free = new Stack<uint>();
                FreeByCount[linkCount] = free;
            }
            free.Push(addr);
        }

        public void Reset(XMemory zone, bool restoreOriginal, bool unmap)
        {
            if (restoreOriginal)
            {
                foreach (PathnodeResizedLinks entry in Map.Values)
                {
                    uint node = entry.Node;
                    zone.W32(node + (uint)L.pathnode_constant_t.Links, entry.OriginalLinks);
                    BinaryPrimitives.WriteUInt16LittleEndian(zone.Span(node + (uint)L.pathnode_constant_t.totalLinkCount, 2), (ushort)entry.OriginalLinkCount);
                    BinaryPrimitives.WriteInt16LittleEndian(zone.Span(node + PN_wLinkCount, 2), (short)entry.OriginalLinkCount);
                }
            }
            Map.Clear();
            FreeByCount.Clear();
            if (Mapped)
            {
                if (unmap)
                {
                    zone.Unmap(PathDynamicLinksRegion);
                    Mapped = false;
                }
                else if (Cursor > 0)
                {
                    zone.Span(PathDynamicLinksRegion, (int)Cursor).Clear();
                }
            }
            Cursor = 0;
        }
    }

    static readonly ConditionalWeakTable<XMemory, PathDynamicLinksArena> s_pathDynamicLinksArenas = new();

    PathDynamicLinksArena GetPathDynamicLinksArena() => s_pathDynamicLinksArenas.GetOrCreateValue(Database.Memory);

    // ===== server 007b47b0 / 007b4750: init_pathnode_resized_links / destroy_pathnode_resized_links =====
    // Clears the dynamic link-override map; when restoreOriginal is true, restores each resized node's
    // constant.Links, constant.totalLinkCount, and dynamic.wLinkCount to its authored zone values.
    internal void Path_InitResizedLinks(bool restart, bool unmap = false)
    {
        if (s_pathDynamicLinksArenas.TryGetValue(Database.Memory, out PathDynamicLinksArena? arena))
            arena.Reset(Database.Memory, restoreOriginal: restart, unmap: unmap);
    }

    // ===== t6mp 004eef90 / server 007b4840: pathnode_resized_links_get(node) =====
    // Returns the node's resized-links record, creating one on first access by copying its authored link array
    // into mutable zone storage, clearing disconnectCount (+6) on the original links, and repointing node+0x40.
    PathnodeResizedLinks Path_ResizedLinksGet(uint node)
    {
        XMemory zone = Database.Memory;
        PathDynamicLinksArena arena = GetPathDynamicLinksArena();
        if (arena.Map.TryGetValue(node, out PathnodeResizedLinks? existing))
            return existing;

        uint originalLinks = zone.U32(node + (uint)L.pathnode_constant_t.Links);
        int originalCount = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
        uint newLinks = originalCount == 0 ? 0u : arena.Alloc(zone, originalCount);

        if (originalCount != 0)
        {
            for (int i = 0; i < originalCount; ++i)
            {
                uint offset = (uint)(i * L.pathlink_s.Size);
                zone.Copy(newLinks + offset, originalLinks + offset, L.pathlink_s.Size);
                zone.Span(originalLinks + offset + (uint)L.pathlink_s.disconnectCount, 1)[0] = 0;
            }
        }

        zone.W32(node + (uint)L.pathnode_constant_t.Links, newLinks);

        var entry = new PathnodeResizedLinks
        {
            Node = node,
            OriginalLinks = originalLinks,
            OriginalLinkCount = originalCount,
            NewLinks = newLinks,
            NewLinkCount = originalCount,
        };
        arena.Map[node] = entry;
        return entry;
    }

    // ===== t6mp 005d5c00 / server 007b4950: Path_AreNodesLinked(nodeFrom, nodeTo) =====
    internal int Path_AreNodesLinked(uint nodeFrom, uint nodeTo)
    {
        XMemory zone = Database.Memory;
        PathnodeResizedLinks entry = Path_ResizedLinksGet(nodeFrom);
        ushort targetNum = (ushort)((nodeTo - PathNodes) / (uint)L.pathnode_t.Size);
        for (int i = 0; i < entry.NewLinkCount; ++i)
        {
            uint link = entry.NewLinks + (uint)(i * L.pathlink_s.Size);
            if (zone.U16(link + (uint)L.pathlink_s.nodeNum) == targetNum)
                return 1;
        }
        return 0;
    }

    // ===== t6mp 00664650 / server 007b49b0: pathnode_resized_links_add(nodeFrom, nodeTo) =====
    // Prepends a new live link at index 0 (flags |= 4, and |= 8 if both nodes have spawnflags 0x100000),
    // copies existing links behind it, and increments dynamic.wLinkCount and constant.totalLinkCount.
    internal void Path_ResizedLinksAdd(uint nodeFrom, uint nodeTo)
    {
        XMemory zone = Database.Memory;
        PathDynamicLinksArena arena = GetPathDynamicLinksArena();
        PathnodeResizedLinks entry = Path_ResizedLinksGet(nodeFrom);
        int oldCount = entry.NewLinkCount;
        ushort targetNum = (ushort)((nodeTo - PathNodes) / (uint)L.pathnode_t.Size);

        for (int i = 0; i < oldCount; ++i)
        {
            uint link = entry.NewLinks + (uint)(i * L.pathlink_s.Size);
            if (zone.U16(link + (uint)L.pathlink_s.nodeNum) == targetNum)
                return;
        }

        int newCount = oldCount + 1;
        uint newLinks = arena.Alloc(zone, newCount);
        zone.Span(newLinks, newCount * L.pathlink_s.Size).Clear();

        uint fromOrigin = nodeFrom + (uint)L.pathnode_constant_t.vOrigin;
        uint toOrigin = nodeTo + (uint)L.pathnode_constant_t.vOrigin;
        float dx = zone.F32(fromOrigin) - zone.F32(toOrigin);
        float dy = zone.F32(fromOrigin + 4) - zone.F32(toOrigin + 4);
        float dz = zone.F32(fromOrigin + 8) - zone.F32(toOrigin + 8);
        float dist = MathF.Sqrt(dy * dy + dx * dx + dz * dz);

        BinaryPrimitives.WriteSingleLittleEndian(zone.Span(newLinks + (uint)L.pathlink_s.fDist, 4), dist);
        BinaryPrimitives.WriteUInt16LittleEndian(zone.Span(newLinks + (uint)L.pathlink_s.nodeNum, 2), targetNum);
        byte flags = 4;
        if ((zone.U32(nodeFrom + (uint)L.pathnode_constant_t.spawnflags) & 0x100000u) != 0 &&
            (zone.U32(nodeTo + (uint)L.pathnode_constant_t.spawnflags) & 0x100000u) != 0)
            flags |= 8;
        zone.Span(newLinks + (uint)L.pathlink_s.flags, 1)[0] = flags;

        if (oldCount > 0)
            zone.Copy(newLinks + (uint)L.pathlink_s.Size, entry.NewLinks, oldCount * L.pathlink_s.Size);

        short liveCount = (short)(zone.I16(nodeFrom + PN_wLinkCount) + 1);
        BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodeFrom + PN_wLinkCount, 2), liveCount);
        zone.W32(nodeFrom + (uint)L.pathnode_constant_t.Links, newLinks);
        BinaryPrimitives.WriteUInt16LittleEndian(zone.Span(nodeFrom + (uint)L.pathnode_constant_t.totalLinkCount, 2), (ushort)newCount);

        arena.Free(entry.NewLinks, oldCount);
        entry.NewLinks = newLinks;
        entry.NewLinkCount = newCount;
    }

    // ===== t6mp 005745c0 / server 007b4b00: pathnode_resized_links_remove(nodeFrom, nodeTo) =====
    // Removes the matching link from nodeFrom's link array and decrements dynamic.wLinkCount if the
    // removed link was among the live links (index < wLinkCount).
    internal void Path_ResizedLinksRemove(uint nodeFrom, uint nodeTo)
    {
        XMemory zone = Database.Memory;
        PathDynamicLinksArena arena = GetPathDynamicLinksArena();
        PathnodeResizedLinks entry = Path_ResizedLinksGet(nodeFrom);
        int oldCount = entry.NewLinkCount;
        ushort targetNum = (ushort)((nodeTo - PathNodes) / (uint)L.pathnode_t.Size);

        int foundIndex = -1;
        for (int i = 0; i < oldCount; ++i)
        {
            uint link = entry.NewLinks + (uint)(i * L.pathlink_s.Size);
            if (zone.U16(link + (uint)L.pathlink_s.nodeNum) == targetNum)
            {
                foundIndex = i;
                break;
            }
        }
        if (foundIndex < 0)
            return;

        int newCount = oldCount - 1;
        uint newLinks = newCount == 0 ? 0u : arena.Alloc(zone, newCount);

        int dst = 0;
        for (int i = 0; i < oldCount; ++i)
        {
            if (i == foundIndex)
                continue;
            zone.Copy(
                newLinks + (uint)(dst * L.pathlink_s.Size),
                entry.NewLinks + (uint)(i * L.pathlink_s.Size),
                L.pathlink_s.Size);
            ++dst;
        }

        short liveCount = zone.I16(nodeFrom + PN_wLinkCount);
        zone.W32(nodeFrom + (uint)L.pathnode_constant_t.Links, newLinks);
        BinaryPrimitives.WriteUInt16LittleEndian(zone.Span(nodeFrom + (uint)L.pathnode_constant_t.totalLinkCount, 2), (ushort)newCount);
        if (foundIndex < liveCount)
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(nodeFrom + PN_wLinkCount, 2), (short)(liveCount - 1));

        arena.Free(entry.NewLinks, oldCount);
        entry.NewLinks = newLinks;
        entry.NewLinkCount = newCount;
    }
}
