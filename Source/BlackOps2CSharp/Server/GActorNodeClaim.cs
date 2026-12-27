using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Admission-only shadow of the ordered ForceClaim closure. Every authored
    // cylinder query runs through the production owner before the caller writes
    // actors, sentients, nodes, notifications or incoming handles. Shadow state
    // is necessary: relinquishing the actor's claim changes subsequent clients.
    sealed class NodeClaimPreflight(T6ServerGame game)
    {
        readonly Dictionary<uint, uint> nodes = [];
        readonly Dictionary<uint, uint> sentients = [];
        readonly Dictionary<uint, short> overlaps = [];
        uint N(uint p) => nodes.TryGetValue(p, out uint v) ? v : game.Database.Memory.U32(p);
        int I(uint p) => unchecked((int)N(p));
        short C(uint p) => overlaps.TryGetValue(p, out short v) ? v : game.Database.Memory.I16(p);
        uint S(uint p) => sentients.TryGetValue(p, out uint v) ? v : game.mem.U32(p);
        uint Owner(uint n) => game.Sentient_NodeHandleOwner(unchecked((ushort)N(n + 0x44)));
        void Handle(uint n, uint s) => nodes[n + 0x44] = s == 0 ? 0 : (s - T6GameMemory.SentientsAddress) / SentientSize + 1;
        public uint Claim(uint s) => S(s + 0x64);
        IEnumerable<uint> Overlaps(uint n)
        {
            for (uint offset = 0x38; offset <= 0x3a; offset += 2)
            {
                short index = game.Database.Memory.I16(n + offset);
                if (index < 0) yield break;
                yield return PathNodeAt(game.PathNodes, index);
            }
        }
        void Relinquish(uint s, int delay)
        {
            uint n = Claim(s);
            sentients[s + 0x64] = 0;
            uint free = delay > 0 ? unchecked((uint)(game.level_time + delay)) : 0;
            uint owner = delay > 0 ? s : 0;
            nodes[n + 0x48] = free; Handle(n, owner);
            foreach (uint o in Overlaps(n))
            {
                short count = unchecked((short)(C(o + 0x6a) - 1));
                overlaps[o + 0x6a] = count;
                if (count != 0) continue;
                Handle(o, owner); nodes[o + 0x48] = free;
            }
        }
        void Invalid(uint n, int team, int duration)
        {
            uint owner = Owner(n);
            if (owner != 0 && game.mem.I32(owner + 4) == team)
            {
                if (Claim(owner) != 0) Relinquish(owner, 5000);
                Handle(n, 0);
            }
            nodes[n + 0x48 + unchecked((uint)(team * 4))] = unchecked((uint)(game.level_time + duration));
            if (C(n + 0x6a) != 0) return;
            nodes[n + 0x48] = 0;
            foreach (uint o in Overlaps(n))
            {
                if (C(o + 0x6a) != 0 || I(o + 0x48) >= int.MaxValue) continue;
                owner = Owner(o);
                if (owner != 0 && game.mem.I32(owner + 4) == team) Handle(o, 0);
                nodes[o + 0x48] = 0;
            }
        }
        void Ban(uint s)
        {
            if (unchecked(game.level_time - (int)S(s + 0x84)) < 0) return;
            uint n = Claim(s);
            sentients[s + 0x84] = unchecked((uint)(game.level_time + 0x992));
            var zone = game.Database.Memory;
            if (n == 0 || (zone.U32(n + 4) & 0x8000) == 0) return;
            var candidates = new PathSortEntry[64];
            float[] origin = [zone.F32(n + 0x18), zone.F32(n + 0x1c), zone.F32(n + 0x20)];
            int count = game.Path_NodesInCylinder(origin, default, false, 80f, 80f, candidates, 64, 0x83dfc, 0);
            float forwardX = zone.F32(n + 0x28), forwardY = zone.F32(n + 0x2c);
            int team = game.mem.I32(s + 4);
            for (int i = 0; i < count; ++i)
            {
                uint other = candidates[i].Node;
                if ((zone.U32(other + 4) & 0x8000) == 0 || I(other + 0x48) == int.MaxValue) continue;
                float x = origin[0] - zone.F32(other + 0x18), y = origin[1] - zone.F32(other + 0x1c);
                float length = MathF.Sqrt(y * y + x * x);
                float divisor = -length >= 0 ? 1f : length;
                float inverse = 1f / divisor;
                x *= inverse; y *= inverse;
                if (y * forwardY + x * forwardX > -.5f) continue;
                if (.5f > zone.F32(other + 0x2c) * y + zone.F32(other + 0x28) * x) continue;
                Invalid(other, team, 2500);
            }
        }
        void Take(uint n, uint s)
        {
            Handle(n, s); nodes[n + 0x48] = int.MaxValue;
            foreach (uint o in Overlaps(n))
            {
                Handle(o, 0); overlaps[o + 0x6a] = unchecked((short)(C(o + 0x6a) + 1));
                nodes[o + 0x48] = int.MaxValue;
            }
            sentients[s + 0x64] = n; sentients[s + 0x84] = 0;
            Ban(s);
        }
        public void Force(uint n, uint s)
        {
            uint old = Claim(s);
            if (old != 0 && old != n) Relinquish(s, 5000);
            uint owner = Owner(n);
            if (owner == s)
            {
                if (Claim(s) != n) Take(n, s);
                return;
            }
            if (owner != 0 && I(n + 0x48) == int.MaxValue) Invalid(n, game.mem.I32(owner + 4), 5000);
            foreach (uint o in Overlaps(n))
            {
                owner = Owner(o);
                if (owner != 0 && owner != s && I(o + 0x48) == int.MaxValue) Invalid(o, game.mem.I32(owner + 4), 5000);
            }
            if (I(n + 0x48) == int.MaxValue) return;
            Take(n, s);
        }
    }

    // Original ZM0045dcb0. COMISS/JBE admits unordered vertically;
    // COMISS/JB rejects unordered horizontally.
    bool Actor_PointNearNode(uint point, uint node)
    {
        var zone = Database.Memory;
        float z = mem.F32(point + 8) - zone.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = zone.F32(node + 0x18) - mem.F32(point);
        float y = zone.F32(node + 0x1c) - mem.F32(point + 4);
        return 225f >= y * y + x * x;
    }

    // Whole ZM008f9f50, including genuine Path_Clear/ref retirement.
    void Actor_CheckClearNodeClaimCloseEnt(uint actor)
    {
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);
        ushort close = mem.U16(actor + 0x9b0);
        if (node == 0 || close == 0) return;
        uint point = T6GameMemory.Ent(close - 1) + GE.r_currentOrigin;
        if (!Actor_PointNearNode(point, node) || !Actor_HasPath(actor)) return;
        var zone = Database.Memory;
        float z = mem.F32(actor + 0x8d8) - zone.F32(node + 0x20);
        if (z * z > 6400f) return;
        float x = zone.F32(node + 0x18) - mem.F32(actor + 0x8d0);
        float y = zone.F32(node + 0x1c) - mem.F32(actor + 0x8d4);
        if (4f >= y * y + x * x) Actor_ClearPath(actor);
    }

    // Whole ZM00606880. No query injection: cache misses acquire the real map search.
    void Actor_CheckNodeClaim(uint actor)
    {
        if (mem.I32(actor + 0x1bc8) == 0 || mem.U8(actor + 0xb8f) != 0 ||
            mem.I32(actor + 0x2b0) != 0 || Actor_KeepClaimedNode(actor)) return;
        uint point = Actor_HasPath(actor) ? actor + 0x8d0 : mem.U32(actor + 4) + GE.r_currentOrigin;
        uint self = mem.U32(actor + 8), node = mem.U32(self + 0x64);
        if (node != 0)
        {
            if (Actor_PointNearNode(point, node) || level_time < mem.I32(actor + 0x96c)) return;
            Sentient_ClaimNode(self, 0);
        }
        node = Sentient_NearestNode(mem.U32(actor + 8));
        var zone = Database.Memory;
        if (node == 0 || ((1u << (zone.I32(node) & 31)) & 0x83dfc) == 0 ||
            (zone.U32(node + 4) & 0x8000) == 0 || !Actor_PointNearNode(point, node)) return;
        self = mem.U32(actor + 8);
        if (!Path_CanClaimNode(node, self)) { mem.U8(self + 0x70) = 0; return; }
        Sentient_ClaimNode(self, node);
    }

    // Whole ZM004942d0. A missing first overlap terminates this original owner.
    uint Path_GetNodeOwner(uint node)
    {
        var zone = Database.Memory;
        ushort owner = zone.U16(node + 0x44);
        if (owner != 0) return Sentient_NodeHandleOwner(owner);
        short first = zone.I16(node + 0x38);
        if (first < 0) return 0;
        owner = zone.U16(PathNodeAt(PathNodes, first) + 0x44);
        if (owner != 0) return Sentient_NodeHandleOwner(owner);
        short second = zone.I16(node + 0x3a);
        return second < 0 ? 0 : Sentient_NodeHandleOwner(zone.U16(PathNodeAt(PathNodes, second) + 0x44));
    }

    uint Sentient_NodeHandleOwner(ushort number) => number == 0 ? 0 :
        T6GameMemory.SentientsAddress + (uint)((number - 1) * SentientSize);

    // Original005a22b0, using the same port convention as EntHandle: the map
    // array itself owns incoming references; Sentient_Free scans it by pool slot.
    // The original allocator's infoIndex is internal and stays zero in the port.
    void Sentient_SetNodeHandle(uint node, uint self)
    {
        var zone = Database.Memory;
        ushort old = zone.U16(node + 0x44);
        if (Sentient_NodeHandleOwner(old) == self) return;
        zone.W32(node + 0x44, self == 0 ? 0 : (self - T6GameMemory.SentientsAddress) / SentientSize + 1);
    }

    // Whole ZM0052b9b0. Unlike GetNodeOwner, a negative overlap skips that
    // entry; it does not terminate the two-entry ownership check.
    bool Path_IsOnlyOwner(uint node, uint self)
    {
        var zone = Database.Memory;
        bool result = false;
        ushort owner = zone.U16(node + 0x44);
        if (owner != 0)
        {
            if (Sentient_NodeHandleOwner(owner) != self) return false;
            result = true;
        }
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) continue;
            owner = zone.U16(PathNodeAt(PathNodes, index) + 0x44);
            if (owner == 0) continue;
            if (Sentient_NodeHandleOwner(owner) != self) return false;
            result = true;
        }
        return result;
    }

    // Whole ZM0090cdb0, including real owner/actor movement policy0054dc10.
    bool Path_CanStealNode(uint node, uint self)
    {
        uint owner = Path_GetNodeOwner(node);
        if (owner == 0) return true;
        var zone = Database.Memory;
        if (zone.I16(node + 0x6a) > 1 || mem.U32(mem.U32(owner) + GL.gentity_t.actor) == 0) return false;
        if (owner == self) return true;
        uint actor = mem.U32(mem.U32(self) + GL.gentity_t.actor);
        if (actor == 0 || mem.U32(self + 0x64) != 0 || mem.U8(actor + 0x520) > 1) return false;
        return Actor_PointNearNode(mem.U32(self) + GE.r_currentOrigin, node) &&
            !Actor_PointNearNode(mem.U32(owner) + GE.r_currentOrigin, node);
    }

    // Whole ZM0090ccf0, including actual owner state6 policy00659d60.
    bool Path_CanStealPriorityNode(uint node, uint self)
    {
        uint owner = Path_GetNodeOwner(node);
        if (owner == 0) return true;
        var zone = Database.Memory;
        if (zone.I16(node + 0x6a) > 1) return false;
        uint actor = mem.U32(mem.U32(owner) + GL.gentity_t.actor);
        if (actor == 0) return false;
        if (owner == self) return true;
        if (mem.I32(owner + 4) != mem.I32(self + 4)) return false;
        if (mem.I32(actor + 0x10 + Actor_StateDepth(actor) * 4) == 6) return true;
        float x = zone.F32(node + 0x18) - mem.F32(mem.U32(owner) + GE.r_currentOrigin);
        float y = zone.F32(node + 0x1c) - mem.F32(mem.U32(owner) + GE.r_currentOrigin + 4);
        float distance = y * y + x * x;
        if (225f > distance) return false;
        x = zone.F32(node + 0x18) - mem.F32(mem.U32(self) + GE.r_currentOrigin);
        y = zone.F32(node + 0x1c) - mem.F32(mem.U32(self) + GE.r_currentOrigin + 4);
        return distance > (y * y + x * x) + 225f;
    }

    // Whole ZM0064f530. The valid-time comparison is strictly earlier.
    bool Path_CanClaimNode(uint node, uint self)
    {
        if (Path_IsOnlyOwner(node, self)) return true;
        var zone = Database.Memory;
        if (level_time <= zone.I32(node + 0x48 + (uint)(mem.I32(self + 4) * 4))) return false;
        int free = zone.I32(node + 0x48);
        if (level_time > free) return true;
        if (free == int.MaxValue && Path_CanStealNode(node, self))
        {
            Path_RelinquishNode(Path_GetNodeOwner(node), 0);
            return true;
        }
        return (zone.U32(node + 4) & 0x40) != 0 && Path_CanStealPriorityNode(node, self);
    }

    // Whole ZM006a4120, including notification, actor override and signed delay.
    void Path_RelinquishNode(uint self, int delay)
    {
        var zone = Database.Memory;
        uint node = mem.U32(self + 0x64);
        mem.U32(self + 0x64) = 0;
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(self) + GE.s_number), 0, scr_const["node_relinquished"], 0);
        mem.U8(self + 0x70) = 0;
        uint actor = mem.U32(mem.U32(self) + GL.gentity_t.actor);
        if (actor != 0) mem.I32(actor + 0x2b0) = 0;
        int free = delay > 0 ? unchecked(level_time + delay) : 0;
        uint owner = delay > 0 ? self : 0;
        zone.W32(node + 0x48, unchecked((uint)free));
        Sentient_SetNodeHandle(node, owner);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            uint overlap = PathNodeAt(PathNodes, index);
            short count = unchecked((short)(zone.I16(overlap + 0x6a) - 1));
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(overlap + 0x6a, 2), count);
            if (count != 0) continue;
            Sentient_SetNodeHandle(overlap, owner);
            zone.W32(overlap + 0x48, unchecked((uint)free));
        }
    }

    // Whole ZM0052dba0 and0040c800 marking policy.
    void Path_MarkNodeInvalid(uint node, int team, int duration)
    {
        var zone = Database.Memory;
        uint owner = Sentient_NodeHandleOwner(zone.U16(node + 0x44));
        if (owner != 0 && mem.I32(owner + 4) == team)
        {
            if (mem.U32(owner + 0x64) != 0) Path_RelinquishNode(owner, 5000);
            Sentient_SetNodeHandle(node, 0);
        }
        zone.W32(node + 0x48 + (uint)(team * 4), unchecked((uint)(level_time + duration)));
        if (zone.I16(node + 0x6a) != 0) return;
        zone.W32(node + 0x48, 0);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            uint overlap = PathNodeAt(PathNodes, index);
            if (zone.I16(overlap + 0x6a) != 0 || zone.I32(overlap + 0x48) >= int.MaxValue) continue;
            owner = Sentient_NodeHandleOwner(zone.U16(overlap + 0x44));
            if (owner != 0 && mem.I32(owner + 4) == team) Sentient_SetNodeHandle(overlap, 0);
            zone.W32(overlap + 0x48, 0);
        }
    }

    // Whole ZM00447fe0. The query is the actual authored spatial tree owner;
    // normalization preserves COMISS unordered behavior and multiplication order.
    void Sentient_BanNearNodes(uint self)
    {
        if (unchecked(level_time - mem.I32(self + 0x84)) < 0) return;
        uint node = mem.U32(self + 0x64);
        mem.I32(self + 0x84) = unchecked(level_time + 0x992);
        var zone = Database.Memory;
        if (node == 0 || (zone.U32(node + 4) & 0x8000) == 0) return;
        var candidates = new PathSortEntry[64];
        float[] origin = [zone.F32(node + 0x18), zone.F32(node + 0x1c), zone.F32(node + 0x20)];
        int count = Path_NodesInCylinder(origin, default, false, 80f, 80f, candidates, 64, 0x83dfc, 0);
        float forwardX = zone.F32(node + 0x28), forwardY = zone.F32(node + 0x2c);
        int team = mem.I32(self + 4);
        for (int i = 0; i < count; ++i)
        {
            uint other = candidates[i].Node;
            if ((zone.U32(other + 4) & 0x8000) == 0 || zone.I32(other + 0x48) == int.MaxValue) continue;
            float x = origin[0] - zone.F32(other + 0x18), y = origin[1] - zone.F32(other + 0x1c);
            float length = MathF.Sqrt(y * y + x * x);
            float divisor = -length >= 0 ? 1f : length;
            float inverse = 1f / divisor;
            x *= inverse; y *= inverse;
            if (y * forwardY + x * forwardX > -.5f) continue;
            if (.5f > zone.F32(other + 0x2c) * y + zone.F32(other + 0x28) * x) continue;
            Path_MarkNodeInvalid(other, team, 2500);
        }
    }

    // Whole ZM00535620, with real incoming handle and overlap count owners.
    void Path_ClaimNode(uint node, uint self)
    {
        var zone = Database.Memory;
        Sentient_SetNodeHandle(node, self);
        zone.W32(node + 0x48, int.MaxValue);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            uint overlap = PathNodeAt(PathNodes, index);
            Sentient_SetNodeHandle(overlap, 0);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(overlap + 0x6a, 2), unchecked((short)(zone.I16(overlap + 0x6a) + 1)));
            zone.W32(overlap + 0x48, int.MaxValue);
        }
        mem.U32(self + 0x64) = node;
        mem.I32(self + 0x84) = 0;
        Sentient_BanNearNodes(self);
    }

    // Whole ZM006c6280. Invalidating other owners can relinquish their actual
    // claims, so owner and free-time fields are reread after every call.
    void Path_ForceClaimNode(uint node, uint self)
    {
        var zone = Database.Memory;
        uint old = mem.U32(self + 0x64);
        if (old != 0 && old != node) Path_RelinquishNode(self, 5000);
        uint owner = Sentient_NodeHandleOwner(zone.U16(node + 0x44));
        if (owner == self)
        {
            if (mem.U32(self + 0x64) != node) Path_ClaimNode(node, self);
            return;
        }
        if (owner != 0 && zone.I32(node + 0x48) == int.MaxValue)
            Path_MarkNodeInvalid(node, mem.I32(owner + 4), 5000);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            uint overlap = PathNodeAt(PathNodes, index);
            owner = Sentient_NodeHandleOwner(zone.U16(overlap + 0x44));
            if (owner != 0 && owner != self && zone.I32(overlap + 0x48) == int.MaxValue)
                Path_MarkNodeInvalid(overlap, mem.I32(owner + 4), 5000);
        }
        if (zone.I32(node + 0x48) == int.MaxValue) return;
        Path_ClaimNode(node, self);
    }

    // Whole ZM0048a8e0. No-op retains previous-node and notification state.
    void Sentient_ClaimNode(uint self, uint node)
    {
        uint old = mem.U32(self + 0x64);
        if (old == node) return;
        mem.U32(self + 0x68) = old;
        if (old != 0) Path_RelinquishNode(self, 0);
        if (node == 0) return;
        var zone = Database.Memory;
        if ((zone.U32(node + 4) & 0x40) != 0 && level_time <= zone.I32(node + 0x48))
            Path_ForceClaimNode(node, self);
        else Path_ClaimNode(node, self);
    }
}


