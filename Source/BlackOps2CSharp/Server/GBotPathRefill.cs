using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    int pathLookaheadIterations = 1;
    void RegisterBotRefillDvars()
    {
        // G_RegisterDvars, authenticated server data00ad1af4=300,
        // 00aba2a8=1000 and immediate44800000=1024.
        if (Dvar("ai_pathNegotiationOverlapCost") is null)
            Dvars.Dvar_RegisterFloat("ai_pathNegotiationOverlapCost"u8, 300f, 0f, 1000f, 0x2080, "");
        if (Dvar("ai_pathChokePointCost") is null)
            Dvars.Dvar_RegisterFloat("ai_pathChokePointCost"u8, 1024f, 0f, float.MaxValue, 0x2080, "");
        if (Dvar("ai_useBetterLookahead") is null)
            Dvars.Dvar_RegisterBool("ai_useBetterLookahead"u8, false, 0x4080, "");
    }
    T6BotRoute.Node BotRefillGraphNode(int index)
    {
        XMemory zone = Database.Memory;
        uint node = PathNodeAt(PathNodes, index);
        return new(BotNodePosition(node), zone.I32(node), zone.U32(node + 4), zone.U16(node + 14),
            zone.U16(node + 8), NodeString(node, L.pathnode_constant_t.script_noteworthy) == "nopatrol",
            zone.U32(node + 0x4c), zone.U32(node + 0x58), zone.U16(node + 0x3c), zone.I16(node + 0x68));
    }

    int BotRefillNodeOwner(uint node)
    {
        XMemory zone = Database.Memory;
        ushort handle = zone.U16(node + 0x44);
        if (handle == 0)
            for (uint offset = 0x38; offset <= 0x3a; offset += 2)
            {
                int overlap = zone.I16(node + offset);
                if (overlap < 0) break;
                handle = zone.U16(PathNodeAt(PathNodes, overlap) + 0x44);
                if (handle != 0) break;
            }
        if (handle == 0) return -1;
        if (handle > SentientCount) throw Trap(0x007ba820, "Path_GetNodeOwner: sentient handle outside source pool");
        uint sentient = T6GameMemory.SentientsAddress + (uint)((handle - 1) * SentientSize);
        return mem.I32(mem.U32(sentient) + GE.s_number);
    }

    bool BotRefillPath(uint record, Vector3 origin) => Path_RefillPath(record + 0xb8, origin);

    // Shared path_t owner: actors and bots retain their actual record address.
    bool Path_RefillPath(uint path, Vector3 origin)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        uint flags = unchecked((uint)T6BotPath.I(p, T6BotPath.Flags));
        // Generated length is unknown until the genuine randomized search.
        // Flag0x100 without0x80 selects MinNodes2; its transfer can read an
        // unowned preceding point. Refuse the unresolved domain before even
        // nearest-node work, constructor RNG or shared path publication.
        if ((flags & 0x40000) == 0 && T6BotPath.F(p, T6BotPath.Amount) != 0 &&
            (flags & 0x100) != 0 && (flags & 0x80) == 0)
            throw Trap(0x00900730, "Path_RefillPath: nonzero MinNodes2 transfer preceding point ownership is not ported");
        int owner = mem.I32(path + 0x408), team = mem.I32(path + 0x3dc);
        float radius = mem.F32(path + 0x40c), height = mem.F32(path + 0x410);
        uint typeFlags = (flags & 0x20000) != 0 ? 0x100000u : (flags & 0x10000) << 5;
        uint Nearest(Vector3 position) => Path_NearestNodeNotCrossPlanes([position.X, position.Y, position.Z],
            new PathSortEntry[64], 0xfffffffeu, 192f, null, out _, 64, true, owner, radius, height, typeFlags);
        Vector3 goal = T6BotPath.V(p, T6BotPath.FinalGoal);
        uint endNode = Nearest(goal);
        if (endNode == 0) return false;
        uint startNode = Nearest(origin);
        if (startNode == 0) return false;
        int start = (int)((startNode - PathNodes) / L.pathnode_t.Size), end = (int)((endNode - PathNodes) / L.pathnode_t.Size);
        XMemory zone = Database.Memory;
        Vector3 endpointDelta = BotNodePosition(endNode) - origin;
        float endpointSquared = endpointDelta.Y * endpointDelta.Y + endpointDelta.X * endpointDelta.X + endpointDelta.Z * endpointDelta.Z;
        int randomPercent = endpointSquared <= 262144f ? 0 : mem.I32(path + 0x404);
        var profile = Path_FindProfile(owner, owner, randomPercent, (flags & 0x800) != 0,
            false, (flags & 0x10) != 0);
        T6PathRoute.Node NodeAt(int index)
        {
            uint node = PathNodeAt(PathNodes, index);
            return new(BotRefillGraphNode(index), zone.I16(node + 0x6e), zone.F32(node + 0x34),
                zone.U16(node + 0x6a), BotRefillNodeOwner(node));
        }
        T6BotRoute.Link LinkAt(int index, int offset)
        {
            uint links = zone.U32(PathNodeAt(PathNodes, index) + 0x40);
            if (links == 0) throw new InvalidDataException("Active path links have no loaded storage");
            uint link = links + (uint)(offset * L.pathlink_s.Size);
            return new(zone.U16(link + 4), zone.F32(link), zone.U8(link + 8), zone.U8(link + 9 + (uint)team));
        }
        int[]? parent = T6PathRoute.Search(PathStaticNodeCount, start, end, origin, goal, flags, profile, NodeAt, LinkAt);
        if (parent == null) return false;
        if ((flags & 0x40000) == 0 && (SessionModeStateForPmove & 0x10) == 0)
            T6BotRoute.Smooth(parent, start, end, team, BotRefillGraphNode, LinkAt, BotNodesSmoothIndices);
        return Path_GeneratePath(path, origin, goal, start, end, parent, profile.Hints, profile.Links,
            (flags & 0x800) != 0, radius, height);
    }

    void BotTransferLookahead(uint record, Vector3 origin) => Path_TransferLookahead(record + 0xb8, origin);

    void Path_TransferLookahead(uint path, Vector3 origin)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        var transfer = T6BotPath.TransferDecision(p, origin);
        if (transfer.Crossing) { Path_UpdateLookahead(path, origin, 0, 1, 1, 1); return; }
        T6BotPath.SetDirection(p, origin, T6BotPath.V(p, T6BotPath.CurrentPoint), T6BotPath.S(p, T6BotPath.Length) - 1, 0);
        T6BotPath.S(p, 0x38a, -1);
        if (DvarBool("ai_useBetterLookahead") && (SessionModeStateForPmove & 0x10) == 0) pathLookaheadIterations = 3;
        for (int i = 0; i < pathLookaheadIterations; ++i) Path_UpdateLookahead(path, origin, 0, transfer.Trim ? 1 : 0, 1, 1);
        if (transfer.Trim && (T6BotPath.I(p, T6BotPath.Flags) & 2) == 0 && T6BotPath.F(p, T6BotPath.Amount) > transfer.ClosestArea)
            T6BotPath.F(p, T6BotPath.Amount, Math.Max(transfer.ClosestArea, 64f));
    }
}
