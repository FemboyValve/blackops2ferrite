using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== t6zm 006b5030: Path_FindFacingNode (ECX node, EDX other sentient, sentient_info) =====
    // The node from which the other sentient's last known position (info +1c) can attack `node`: its own last known
    // node (info +28, found once with 005b6480) when the two nodes see each other, else the CouldAttack A* search.
    uint Path_FindFacingNode(uint node, uint other, uint info)
    {
        if (node == 0) return 0;
        if (mem.U32(info + 0x28) == 0)
            // 005b6480 -> 0068cb60: g_nearestNodes, any type but negotiation (-2), 192, no planes, 0x40, height check, 0x3ff.
            mem.U32(info + 0x28) = Path_NearestNodeNotCrossPlanes([mem.F32(info + 0x1c), mem.F32(info + 0x20),
                mem.F32(info + 0x24)], nearestNodes_, 0xfffffffeu, 192f, null, out _, 0x40, heightCheck: true, 0x3ff, 0f, 0f, 0);
        uint from = mem.U32(info + 0x28);
        if (from == 0) return 0;
        if (Actor_ThreatNodesVisible(from, node)) return from;                                  // 006b50be 00507030
        // 006b50d6..006b515b: PathFindInput { pPath 0, vStartPos = info +1c, vGoalPos = node origin, pNodeFrom = from,
        // pNodeTo = node, negotiation links 1, hints 0, choke points 0, searchEntNum = the other's entity number,
        // eTeam = its team, radius / height 0 }; CustomSearchInfo_CouldAttack { m_pNodeTo = node }. Argument 4 is 0.
        XMemory zone = Database.Memory;
        var input = new PathFindInput
        {
            NodeFrom = from, NodeTo = node, AllowNegotiationLinks = 1,
            SearchEntity = mem.I32(mem.U32(other) + GE.s_number), Team = mem.I32(other + 4),
        };
        Vector3 goal = new(zone.F32(node + 0x18), zone.F32(node + 0x1c), zone.F32(node + 0x20));
        return Path_AStarCouldAttack(ref input, goal, node, out uint attackNode) ? attackNode : 0;   // 006b5164 neg/sbb/and
    }

    // The A* visit stamp (t6zm 02340338), shared by every Path_AStarAlgorithm instance in retail. The managed FindPath
    // search (T6PathRoute) keeps no stamps in the node records, so this counter is the only writer of node +74.
    int pathSearchStamp;

    // The stack-resident list head of 00902800 (a fake node at [esp+20h]); only its +78 (first open node) is used.
    // Nodes linked directly after it store this sentinel as +7c (prev); the start node stores it as +80 (parent).
    const uint PathOpenListHead = 0xfffffff0;

    // ===== t6zm 00902800: Path_AStarAlgorithm<CustomSearchInfo_CouldAttack>(input, arg2, custom, arg4 = 0) =====
    // A uniform-cost search (the CouldAttack heuristic +88 is 0 on every first visit) from pNodeFrom until a popped node
    // sees m_pNodeTo (00507030); that node is the attack node. Node transient fields: +74 stamp, +78 next, +7c prev,
    // +80 parent, +84 cost, +88 heuristic, +8c cost bias (zeroed on first visit, added on a revisit).
    bool Path_AStarCouldAttack(ref PathFindInput input, Vector3 goal, uint nodeTo, out uint attackNode)
    {
        attackNode = 0;
        // Path_FindFacingNode passes pPath 0: the path-flag link filters (0090295a..), the disconnected-team cost
        // multiplier (00902aa6.., which also needs argument 4 == 0) and the Path_GeneratePath arm (00902c1d 00900e00)
        // are unreachable from this instance's only caller.
        if (input.Path != 0)
            throw Trap(0x00902800, "Path_AStarAlgorithm<CouldAttack>: a search with a path_t is not ported");
        XMemory zone = Database.Memory;
        uint U(uint a) => zone.U32(a);
        float F(uint a) => zone.F32(a);
        void W(uint a, uint v) => zone.W32(a, v);
        void WF(uint a, float v) => zone.W32(a, BitConverter.SingleToUInt32Bits(v));
        pathAttemptGoalPos = goal;                                                              // 00902827 02dfea20 (vGoalPos)
        int stamp = ++pathSearchStamp;                                                          // 00902867
        uint start = input.NodeFrom, head = start;                                              // head: the list head's +78
        W(start + 0x74, (uint)stamp);
        W(start + 0x80, PathOpenListHead);
        W(start + 0x78, 0);
        W(start + 0x7c, PathOpenListHead);
        WF(start + 0x84, 0f);
        uint noPatrol = scr_const["nopatrol"];                                                  // 0x24bb8cc
        while (head != 0)
        {
            uint current = head;
            if (Actor_ThreatNodesVisible(current, nodeTo))                                      // 009028ca 00507030
            {
                attackNode = current;                                                           // 00902bee custom +4
                return true;                                                                    // pPath 0: eax = 1
            }
            head = U(current + 0x78);
            if (head != 0) W(head + 0x7c, PathOpenListHead);
            uint links = U(current + 0x40);
            for (int i = 0; i < zone.I16(current + 0x68); ++i)
            {
                uint link = links + (uint)(i * 16);
                uint neighbor = PathNodeAt(PathNodes, zone.U16(link + 4));                       // 00902943 004b60c0
                if ((zone.U8(link + 8) & 0x10) != 0) continue;
                // 00902995: leaving a "nopatrol" node needs a searching entity whose actor is a dog (004d52a0: 0 or 3).
                if (zone.U16(current + 0xc) == noPatrol)
                {
                    if (input.SearchEntity == 0x3ff) continue;
                    uint actor = mem.U32(T6GameMemory.Ent(input.SearchEntity) + GL.gentity_t.actor);
                    if (actor == 0 || mem.I32(actor + 0xc) is not (0 or 3)) continue;
                }
                if (zone.I32(current) == 0x11 && zone.I32(neighbor) == 0x12)
                {
                    bool hint = (zone.U32(current + 4) & 0x3c00000) != 0;                       // 00519980
                    if (hint && input.AllowNegotiationHints == 0 && zone.U16(current + 0xe) == zone.U16(neighbor + 8))
                        continue;
                    if (!hint && input.AllowNegotiationLinks == 0) continue;
                    if (input.SearchEntity != 0x3ff && (Path_NodeOwnedByOther(current, input.SearchEntity) ||
                        Path_NodeOwnedByOther(neighbor, input.SearchEntity)))
                        continue;
                }
                float cost = F(link);
                float total;
                if (zone.I32(neighbor + 0x74) == stamp)
                {
                    total = F(current + 0x84) + cost;
                    total += F(neighbor + 0x8c);
                    if (total >= F(neighbor + 0x84)) continue;                                  // COMISS/JAE
                    uint prev = U(neighbor + 0x7c);
                    if (prev != 0)
                    {
                        uint next = U(neighbor + 0x78);
                        if (prev == PathOpenListHead) head = next; else W(prev + 0x78, next);
                        if (next != 0) W(next + 0x7c, prev);
                    }
                }
                else
                {
                    WF(neighbor + 0x8c, 0f);
                    WF(neighbor + 0x88, 0f);
                    W(neighbor + 0x74, (uint)stamp);
                    total = F(current + 0x84) + cost;
                }
                W(neighbor + 0x80, current);
                WF(neighbor + 0x84, total);
                float priority = F(neighbor + 0x88) + total;
                // 00902b5f: inserted after the last leading node whose (+88 + +84) is below the priority.
                uint after = PathOpenListHead;
                for (uint candidate = head; candidate != 0; candidate = U(candidate + 0x78))
                {
                    if (F(candidate + 0x88) + F(candidate + 0x84) >= priority) break;
                    after = candidate;
                }
                uint following = after == PathOpenListHead ? head : U(after + 0x78);
                W(neighbor + 0x7c, after);
                W(neighbor + 0x78, following);
                if (after == PathOpenListHead) head = neighbor; else W(after + 0x78, neighbor);
                if (following != 0) W(following + 0x7c, neighbor);
            }
            W(current + 0x7c, 0);                                                               // 00902bc9: closed
        }
        return false;
    }

    // ===== t6zm 004942d0 use at 00902a47: a node with users (+6a) whose owner sentient (+44 handle) is not the searcher =====
    bool Path_NodeOwnedByOther(uint node, int searchEntity)
    {
        XMemory zone = Database.Memory;
        if (zone.U16(node + 0x6a) == 0) return false;
        ushort handle = zone.U16(node + 0x44);
        if (handle == 0) return false;
        uint sentient = LevelU32(GL.level_locals_t.sentients) + (uint)((handle - 1) * SentientSize);
        return mem.I32(mem.U32(sentient) + GE.s_number) != searchEntity;
    }
}
