using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content.Loader;

namespace T6.Game;

// Actual ZM callers and 008ff290 consume these thirteen words in this order.
// Boolean policy fields are native int words, not managed one-byte bools.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PathFindInput
{
    internal uint Path, StartPosition, GoalPosition, NodeFrom, NodeTo;
    internal int AllowNegotiationLinks, AllowNegotiationHints, UseChokePoints, IgnoreBadPlaces;
    internal int SearchEntity, Team;
    internal float Radius, Height;
}

internal sealed partial class T6ServerGame
{
    // Genuine AStar attempted-goal global. Actor_HandleInvalidPath consumes it.
    Vector3 pathAttemptGoalPos;

    internal bool Path_CheckFromAndToNodes(ref PathFindInput input)
    {
        uint flags = mem.U32(input.Path + 0x3d0);
        uint typeFlags = (flags & 0x20000) != 0 ? 0x100000u : (flags & 0x10000) << 5;
        uint Nearest(uint position, int owner, float radius, float height)
        {
            float[] origin = ReadVec(position);
            uint node = Path_NearestNodeNotCrossPlanes(origin, new PathSortEntry[64], 0xfffffffeu,
                192f, null, out _, 64, true, owner, radius, height, typeFlags);
            if (node == 0 && EngineNavigation is { IsAvailable: true } engineNav &&
                engineNav.TryProjectToSurface(new Vector3(origin[0], origin[1], origin[2]), out Vector3 snapped))
            {
                node = Path_NearestNodeNotCrossPlanes([snapped.X, snapped.Y, snapped.Z], new PathSortEntry[64], 0xfffffffeu,
                    192f, null, out _, 64, true, owner, radius, height, typeFlags);
            }
            return node;
        }
        // TO is resolved and retained even if the subsequent FROM lookup fails.
        if (input.NodeTo == 0)
        {
            input.NodeTo = Nearest(input.GoalPosition, input.SearchEntity, input.Radius, input.Height);
            if (input.NodeTo == 0) return false;
        }
        if (input.NodeFrom == 0)
        {
            input.NodeFrom = Nearest(input.StartPosition, input.SearchEntity, input.Radius, input.Height);
            if (input.NodeFrom == 0) return false;
        }
        return true;
    }

    // Whole initial query ZM0061a9c0 -> 00418f70 -> 008ffe60 -> 00900e00.
    // This does not initialize an actor path or implement Actor_FindPath.
    internal bool Path_FindPath(ref PathFindInput input)
    {
        uint flags = mem.U32(input.Path + 0x3d0);
        if ((flags & 0x10000) != 0)
            throw Trap(0x00900e00, "Path_FindPath: flying generation requires the real helicopter-height owner");
        if (input.Team is < 0 or > 4 || input.SearchEntity is < 0 or > 1023)
            throw Trap(0x008ffe60, "Path_FindPath: search team/entity outside native link and entity owners");
        if (input.NodeFrom != 0) PathFindNodeIndex(input.NodeFrom);
        if (input.NodeTo != 0) PathFindNodeIndex(input.NodeTo);
        if (!Path_CheckFromAndToNodes(ref input)) return false;
        int start = PathFindNodeIndex(input.NodeFrom), end = PathFindNodeIndex(input.NodeTo);
        Vector3 origin = BotVector(input.StartPosition), goal = BotVector(input.GoalPosition);
        Vector3 delta = BotNodePosition(input.NodeTo) - origin;
        float squared = (delta.Y * delta.Y + delta.X * delta.X) + delta.Z * delta.Z;
        int randomPercent = squared <= 262144f ? 0 : mem.I32(input.Path + 0x404);
        var profile = Path_FindProfile(input.SearchEntity, mem.I32(input.Path + 0x408), randomPercent,
            input.UseChokePoints != 0, input.AllowNegotiationHints != 0, input.AllowNegotiationLinks != 0);
        pathAttemptGoalPos = goal;
        XMemory zone = Database.Memory;
        T6PathRoute.Node NodeAt(int index)
        {
            uint node = PathNodeAt(PathNodes, index);
            return new(BotRefillGraphNode(index), zone.I16(node + 0x6e), zone.F32(node + 0x34),
                zone.U16(node + 0x6a), BotRefillNodeOwner(node));
        }
        int team = input.Team;
        T6BotRoute.Link LinkAt(int index, int offset)
        {
            uint links = zone.U32(PathNodeAt(PathNodes, index) + 0x40);
            if (links == 0) throw new InvalidDataException("Active path links have no loaded storage");
            uint link = links + (uint)(offset * L.pathlink_s.Size);
            return new(zone.U16(link + 4), zone.F32(link), zone.U8(link + 8), zone.U8(link + 9 + (uint)team));
        }
        // The actual initial caller passes ignoreBadPlaces=0 to AStar. Its
        // similarly named input word is deliberately not read by this owner.
        int[]? parent = T6PathRoute.Search(PathStaticNodeCount, start, end, origin, goal, flags, profile, NodeAt, LinkAt);
        return parent != null && Path_GeneratePath(input.Path, origin, goal, start, end, parent,
            profile.Hints, profile.Links, input.UseChokePoints != 0, input.Radius, input.Height);
    }

    int PathFindNodeIndex(uint node)
    {
        if (node < PathNodes || (node - PathNodes) % L.pathnode_t.Size != 0 ||
            (node - PathNodes) / L.pathnode_t.Size >= PathStaticNodeCount)
            throw Trap(0x008ffe60, "Path_FindPath: explicit node is outside the actual loaded graph");
        return (int)((node - PathNodes) / L.pathnode_t.Size);
    }

    T6PathRoute.Profile Path_FindProfile(int searchEntity, int pathOwner, int randomPercent,
        bool choke, bool hints, bool links)
    {
        float[] randomCosts = new float[4], chokeCosts = new float[4];
        if (randomPercent != 0)
            for (int i = 0; i < 4; ++i) randomCosts[i] = (GameRand() % randomPercent) * BitConverter.Int32BitsToSingle(0x40a3d70a);
        if (choke)
        {
            int bits = GameRand() & ~(1 << (GameRand() % 4));
            float cost = DvarFloat("ai_pathChokePointCost");
            for (int i = 0; i < 4; ++i) if ((bits & (1 << i)) != 0) chokeCosts[i] = cost;
        }
        bool noPatrolAllowed = false, bigDog = false;
        if (searchEntity < 1022)
        {
            uint sentient = mem.U32(T6GameMemory.Ent(searchEntity) + GL.gentity_t.sentient);
            noPatrolAllowed = sentient != 0 && mem.I32(sentient + 12) is 0 or 3;
        }
        if (pathOwner is >= 0 and < 1022)
        {
            uint actor = mem.U32(T6GameMemory.Ent(pathOwner) + GL.gentity_t.actor);
            bigDog = actor != 0 && mem.I32(actor + 12) == 1;
        }
        return new(searchEntity, noPatrolAllowed, bigDog, hints, links,
            DvarFloat("ai_pathNegotiationOverlapCost"), randomCosts, chokeCosts);
    }

    // Shared original ZM00900e00 generated-path transaction. Refills retain
    // their real input/profile; initial searches never fabricate a prior path.
    bool Path_GeneratePath(uint path, Vector3 origin, Vector3 goal, int start, int end,
        int[] parent, bool hints, bool links, bool choke, float radius, float height)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        uint flags = mem.U32(path + 0x3d0);
        if ((flags & 0x40000) != 0)
        {
            mem.I32(path + 0x380) = 0;
            return start != end;
        }
        if ((flags & 0x10000) != 0)
            throw Trap(0x00900e00, "Path_GeneratePath: flying generation requires the real helicopter-height owner");
        T6BotPath.AddTrimmedAmount(p, origin);
        T6BotPath.V(p, 0, goal);
        T6BotPath.I(p, 24, goal.X == BotNodePosition(PathNodeAt(PathNodes, end)).X &&
            goal.Y == BotNodePosition(PathNodeAt(PathNodes, end)).Y ? end : -1);
        T6BotPath.I(p, T6BotPath.Flags, 0);
        T6BotPath.V(p, T6BotPath.Start, origin);
        if (T6BotPath.S(p, T6BotPath.Length) == 0 || T6BotPath.V(p, T6BotPath.FinalGoal) != goal)
        {
            T6BotPath.I(p, 0x3f0, 0);
            T6BotPath.V(p, T6BotPath.FinalGoal, goal);
        }
        // Original first endpoint write precedes Path_Clear; it does not change
        // the negotiated point at its strictly positive index.
        Path_Clear(path);
        T6BotPath.S(p, 0x384, 0);
        for (int current = end; current != start; current = parent[current])
        {
            T6BotRoute.Node node = BotRefillGraphNode(current), prior = BotRefillGraphNode(parent[current]);
            if (prior.Type == 17 && node.Type == 18 && prior.Target == node.TargetName)
            {
                bool isHint = (prior.SpawnFlags & 0x3c00000) != 0;
                if (isHint ? !hints : !links) return false;
            }
        }
        var route = T6BotRoute.Generate(parent, start, end, goal, BotRefillGraphNode);
        int length = route.Points.Length;
        for (int i = 0; i < length; ++i)
        {
            T6BotPath.V(p, i * 28, route.Points[i].Position);
            T6BotPath.I(p, i * 28 + 24, route.Points[i].Node);
        }
        T6BotPath.S(p, T6BotPath.Negotiation, route.Negotiation);
        if (route.Negotiation > 0)
        {
            XMemory zone = Database.Memory;
            uint node = PathNodeAt(PathNodes, route.Points[route.Negotiation].Node);
            BitConverter.TryWriteBytes(zone.Span(node + 0x6e, 2), unchecked((short)(zone.I16(node + 0x6e) + 1)));
        }
        T6BotPath.F(p, (length - 1) * 28 + 12, 0); T6BotPath.F(p, (length - 1) * 28 + 16, 0); T6BotPath.F(p, (length - 1) * 28 + 20, 0);
        T6BotPath.V(p, T6BotPath.CurrentPoint, T6BotPath.V(p, (length - 1) * 28));
        for (int i = 0; i < length - 1; ++i)
        {
            Vector3 delta = T6BotPath.V(p, i * 28) - T6BotPath.V(p, (i + 1) * 28);
            float distance = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y), inverse = 1f / distance;
            T6BotPath.F(p, i * 28 + 12, delta.X * inverse); T6BotPath.F(p, i * 28 + 16, delta.Y * inverse);
            T6BotPath.F(p, i * 28 + 20, distance);
        }
        T6BotPath.F(p, T6BotPath.CurrentLength, length > 1 ? T6BotPath.F(p, (length - 2) * 28 + 20) : 0);
        T6BotPath.S(p, T6BotPath.Length, length); T6BotPath.S(p, T6BotPath.OriginalLength, length);
        T6BotPath.I(p, T6BotPath.Flags, (int)((flags & 0xb0000) | (route.Truncated ? 4u : 0) |
            (links ? 0x10u : 0) | (choke ? 0x800u : 0)));
        mem.F32(path + 0x40c) = radius; mem.F32(path + 0x410) = height;
        mem.I32(path + 0x3d4) = level_time;
        if (T6BotPath.F(p, T6BotPath.Amount) == 0) return true;
        if ((flags & 0x380) == 0) { Path_TransferLookahead(path, origin); return true; }
        T6BotPath.I(p, T6BotPath.MinNodes, 0);
        if ((flags & 0x80) == 0)
        {
            T6BotPath.F(p, T6BotPath.Amount, BitConverter.Int32BitsToSingle(1166016512));
            if ((flags & 0x100) != 0) T6BotPath.I(p, T6BotPath.MinNodes, 2);
        }
        else T6BotPath.F(p, T6BotPath.Amount, BitConverter.Int32BitsToSingle(1191182336));
        T6BotPath.V(p, T6BotPath.Direction, Vector3.Zero);
        Path_UpdateLookahead(path, origin, 0, 0, 1, 0);
        T6BotPath.I(p, T6BotPath.MinNodes, 0);
        return true;
    }
}
