using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-team-events")]
    static void ZombiesActorTeamEventsRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        var distanceDvar = game.Dvar("ai_eventDistNewEnemy") ??
            game.Dvars.Dvar_RegisterFloat("ai_eventDistNewEnemy"u8, 64f, 0f, 30000f, 0, "");
        float beforeDistance = game.DvarFloat("ai_eventDistNewEnemy");
        uint sourceEntity = game.G_Spawn(), recipientEntity = game.G_Spawn(), targetEntity = game.G_Spawn();
        uint self = game.Sentient_Alloc(sourceEntity), recipientSentient = game.Sentient_Alloc(recipientEntity), target = game.Sentient_Alloc(targetEntity);
        uint source = game.Actor_Alloc(), recipient = game.Actor_Alloc();
        game.mem.U32(source + 4) = sourceEntity; game.mem.U32(source + 8) = self;
        game.mem.U32(recipient + 4) = recipientEntity; game.mem.U32(recipient + 8) = recipientSentient;
        game.mem.U32(sourceEntity + GL.gentity_t.actor) = source;
        game.mem.U32(recipientEntity + GL.gentity_t.actor) = recipient;
        game.mem.I32(self + 4) = game.mem.I32(recipientSentient + 4) = 1;
        game.mem.I32(target + 4) = 2;
        game.EntHandle_SetEnt(self + 0x3c, targetEntity);
        game.mem.I32(target + 0x30) = 1;
        game.level_time = 3000;
        game.WriteVec(sourceEntity + GE.r_currentOrigin, [0, 0, 0]);
        game.WriteVec(recipientEntity + GE.r_currentOrigin, [64, 0, 0]);
        uint from = game.Actor_SentientInfo(source, target), to = game.Actor_SentientInfo(recipient, target);
        try
        {
            game.Dvars.Dvar_SetFloatFromSource(distanceDvar, 64f, DvarSetSource.Internal);
            game.mem.I32(from + 0x10) = 2000;
            game.WriteVec(from + 0x1c, [11, 22, 33]);
            game.mem.U32(from + 0x28) = 0x123456;
            game.mem.I32(to + 0x10) = 0;
            game.mem.I32(self + 0x2c) = 3000;
            game.Sentient_SetEnemy(self, targetEntity, true, false);
            rig.CheckEqual(game.mem.I32(to + 0x10), 2000, "due same-target notification really delivers source target information to a same-team actor at inclusive radius");
            rig.Check(game.ReadVec(to + 0x1c).SequenceEqual(new float[] { 11, 22, 33 }), "receiver uses actual source inline target position");
            rig.CheckEqual(game.mem.U32(to + 0x28), 0x123456u, "receiver copies actual nearest-node identity");
            rig.CheckEqual(game.mem.I32(self + 0x2c), 0, "due same-target event clears timer before return");
            rig.CheckEqual(game.mem.I32(target + 0x30), 1, "same-target event preserves attack count");
            game.mem.I32(to + 0x10) = 0;
            game.mem.I32(self + 0x2c) = 4000;
            game.Sentient_SetEnemy(self, targetEntity, true, false);
            rig.Check(game.mem.I32(to + 0x10) == 0 && game.mem.I32(self + 0x2c) == 4000,
                "not-yet-due same-target request neither broadcasts nor clears timer");
            foreach (var fixture in new (float X, int Team, bool Owned, bool Deliver)[]
            {
                (64.01f,1,false,false), (float.NaN,1,false,false), (64,2,false,false),
                (64,1,true,false), (64,1,false,true)
            })
            {
                game.WriteVec(recipientEntity + GE.r_currentOrigin, [fixture.X, 0, 0]);
                game.mem.I32(recipientSentient + 4) = fixture.Team;
                game.EntHandle_SetEnt(recipientSentient + 8, fixture.Owned ? sourceEntity : 0);
                game.mem.I32(to + 0x10) = 0;
                game.Actor_BroadcastNewEnemyTeamEvent(self);
                rig.CheckEqual(game.mem.I32(to + 0x10), fixture.Deliver ? 2000 : 0, "team, owner and ordered-radius policy controls actual recipient information");
            }
            game.WriteVec(recipientEntity + GE.r_currentOrigin, [0, 0, 0]);
            game.mem.I32(recipientSentient + 4) = 1;
            game.mem.I32(to + 0x10) = 0;
            int listenerNumber = game.mem.I32(recipientEntity + GE.s_number);
            game.Actor_EventListener_Register(listenerNumber, 4);
            byte[] actorBefore = game.mem.Bytes(recipient, ActorSize).ToArray();
            bool rejected = false;
            // Force the actual pending-event branch before target retirement.
            game.mem.I32(self + 0x2c) = 4000;
            byte[] selfBefore = game.mem.Bytes(self, SentientSize).ToArray();
            try { game.Sentient_SetEnemy(self, 0, true, false); } catch (T6GameTrap trap) when (trap.Address == 0x00637890) { rejected = true; }
            rig.Check(rejected && actorBefore.AsSpan().SequenceEqual(game.mem.Bytes(recipient, ActorSize)) &&
                selfBefore.AsSpan().SequenceEqual(game.mem.Bytes(self, SentientSize)) && game.mem.I32(target + 0x30) == 1,
                "unavailable original listener constant rejects before receiver info, timer, handle and attack count mutation");
            game.Actor_EventListener_RemoveEntity(listenerNumber);
            game.mem.U32(sourceEntity + GL.gentity_t.actor) = 0;
            uint sourceFlags = game.mem.U32(source);
            game.mem.U32(source) &= ~1u;
            game.mem.I32(recipient + 0xa04) = 0;
            game.WriteVec(targetEntity + GE.r_currentOrigin, [17, 19, 23]);
            game.mem.U32(target + 0x6c) = 0xabcdef;
            game.mem.I32(to + 0x10) = 0;
            game.Actor_BroadcastNewEnemyTeamEvent(self);
            rig.CheckEqual(game.mem.I32(to + 0x10), 3000, "nonactor source executes actual PerfectInfo owner at current level time");
            rig.Check(game.ReadVec(to + 0x1c).SequenceEqual(new float[] { 17, 19, 23 }), "nonactor reception reads target entity position rather than source actor information");
            rig.CheckEqual(game.mem.U32(to + 0x28), 0xabcdefu, "nonactor reception copies actual target sentient nearest-node result");
            // Reserve another real slot while the temporarily detached source
            // remains allocated; Actor_Alloc otherwise reuses and clears it.
            game.mem.U32(source) = sourceFlags;
            uint lateEntity = game.G_Spawn(), lateSentient = game.Sentient_Alloc(lateEntity), lateActor = game.Actor_Alloc();
            game.mem.U32(source) &= ~1u;
            game.mem.U32(lateActor + 4) = lateEntity; game.mem.U32(lateActor + 8) = lateSentient;
            game.mem.U32(lateEntity + GL.gentity_t.actor) = lateActor;
            game.mem.I32(lateSentient + 4) = 1;
            game.WriteVec(lateEntity + GE.r_currentOrigin, [0, 0, 0]);
            game.mem.I32(lateActor + 0xa04) = 3;
            byte[] unsupportedBefore = game.mem.Bytes(recipient, ActorSize).ToArray();
            bool sightRefused = false;
            uint player = T6GameMemory.Client(0);
            int oldDeltaTime = game.mem.I32(player + GL.playerState_s.deltaTime);
            game.mem.U32(targetEntity + GE.client) = player;
            game.mem.I32(player + GL.playerState_s.deltaTime) = 1;
            try
            {
                try { game.Sentient_SetEnemy(self, 0, true, false); } catch (T6GameTrap trap) when (trap.Address == 0x005c4ed0) { sightRefused = true; }
                rig.Check(sightRefused && unsupportedBefore.AsSpan().SequenceEqual(game.mem.Bytes(recipient, ActorSize)) &&
                    game.mem.I32(self + 0x2c) == 4000 && game.mem.U16(self + 0x3c) != 0 && game.mem.I32(target + 0x30) == 1,
                    "later recipient stale combat perception rejects before earlier receiver, timer and outgoing target mutation");
            }
            finally
            {
                game.mem.U32(targetEntity + GE.client) = 0;
                game.mem.I32(player + GL.playerState_s.deltaTime) = oldDeltaTime;
                game.mem.U32(lateEntity + GL.gentity_t.actor) = 0;
                game.mem.U32(lateActor + 4) = game.mem.U32(lateActor + 8) = 0;
                game.Actor_ReleaseUnbound(lateActor);
                game.Sentient_Free(lateSentient);
                game.G_FreeEntity(lateEntity);
            }
            game.mem.U32(sourceEntity + GL.gentity_t.actor) = source;
            game.mem.U32(source) = sourceFlags;
            game.mem.I32(to + 0x10) = 0;
            game.Sentient_SetEnemy(self, 0, true, false);
            rig.CheckEqual(game.mem.I32(to + 0x10), 2000, "pending target retirement delivers the previous target before removing its handle");
            rig.Check(game.mem.U16(self + 0x3c) == 0 && game.mem.I32(self + 0x2c) == 0 && game.mem.I32(target + 0x30) == 0,
                "real event completes before old handle, timer and attacker count retire");
        }
        finally
        {
            game.Actor_EventListener_RemoveEntity(game.mem.I32(recipientEntity + GE.s_number));
            game.Dvars.Dvar_SetFloatFromSource(distanceDvar, beforeDistance, DvarSetSource.Internal);
            game.EntHandle_SetEnt(self + 0x3c, 0);
            game.EntHandle_SetEnt(recipientSentient + 8, 0);
            foreach (var pair in new[] { (source, sourceEntity), (recipient, recipientEntity) })
            {
                game.mem.U32(pair.Item2 + GL.gentity_t.actor) = 0;
                game.mem.U32(pair.Item1 + 4) = game.mem.U32(pair.Item1 + 8) = 0;
                game.Actor_ReleaseUnbound(pair.Item1);
            }
            foreach (uint sentient in new[] { self, recipientSentient, target }) game.Sentient_Free(sentient);
            foreach (uint entity in new[] { sourceEntity, recipientEntity, targetEntity }) game.G_FreeEntity(entity);
            game.G_InitActors();
        }
    }
}
