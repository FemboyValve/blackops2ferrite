using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    /// <summary>TEST SEAM: SV_LinkEntity.</summary>
    internal void TestLinkEntity(uint ent) => SV_LinkEntity(ent);
    /// <summary>TEST SEAM: gameWorldMp.path.nodes and its node count.</summary>
    internal uint TestPathNodes => PathNodes;
    internal int TestPathStaticNodeCount => PathStaticNodeCount;
    /// <summary>TEST SEAM: Path_InitBotNodes (G_InitGame's reset of the nodes' dynamic state: every link live).</summary>
    internal void TestInitBotNodes() => Path_InitBotNodes();
}

internal static class GPathDisconnectTests
{
    const uint WLinkCount = 0x68;

    static uint Node(T6ServerGame g, int i) => g.TestPathNodes + (uint)(i * L.pathnode_t.Size);
    static Vector3 Origin(XMemory z, uint node) => new(z.F32(node + (uint)L.pathnode_constant_t.vOrigin), z.F32(node + (uint)L.pathnode_constant_t.vOrigin + 4), z.F32(node + (uint)L.pathnode_constant_t.vOrigin + 8));
    static int Total(XMemory z, uint node) => z.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
    static int Live(XMemory z, uint node) => z.I16(node + WLinkCount);
    static uint Link(XMemory z, uint node, int i) => z.U32(node + (uint)L.pathnode_constant_t.Links) + (uint)(i * L.pathlink_s.Size);

    /// <summary>The node's links as (linked node, cutters), the live ones then the cut ones, each sorted: the graph without the order.</summary>
    static string Links(XMemory z, uint node)
    {
        var live = new List<string>();
        var cut = new List<string>();
        for (int i = 0; i < Total(z, node); ++i)
        {
            uint link = Link(z, node, i);
            (i < Live(z, node) ? live : cut).Add($"{z.U16(link + (uint)L.pathlink_s.nodeNum)}:{z.U8(link + (uint)L.pathlink_s.disconnectCount)}");
        }
        live.Sort(StringComparer.Ordinal);
        cut.Sort(StringComparer.Ordinal);
        return string.Join(",", live) + " | " + string.Join(",", cut);
    }

    /// <summary>A solid box entity with DYNAMICPATH (flags 0x800), linked.</summary>
    static uint Blocker(T6ServerGame g, Vector3 at, float half)
    {
        uint ent = g.G_Spawn();
        g.mem.F32(ent + GE.r_currentOrigin) = at.X; g.mem.F32(ent + GE.r_currentOrigin + 4) = at.Y; g.mem.F32(ent + GE.r_currentOrigin + 8) = at.Z;
        for (uint i = 0; i < 12; i += 4)
        {
            g.mem.F32(ent + GE.r_mins + i) = -half;
            g.mem.F32(ent + GE.r_maxs + i) = half;
        }
        g.mem.I32(ent + GE.r_contents) = 1;
        g.mem.I32(ent + GE.flags) |= 0x800;
        g.mem.U16(ent + GE.classname) = g.scr_const["script_model"];
        g.TestLinkEntity(ent);
        return ent;
    }

    // Path_DisconnectPathsForEntity (t6mp 0056ad90), Path_ConnectPathsForEntity (006f6f70), Path_DisconnectPath (0090ec90), the
    // link info ring (0090e660), G_FreeEntity's reconnect (0069a6b1) and the script methods disconnectpaths / connectpaths.
    [HudSuite("path-disconnect")]
    static void PathDisconnect(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-65536, -65536, -65536], [65536, 65536, 65536]);
        XMemory z = g.Database.Memory;
        int count = g.TestPathStaticNodeCount;
        rig.Check(count > 16, $"the level has path nodes ({count})");
        if (count <= 16)
            return;

        // The node graph is zone memory (the rig's isolation does not cover it): every node and its links are put back at
        // the end.
        int savedInUse = g.PathNodesInUse;
        var savedLinks = new byte[count][];
        var savedNodes = new byte[count][];
        for (int i = 0; i < count; ++i)
        {
            uint node = Node(g, i);
            savedNodes[i] = z.Span(node, L.pathnode_t.Size).ToArray();
            savedLinks[i] = Total(z, node) == 0 ? [] : z.Span(Link(z, node, 0), Total(z, node) * L.pathlink_s.Size).ToArray();
        }
        try
        {
            g.TestInitBotNodes();                                                               // G_InitGame: every link live
            g.PathNodesInUse = count;
            g.Path_InitPaths();
            rig.CheckEqual(g.PathFreeLinkInfos, 0x9ff, "Path_InitPaths: 0x9ff link infos on the free ring (entry 0 is its head)");

            // A plain node (not a negotiation node, no 0x4100 / 0x4000 flags) with every link live, whose first link is
            // to another such node far enough to put a box between them.
            int a = -1, b = -1;
            for (int i = 0; i < count && a < 0; ++i)
            {
                uint node = Node(g, i);
                int type = z.I32(node + (uint)L.pathnode_constant_t.type);
                if (type is 0 or 0x11 or 0x12 || (z.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x4100) != 0 || Total(z, node) == 0 || Live(z, node) != Total(z, node))
                    continue;
                for (int l = 0; l < Total(z, node); ++l)
                {
                    int to = z.U16(Link(z, node, l) + (uint)L.pathlink_s.nodeNum);
                    uint other = Node(g, to);
                    int otherType = z.I32(other + (uint)L.pathnode_constant_t.type);
                    if (otherType is 0 or 0x11 or 0x12 || (z.U32(other + (uint)L.pathnode_constant_t.spawnflags) & 0x4100) != 0)
                        continue;
                    Vector3 d = Origin(z, other) - Origin(z, node);
                    if (MathF.Sqrt(d.X * d.X + d.Y * d.Y) > 96f && MathF.Abs(d.Z) < 16f)
                    {
                        a = i;
                        b = to;
                        break;
                    }
                }
            }
            rig.Check(a >= 0, "a linked pair of plain nodes to cut");
            if (a < 0)
                return;
            uint nodeA = Node(g, a);
            string before = string.Join(";", Enumerable.Range(0, count).Select(i => Links(z, Node(g, i))));
            int liveA = Live(z, nodeA);

            // A small solid box on the middle of the link, at the height the player-sized sweep covers (18..48 above).
            Vector3 mid = (Origin(z, nodeA) + Origin(z, Node(g, b))) * 0.5f + new Vector3(0, 0, 32);
            uint ent = Blocker(g, mid, 8f);
            g.level_time = 12345;
            g.Path_DisconnectPathsForEntity(ent);
            int cuts = 0x9ff - g.PathFreeLinkInfos;
            rig.Check(cuts >= 1, $"the box cuts links ({cuts})");
            rig.CheckEqual(Live(z, nodeA), liveA - Enumerable.Range(0, Total(z, nodeA)).Count(i => z.U8(Link(z, nodeA, i) + (uint)L.pathlink_s.disconnectCount) != 0),
                "the node's live link count dropped by its cut links");
            bool found = false;
            for (int i = Live(z, nodeA); i < Total(z, nodeA); ++i)
            {
                uint link = Link(z, nodeA, i);
                rig.Check(z.U8(link + (uint)L.pathlink_s.disconnectCount) != 0, $"link {i} behind wLinkCount is cut");
                found |= z.U16(link + (uint)L.pathlink_s.nodeNum) == b && z.U8(link + (uint)L.pathlink_s.disconnectCount) == 1;
            }
            rig.Check(found, "the link through the box is cut once and sits behind wLinkCount");
            for (int i = 0; i < Live(z, nodeA); ++i)
                rig.Check(z.U8(Link(z, nodeA, i) + (uint)L.pathlink_s.disconnectCount) == 0, $"live link {i} is not cut");
            rig.Check(g.mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks) != 0, "the entity heads a ring of its cuts");
            rig.CheckEqual(g.mem.I32(ent + GE.flags) & 0x4000000, 0, "disconnect clears flags 0x4000000");
            rig.CheckEqual(g.mem.I32(ent + (uint)GL.gentity_t.iDisconnectTime), 12345, "iDisconnectTime is level.time");

            // Disconnecting again first connects: the same cuts, not twice.
            g.Path_DisconnectPathsForEntity(ent);
            rig.CheckEqual(0x9ff - g.PathFreeLinkInfos, cuts, "a second disconnect of the same entity leaves the same cuts");
            rig.Check(Enumerable.Range(0, count).All(i => Enumerable.Range(0, Total(z, Node(g, i))).All(l => z.U8(Link(z, Node(g, i), l) + (uint)L.pathlink_s.disconnectCount) <= 1)),
                "no link is cut twice by one entity");

            // A second entity on the same spot: two cutters; connecting one leaves the link cut.
            uint ent2 = Blocker(g, mid, 8f);
            g.Path_DisconnectPathsForEntity(ent2);
            rig.CheckEqual(0x9ff - g.PathFreeLinkInfos, cuts * 2, "a second entity records its own cuts");
            g.Path_ConnectPathsForEntity(ent);
            rig.CheckEqual(0x9ff - g.PathFreeLinkInfos, cuts, "connecting one entity frees its link infos");
            rig.CheckEqual(g.mem.I32(ent + GE.flags) & 0x4000000, 0x4000000, "connect sets flags 0x4000000");
            rig.CheckEqual((int)g.mem.U16(ent + (uint)GL.gentity_t.disconnectedLinks), 0, "connect empties the entity's ring");
            rig.Check(Live(z, nodeA) < liveA, "the link is still cut by the other entity");

            // G_FreeEntity of a DYNAMICPATH entity connects its paths: the graph is whole again.
            g.G_FreeEntity(ent2);
            rig.CheckEqual(g.PathFreeLinkInfos, 0x9ff, "G_FreeEntity returned the link infos");
            rig.CheckEqual(string.Join(";", Enumerable.Range(0, count).Select(i => Links(z, Node(g, i)))), before, "every node has its links live again");

            // ---- the script methods ----
            int number = g.mem.I32(ent + GE.s_number);
            var cutByScript = rig.CallMethod(0x0084b6a0, new T6HudRig.EntityArg(number));
            rig.Check(!cutByScript.Failed && 0x9ff - g.PathFreeLinkInfos == cuts, $"disconnectpaths cuts the links ({cutByScript})");
            var joined = rig.CallMethod(0x0084b720, new T6HudRig.EntityArg(number));
            rig.Check(!joined.Failed && g.PathFreeLinkInfos == 0x9ff, $"connectpaths connects them ({joined})");
            g.mem.I32(ent + GE.flags) &= ~0x800;
            var refused = rig.CallMethod(0x0084b6a0, new T6HudRig.EntityArg(number));
            rig.Check(refused.Failed && refused.Error!.Contains("cannot disconnect paths", StringComparison.Ordinal), $"disconnectpaths without DYNAMICPATH is a script error ({refused})");
            g.mem.U16(ent + GE.classname) = g.scr_const["script_brushmodel"];
            refused = rig.CallMethod(0x0084b720, new T6HudRig.EntityArg(number));
            rig.Check(refused.Failed && refused.Error!.Contains("script_brushmodel must have DYNAMICPATH set to connect paths", StringComparison.Ordinal), $"connectpaths on a brush model without DYNAMICPATH ({refused})");
            rig.CheckEqual(g.PathFreeLinkInfos, 0x9ff, "a refused call cuts nothing");

            // Path_AutoDisconnectPaths: only entities with flags 0x800 and 0x40000000.
            g.mem.I32(ent + GE.flags) |= 0x800;
            g.Path_AutoDisconnectPaths();
            rig.CheckEqual(g.PathFreeLinkInfos, 0x9ff, "auto disconnect skips an entity without flags 0x40000000");
            g.mem.I32(ent + GE.flags) |= 0x40000000;
            g.Path_AutoDisconnectPaths();
            rig.CheckEqual(0x9ff - g.PathFreeLinkInfos, cuts, "auto disconnect cuts for an entity with flags 0x40000800");
            g.Path_ConnectPathsForEntity(ent);
        }
        finally
        {
            for (int i = 0; i < count; ++i)
            {
                uint node = Node(g, i);
                savedNodes[i].CopyTo(z.Span(node, L.pathnode_t.Size));
                if (savedLinks[i].Length != 0)
                    savedLinks[i].CopyTo(z.Span(Link(z, node, 0), savedLinks[i].Length));
            }
            g.PathNodesInUse = savedInUse;
            g.Path_InitPaths();
        }
    }

    // allowbottargetting (00849520), setmovingplatformenabled (00843070), ismovingplatform (008430d0), getmins / getabsmins /
    // getabsmaxs (00849600 / 00849640 / 00849660), and SV_LinkEntity's world bounds of a rotated brush model (005e2320).
    [HudSuite("map-entity-methods")]
    static void MapEntityMethods(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-65536, -65536, -65536], [65536, 65536, 65536]);
        uint ent = g.G_Spawn();
        int number = g.mem.I32(ent + GE.s_number);
        var self = new T6HudRig.EntityArg(number);

        rig.Check(!rig.CallMethod(0x00849520, self, 0).Failed && (g.mem.I32(ent + GE.flags) & 0x20) == 0x20, "allowbottargetting(0) sets flags 0x20");
        rig.Check(!rig.CallMethod(0x00849520, self, 1).Failed && (g.mem.I32(ent + GE.flags) & 0x20) == 0, "allowbottargetting(1) clears flags 0x20");

        uint eFlags2 = ent + (uint)(GE.s_lerp + GL.LerpEntityState.eFlags2);
        g.mem.U32(eFlags2) = 0x10;
        rig.CheckResult(rig.CallMethod(0x008430d0, self), "int:0", "ismovingplatform: 0 without the bit");
        rig.Check(!rig.CallMethod(0x00843070, self, 1).Failed && g.mem.U32(eFlags2) == 0x80000010, "setmovingplatformenabled(1) sets eFlags2 bit 31");
        rig.CheckResult(rig.CallMethod(0x008430d0, self), "int:-2147483648", "ismovingplatform: the bit as it stands in the word");
        rig.Check(!rig.CallMethod(0x00843070, self, 0).Failed && g.mem.U32(eFlags2) == 0x10, "setmovingplatformenabled(0) clears it");
        rig.Check(rig.CallMethod(0x00843070, new T6HudRig.EntityArg(0, 1), 1).Failed, "setmovingplatformenabled on a non-entity object is an error");

        g.mem.I32(ent + GE.s_eFlags) = 0x40;
        rig.Check(!rig.CallMethod(0x00453120, self, 1).Failed && g.mem.I32(ent + GE.s_eFlags) == 0x2040, "setcheapflag(1) sets eFlags 0x2000");
        rig.Check(!rig.CallMethod(0x00453120, self, 0).Failed && g.mem.I32(ent + GE.s_eFlags) == 0x40, "setcheapflag(0) clears it");
        rig.CheckResult(rig.CallMethod(0x00453120, new T6HudRig.EntityArg(0, 1), 1), "error:not an entity", "setcheapflag on a non-entity object");

        // gettouchingvolume (00849ce0): the linked entities in the box origin + mins .. origin + maxs
        uint boxed = g.G_Spawn();
        g.mem.F32(boxed + GE.r_currentOrigin) = 5000; g.mem.F32(boxed + GE.r_currentOrigin + 4) = 5000; g.mem.F32(boxed + GE.r_currentOrigin + 8) = 5000;
        for (uint i = 0; i < 12; i += 4) { g.mem.F32(boxed + GE.r_mins + i) = -8; g.mem.F32(boxed + GE.r_maxs + i) = 8; }
        g.mem.I32(boxed + GE.r_contents) = 1;
        g.TestLinkEntity(boxed);
        int boxedNumber = g.mem.I32(boxed + GE.s_number);
        rig.Check(g.TouchingVolume([5000, 5000, 5000], [-32, -32, -32], [32, 32, 32]).SequenceEqual([boxedNumber]), "gettouchingvolume: the entity in the box");
        rig.Check(g.TouchingVolume([5000, 5000, 5100], [-32, -32, -32], [32, 32, 32]).Count == 0, "gettouchingvolume: a box above it is empty");
        rig.Check(g.TouchingVolume([5000, 5000, 5100], [-200, -200, -1], [200, 200, 1]).SequenceEqual([boxedNumber]), "gettouchingvolume: a flat box grows in z to its width (00466c90) and reaches it");
        g.mem.I32(boxed + GE.r_contents) = 8;
        rig.Check(g.TouchingVolume([5000, 5000, 5000], [-32, -32, -32], [32, 32, 32]).Count == 0, "gettouchingvolume: contents outside the mask 0xbfa3fff7 are not returned");
        g.mem.I32(boxed + GE.r_contents) = 1;
        rig.Check(!rig.CallFn(0x00849ce0, new T6HudRig.VectorArg(5000, 5000, 5000), new T6HudRig.VectorArg(-32, -32, -32), new T6HudRig.VectorArg(32, 32, 32)).Failed, "gettouchingvolume: the builtin returns its array");
        g.G_FreeEntity(boxed);

        // ---- a brush model's world bounds: the box rotated by the entity's angles, one unit of slack ----
        g.mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) = 1;
        float[] mins = [-10, -40, 0], maxs = [30, 20, 64], origin = [100, 200, 300];
        for (int i = 0; i < 3; ++i)
        {
            g.mem.F32(ent + GE.r_mins + (uint)i * 4) = mins[i];
            g.mem.F32(ent + GE.r_maxs + (uint)i * 4) = maxs[i];
            g.mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = origin[i];
        }
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        foreach (var angles in (float[][])[[0, 0, 0], [0, 90, 0], [0, 180, 0], [30, 45, 0], [-20, 135, 60], [90, 0, 0]])
        {
            for (int i = 0; i < 3; ++i)
                g.mem.F32(ent + GE.r_currentAngles + (uint)i * 4) = angles[i];
            g.TestLinkEntity(ent);
            // The oracle: the eight corners through Quake's AngleVectors (forward, -right as left, up), in doubles.
            double lo0 = double.MaxValue, lo1 = double.MaxValue, lo2 = double.MaxValue, hi0 = double.MinValue, hi1 = double.MinValue, hi2 = double.MinValue;
            T6View.AngleVectors(new Vector3(angles[0], angles[1], angles[2]), out var forward, out var right, out var up);
            for (int corner = 0; corner < 8; ++corner)
            {
                double x = (corner & 1) != 0 ? maxs[0] : mins[0], y = (corner & 2) != 0 ? maxs[1] : mins[1], zz = (corner & 4) != 0 ? maxs[2] : mins[2];
                double wx = origin[0] + x * forward.X - y * right.X + zz * up.X;
                double wy = origin[1] + x * forward.Y - y * right.Y + zz * up.Y;
                double wz = origin[2] + x * forward.Z - y * right.Z + zz * up.Z;
                lo0 = Math.Min(lo0, wx); lo1 = Math.Min(lo1, wy); lo2 = Math.Min(lo2, wz);
                hi0 = Math.Max(hi0, wx); hi1 = Math.Max(hi1, wy); hi2 = Math.Max(hi2, wz);
            }
            string what = $"angles ({angles[0]}, {angles[1]}, {angles[2]})";
            rig.Check(Math.Abs(g.mem.F32(absmin) - (lo0 - 1)) < 0.01 && Math.Abs(g.mem.F32(absmin + 4) - (lo1 - 1)) < 0.01 && Math.Abs(g.mem.F32(absmin + 8) - (lo2 - 1)) < 0.01,
                $"{what}: absmin ({g.mem.F32(absmin)}, {g.mem.F32(absmin + 4)}, {g.mem.F32(absmin + 8)}) is the rotated box's minimum minus 1 ({lo0 - 1:F3}, {lo1 - 1:F3}, {lo2 - 1:F3})");
            rig.Check(Math.Abs(g.mem.F32(absmax) - (hi0 + 1)) < 0.01 && Math.Abs(g.mem.F32(absmax + 4) - (hi1 + 1)) < 0.01 && Math.Abs(g.mem.F32(absmax + 8) - (hi2 + 1)) < 0.01,
                $"{what}: absmax ({g.mem.F32(absmax)}, {g.mem.F32(absmax + 4)}, {g.mem.F32(absmax + 8)}) is the rotated box's maximum plus 1 ({hi0 + 1:F3}, {hi1 + 1:F3}, {hi2 + 1:F3})");
        }
        // unrotated: exactly origin + mins - 1 .. origin + maxs + 1
        for (int i = 0; i < 3; ++i)
            g.mem.F32(ent + GE.r_currentAngles + (uint)i * 4) = 0;
        g.TestLinkEntity(ent);
        rig.Check(g.mem.F32(absmin) == 89f && g.mem.F32(absmin + 4) == 159f && g.mem.F32(absmin + 8) == 299f && g.mem.F32(absmax) == 131f && g.mem.F32(absmax + 4) == 221f && g.mem.F32(absmax + 8) == 365f,
            "an unrotated brush model's bounds are exact");

        rig.CheckResult(rig.CallMethod(0x00849600, self), "vector:(-10, -40, 0)", "getmins");
        rig.CheckResult(rig.CallMethod(0x00849620, self), "vector:(30, 20, 64)", "getmaxs");
        rig.CheckResult(rig.CallMethod(0x00849640, self), "vector:(89, 159, 299)", "getabsmins");
        rig.CheckResult(rig.CallMethod(0x00849660, self), "vector:(131, 221, 365)", "getabsmaxs");
    }

    // A brush with side planes and no vertices (retail data: mp_pod brushes 653, 946, 1843, 2845..2852): the GJK brush geom
    // sees the one vertex the brush's verts pointer addresses (gjk_brush_t::support 00738fe0 reads verts[0] unconditionally).
    // It was an IndexOutOfRangeException in a bot's step slide move on mp_pod.
    [HudSuite("gjk-brush-no-verts")]
    static void GjkBrushNoVerts(T6HudRig rig)
    {
        var clip = new T6ClipMap
        {
            Planes = [new(new Vector3(0, 0, 1), 10f, 2, 0)],
            Sides = [new(0, 1, 0)],
            BrushVerts = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9), new(10, 11, 12), new(13, 14, 15)],
            Brushes =
            [
                new(new Vector3(0, 0, 0), 1, new Vector3(1, 1, 1), 1, 0, new int[6], new int[6], 2, 0, 0),      // an ordinary brush: verts 0..1
                new(new Vector3(0, 0, 0), 1, new Vector3(1, 1, 1), 1, 0, new int[6], new int[6], 0, 2, 0),      // sides, no verts, pointer at vert 2
                new(new Vector3(0, 0, 0), 1, new Vector3(1, 1, 1), 0, 0, new int[6], new int[6], 0, 2, 0),      // no sides: an AABB, no verts needed
                new(new Vector3(0, 0, 0), 1, new Vector3(1, 1, 1), 1, 0, new int[6], new int[6], 3, 2, 0),      // the next brush: verts 2..4
            ],
        };
        var map = new T6CollisionMap(clip);
        rig.CheckEqual(map.BrushVerts[0].Length, 2, "an ordinary brush keeps its vertices");
        rig.CheckEqual(map.BrushVerts[3].Length, 3, "the brush after it keeps its vertices");
        rig.CheckEqual(map.BrushVerts[2].Length, 0, "a brush without sides has no vertex list (it is an AABB geom)");
        rig.Check(map.BrushVerts[1].Length == 1 && map.BrushVerts[1][0] == new Vector3(7, 8, 9), "sides and no vertices: the vertex its pointer addresses");
        var geom = new T6GjkBrush { Vertices = map.BrushVerts[1], Mins = clip.Brushes[1].Mins, Maxs = clip.Brushes[1].Maxs, Sides = map.BrushSides[1] };
        foreach (Vector3 dir in (Vector3[])[new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0.3f, -0.8f, 0.5f)])
        {
            Vector3 index = default;
            geom.Support(dir, out Vector3 vertex, ref index);
            rig.Check(vertex == new Vector3(7, 8, 9) && BitConverter.SingleToInt32Bits(index.X) == 0, $"support along {dir} is that vertex, index 0");
        }
        Span<Vector3> vertices = stackalloc Vector3[1], indices = stackalloc Vector3[1];
        Vector3 cached = default;
        geom.Support(new(1, 0, 0), out _, ref cached);
        geom.GetSimplex([cached], 1, vertices, indices);
        rig.Check(vertices[0] == new Vector3(7, 8, 9), "get_simplex returns it for the cached index");
        bool threw = false;
        try
        {
            _ = new T6CollisionMap(new T6ClipMap { Planes = clip.Planes, Sides = clip.Sides, BrushVerts = clip.BrushVerts,
                Brushes = [new(new Vector3(0, 0, 0), 1, new Vector3(1, 1, 1), 1, 0, new int[6], new int[6], 0, 5, 0)] });
        }
        catch (InvalidDataException) { threw = true; }
        rig.Check(threw, "a vertex pointer at the end of the array is refused loudly (retail would read past it)");
    }
}
