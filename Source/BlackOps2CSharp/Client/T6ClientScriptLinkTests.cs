using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // linkto / unlink on client script entities: the link matrix, the linked pose each frame, and the link's end.
    [HudSuite("csc-client-links")]
    static void Links(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        f.Admit();
        int start = f.Time;
        f.SetClientTime(start);
        // (The parameters of the last builtin call leave the VM stack before the frame runs threads on it.)
        void At(int milliseconds) { f.Reset(); f.SetClientTime(start + milliseconds); f.Runtime.Frame(); }
        static scr_entref_t Ref(int number) => new((ushort)number, 0, 0);
        static bool Near(Vector3 a, Vector3 b) => (a - b).Length() < 0.001f;
        Vector3 Offset(int number) { var axis = world.RequireClientCent(number).Link!.Axis; return new(axis[9], axis[10], axis[11]); }

        // The link matrix is the child in the parent's space; the frame poses the child from the parent's pose.
        int parent = f.Spawn(100, 0, 0, "script_origin");
        int child = f.Spawn(110, 0, 0, "script_origin");
        rig.Check(child > parent, "the child is processed after its parent");
        f.On(0x007c6cb0, child, Ref(parent));
        var link = world.RequireClientCent(child).Link;
        rig.Check(link is { LinkEnt: var linked, Tag: null } && linked == parent, "linkto records the parent, with no tag");
        rig.Check(Offset(child) == new Vector3(10, 0, 0) && link!.Axis[0] == 1f && link.Axis[4] == 1f && link.Axis[8] == 1f, "the link matrix is the child's base pose in the parent's space");
        rig.CheckEqual(f.EntityNumber(f.On(0x007cf110, child)), parent, "getparententity answers the linked parent");
        // (One command at a time: a turn and a move on one entity share the cgScriptMover_s members.)
        f.On(0x00521170, parent, 90f, 1f);
        At(1001);
        var childEntity = world.FakeEntities.FindEntity(child)!;
        rig.Check(Near(childEntity.Origin, new(100, 10, 0)), "the child follows the parent's turn");
        rig.Check(Near(childEntity.Angles, new(0, 90, 0)), "the child takes the parent's angles");
        f.On(0x0068c430, parent, new float[] { 100, 0, 50 }, 1f);
        At(2100);
        rig.Check(Near(world.FakeEntities.FindEntity(parent)!.Origin, new(100, 0, 50)), "the parent moved");
        rig.Check(Near(childEntity.Origin, new(100, 10, 50)), "the child follows the parent's move");

        // A second linkto to the same parent keeps the first matrix.
        f.On(0x007c6cb0, child, Ref(parent));
        rig.Check(Offset(child) == new Vector3(10, 0, 0), "linking again to the same parent changes nothing");

        // unlink frees the link: the child stays where the last linked frame left it.
        f.On(0x007c6db0, child);
        rig.Check(world.RequireClientCent(child).Link == null, "unlink frees the link");
        rig.Check(f.On(0x007cf110, child).type == VarType.VAR_UNDEFINED, "getparententity without a link");
        f.On(0x0068c430, parent, new float[] { 0, 0, 0 }, 1f);
        At(4000);
        rig.Check(Near(childEntity.Origin, new(100, 10, 50)), "an unlinked child no longer follows");

        // A parent that goes away takes the link with it (CG_UpdateFakeEntityLink in the child's frame).
        f.On(0x007c6cb0, child, Ref(parent));
        rig.Check(world.RequireClientCent(child).Link != null, "linked again");
        f.On(0x007c2a10, parent);
        At(4050);
        rig.Check(world.RequireClientCent(child).Link == null, "the link is freed once the parent is gone");

        // A parent the snapshot does not hold: the identity matrix, freed by the next frame.
        f.On(0x007c6cb0, child, Ref(50));
        link = world.RequireClientCent(child).Link;
        rig.Check(link is { LinkEnt: 50 } && Offset(child) == Vector3.Zero && link.Axis[0] == 1f, "a link to an entity outside the snapshot is the identity");
        At(4100);
        rig.Check(world.RequireClientCent(child).Link == null, "and does not outlive the frame");

        // Parent 0x3ff unlinks.
        int other = f.Spawn(0, 0, 0, "script_origin");
        f.On(0x007c6cb0, child, Ref(other));
        f.On(0x007c6cb0, child, Ref(0x3ff));
        rig.Check(world.RequireClientCent(child).Link == null, "linkto entity 0x3ff frees the link");

        // Tags: the parent's DObj tag matrix; tag_origin is refused; a missing tag (or no DObj) is the identity.
        world.DObjs.Bind(request => request.Tag == "tag_test"
            ? new(T6WeaponBoltPose.Result.Bone, new(new(0, 0, 50), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ))
            : new(T6WeaponBoltPose.Result.MissingBone, default));
        world.RequireClientCent(other).HasDObj = true;
        int tagged = f.Spawn(10, 0, 0, "script_origin");
        f.On(0x007c6cb0, tagged, Ref(other), "tag_test");
        rig.Check(world.RequireClientCent(tagged).Link is { Tag: "tag_test" } && Offset(tagged) == new Vector3(10, 0, -50), "a tag link is relative to the tag's matrix");
        int missing = f.Spawn(10, 0, 0, "script_origin");
        f.On(0x007c6cb0, missing, Ref(other), "tag_absent", new float[] { 0, 0, 0 }, new float[] { 0, 0, 0 });
        rig.Check(world.RequireClientCent(missing).Link is { Tag: "tag_absent" } && Offset(missing) == new Vector3(10, 0, 0), "a tag the DObj lacks is the identity at the world origin");
        int origin = f.Spawn(10, 0, 0, "script_origin");
        f.On(0x007c6cb0, origin, Ref(other), "tag_origin");
        rig.Check(world.RequireClientCent(origin).Link is { Tag: null } && Offset(origin) == new Vector3(10, 0, 0), "tag_origin links to the entity itself");

        // Only client script entities link.
        rig.CheckEqual(f.Error(() => f.On(0x007c6cb0, 5, Ref(other))), "LinkTo: Only works on fake entities\n", "linkto on a packet entity");
        rig.CheckEqual(f.Error(() => f.On(0x007c6db0, 5)), "Unlink: Only works on fake entities\n", "unlink on a packet entity");
    }
}
