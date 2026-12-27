using System.Numerics;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Independent policy consumers record real resource-operation contracts.
    // This fixture does not certify native body/render production acceptance.
    sealed class DynEntFixtureResources : IT6ClientDynEntModelResources
    {
        internal sealed class Resource(ushort id, Frame pose)
        { internal readonly ushort Id = id; internal Frame Pose = pose; internal bool Physics = true, Linked = true; internal float Burn; }
        internal readonly List<string> Actions = [];
        internal readonly Dictionary<ushort, Resource> Live = [];
        public void Prepare(uint model) => Actions.Add($"prepare:{model}");
        public object Create(ushort id, uint model, int entity, int generation, int begin,
            Matrix4x4 transform, T6ClientDebrisBodies.Hit hit, T6DestructiblePhysicsCapture.Preset? presetOverride)
        {
            var resource = new Resource(id, new(transform.Translation, Quaternion.CreateFromRotationMatrix(transform)));
            Live.Add(id, resource); Actions.Add($"create:{id}"); return resource;
        }
        public Frame CompletedPose(object resource) => ((Resource)resource).Pose;
        public bool HasPhysics(object resource) => ((Resource)resource).Physics;
        public void RecreatePhysics(object resource)
        { var body = (Resource)resource; body.Physics = true; Actions.Add($"physics-create:{body.Id}"); }
        public void DestroyPhysics(object resource)
        { var body = (Resource)resource; body.Physics = false; Actions.Add($"physics-destroy:{body.Id}"); }
        public void Unlink(object resource)
        { var body = (Resource)resource; body.Linked = false; Live.Remove(body.Id); Actions.Add($"unlink:{body.Id}"); }
        public void PublishBurn(object resource, float amount) => ((Resource)resource).Burn = amount;
    }

    [HudSuite("client-dynent-models")]
    static void ExtraDynEnts(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint frag = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, frag);
        var effects = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        var resources = new DynEntFixtureResources();
        int clock = 0, limit = 256;
        bool split = false;
        using var owner = new T6ClientDynEntModels(100, resources, effects, frag,
            () => clock, () => limit, () => split, () => new[] { Vector3.Zero });
        effects.ResolveBolt = owner.ResolveBolt;
        bool rejects = false;
        try { Spawn(7); } catch (InvalidOperationException) { rejects = true; }
        rig.Check(rejects && owner.Count == 0 && resources.Live.Count == 0, "source precache failure admits no pool slot/body");
        owner.Prepare(1);
        ushort a = Spawn(100), b = Spawn(10);
        rig.Check(a == 100 && b == 101 && owner.Count == 2 && owner.HighWatermark == 102,
            "ascending extra slots begin at actual original model count");
        var old = owner.CaptureBolt(a);
        owner.Destroy(a);
        rig.Check(owner.Count == 1 && owner.HighWatermark == 102 && !owner.ResolveBolt(old, 0).Available,
            "interior retirement preserves high watermark and retires captured incarnation");
        rig.Check(resources.Actions.TakeLast(2).SequenceEqual(new[] { "physics-destroy:100", "unlink:100" }),
            "source destroys real physics before renderer/collision unlink");
        a = Spawn(200);
        rig.Check(a == 100 && !owner.ResolveBolt(old, 0).Available && owner.ResolveBolt(owner.CaptureBolt(a), 0).Available,
            "slot reuse owns a fresh identity without reviving old FX bindings");
        limit = 1;
        var cleanupVictim = owner.CaptureBolt(a);
        a = Spawn(300);
        rig.Check(a == 100 && owner.Count == 2 && !owner.ResolveBolt(cleanupVictim, 0).Available && resources.Live.ContainsKey(b),
            "cleanup retires greatest squared distance then admits ascending freed slot");
        owner.Destroy(a); limit = 0;
        a = Spawn(5);
        rig.Check(owner.Count == 1 && resources.Live.Count == 2 && a == 100,
            "source cleanup may select a retained unlinked hole and decrement its counter without destroying another live resource");
        owner.Clear(); effects.Clear(); limit = 256;
        rig.Check(owner.Count == 0 && owner.HighWatermark == 100 && resources.Live.Count == 0,
            "level reset retires actual resources and zeros source extra counter");

        a = Spawn(100); b = Spawn(10); clock = 0;
        owner.SetFadeOut(a); owner.SetFadeOut(b);
        clock = 25000; owner.Frame();
        rig.Check(owner.Require(a).FadeTime == 0 && owner.Count == 2, "fade starts strictly after25seconds");
        clock = 25001; owner.Frame();
        rig.Check(owner.Require(a).FadeTime == 1, "fade time owns exact uint16 elapsed-minus25000");
        clock = 26000; owner.Frame();
        rig.Check(owner.Require(a).FadeTime == 1000 && owner.Count == 2, "fadeTime1000 preserves both models");
        clock = 26001; owner.Frame();
        rig.Check(owner.Count == 1 && resources.Live.ContainsKey(b) && owner.FadingCount == 1,
            "source forward swap removal defers swapped fading entry until following frame");
        owner.Frame();
        rig.Check(owner.Count == 0 && owner.FadingCount == 0, "next source frame retires deferred fading model");
        owner.Clear();

        clock = 0;
        var ids = Enumerable.Range(0, 33).Select(index => Spawn(index + 1)).ToArray();
        foreach (ushort id in ids.Take(32)) owner.SetFadeOut(id);
        clock = 42; owner.SetFadeOut(ids[32]);
        rig.Check(owner.FadingCount == 32 && owner.Count == 32 && !resources.Live.ContainsKey(ids[0]),
            "full32-entry fade list replaces first greatest signed-age candidate and destroys that source model");
        owner.Clear(); effects.Clear(); clock = 0;

        ids = Enumerable.Range(0, 17).Select(index => Spawn(index + 1)).ToArray();
        foreach (ushort id in ids) owner.SetBurning(id, true);
        rig.Check(owner.BurningCount == 16 && (owner.Require(ids[0]).Flags & 8) != 0,
            "burn overflow replaces first handle while source flag8 prevents evicted-body automatic reburn");
        owner.InheritBurnTime(ids[1], 2500); owner.Frame();
        rig.Check(Math.Abs(resources.Live[ids[1]].Burn - .5f) < .00001f,
            "inherited source burnTime reaches required per-instance shader payload");
        resources.Live[ids[1]].Physics = false;
        effects.Update(3422); clock = 3422; owner.Frame();
        rig.Check(resources.Live[ids[1]].Physics && resources.Actions.Contains("physics-create:101"),
            "source absolute-id staggered burn window recreates actual missing physics");
        effects.Update(6001); clock = 6001; owner.Frame();
        rig.Check(owner.BurningCount == 8, "burn pressure/retirement retains source forward swap iteration semantics");
        ushort scorchTime = owner.Require(ids[1]).BurnTime;
        owner.SetBurning(ids[1], false);
        rig.Check((owner.Require(ids[1]).Flags & 8) == 0 && owner.Require(ids[1]).BurnTime == scorchTime,
            "stopping burn clears source burning flag and retains authored scorch time");
        owner.Clear(); effects.Clear();

        ushort Spawn(float x) => owner.Spawn(1, 71, 9, clock, Matrix4x4.CreateTranslation(x, 0, 0),
            new(Vector3.Zero, Vector3.UnitX, 1));
    }
}
