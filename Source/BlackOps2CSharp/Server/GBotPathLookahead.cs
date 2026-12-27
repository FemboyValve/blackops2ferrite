using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void BotInitializeLookahead(uint record)
    {
        Span<byte> p = mem.Bytes(record + 0xb8, 0x414);
        int length = T6BotPath.S(p, T6BotPath.Length);
        T6BotPath.F(p, T6BotPath.Amount, 32768f);
        T6BotPath.S(p, 0x38c, 0x3ff);
        T6BotPath.S(p, 0x384, 0);
        for (int i = 0; i < length - 1; ++i)
        {
            Vector3 delta = T6BotPath.V(p, i * 28) - T6BotPath.V(p, (i + 1) * 28);
            float distance = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
            float inverse = 1f / distance; // Path_GeneratePath performs the native unguarded DIVSS.
            T6BotPath.F(p, i * 28 + 12, delta.X * inverse);
            T6BotPath.F(p, i * 28 + 16, delta.Y * inverse);
            T6BotPath.F(p, i * 28 + 20, distance);
        }
        T6BotPath.V(p, T6BotPath.CurrentPoint, T6BotPath.V(p, (length - 1) * 28));
        T6BotPath.F(p, T6BotPath.CurrentLength, length > 1 ? T6BotPath.F(p, (length - 2) * 28 + 20) : 0);
        T6BotPath.S(p, T6BotPath.Next, length - 1);
        // Initial source call allows backtracking; its freshly cleared direction
        // has projection zero, so the backtrack branch cannot be entered.
        BotUpdateLookahead(record, initial: true);
    }

    // Bot_UpdateLookahead00573210 frees references removed by projected trimming.
    // The active path prefix retains goal-to-start source indices, so no ownership
    // depends on the old forward cursor or a 24-unit sphere around authored points.
    void BotReleasePathPoint(uint record, int index)
    {
        int nodeIndex = mem.I32(record + 0xb8 + (uint)(index * 28) + 24);
        int team = mem.I32(record + 0x494);
        if (nodeIndex < 0 || team is < 1 or > 8) return;
        uint node = PathNodeAt(PathNodes, nodeIndex);
        XMemory zone = Database.Memory;
        int shift = (team - 1) * 4;
        uint users = zone.U32(node + 0x4c), mask = 0xfu << shift;
        uint count = unchecked(((users & mask) >> shift) - 1);
        zone.W32(node + 0x4c, (users & ~mask) | (count << shift));
    }

    void BotUpdateLookahead(uint record, bool initial = false)
    {
        Span<byte> p = mem.Bytes(record + 0xb8, 0x414);
        int oldLength = T6BotPath.S(p, T6BotPath.Length);
        if (oldLength < 1) return;
        uint client = mem.U32(mem.U32(record) + GE.client);
        if (!initial && (mem.U32(client + GL.playerState_s.pm_flags) & 0xc) != 0)
        { mem.F32(record + 0xa0) = 0f; return; }
        Vector3 origin = BotVector(mem.U32(record) + GE.r_currentOrigin);
        bool reclaim = !initial && (BotSourceLinkDisconnected(record) ||
            (T6BotPath.I(p, T6BotPath.Flags) & 4) != 0 && oldLength < 9);
        if (reclaim) Bot_FreePath(record);
        T6BotPath.F(p, T6BotPath.LookPosition, 0f);
        T6BotPath.F(p, T6BotPath.LookPosition + 4, 0f);
        BotPathUpdateLookahead(record, origin, initial, false);
        if (reclaim) BotClaimPath(record);
        else if (!initial)
            for (int i = T6BotPath.S(p, T6BotPath.Length); i < oldLength; ++i) BotReleasePathPoint(record, i);
    }

    // Original MP0079f050 / ZM004fcde0 use the same path_t dispatch.
    // Outer bot updates retain their actual reduce0/restore0 call profile;
    // refill transfers use the shared owner directly with restore1.
    void BotPathUpdateLookahead(uint record, Vector3 origin, bool backtrack, bool trimAmount) =>
        Path_UpdateLookahead(record + 0xb8, origin, 0, trimAmount ? 1 : 0, backtrack ? 1 : 0, 0);

    bool BotSourceLinkDisconnected(uint record) => Path_CurrentLinkDisconnected(record + 0xb8);

    bool Path_CurrentLinkDisconnected(uint path)
    {
        int length = mem.I16(path + 0x380);
        if (length < 1) return false;
        int from = mem.I32(unchecked(path + (uint)((length - 1) * 28) + 24));
        int to = mem.I32(unchecked(path + (uint)((length - 2) * 28) + 24));
        if (from < 0 || to < 0) return false;
        uint node = PathNodeAt(PathNodes, from), links = Database.Memory.U32(node + (uint)L.pathnode_constant_t.Links);
        int total = Database.Memory.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
        if (Database.Memory.I16(node + (uint)L.pathnode_t.dynamic + 0x24) == total) return false;
        for (int i = 0; i < Database.Memory.U16(node + (uint)L.pathnode_constant_t.totalLinkCount) && links != 0; ++i)
        {
            uint link = links + (uint)(i * L.pathlink_s.Size);
            if (Database.Memory.U16(link + (uint)L.pathlink_s.nodeNum) == to)
                return Database.Memory.U8(link + (uint)L.pathlink_s.disconnectCount) != 0;
        }
        return false;
    }

    uint BotSourceNegotiationFlags(uint record)
    {
        int negotiation = mem.I16(record + 0x43e);
        if (negotiation < 1 || negotiation != mem.I16(record + 0x440)) return 0;
        int node = mem.I32(record + 0xb8 + (uint)(negotiation * 28) + 24);
        return node < 0 ? 0 : Database.Memory.U32(PathNodeAt(PathNodes, node) + (uint)L.pathnode_constant_t.spawnflags) & 0x3c00000;
    }

    bool BotSourceNegotiationEnded(uint record, uint client)
    {
        uint flags = BotSourceNegotiationFlags(record);
        if (flags == 0 || (mem.U16(record + BotRecordButtons) & 0x10) == 0) return false;
        if ((mem.U32(client + GL.playerState_s.mantleState + GL.MantleState.flags) & 0x100) != 0) return true;
        int ground = mem.I32(client + GL.playerState_s.groundEntityNum);
        if ((flags & 0x2400000) != 0) return ground == 0x3ff;
        if ((flags & 0x800000) == 0 || (mem.U32(client + GL.playerState_s.pm_flags) & 4) != 0 || ground == 0x3ff) return false;
        int end = mem.I16(record + 0x43e) - 1;
        Vector3 delta = BotVector(record + 0xb8 + (uint)(end * 28)) - BotVector(mem.U32(record) + GE.r_currentOrigin);
        return delta.LengthSquared() < 225f;
    }

    Vector3 BotNavigationFacingOrigin(uint ent, uint client, uint negotiation)
    {
        if ((negotiation & 0x800000) == 0) return BotVector(ent + GE.r_currentOrigin);
        float[] body = G_GetPlayerBodyViewOrigin(client);
        return new(body[0], body[1], body[2]);
    }

    internal void TestBotUpdateLookahead(uint record) => BotUpdateLookahead(record);
    internal Vector3 TestBotNavigationFacingOrigin(uint ent, uint client, uint negotiation) =>
        BotNavigationFacingOrigin(ent, client, negotiation);

    // Bot_FarthestSeenNode00573080: from the nearest authored node, scan in
    // source order from the goal to the current position using authored visibility.
    uint BotFarthestSeenNode(uint record, bool negotiation)
    {
        int length = mem.I16(record + 0x438);
        if (length < 1) return 0;
        int nearest = mem.I32(record + 0xb8 + (uint)((length - 1) * 28) + 24);
        if (nearest < 0) return 0;
        int last = length - 2;
        uint ent = mem.U32(record);
        if (negotiation)
            nearest = mem.I32(record + 0xb8 + (uint)((mem.I16(record + 0x43e) - 1) * 28) + 24);
        else if (last >= 0)
        {
            int index = mem.I32(record + 0xb8 + (uint)(last * 28) + 24);
            if (index >= 0 && Vector3.DistanceSquared(BotVector(record + 0xb8 + (uint)(last * 28)), BotVector(ent + GE.r_currentOrigin)) < 36864f)
            { nearest = index; --last; }
        }
        uint anchor = PathNodeAt(PathNodes, nearest);
        for (int i = 0; i <= last; ++i)
        {
            int index = mem.I32(record + 0xb8 + (uint)(i * 28) + 24);
            if (index >= 0 && BotNodesVisible(anchor, PathNodeAt(PathNodes, index))) return PathNodeAt(PathNodes, index);
        }
        int next = mem.I16(record + 0x440);
        if (next < 0 || next >= length) return 0;
        int node = mem.I32(record + 0xb8 + (uint)(next * 28) + 24);
        return node < 0 ? 0 : PathNodeAt(PathNodes, node);
    }

    // Path_LookaheadPredictionTrace0079d920. No fabricated visibility; prediction
    // uses the real server capsule trace. WorldObject dodge/bad-place cylinders retain
    // explicit gates until those source producers have a real owner in this port.
    bool BotLookaheadPredictionTrace(uint record, Vector3 start, Vector3 end) =>
        Path_LookaheadPredictionTrace(record + 0xb8, start, end);

    bool Path_LookaheadPredictionTrace(uint path, Vector3 start, Vector3 end)
    {
        if ((env_.SessionModeState() & 0x10) != 0) return Path_LookaheadPredictionTraceZm(path, start, end);   // t6zm 0062d260
        Span<byte> p = mem.Bytes(path, 0x414);
        int dodge = T6BotPath.S(p, 0x38c);
        if (T6BotPath.S(p, 0x384) != 0 && dodge != 0x3ff && mem.U32(T6GameMemory.Ent(dodge) + GL.gentity_t.actor) != 0)
            throw Trap(0x0079d0e0, "Path_PredictionTraceCheckForEntities: actor dodge prediction has no source actor owner");
        uint flags = unchecked((uint)T6BotPath.I(p, T6BotPath.Flags));
        uint mask = T6BotPath.S(p, 0x384) != 0 && dodge != 0x3ff ? 0x2820011u : 0x820011u;
        if ((flags & 0x30000) != 0) mask |= 0x211;
        int next = T6BotPath.S(p, T6BotPath.Next);
        if ((flags & 0x2000) == 0 && next > 0 && next < T6BotPath.S(p, T6BotPath.Length))
        {
            int node = T6BotPath.I(p, next * 28 + 24);
            if (node >= 0 && Database.Memory.U8(PathNodeAt(PathNodes, node) + (uint)L.pathnode_t.dynamic + 0x2c) != 0)
                throw Trap(0x0079d920, "Path_LookaheadPredictionTrace: bad-place cylinder producer/intersection is not ported");
        }
        if ((flags & 0x80000) != 0) mask &= ~0x8000u;
        return BotPathPredictionTrace(start, end, mem.I32(path + 0x408), mask, (flags & 0x10000) != 0,
            mem.F32(path + 0x40c), mem.F32(path + 0x410));
    }

    // Path_PredictionTrace0079d270, the bot's default zero-radius/zero-height
    // profile becomes source15x48 with18step. Positive physical bounds retain
    // source scaling; flying paths keep 3D endpoint and source flying bounds.
    bool BotPathPredictionTrace(Vector3 start, Vector3 wanted, int owner, uint mask, bool flying, float radius, float height)
    {
        float step = 18f;
        Vector3 mins, maxs;
        if (flying) { mins = new(-28, -28, -46); maxs = new(28, 28, 10); }
        else
        {
            if (radius > 0f) step = (radius * BitConverter.Int32BitsToSingle(0x3d888889) - 1f) * 18f * 0.5f + 18f;
            else { radius = 15f; height = 48f; }
            mins = new(-radius, -radius, step);
            maxs = new(radius, radius, height);
        }
        Vector3 end = wanted;
        if (!flying && (radius <= 15f || start.Z >= end.Z)) end.Z = start.Z;
        while (true)
        {
            T6Trace trace = GTraceWorld.HandlerTrace(start, mins, maxs, end, owner, mask);
            Vector3 stopped = start + (end - start) * trace.Fraction;
            if (trace.StartSolid && radius > 10f)
            {
                radius -= 5f; height -= 5f;
                mins = new(-radius, -radius, 0);
                maxs = new(radius, radius, height);
                continue;
            }
            if (trace.Fraction < 0.001f) return false;
            if (!trace.AllSolid && trace.Fraction == 1f)
            {
                if (flying) return true;
                Vector3 down = new(stopped.X, stopped.Y, start.Z - height);
                T6Trace ground = GTraceWorld.HandlerTrace(stopped, mins, maxs, down, owner, mask);
                Vector3 landed = stopped + (down - stopped) * ground.Fraction;
                if (stopped.Z <= landed.Z && ground.Fraction != 1f && ground.Normal.Z < 0.7f) return false;
                return MathF.Abs(landed.Z + step - wanted.Z) < height;
            }
            if (flying) return false;
            int hit = trace.HitType is 2 or 3 or 4 ? 0x3fe : trace.HitType == 1 ? trace.HitId : 0x3ff;
            uint entity = T6GameMemory.Ent(hit);
            if (mem.U32(entity + GL.gentity_t.sentient) != 0)
            {
                if (mem.U32(entity + GL.gentity_t.actor) == 0) return false;
                throw Trap(0x0079d270, "Path_PredictionTrace: actor pile-up/avoidance ownership is not ported");
            }
            Vector2 progress = new(stopped.X - start.X, stopped.Y - start.Y);
            if (progress.LengthSquared() < radius * radius) return false;
            Vector3 floorEnd = new(stopped.X, stopped.Y, start.Z - height);
            Vector3 floorStart = new(stopped.X, stopped.Y, start.Z);
            T6Trace floor = GTraceWorld.HandlerTrace(floorStart, mins, maxs, floorEnd, owner, mask);
            float floorZ = floorStart.Z + (floorEnd.Z - floorStart.Z) * floor.Fraction;
            if (floorStart.Z <= floorZ && floor.Fraction != 1f && floor.Normal.Z < 0.7f) return false;
            start = new(stopped.X, stopped.Y, floorZ + step);
            end.Z = start.Z;
        }
    }
}
