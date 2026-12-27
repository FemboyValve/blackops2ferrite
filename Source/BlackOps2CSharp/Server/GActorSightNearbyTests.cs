
namespace T6.Game;
internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-sight-nearby")]
    static void ZombiesActorSightNearbyRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint actor = game.Actor_Alloc();
        uint[] entities = Enumerable.Range(0, 5).Select(_ => game.G_Spawn()).ToArray();
        uint[] sentients = entities.Select(e => game.Sentient_Alloc(e)).ToArray();
        game.mem.U32(actor + 4) = entities[0]; game.mem.U32(actor + 8) = sentients[0];
        game.mem.I32(sentients[0] + 4) = 1;
        game.level_time = 3000; game.mem.I32(entities[0] + 0x22c) = 3000;
        // Every nonzero-distance record is cached: scheduling must preserve it.
        for (int i = 1; i < 5; ++i)
        {
            game.mem.I32(sentients[i] + 4) = 2;
            game.WriteVec(entities[i] + GE.r_currentOrigin, [600f + i * 10f, 0f, 0f]);
            game.mem.I32(game.Actor_SentientInfo(actor, sentients[i]) + 4) = 3000;
        }
        game.WriteVec(entities[1] + GE.r_currentOrigin, [0f, 0f, 0f]);
        game.mem.U16(sentients[0] + 8) = (ushort)(game.mem.I32(entities[2] + GE.s_number) + 1);
        game.mem.I32(game.Actor_SentientInfo(actor, sentients[1]) + 4) = 0;
        game.mem.I32(game.Actor_SentientInfo(actor, sentients[2]) + 4) = 0;
        byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
        game.Actor_UpdateSight(actor);
        rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before), "cached records, zero distance and script owner consume no trace or actor mutation");
        game.mem.F32(actor + 0xa78) = 100f;
        // Native nearby follows the sorted prefix, including strict radius equality.
        ActorSightCandidate[] entries = [new(sentients[1], 3f, 99f), new(sentients[2], 2f, 10000f), new(sentients[3], 1f, 1f)];
        game.Actor_UpdateNearbyEnemyInfo(actor, entries);
        uint first = game.Actor_SentientInfo(actor, sentients[1]);
        rig.CheckEqual(game.mem.I32(first + 0x10), 3000, "first in-radius sorted entry publishes actual perfect information");
        rig.CheckEqual(game.mem.I32(game.Actor_SentientInfo(actor, sentients[2]) + 0x10), 0, "radius equality ends nearby prefix");
        rig.CheckEqual(game.mem.I32(game.Actor_SentientInfo(actor, sentients[3]) + 0x10), 0, "later closer entry is not scanned after prefix exit");
        game.mem.U16(sentients[0] + 8) = 0;
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0; game.Actor_ReleaseUnbound(actor);
        for (int i = 0; i < entities.Length; ++i) { game.Sentient_Free(sentients[i]); game.G_FreeEntity(entities[i]); }
    }
}
