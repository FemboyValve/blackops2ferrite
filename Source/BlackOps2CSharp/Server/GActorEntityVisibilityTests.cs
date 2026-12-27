using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-entity-visibility")]
    static void ZombiesActorEntityVisibilityRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), candidate = game.Sentient_Alloc(other), actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = self;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        uint info = game.Actor_SentientInfo(actor, candidate);
        game.level_time = 3000;
        game.mem.I32(self + 4) = 1;
        foreach (var fixture in T6ZombiesActorReactionOracle.Cases)
        {
            game.mem.Clear(info, ActorSentientInfoSize);
            game.mem.Clear(actor + 0xa40, 12);
            game.mem.I32(candidate + 4) = fixture.Team;
            game.mem.U8(info + 0x18) = fixture.Surprise;
            game.mem.I32(entity + 0x22c) = 3000 - fixture.Age;
            game.mem.I32(actor + 0xa04) = fixture.Mode;
            game.mem.I32(actor + 0xa00) = fixture.Alert;
            game.mem.I32(info + 0x10) = fixture.Known;
            game.mem.I32(info + 4) = 3000;
            game.mem.U8(info) = fixture.Seen ? (byte)1 : (byte)0;
            game.mem.U32(actor + 0xa3c) = fixture.Radius;
            game.mem.U32(candidate + 0x28) = fixture.Ambush;
            for (uint k = 0; k < 3; ++k) game.mem.U32(other + GE.r_currentOrigin + k * 4) = fixture.Position[k];
            byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
            expected[(int)(info - actor + 0x18)] = fixture.Result;
            for (int k = 0; k < 3; ++k) BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(0xa40 + k * 4, 4), fixture.Reaction[k]);
            game.Actor_CheckNewEnemyReaction(actor, candidate);
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(expected), "whole actor reaction record matches unchanged retail CPU execution");
        }
        // Exact cache boundary and wrapping signed expiry require no trace.
        foreach (var fixture in new (int Timestamp, int Latency, int Time)[] { (2750,250,3000), (int.MaxValue,1,int.MinValue), (-1,1,0) })
        {
            game.level_time = fixture.Time;
            game.mem.I32(info + 4) = fixture.Timestamp;
            game.mem.U8(info) = 1;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            rig.Check(game.Actor_CanSeeSentient(actor, candidate, fixture.Latency), "equality and wrapping expiry retain cached visibility");
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before), "cached visibility performs no actor writes");
        }
        game.level_time = 3000;
        game.mem.I32(actor + 0xa04) = 0;
        game.mem.I32(candidate + 4) = 1;
        game.mem.Clear(info, ActorSentientInfoSize);
        game.WriteVec(other + GE.r_currentOrigin, [10f,0f,0f]);
        game.mem.U32(candidate + 0x6c) = 123;
        byte[] expectedCacheActor = game.mem.Bytes(actor, ActorSize).ToArray();
        uint[] cacheWords = [1,3000,3000,0,3000,0,0,0x41200000,0,0,123,0,0];
        for (int k = 0; k < cacheWords.Length; ++k)
            BinaryPrimitives.WriteUInt32LittleEndian(expectedCacheActor.AsSpan((int)(info - actor) + k * 4, 4), cacheWords[k]);
        game.Actor_UpdateVisCache(actor, other, true);
        rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(expectedCacheActor),
            "whole composed cache/reaction/perfect-info record matches actual EntityEx retail CPU capture");
        game.mem.U32(candidate + 0x6c) = 0x12345678;
        game.mem.I32(info + 0x14) = 456;
        game.Actor_UpdateVisCache(actor, other, true);
        rig.CheckEqual(game.mem.I32(info + 4), 3000, "cache refresh time");
        rig.CheckEqual(game.mem.I32(info + 8), 3000, "last visible time");
        rig.CheckEqual(game.mem.I32(info + 0x10), 3000, "full perfect-info timestamp");
        rig.CheckEqual(game.mem.I32(info + 0x14), 0, "visible enemy clears attack time");
        rig.CheckEqual(game.mem.U32(info + 0x28), 0x12345678u, "perfect info retains native position-node owner");
        game.level_time = 3100;
        game.Actor_UpdateVisCache(actor, other, false);
        rig.CheckEqual(game.mem.I32(info + 4), 3100, "negative visibility updates refresh time");
        rig.CheckEqual(game.mem.I32(info + 8), 3000, "negative visibility retains last sight");
        rig.CheckEqual(game.mem.I32(info + 0x10), 3000, "negative visibility retains known position time");
        game.mem.U32(other + GL.gentity_t.vehicle) = 1;
        byte[] unsupported = game.mem.Bytes(actor, ActorSize).ToArray();
        bool refused = false;
        try { game.Actor_CanSeeEntityEx(actor, other, 0f, 0f); } catch (T6GameTrap) { refused = true; }
        rig.Check(refused && game.mem.Bytes(actor, ActorSize).SequenceEqual(unsupported), "unported vehicle correction fails before actor/cache writes");
        game.mem.U32(other + GL.gentity_t.vehicle) = 0;
        game.mem.U32(entity + GL.gentity_t.actor) = 0;
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
        game.Actor_ReleaseUnbound(actor);
        game.Sentient_Free(candidate);
        game.Sentient_Free(self);
        game.G_FreeEntity(other);
        game.G_FreeEntity(entity);
    }
}
