using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterBotPathQueries()
    {
        RegisterTargetRegistry();
        Fn(0x005a0b50, g => g.Scr_BotNodesInRadius(false));
        Fn(0x006c47b0, g => g.Scr_BotNodesInRadius(true));
        Fn(0x006cd160, g => AddBool(g.inst, g.BotNodesVisible(g.BotParameterNode(0), g.BotParameterNode(1))));
        Fn(0x00614ed0, g => AddBool(g.inst, g.BotNodesCanPath(g.BotParameterNode(0), g.BotParameterNode(1))));
        Fn(0x0043f8b0, g => g.Scr_BotVisibleNodes());
        Fn(0x0048f960, g => g.Scr_BotFindPath(visibleNode: true));
        Fn(0x005dddb0, g => g.Scr_BotFindPath(visibleNode: false));
        Fn(0x004e1dc0, g =>
        {
            uint node = g.BotParameterNode(0);
            int team = g.Scr_GetTeam(1);
            AddBool(g.inst, team is not (1 or 2) || g.Database.Memory.I32(node + (uint)L.pathnode_t.dynamic + 8 + (uint)(team * 4)) <= 0);
        });
        Method(0x004780a0, (g, e) => g.Scr_BotDangerousNode(e, false));
        Method(0x005417c0, (g, e) => g.Scr_BotDangerousNode(e, true));
        Fn(0x00847da0, g =>
        {
            bool filter = GscVm.Scr_GetNumParam(g.inst) != 0 && g.ScriptStringText(GscVm.Scr_GetConstString(g.inst, 0)) != "all";
            int team = filter ? g.Scr_GetTeam(0) : 1, count = 0;
            for (int slot = 0; slot < Math.Min(g.DvarInt("com_maxclients"), g.svs_clients.Length); ++slot)
            {
                uint client = g.mem.U32(T6GameMemory.Ent(slot) + GE.client);
                if (client != 0 && (!filter || g.mem.I32(client + GC.sess_cs + GL.clientState_s.team) == team)) ++count;
            }
            GscVm.Scr_AddInt(g.inst, count);
        });
        Method(0x0061ace0, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.weapFlags) & 0x1000000) != 0));
        // PlayerCmd_DeathStreakActive, source_part95:2669, validates a player then returns zero.
        Method(0x00821f30, (g, e) => { g.PlayerOfEntref(e); GscVm.Scr_AddInt(g.inst, 0); });
    }

    // GetNodesInRadius source_part61:2536. Retail client 0090f2b6 reads default height 512 at 00bcee64.
    void Scr_BotNodesInRadius(bool sorted)
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        float max = (float)GscVm.Scr_GetFloat(inst, 1), min = (float)GscVm.Scr_GetFloat(inst, 2);
        uint parameters = GscVm.Scr_GetNumParam(inst);
        float height = parameters > 3 ? (float)GscVm.Scr_GetFloat(inst, 3) : 512f;
        uint types = 0xfffffffe;
        if (parameters > 4)
        {
            string? name = ScriptStringText(GscVm.Scr_GetConstString(inst, 4));
            if (string.Equals(name, "Cover", StringComparison.OrdinalIgnoreCase)) types = 0x83dfc;
            else for (int i = 0; i < NodeTypeNames.Length; ++i)
                if (string.Equals(name, NodeTypeNames[i], StringComparison.OrdinalIgnoreCase)) { types = 1u << i; break; }
        }
        int limit = parameters > 5 ? Math.Clamp(GscVm.Scr_GetInt(inst, 5), 1, 256) : 256;
        PathSortEntry[] entries = new PathSortEntry[limit];
        int count = Path_NodesInCylinder(origin, default, false, max, height, entries, limit, types, 0);
        if (sorted)
        {
            Vector3 centre = new(origin[0], origin[1], origin[2]);
            for (int i = 0; i < count; ++i) entries[i].Metric = Vector3.DistanceSquared(centre, BotNodePosition(entries[i].Node));
            MsvcSort.Sort(entries.AsSpan(), 0, count, count, new PathSortLess(this));
        }
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < count; ++i)
        {
            uint node = entries[i].Node;
            Vector3 position = BotNodePosition(node);
            float x = position.X - origin[0], y = position.Y - origin[1];
            if ((min != 0 && x * x + y * y < min * min) || PathNodeLinkCount(node) == 0 || Database.Memory.I32(node) == 0) continue;
            Scr_AddNode((int)((node - PathNodes) / L.pathnode_t.Size));
            GscVm.Scr_AddArray(inst);
        }
    }

    // Path_NodesVisible and Path_NodesSmooth use the map's authored bit caches.
    bool BotNodesVisible(uint first, uint second)
    {
        int a = (int)((first - PathNodes) / L.pathnode_t.Size), b = (int)((second - PathNodes) / L.pathnode_t.Size);
        if (a == b) return true;
        int bit = PathNodesInUse * Math.Min(a, b) + Math.Max(a, b);
        uint cache = Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.pathVis);
        return cache != 0 && (Database.Memory.U8(cache + (uint)(bit >> 3)) & (1 << (bit & 7))) != 0;
    }

    bool BotNodesCanPath(uint first, uint second)
    {
        XMemory zone = Database.Memory;
        uint path = GameWorldMpPath(), cache = zone.U32(path + (uint)L.PathData.smoothCache);
        int original = zone.I32(path + (uint)L.PathData.originalNodeCount);
        int a = (int)((first - PathNodes) / L.pathnode_t.Size), b = (int)((second - PathNodes) / L.pathnode_t.Size);
        int bit = original * a + b;
        if (cache != 0 && a < original && b < original && (zone.U8(cache + (uint)(bit >> 3)) & (1 << (bit & 7))) != 0) return true;
        uint links = zone.U32(first + (uint)L.pathnode_constant_t.Links);
        for (int i = 0; links != 0 && i < zone.U16(first + (uint)L.pathnode_constant_t.totalLinkCount); ++i)
            if (zone.U16(links + (uint)(i * L.pathlink_s.Size) + (uint)L.pathlink_s.nodeNum) == b) return true;
        return false;
    }

    // Path_NodesSmooth004edd50 uses the directed authored cache only. A direct
    // link is not a smoothing certificate (the script can-path query differs).
    bool BotNodesSmoothIndices(int first, int second)
    {
        XMemory zone = Database.Memory;
        uint path = GameWorldMpPath(), cache = zone.U32(path + (uint)L.PathData.smoothCache);
        int original = zone.I32(path + (uint)L.PathData.originalNodeCount);
        if (cache == 0 || (uint)first >= original || (uint)second >= original) return false;
        int bit = checked(original * first + second);
        return (zone.U8(cache + (uint)(bit >> 3)) & (1 << (bit & 7))) != 0;
    }

    void Scr_BotVisibleNodes()
    {
        uint node = BotParameterNode(0);
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < PathNodesInUse; ++i)
        {
            uint candidate = PathNodeAt(PathNodes, i);
            if (candidate == node || Database.Memory.I32(candidate) == 0 || !BotNodesVisible(node, candidate)) continue;
            Scr_AddNode(i); GscVm.Scr_AddArray(inst);
        }
    }

    void Scr_BotDangerousNode(scr_entref_t reference, bool write)
    {
        if (reference.classnum != 2 || reference.entnum >= PathStaticNodeCount)
        { GscVm.Scr_Error(inst, (write ? "SetDangerous" : "IsDangerous") + " not called on pathnode", false); return; }
        int team = Scr_GetTeam(0), value = 0;
        uint node = PathNodeAt(PathNodes, reference.entnum), address = node + (uint)L.pathnode_t.dynamic + 0x14;
        if (team is >= 1 and <= 8)
        {
            int shift = (team - 1) * 4;
            uint mask = 0xfu << shift, old = Database.Memory.U32(address);
            value = unchecked((int)(old & mask)) >> shift;
            if (write)
            {
                value = Math.Clamp(value + (GscVm.Scr_GetInt(inst, 1) != 0 ? 1 : -1), 0, 15);
                Database.Memory.W32(address, (old & ~mask) | ((uint)value << shift));
            }
        }
        else if (write) GscVm.Scr_GetInt(inst, 1);
        if (!write) AddBool(inst, value > 0);
    }

    // Script queries share loaded directed links with Bot_Think. Path existence uses a
    // bounded graph traversal; native physical end-point and negotiation policies remain adapter limits.
    List<int>? BotQueryRoute(uint first, uint last, bool negotiationLinks, bool hints)
    {
        if (first == 0 || last == 0) return null;
        int start = (int)((first - PathNodes) / L.pathnode_t.Size), end = (int)((last - PathNodes) / L.pathnode_t.Size);
        int[] previous = new int[PathStaticNodeCount]; Array.Fill(previous, -1);
        Queue<int> open = new(); open.Enqueue(start); previous[start] = start;
        XMemory zone = Database.Memory;
        while (open.TryDequeue(out int current))
        {
            if (current == end) break;
            uint node = PathNodeAt(PathNodes, current), links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            for (int i = 0; links != 0 && i < zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount); ++i)
            {
                uint link = links + (uint)(i * L.pathlink_s.Size);
                int next = zone.U16(link + (uint)L.pathlink_s.nodeNum);
                if ((uint)next >= previous.Length || previous[next] >= 0 || zone.U8(link + (uint)L.pathlink_s.disconnectCount) != 0 ||
                    (zone.U8(link + (uint)L.pathlink_s.flags) & 0x10) != 0) continue;
                if (!negotiationLinks && zone.U8(link + (uint)L.pathlink_s.negotiationLink) != 0 &&
                    (!hints || (zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x3c00000) == 0)) continue;
                previous[next] = current; open.Enqueue(next);
            }
        }
        if (previous[end] < 0) return null;
        List<int> route = [];
        for (int at = end; ; at = previous[at]) { route.Add(at); if (at == start) break; }
        route.Reverse(); return route;
    }

    void Scr_BotFindPath(bool visibleNode)
    {
        Span<float> from = stackalloc float[3], to = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, from); GscVm.Scr_GetVector(inst, 1, to);
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count > 2 && GscVm.Scr_GetType(inst, 2) == 1) Scr_GetEntity(2);
        bool allowLinks = !visibleNode && (count < 4 || GscVm.Scr_GetInt(inst, 3) != 0);
        bool allowHints = visibleNode || count > 4 && GscVm.Scr_GetInt(inst, 4) != 0;
        uint first = BotNearestNode(new(from[0], from[1], from[2])), last = BotNearestNode(new(to[0], to[1], to[2]));
        List<int>? route = BotQueryRoute(first, last, allowLinks, allowHints);
        if (!visibleNode) { AddBool(inst, route != null); return; }
        if (route != null)
            for (int i = route.Count - 1; i >= 0; --i)
                if (BotNodesVisible(first, PathNodeAt(PathNodes, route[i]))) { Scr_AddNode(route[i]); return; }
        GscVm.Scr_AddUndefined(inst);
    }
}
