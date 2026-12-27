using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// pathnode.cpp: the path links an entity cuts. A DYNAMICPATH brush model or model (spawnflags 1: flags 0x800) that
// stands on the node graph disconnects the links its box blocks (Path_DisconnectPathsForEntity: script disconnectpaths,
// and Path_AutoDisconnectPaths once at G_InitGame for the entities that also carry flags 0x40000000), and connects them
// again (Path_ConnectPathsForEntity: script connectpaths, the next disconnect, G_FreeEntity).
//
// A cut link counts its cutters (pathlink_s.disconnectCount) and, at its first cut, moves behind the node's live
// links (pathnode_t.dynamic.wLinkCount counts the links a search walks; the cut ones follow up to totalLinkCount).
// Each cut is remembered in g_path.pathLinkInfoArray (t6mp 02e2ff80: 0xa00 entries of from / to node, prev / next),
// a ring per entity headed by gentity_t.disconnectedLinks (+0x2fc), the free entries a ring through entry 0.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int PathLinkInfoCount = 0xa00;
    /// <summary>g_path.pathLinkInfoArray (t6mp 02e2ff80, 8 bytes each): from (+0), to (+2), prev (+4), next (+6).</summary>
    readonly ushort[] pathLinkFrom_ = new ushort[PathLinkInfoCount], pathLinkTo_ = new ushort[PathLinkInfoCount],
        pathLinkPrev_ = new ushort[PathLinkInfoCount], pathLinkNext_ = new ushort[PathLinkInfoCount];

    const uint PN_wLinkCount = (uint)L.pathnode_t.dynamic + 0x24;                               // pathnode_t +0x68

    /// <summary>The number of entries on the free ring (the path suite pins it).</summary>
    internal int PathFreeLinkInfos
    {
        get
        {
            int n = 0;
            for (int i = pathLinkNext_[0]; i != 0; i = pathLinkNext_[i])
                ++n;
            return n;
        }
    }

    // ===== t6mp 00579b00: Path_InitPaths() (server 007b8590) =====
    // The link info ring (0090e660); with g_connectpaths (02366aa4) set the offline path tools run (the node links are
    // rebuilt and, from 2, written out and the process exits): not part of a game.
    internal void Path_InitPaths()
    {
        EngineNavigation?.ClearObstacles();
        Path_InitResizedLinks(restart: true);                                                   // server 007b47b0 (GPathDynamicLinks.cs)
        Path_InitLinkInfoArray();                                                               // 00579b11 0090e660
        if (DvarInt("g_connectpaths") != 0)                                                     // 00579b00..00579b18
            throw Trap(0x00579b1a, "Path_InitPaths: g_connectpaths (the offline path-connection tools) is not ported");
    }

    // ===== t6mp 0090e660: every link info entry on the free ring (prev i - 1, next i + 1, closed through entry 0) =====
    void Path_InitLinkInfoArray()
    {
        for (int i = 0; i < PathLinkInfoCount; ++i)
        {
            pathLinkFrom_[i] = 0;                                                               // 004af550: G_InitGame zeroes g_path
            pathLinkTo_[i] = 0;
            pathLinkPrev_[i] = (ushort)(i == 0 ? PathLinkInfoCount - 1 : i - 1);
            pathLinkNext_[i] = (ushort)(i == PathLinkInfoCount - 1 ? 0 : i + 1);
        }
    }

    // ===== t6mp 006f6f70: Path_ConnectPathsForEntity(ent) (server 007bb130) =====
    // flags |= 0x4000000. The entity's ring goes back to the free ring in one splice; then every remembered cut is
    // undone unless its node is a 0x4100 node (spawnflags) or the linked node has type 0 (NODE_BADNODE): the link to
    // that node among the node's cut links (wLinkCount .. totalLinkCount) loses one cutter and, at none, swaps places
    // with the first cut link and wLinkCount grows over it. (A link that is not found is looked up in the resized
    // links map, t6mp 02e3574c, to no effect in the client image; the server image prints a warning.)
    internal void Path_ConnectPathsForEntity(uint ent)
    {
        ushort head = mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks);
        mem.I32(ent + GE.flags) |= 0x4000000;                                                   // 006f6f7b
        if (head == 0)
        {
            SyncEngineNavigationObstacle(ent, block: false);
            return;
        }
        mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks) = 0;                                // 006f6f90
        pathLinkNext_[pathLinkPrev_[head]] = 0;                                                 // 006f6fa5
        pathLinkNext_[pathLinkPrev_[0]] = head;                                                 // 006f6fb4
        ushort freeTail = pathLinkPrev_[0];
        pathLinkPrev_[0] = pathLinkPrev_[head];                                                 // 006f6fcb
        pathLinkPrev_[head] = freeTail;                                                         // 006f6fd3
        XMemory zone = Database.Memory;
        uint nodes = PathNodes;
        for (int info = head; info != 0; info = pathLinkNext_[info])
        {
            uint node = PathNodeAt(nodes, pathLinkFrom_[info]);
            int to = pathLinkTo_[info];
            if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x4100) != 0)       // 006f7009
                continue;
            if (zone.I32(PathNodeAt(nodes, to) + (uint)L.pathnode_constant_t.type) == 0)        // 006f701b
                continue;
            int live = zone.I16(node + PN_wLinkCount);
            int total = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            for (int i = live; i < total; ++i)
            {
                uint link = links + (uint)(i * L.pathlink_s.Size);
                if (zone.U16(link + (uint)L.pathlink_s.nodeNum) != to)
                    continue;
                byte cutters = (byte)(zone.U8(link + (uint)L.pathlink_s.disconnectCount) - 1);  // 006f706e
                zone.Span(link + (uint)L.pathlink_s.disconnectCount, 1)[0] = cutters;
                if (cutters == 0)
                {
                    PathSwapLinks(zone, link, links + (uint)(zone.I16(node + PN_wLinkCount) * L.pathlink_s.Size));   // 006f7073..006f70a6
                    BitConverter.TryWriteBytes(zone.Span(node + PN_wLinkCount, 2), (short)(zone.I16(node + PN_wLinkCount) + 1));   // 006f70ab
                }
                break;
            }
        }
        SyncEngineNavigationObstacle(ent, block: false);
    }

    static void PathSwapLinks(XMemory zone, uint a, uint b)
    {
        Span<byte> first = zone.Span(a, L.pathlink_s.Size), second = zone.Span(b, L.pathlink_s.Size);
        Span<byte> saved = stackalloc byte[L.pathlink_s.Size];
        first.CopyTo(saved);
        second.CopyTo(first);
        saved.CopyTo(second);
    }

    // ===== t6mp 0090ec90 [ECX = node, EAX = link]: Path_DisconnectPath(ent, node, link) (server 007b8100) =====
    // Not for a node with spawnflags 0x100. The first free link info (none: Com_Error(ERR_DROP, "Max number of
    // disconnected paths exceeded")) records the node and the linked node and joins the entity's ring; then 0090ec30:
    // the link gains a cutter (the count wrapping to 0 is the script error "too many disconnects on a single path link
    // (overflow on disconnect count)") and, at its first, swaps with the last live link, which wLinkCount gives up.
    void Path_DisconnectPath(uint ent, uint node, uint link)
    {
        XMemory zone = Database.Memory;
        if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x100) != 0)             // 0090ec98
            return;
        ushort info = pathLinkNext_[0];
        if (info == 0)
            throw Com_Error(1, "\u0015Max number of disconnected paths exceeded");              // 0090ecbc 004ecfd0
        pathLinkNext_[0] = pathLinkNext_[info];                                                 // 0090eccf
        pathLinkPrev_[pathLinkNext_[info]] = 0;                                                 // 0090ece6
        pathLinkFrom_[info] = (ushort)((node - PathNodes) / (uint)L.pathnode_t.Size);           // 0090ecf3..0090ed09
        pathLinkTo_[info] = zone.U16(link + (uint)L.pathlink_s.nodeNum);                        // 0090ed0c
        ushort head = mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks);
        if (head == 0)
        {
            mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks) = info;                         // 0090ed20
            pathLinkNext_[info] = info;
            pathLinkPrev_[info] = info;
        }
        else
        {
            pathLinkPrev_[info] = head;                                                         // 0090ed39
            pathLinkNext_[info] = pathLinkNext_[head];                                          // 0090ed4c
            pathLinkPrev_[pathLinkNext_[info]] = info;                                          // 0090ed52
            pathLinkNext_[pathLinkPrev_[info]] = info;                                          // 0090ed5e
        }
        byte cutters = (byte)(zone.U8(link + (uint)L.pathlink_s.disconnectCount) + 1);          // 0090ec30
        zone.Span(link + (uint)L.pathlink_s.disconnectCount, 1)[0] = cutters;
        if (cutters == 0)
            GscVm.Scr_Error(inst, "too many disconnects on a single path link (overflow on disconnect count)", false);   // 0090ec3e
        if (cutters > 1)
            return;
        short live = (short)(zone.I16(node + PN_wLinkCount) - 1);                               // 0090ec4c
        BitConverter.TryWriteBytes(zone.Span(node + PN_wLinkCount, 2), live);
        PathSwapLinks(zone, link, zone.U32(node + (uint)L.pathnode_constant_t.Links) + (uint)(live * L.pathlink_s.Size));   // 0090ec54..0090ec84
    }

    readonly SightClip pathDisconnectClip_ = new() { Mask = 0x2820011 };

    // ===== t6mp 0056ad90: Path_DisconnectPathsForEntity(ent) (server 007bb2a0) =====
    // The entity's own cuts are undone first; flags &= ~0x4000000; iDisconnectTime = level.time. Every node in use that
    // is a negotiation node (types 0x11 / 0x12) or lies in the entity's absolute box grown by 266, and is no 0x4000
    // node (spawnflags), has each link tested from the last to the first: a player-sized box (-15 -15 18)..(15 15 48)
    // swept from the node to the linked node against the entity alone (SV_SightTraceCapsuleToEntity 005d3490, mask
    // 0x2820011); a blocked link is cut.
    internal void Path_DisconnectPathsForEntity(uint ent)
    {
        Path_ConnectPathsForEntity(ent);                                                        // 0056ad9c 006f6f70
        mem.I32(ent + GE.flags) &= unchecked((int)0xfbffffff);                                  // 0056ada1
        mem.I32(ent + (uint)GL.gentity_t.iDisconnectTime) = level_time;                         // 0056adbb
        int entnum = mem.I32(ent + GE.s_number);
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        const float Expand = 266.0f;                                                            // 00c87ee4
        float minX = mem.F32(absmin) - Expand, minY = mem.F32(absmin + 4) - Expand, minZ = mem.F32(absmin + 8) - Expand;
        float maxX = mem.F32(absmax) + Expand, maxY = mem.F32(absmax + 4) + Expand, maxZ = mem.F32(absmax + 8) + Expand;
        SightClip clip = pathDisconnectClip_;
        clip.Mins[0] = -15.0f; clip.Mins[1] = -15.0f; clip.Mins[2] = 18.0f;                    // 00c87d30, 00c87d38
        clip.Maxs[0] = 15.0f; clip.Maxs[1] = 15.0f; clip.Maxs[2] = 48.0f;                      // 00c3a6ec, 00c87d44
        XMemory zone = Database.Memory;
        uint nodes = PathNodes;
        for (int i = 0; i < pathActualNodeCount_; ++i)
        {
            uint node = PathNodeAt(nodes, i);
            uint o = node + (uint)L.pathnode_constant_t.vOrigin;
            float x = zone.F32(o), y = zone.F32(o + 4), z = zone.F32(o + 8);
            int type = zone.I32(node + (uint)L.pathnode_constant_t.type);
            // 0056aee4..0056af22: comiss / ja against the grown box (an unordered compare stays inside).
            if (type != 0x11 && type != 0x12 && (x > maxX || y > maxY || z > maxZ || minX > x || minY > y || minZ > z))
                continue;
            if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x4000) != 0)       // 0056af28
                continue;
            clip.Start[0] = x; clip.Start[1] = y; clip.Start[2] = z;
            for (int l = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount) - 1; l >= 0; --l)
            {
                // The links are read again at every step: a cut swaps them behind wLinkCount.
                uint link = zone.U32(node + (uint)L.pathnode_constant_t.Links) + (uint)(l * L.pathlink_s.Size);
                uint to = PathNodeAt(nodes, zone.U16(link + (uint)L.pathlink_s.nodeNum)) + (uint)L.pathnode_constant_t.vOrigin;
                clip.End[0] = zone.F32(to); clip.End[1] = zone.F32(to + 4); clip.End[2] = zone.F32(to + 8);
                if (SV_SightTraceCapsuleToEntity(clip, entnum) != 0)                            // 0056afbb 005d3490
                    Path_DisconnectPath(ent, node, link);                                       // 0056afcc 0090ec90
            }
        }
        SyncEngineNavigationObstacle(ent, block: true);
    }

    void SyncEngineNavigationObstacle(uint ent, bool block)
    {
        if (EngineNavigation is not { IsAvailable: true } engineNav)
            return;
        int entNum = mem.I32(ent + GE.s_number);
        if (!block)
        {
            engineNav.SyncEntityObstacle(entNum, Vector3.Zero, Vector3.Zero, 0f, block: false);
            return;
        }
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin);
        uint absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        Vector3 mins = new(mem.F32(absmin), mem.F32(absmin + 4), mem.F32(absmin + 8));
        Vector3 maxs = new(mem.F32(absmax), mem.F32(absmax + 4), mem.F32(absmax + 8));
        Vector3 center = (mins + maxs) * 0.5f;
        Vector3 halfExtents = Vector3.Max((maxs - mins) * 0.5f, Vector3.Zero);
        // absmin/absmax is already the world-space AABB enclosing the rotated entity; do not double-rotate by yaw.
        engineNav.SyncEntityObstacle(entNum, center, halfExtents, yawDeg: 0f, block: true);
    }

    // ===== t6mp 00676c00: Path_AutoDisconnectPaths() (server 007b8440) =====
    // Every entity in use with flags 0x800 (DYNAMICPATH) and 0x40000000 cuts its links (G_InitGame, before the scripts).
    internal void Path_AutoDisconnectPaths()
    {
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            int flags = mem.I32(ent + GE.flags);
            if ((flags & 0x800) != 0 && (flags & 0x40000000) != 0)
                Path_DisconnectPathsForEntity(ent);                                             // 00676c37 0056ad90
        }
    }

    // ===== t6mp 00502c10: the bots' paths after a disconnect =====
    // Every active test client (svs.clients[i]: state CS_ACTIVE, bIsTestClient, a game entity) has its bot's path
    // checked (00415df0): a path any of whose nodes has a cut link is given up (Bot_FreePath 0081e2e0, Path_Clear
    // 00413aa0, the bot's path time +0x490 = level.time).
    void Bot_CheckPathsAfterDisconnect()
    {
        XMemory zone = Database.Memory;
        int count = DvarInt("com_maxclients");                                                  // 025e456c
        for (int slot = 0; slot < count; ++slot)
        {
            client_t cl = svs_clients[slot];
            if (cl.state != CS_ACTIVE || !cl.bIsTestClient)                                     // 00502c30..00502c46
                continue;
            uint record = LevelU32(GL.level_locals_t.bots) + (uint)(mem.I32(T6GameMemory.Ent(slot) + GE.s_number) * 0x510);
            int length = mem.I16(record + 0x438);                                               // 00627250: path.wPathLen > 0
            if (length <= 0)
                continue;
            uint nodes = PathNodes;
            bool cut = false;
            for (int i = length - 1; i >= 0 && !cut; --i)                                       // 00415e0a..00415e55
            {
                int index = mem.I32(record + 0xb8 + (uint)(i * 0x1c) + 0x18);
                if (index < 0)
                    continue;
                uint node = PathNodeAt(nodes, index);                                           // 00415e2c 00577600
                uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
                int total = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
                for (int l = 0; l < total; ++l)
                {
                    if (zone.U8(links + (uint)(l * L.pathlink_s.Size) + (uint)L.pathlink_s.disconnectCount) > 0)
                    {
                        cut = true;
                        break;
                    }
                }
            }
            if (cut)
                BotClearPath(record);                                                           // 00415e5c..00415e85
        }
    }
}
