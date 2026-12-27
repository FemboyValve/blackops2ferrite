using System.IO.Compression;
using System.Numerics;
using System.Text;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-physics")]
    static void ZombiesActorPhysicsRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        // The rig does not run SV_SpawnServer: build the entity sector tree the live server GJK source walks
        // (SV_AreaEntities 008875d0) exactly as CM_ClearWorld does at map load.
        game.CM_ClearWorldSectors([-4096f, -4096f, -4096f], [4096f, 4096f, 4096f]);
        static IEnumerable<string[]> Rows(string encoded)
        {
            using var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(encoded)), CompressionMode.Decompress);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is string line) yield return line.Split('|');
        }
        uint actor = game.Actor_Alloc(), physics = actor + 0x1b90, entity = game.G_Spawn();
        try
        {
            int count = 0;
            foreach (var fields in Rows(OriginalActorPhysicsClip))
            {
                byte[] bytes = Convert.FromHexString(fields[1]);
                Vector3 Vector(int offset) => new(BitConverter.ToSingle(bytes, offset),
                    BitConverter.ToSingle(bytes, offset + 4), BitConverter.ToSingle(bytes, offset + 8));
                Vector3 actual = AIPhys_ClipVelocity(Vector(0), Vector(12), fields[0] == "1", BitConverter.ToSingle(bytes, 24));
                byte[] expected = Convert.FromHexString(fields[2]);
                rig.Check(BitConverter.SingleToUInt32Bits(actual.X) == BitConverter.ToUInt32(expected, 0) &&
                    BitConverter.SingleToUInt32Bits(actual.Y) == BitConverter.ToUInt32(expected, 4) &&
                    BitConverter.SingleToUInt32Bits(actual.Z) == BitConverter.ToUInt32(expected, 8),
                    $"whole original903de0 clip case{count++} matches every output float bit");
            }
            rig.CheckEqual(count, 256, "original actor clip covers walkable and overbounce arms");
            count = 0;
            foreach (var fields in Rows(OriginalActorPhysicsTouches))
            {
                Convert.FromHexString(fields[1]).CopyTo(game.mem.Bytes(physics, 0x118));
                game.AIPhys_AddTouchEnt(physics, int.Parse(fields[0]));
                rig.Check(Convert.FromHexString(fields[2]).AsSpan().SequenceEqual(game.mem.Bytes(physics, 0x118)),
                    $"whole original41cab0 touch case{count++} preserves full physics prefix");
            }
            rig.CheckEqual(count, 96, "original actor touches cover world, none, dedupe and full32 slots");

            var clip = new T6ClipMap
            {
                Planes = [new(Vector3.UnitZ, 0f, 2, 0)], Nodes = [new(0, -1, -1)],
                Leafs = [new(0, 0, 1, 0, new(-2000f), new(2000f), 1, 0)],
                LeafBrushNodes = [default, new(0, 1, 1, 0, 0f, 0f, 0, 0)], LeafBrushes = [0],
                Materials = [new(0, 1)],
                Brushes = [new(new(-2000, -2000, -64), 1, new(2000, 2000, 0), 0, 0, new int[6], new int[6], 0, 0, 0)]
            };
            var map = new T6CollisionMap(clip);
            var visitor = new T6ProximityVisitor(map);
            var tree = new T6XAnimTree(new T6XAnims("physics_fixture", 1), new T6XAnimInfoPool());
            game.actorCollisionMap = map;
            game.activeActorOwners.Add(actor, new(tree, visitor));
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.mem.I32(actor + 0xc) = 2;
            game.mem.U8(entity + GL.gentity_t.avoidHandle) = 0x61;
            game.mem.I32(physics + 0x3c) = game.mem.I32(entity + GE.s_number);
            game.mem.Clear(physics, 0x118);
            game.mem.I32(physics + 0x3c) = game.mem.I32(entity + GE.s_number);
            var input = game.Actor_BeginThinkContext(actor);
            count = 0;
            foreach (var fields in Rows(OriginalActorPhysicsNoclip))
            {
                Convert.FromHexString(fields[0]).CopyTo(game.mem.Bytes(physics, 0x118));
                rig.CheckEqual(game.AIPhys_Core(actor), 1, "original noclip core (005e9740) returns success");
                rig.Check(Convert.FromHexString(fields[1]).AsSpan().SequenceEqual(game.mem.Bytes(physics, 0x118)),
                    $"whole original5e9740 noclip case{count++} preserves complete physics prefix");
            }
            rig.CheckEqual(count, 48, "original noclip core type3 complete before/after images");

            // Genuine managed static brush composition. These cases do not
            // claim original loaded Town differential; no trace seam is injected.
            game.mem.Clear(physics, 0x118);
            game.mem.I32(physics + 0x3c) = game.mem.I32(entity + GE.s_number);
            game.mem.I32(physics + 0x40) = 1;
            game.mem.U16(physics + 0x18) = 0x3fe;
            game.mem.I32(physics + 0xf4) = 0x3ff;
            game.AIPhys_WriteVector(physics + 0x4c, new(-15, -15, 0));
            game.AIPhys_WriteVector(physics + 0x58, new(15, 15, 48));
            var local = new ActorPhysicsLocal { FrameTime = 0.05f, StepHeight = 18f, TraceMask = 1 };
            game.AIPhys_GroundTrace(physics, input.Context, local);
            rig.Check(local.Walking && local.GroundPlane && local.Ground.Walkable &&
                game.mem.U16(physics + 0x18) == 0x3fe,
                "actor ground owner consumes real static brush GJK collision with type7 retained context");
            game.AIPhys_WriteVector(physics + 0x2c, new(5f, 0, 0));
            _ = game.AIPhys_WalkMove(physics, input.Context, ref local);
            rig.Check(game.mem.F32(physics) > 4.9f && game.mem.F32(physics) < 5.1f &&
                MathF.Abs(game.mem.F32(physics + 8)) < 1f,
                "actor walk/slide uses genuine ground collision without player movement policy");
            var saved = game.AIPhys_Save(physics, input.Context);
            Vector3 oldMin = visitor.Mn, oldMax = visitor.Mx;
            var oldPrims = visitor.Prims.ToArray();
            game.AIPhys_WriteVector(physics, new(999, 888, 777));
            visitor.Mn = new(-17f); visitor.Mx = new(71f); visitor.Prims.Clear();
            game.AIPhys_Restore(physics, input.Context, saved);
            rig.Check(ReferenceEquals(input.Context.Proximity, visitor) && visitor.Mn == oldMin && visitor.Mx == oldMax &&
                visitor.Prims.SequenceEqual(oldPrims) && game.mem.F32(physics) < 5.1f,
                "step restore preserves the same persistent visitor and restores its cached primitive domain");
            game.Actor_EndThinkContext(actor);
            rig.Check(!game.actorActiveThinkInputs.ContainsKey(actor), "physics epilog retires active scope");
            byte[] before = game.mem.Bytes(physics, 0x118).ToArray();
            bool rejected = false;
            try { game.Actor_Physics(actor); }
            catch (T6GameTrap trap) { rejected = trap.Address == 0x00588bd9; }
            rig.Check(rejected && before.AsSpan().SequenceEqual(game.mem.Bytes(physics, 0x118)),
                "a tracing physics type outside CallThink (null gjkcc, 00588bd9) is refused before any store");
        }
        finally
        {
            if (game.actorActiveThinkInputs.ContainsKey(actor)) game.Actor_EndThinkContext(actor);
            game.Actor_RetireThinkContext(actor);
            game.activeActorOwners.Remove(actor);
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.G_FreeEntity(entity);
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
