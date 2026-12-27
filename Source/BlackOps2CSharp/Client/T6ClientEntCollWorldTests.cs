using System.Numerics;

namespace T6.Game;

// The cgame entity collision sectors (T6ClientEntCollWorld.cs): cg_colltree.cpp's clear / link / sort / unlink and
// cg_world.cpp's CG_AreaEntities_r visiting order, on a world of 8000 x 8000 (root plane: axis 1 through y = 0). The expected
// sectors are worked out from the recovered code: the first allocation takes sector 2, the next sector 3, a freed sector goes to
// the head of the free list.
internal static class T6ClientEntCollWorldTests
{
    readonly struct BoxTest(T6ClientEntCollWorld world, Vector3 mins, Vector3 maxs) : IT6ClientEntityAreaTest
    {
        public bool InArea(int entity)
        {
            var (lo, hi) = world.LinkBounds(entity);
            return mins.X <= hi.X && mins.Y <= hi.Y && mins.Z <= hi.Z && lo.X <= maxs.X && lo.Y <= maxs.Y && lo.Z <= maxs.Z;
        }
    }

    static void Link(T6ClientEntCollWorld world, int entity, Vector3 lo, Vector3 hi) =>
        world.Link(entity, [lo.X, lo.Y, lo.Z], [hi.X, hi.Y, hi.Z]);

    static List<int> Area(T6ClientEntCollWorld world, Vector3 mins, Vector3 maxs, int maxCount, out bool complete)
    {
        var list = new List<int>();
        var test = new BoxTest(world, mins, maxs);
        complete = world.AreaEntities(mins, maxs, ref test, list, maxCount);
        return list;
    }

    [HudSuite("client-ent-coll-world")]
    static void Sectors(T6HudRig rig)
    {
        var world = new T6ClientEntCollWorld();
        rig.Check(!world.Initialized, "a world nothing has cleared is not initialised");
        world.Clear(new(-4000, -4000, -1000), new(4000, 4000, 1000));
        rig.Check(world.Initialized, "CG_ClearEntityCollWorld initialises it");

        // A straddles the root plane (y = 0) and stays in the root; B lies above it (child 0), C below (child 1): each
        // allocates a sector when the root is sorted.
        Link(world, 7, new(-10, -5, 0), new(10, 5, 50));
        Link(world, 3, new(990, 990, 0), new(1010, 1010, 50));
        Link(world, 5, new(990, -1010, 0), new(1010, -990, 50));
        rig.CheckEqual(world.SectorOf(7), 1, "an entity that straddles the plane stays in the root");
        rig.CheckEqual(world.SectorOf(3), 2, "an entity above the plane moves to a new child 0 (sector 2)");
        rig.CheckEqual(world.SectorOf(5), 3, "an entity below the plane moves to a new child 1 (sector 3)");
        rig.CheckEqual(world.LinkedCount, 3, "three entities are linked");

        var everything = Area(world, new(-5000, -5000, -2000), new(5000, 5000, 2000), 0x400, out bool complete);
        rig.Check(complete && everything.SequenceEqual([7, 3, 5]),
            "a box over everything lists the root, then child 0, then child 1 (sector order, not entity order): " + string.Join(",", everything));
        var above = Area(world, new(900, 900, -10), new(1100, 1100, 100), 0x400, out _);
        rig.Check(above.SequenceEqual([3]), "a box above the plane lists the root's overlapping entities and child 0's: " + string.Join(",", above));
        var below = Area(world, new(900, -1100, -10), new(1100, -900, 100), 0x400, out _);
        rig.Check(below.SequenceEqual([5]), "a box below the plane lists child 1's: " + string.Join(",", below));
        var capped = Area(world, new(-5000, -5000, -2000), new(5000, 5000, 2000), 2, out complete);
        rig.Check(!complete && capped.SequenceEqual([7, 3]), "a full list stops the walk: " + string.Join(",", capped));

        // Re-linking into the same sector only refreshes the link bounds.
        Link(world, 7, new(-20, -4, 0), new(20, 4, 60));
        rig.CheckEqual(world.SectorOf(7), 1, "a relink into the same sector keeps it");
        rig.CheckEqual(world.LinkBounds(7).Maxs.Z, 60f, "a relink refreshes the link bounds");

        // A moved entity leaves its sector; the emptied sector returns to the free list and is the next one allocated.
        world.Unlink(3);
        rig.CheckEqual(world.SectorOf(3), 0, "an unlinked entity has no sector");
        rig.CheckEqual(world.LinkedCount, 2, "two entities stay linked");
        Link(world, 3, new(990, 990, 0), new(1010, 1010, 50));
        rig.CheckEqual(world.SectorOf(3), 2, "the sector freed by the unlink is the next allocated");
        Link(world, 3, new(-1010, 990, 0), new(-990, 1010, 50));
        rig.CheckEqual(world.SectorOf(3), 4, "an entity left of child 0's plane (x = 0) moves to a new child 1 of it (sector 4)");

        // Entity-number order inside one sector.
        Link(world, 9, new(1500, 1500, 0), new(1510, 1510, 50));
        Link(world, 4, new(1500, 1500, 0), new(1510, 1510, 50));
        var sector = Area(world, new(1400, 1400, -10), new(1600, 1600, 100), 0x400, out _);
        rig.Check(sector.SequenceEqual([4, 9]), "a sector's list is ascending by entity number: " + string.Join(",", sector));

        world.Unlink(9); world.Unlink(4); world.Unlink(3); world.Unlink(5); world.Unlink(7);
        rig.CheckEqual(world.LinkedCount, 0, "everything unlinked");
        Link(world, 11, new(990, 990, 0), new(1010, 1010, 50));
        rig.CheckEqual(world.SectorOf(11), 3, "the sector freed last (5's, after 9/4's 6 and 5, 3's 4 and 2) is allocated first");

        world.Reset();
        rig.Check(!world.Initialized, "Reset returns to the uninitialised state");
    }

    [HudSuite("client-ent-coll-world")]
    static void Subdivision(T6HudRig rig)
    {
        // An area at most 512 wide is never split: entities of a small world stay in the root whichever side they are on.
        var small = new T6ClientEntCollWorld();
        small.Clear(new(0, 0, 0), new(400, 400, 100));
        Link(small, 1, new(300, 300, 0), new(310, 310, 10));
        Link(small, 2, new(10, 10, 0), new(20, 20, 10));
        rig.CheckEqual(small.SectorOf(1), 1, "an entity of a world no wider than 512 stays in the root (above)");
        rig.CheckEqual(small.SectorOf(2), 1, "an entity of a world no wider than 512 stays in the root (below)");
        var list = Area(small, new(0, 0, -10), new(400, 400, 200), 0x400, out _);
        rig.Check(list.SequenceEqual([1, 2]), "the root's list is ascending by entity number: " + string.Join(",", list));
    }
}
