using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // The client triggers at run time (T6ClientTriggers.cs): the link of a trigger, CG_EntityContact for the radius
    // and box shapes, istouching, and the touch pass of the local player with its pending / current lists.
    [HudSuite("csc-client-triggers")]
    static void Triggers(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        var instance = f.Instance;
        f.Admit();
        Console.WriteLine($"csc-client-triggers: the map's client triggers: {world.ClientTriggerSummary()}");

        // ---- spawn and link ----
        int radius = world.SpawnClientEntityFromFields(instance, ("classname", "trigger_radius"), ("spawnflags", "128"),
            ("origin", "5000 6000 100"), ("radius", "50"), ("height", "80"));
        int box = world.SpawnClientEntityFromFields(instance, ("classname", "trigger_box"), ("spawnflags", "128"),
            ("origin", "7000 6000 100"), ("angles", "0 90 0"), ("width", "200"), ("length", "40"), ("height", "60"));
        var radiusCent = world.RequireClientCent(radius);
        var boxCent = world.RequireClientCent(box);
        rig.Check((radiusCent.Flags & 0x1c0000) == 0xc0000 && (boxCent.Flags & 0x1c0000) == 0x140000, "the radius and box triggers carry their shape bits");
        rig.Check(!radiusCent.TriggerLinked, "a trigger is not linked before its first frame");
        world.ProcessClientScriptEntities(f.Runtime);
        rig.Check(radiusCent.TriggerLinked && radiusCent.AbsMin == new Vector3(4950, 5950, 100) && radiusCent.AbsMax == new Vector3(5050, 6050, 180),
            $"CG_LinkEntity gives a radius trigger its cylinder's box ({radiusCent.AbsMin}, {radiusCent.AbsMax})");
        rig.Check(boxCent.TriggerLinked, "the box trigger is linked by its first frame too");

        // ---- CG_EntityContact: the radius trigger ----
        Vector3 Lo(float x, float y, float z) => new(x - 15, y - 15, z);
        Vector3 Hi(float x, float y, float z) => new(x + 15, y + 15, z + 70);
        bool Radius(float x, float y, float z) => world.EntityContact(Lo(x, y, z), Hi(x, y, z), radius);
        rig.Check(Radius(5000, 6000, 100), "a hull at the cylinder's axis touches it");
        rig.Check(Radius(5064, 6000, 100) && !Radius(5066, 6000, 100), "the reach is the radius plus the hull's half width (65)");
        rig.Check(!Radius(5000, 6000, 180) && Radius(5000, 6000, 179), "the hull's floor must be under the cylinder's top");
        rig.Check(!Radius(5000, 6000, 30) && Radius(5000, 6000, 31), "the hull's top must be above the cylinder's floor");
        rig.Check(!world.EntityContact(Lo(5000, 6000, 100), Hi(5000, 6000, 100), f.Spawn(5000, 6000, 100)), "an entity that is no trigger is never touched");

        // ---- CG_EntityContact: the box trigger (200 x 40 x 60, turned 90 degrees: long along y) ----
        bool Box(float x, float y, float z) => world.EntityContact(Lo(x, y, z), Hi(x, y, z), box);
        rig.Check(Box(7000, 6000, 80), "a hull through the box's centre touches it");
        rig.Check(Box(7000, 6110, 80) && !Box(7000, 6120, 80), "along the turned box's length the reach is 100 plus the hull's half width");
        rig.Check(Box(7030, 6000, 80) && !Box(7040, 6000, 80), "across it the reach is 20 plus the hull's half width");
        rig.Check(!Box(7000, 6000, 200) && !Box(7000, 6000, -60), "above and below the box nothing touches");

        // ---- istouching ----
        // The local player (entity 0, a player at the origin of its player state) and a trigger around it.
        int near = world.SpawnClientEntityFromFields(instance, ("classname", "trigger_radius"), ("spawnflags", "128"),
            ("origin", "10 0 0"), ("radius", "40"), ("height", "80"));
        int once = world.SpawnClientEntityFromFields(instance, ("classname", "trigger_radius"), ("spawnflags", "128"),
            ("origin", "0 10 0"), ("radius", "40"), ("height", "80"), ("wait", "-1"));
        int Touching(int self, int other) => unchecked((int)f.On(0x007cac80, self, new scr_entref_t((ushort)other, 0, 0)).u);
        rig.CheckEqual(Touching(0, near), 1, "player istouching(trigger) inside it");
        rig.CheckEqual(Touching(near, 0), 1, "trigger istouching(player) is the same test");
        rig.CheckEqual(Touching(0, radius), 0, "player istouching a far trigger");
        rig.CheckEqual(Touching(radius, 0), 0, "and the far trigger the player");
        rig.CheckEqual(f.Error(() => Touching(near, radius)), "istouching cannot be called on 2 brush/cylinder/box entities", "two volumes are the script error");
        int plain = f.Spawn(10, 0, 0);
        rig.CheckEqual(Touching(plain, near), 0, "an entity without solid and without a DObj touches nothing");
        rig.CheckEqual(Touching(0, plain), 0, "and an entity that is no trigger is not touched");

        // ---- the touch pass ----
        world.DObjs.BindExistence(_ => true);
        rig.CheckEqual(world.PendingTriggerList.Count, 0, "nothing is pending before a player was processed");
        f.SetClientTime(f.Time);
        f.Runtime.Frame();
        f.SetClientTime(f.Time + 16);
        f.Runtime.Frame();
        var pending = world.PendingTriggerList.Select(info => (int)info.Entnum).OrderBy(number => number).ToArray();
        // (The map's own trigger around the world origin is touched too.)
        rig.Check(pending.Contains(near) && pending.Contains(once) && pending.Distinct().Count() == pending.Length &&
            !pending.Contains(radius) && !pending.Contains(box) && world.PendingTriggerList.All(info => info.OtherEntnum == 0),
            $"the player's frame queues each trigger it stands in once ({string.Join(",", pending)})");
        int notified = world.TriggerNotifies;
        f.SetClientTime(f.Time + 32);
        f.Runtime.Frame();
        rig.Check(world.TriggerNotifies >= notified + 2 && world.CurrentTriggerList.Count == 0,
            $"the next frame notifies \"trigger\" for each queued pair and empties the current list ({world.TriggerNotifies - notified})");
        rig.Check((world.RequireClientCent(once).Flags1 & 1) != 0 && (world.RequireClientCent(near).Flags1 & 1) == 0,
            "a \"wait <= 0\" trigger runs codescripts/delete on its touch (the delete follows the script's wait)");
        // A trigger that is freed between the touch and the notify drops its pair.
        notified = world.TriggerNotifies;
        world.FreeClientEntity(near);
        f.SetClientTime(f.Time + 48);
        f.Runtime.Frame();
        rig.Check(world.CurrentTriggerList.Count == 0 && world.PendingTriggerList.All(info => info.Entnum != near),
            "a pair whose trigger left is dropped, and a freed trigger is touched no more");
        Console.WriteLine($"csc-client-triggers: {world.ClientTriggerSummary()}");
    }
}
