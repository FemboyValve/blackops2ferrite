using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-collision")]
    static void CheckAuthoredFxCollision(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var graph = T6FxGraph.Capture(game.Database.Memory, game.WeaponDefs.Def(weapon).viewFlashEffect);
        var original = graph.Effects.Values.SelectMany(e => e.Elements).First();
        var definition = original with { Flags = 0, OnImpact = 0, Gravity = default,
            Reflection = new(.5f, 0), Velocities = [default, default], VelocityIntervals = 1,
            CollisionMins = new(-1, -2, -3), CollisionMaxs = new(1, 2, 3) };
        var cases = new (uint Flags, float Fraction, Vector3 Normal, Vector3 Velocity, Vector3 End,
            int Time, uint[] Bits, Vector3 ResultVelocity, int RestFraction)[]
        {
            (0x400, .25f, Vector3.UnitZ, new(10,20,-30), new(10,20,-30),1012,
                [0x40200000,0x40a00000,0xc0f00000],new(10,20,-30),255),
            (0,.25f,Vector3.UnitZ,new(10,20,-30),new(10,20,-30),1012,
                [0x40200000,0x40a00000,0xc0f00000],new(5,10,15),255),
            (0,.33f,Vector3.UnitX,new(10,20,-30),new(10,20,-30),1016,
                [0x40533334,0x40d33334,0xc11e6667],new(-5,10,-15),255),
            (0,0,Vector3.UnitZ,new(.1f,.1f,-.1f),new(1,2,3),1050,
                [0,0,0],Vector3.Zero,1),
        };
        foreach (var fixture in cases)
        {
            var state = new T6FxCollision.State(Vector3.Zero, 1000) { BaseVelocity = fixture.Velocity };
            Vector3 world = fixture.End, old = Vector3.Zero;
            int result = T6FxCollision.Respond(definition with { Flags = fixture.Flags }, state,
                Orientation.Identity, 0, 1000, 2000, 1000,
                new(fixture.Fraction, fixture.Normal, false, false), 1000, 1050, ref world, ref old, null);
            uint[] bits = [BitConverter.SingleToUInt32Bits(world.X), BitConverter.SingleToUInt32Bits(world.Y), BitConverter.SingleToUInt32Bits(world.Z)];
            rig.Check(result == fixture.Time && bits.SequenceEqual(fixture.Bits),
                $"original00819880 response impact floor/position flags={fixture.Flags:x} fraction={fixture.Fraction}");
            rig.Check(state.BaseVelocity == fixture.ResultVelocity && state.AtRestFraction == fixture.RestFraction,
                "original00819880 sampled restitution, zero-time progress and rest fraction");
        }
        var moving = new T6FxCollision.State(Vector3.Zero, 1000) { BaseVelocity = new(100, 0, 0) };
        var queries = new List<T6FxCollision.Query>();
        // Miss-only query observer verifies scheduling and authored shape transport;
        // it explicitly is not positive world collision acceptance.
        var advance = T6FxCollision.Update(definition with { Flags = 0x4200 }, moving, Orientation.Identity,
            0, 1000, 2000, 1000, 1121, query => { queries.Add(query); return new(1, Vector3.Zero, false, false); }, null);
        rig.Check(queries.Count == 3 && queries.Select(q => q.End.X).SequenceEqual(new[] { 5f, 10f, 12.1f }),
            "original colliding 50ms chunks plus remainder preserve cumulative base velocity");
        rig.Check(queries.All(q => q.Mins == definition.CollisionMins && q.Maxs == definition.CollisionMaxs &&
            q.ContentsMask == 0x2c11 && q.ContextMask == 0x811),
            "authored collision box and distinct source contents/context masks reach query owner");
        rig.Check(!advance.Remove && moving.Time == 1121, "ordinary colliding update advances retained clock");
        int calls = 0;
        moving.AtRestFraction = 1;
        var resting = T6FxCollision.Update(definition, moving,
            new(new(10,20,30),Vector3.UnitX,Vector3.UnitY,Vector3.UnitZ),
            0,1000,2000,1000,1200,q => { ++calls; throw new Exception("resting particle traced"); },null);
        rig.Check(calls == 0 && resting.Position == moving.Local + new Vector3(10,20,30),
            "original at-rest retained local origin follows frame without tracing");
        var impacts = new List<T6FxCollision.Impact>();
        var terminal = new T6FxCollision.State(Vector3.Zero,1000) { BaseVelocity = new(100,0,0) };
        var killed = T6FxCollision.Update(definition with { Flags = 0x600, OnImpact = 0x1234 },terminal,
            Orientation.Identity,0,1000,2000,1000,1050,
            _ => new(.25f,Vector3.UnitZ,false,false),impacts.Add);
        rig.Check(killed.Remove && killed.Time == 1012 && impacts.Count == 1 && impacts[0].Time == 1012 &&
            impacts[0].Effect == 0x1234 && impacts[0].Position == new Vector3(1.25f,0,0),
            "source kill-on-impact publishes child at collision time before terminal retirement");
        // Paired full unchanged0081a790 caller oracle: controlled trace only;
        // impact uses clipped world/time, death uses retained local/updateBegin.
        var storage = (Dictionary<uint, T6FxGraph.Effect>)graph.Effects;
        uint root = graph.Effects.Keys.First();
        var template = graph[root];
        var child = definition with { Index = 0, Type = 0, Spawn = new(1,0), Delay = default,
            Life = new(1000,0), SpawnOrigin = [default,default,default], OnImpact = 0,
            OnDeath = 0, Emitted = 0, Attached = 0, SpawnSound = "", Flags = 0 };
        storage[0x1234] = template with { Header = 0x1234, LoopingCount = 0, OneShotCount = 1,
            EmissionCount = 0, LoopingLife = 0, Elements = [child] };
        storage[0x1235] = storage[0x1234] with { Header = 0x1235 };
        var constant = new VelocityFrame(new(new(.1f,0,0),Vector3.Zero),default);
        var parent = child with { Flags = 0x1000640, OnImpact = 0x1234, OnDeath = 0x1235,
            Velocities = [new(constant,default),new(constant,default)] };
        storage[root] = template with { LoopingCount = 0, OneShotCount = 1, EmissionCount = 0,
            LoopingLife = 0, Elements = [parent] };
        var lifecycleMotion = new T6FxMotion(graph) { TraceSource = _ => new(.25f,Vector3.UnitZ,false,false) };
        var lifecycle = new T6FxRuntime(graph,()=>17,lifecycleMotion.Position);
        int parentId = lifecycle.Play(root,1000,Frame.Identity with { Origin = new(10,20,30) },owner:17);
        var publication = lifecycle.Update(1050);
        var impactChild = lifecycle.InspectReplay(parentId+1);
        var deathChild = lifecycle.InspectReplay(parentId+2);
        rig.Check(publication.Elements.Count == 0 && impactChild is { Begin:1012, Owner:17 } &&
            impactChild.Value.Spawn.Origin == new Vector3(11.25f,20,30),
            "original0081a790 collision removal queues impact at clipped world/time and preserves owner");
        rig.Check(deathChild is { Begin:1000, Owner:17 } && deathChild.Value.Spawn.Origin == new Vector3(10,20,30) &&
            deathChild.Value.Spawn.Rotation == Quaternion.Identity,
            "original0081a790 death retains preimpact local origin and original updateBegin");
        var impactRotation = impactChild!.Value.Spawn.Rotation;
        rig.Check(new[] { impactRotation.X, impactRotation.Y, impactRotation.Z, impactRotation.W }
            .Select(BitConverter.SingleToUInt32Bits).SequenceEqual(new uint[] {0x3f3504f3,0,0x3f3504f3,0}),
            "actual00819810 normal basis and005de290 impact quaternion bits");
        var identityFrame = new T6FxRuntime.ElementFrame(99,root,0,0,1000,1000,0,
            Frame.Identity,Frame.Identity,Frame.Identity,Vector3.Zero) { PlayedFrame = Frame.Identity };
        // Low-byte storage is authenticated separately from the raw ceil helper.
        storage[root] = storage[root] with { Elements = [child] };
        var idleMotion = new T6FxMotion(graph);
        idleMotion.Position(identityFrame,2100);
        idleMotion.FinishUpdate(identityFrame,Vector3.Zero,2100);
        rig.Check(idleMotion.AtRestFraction(identityFrame) == 25,
            "original caller ceil281 persists byte25 instead of clamping or preserving raw integer");
        foreach (string name in new[] { "mp7_mp", "mk48_mp", "hamr_mp" })
        {
            var def = game.WeaponDefs.Def(game.G_GetWeaponForFullName(name));
            var brass = T6FxGraph.Capture(game.Database.Memory, def.viewShellEjectEffect);
            var colliding = brass.Effects.Values.SelectMany(e=>e.Elements).Where(e=>(e.Flags&0x200)!=0).ToArray();
            rig.Check(colliding.Length > 0 && colliding.All(e=> e.CollisionMins.X <= e.CollisionMaxs.X &&
                e.CollisionMins.Y <= e.CollisionMaxs.Y && e.CollisionMins.Z <= e.CollisionMaxs.Z),
                $"actual {name} brass graph captures authored CM bounds");
        }
    }
}
