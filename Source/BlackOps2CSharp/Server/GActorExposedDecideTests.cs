using System.Buffers.Binary;
using System.Security.Cryptography;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-exposed-decide")]
    static void ZombiesActorExposedDecideRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), target = game.Sentient_Alloc(other), actor = game.Actor_Alloc();
        uint info = game.Actor_SentientInfo(actor, target);
        void Seed(int state, short path, bool hasTarget = true)
        {
            game.mem.Clear(actor, ActorSize);
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(actor + 8) = self;
            game.mem.I32(actor + 0xc) = 2;
            game.mem.U32(actor + 0x40) = 2;
            game.mem.I32(actor + 0x30) = state;
            game.mem.I16(actor + 0x8c0) = path;
            game.mem.I32(actor + 0x9bc) = 123;
            game.level_time = 20000;
            game.mem.I32(info + 8) = game.mem.I32(info + 0x10) = 10000;
            game.EntHandle_SetEnt(self + 0x3c, hasTarget ? other : 0);
        }
        try
        {
            foreach (var fixture in T6ActorExposedDecideOracle.Cases)
            {
                Seed(fixture.State, (short)fixture.Path, fixture.Variant != "no-target");
                if (fixture.Variant == "known-recent") game.mem.I32(info + 0x10) = 19999;
                if (fixture.Variant == "seen-recent") game.mem.I32(info + 8) = 19999;
                // Execute the real CanSeeSentient cache owner, not the oracle's bool seam.
                game.mem.I32(info + 4) = 20000;
                game.mem.U8(info) = fixture.Variant == "sight" ? (byte)1 : (byte)0;
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(0x30, 4), fixture.Substate);
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(0x9bc, 4), fixture.Timestamp);
                game.Actor_ZombieExposedDecide(actor);
                rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(expected),
                    $"whole original Decide record {fixture.State}/{fixture.Path}/{fixture.Variant}");
            }
            foreach (short path in new short[] { -1, short.MinValue, 0, 1, short.MaxValue })
            {
                Seed(103, path);
                game.Actor_ZombieExposedDecide(actor);
                rig.CheckEqual(game.mem.I32(actor + 0x30), path > 0 ? 103 : 100, "path count uses signed native short");
            }
            foreach (var fixture in new (int Time, int Stamp, bool Recent)[]
                { (20000,0,false), (20000,10000,false), (20000,10001,true), (int.MinValue,int.MaxValue,true) })
            {
                Seed(101, 0);
                game.level_time = fixture.Time;
                game.mem.I32(info + 0x10) = game.mem.I32(info + 8) = fixture.Stamp;
                rig.CheckEqual(game.Actor_IsEnemyKnown(actor), fixture.Recent, "known timestamp zero/exact expiry/wrap");
                rig.CheckEqual(game.Actor_IsEnemySeen(actor), fixture.Recent, "seen timestamp zero/exact expiry/wrap");
            }
            Seed(102, 1);
            game.mem.I32(actor + 0x914) = 19001;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            game.Actor_ZombieExposedDecide(actor);
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before), "young path does not invoke reacquisition");
            game.mem.I32(actor + 0x914) = 19000;
            before = game.mem.Bytes(actor, ActorSize).ToArray();
            uint rejected = 0;
            try { game.Actor_ZombieExposedDecide(actor); } catch (T6GameTrap trap) { rejected = trap.Address; }
            rig.Check(rejected == 0x008fe260 && game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                "mature path rejects before timestamp/substate publication");
            Seed(100, 0);
            game.mem.U8(actor + 0xa4c) = 1;
            game.mem.U32(actor + 0xb08) = 1;
            before = game.mem.Bytes(actor, ActorSize).ToArray();
            game.Actor_ZombieExposedDecide(actor);
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before), "species2 skips surprise/negotiation overrides");
            foreach (var fixture in T6ActorReacquireStartOracle.Cases)
            {
                for (uint i = 0; i < ActorSize; ++i) game.mem.U8(actor + i) = unchecked((byte)(i * 17 + 3));
                game.mem.U32(actor + 8) = self;
                game.mem.U32(actor + 0x40) = fixture.Depth;
                game.mem.I32(actor + 0x10 + fixture.Depth * 4) = fixture.State;
                game.mem.I16(actor + 0x8c0) = fixture.Path;
                game.EntHandle_SetEnt(self + 0x3c, fixture.Target ? other : 0);
                bool result = game.Actor_ExposedStartReacquireMove(actor);
                byte[] normalized = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(normalized.AsSpan(8, 4), 0x40002720);
                rig.Check(result == fixture.Result && Convert.ToHexString(SHA256.HashData(normalized)) == fixture.Hash,
                    $"whole unchanged original reacquire-start depth{fixture.Depth}/state{fixture.State}/target{fixture.Target}/path{fixture.Path}");
            }
            Seed(100, 0);
        }
        finally
        {
            game.EntHandle_SetEnt(self + 0x3c, 0);
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(target);
            game.Sentient_Free(self);
            game.G_FreeEntity(other);
            game.G_FreeEntity(entity);
        }
    }
}
