namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-sight-composition")]
    static void ZombiesActorSightCompositionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        int session = rig.ClientEngine.sessionModeState, mode = rig.ClientEngine.gameModeState;
        float fog = game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd);
        uint[] clients = Enumerable.Range(0, 3).Select(T6GameMemory.Client).ToArray();
        byte[][] clientBefore = clients.Select(c => game.mem.Bytes(c, T6GameMemory.GCLIENT_SIZE).ToArray()).ToArray();
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint[] entities = Enumerable.Range(0, 4).Select(_ => game.G_Spawn()).ToArray();
        uint[] sentients = entities.Select(game.Sentient_Alloc).ToArray();
        uint actor = game.Actor_Alloc();
        uint Info(int i) => game.Actor_SentientInfo(actor, sentients[i]);
        void Position(int i, float distance)
        {
            game.WriteVec(entities[i] + GE.r_currentOrigin, [100000f + distance, 100000f, 100000f]);
            if (i == 0) return;
            uint client = clients[i - 1];
            game.mem.Clear(client, T6GameMemory.GCLIENT_SIZE);
            game.mem.I32(client + GL.playerState_s.deltaTime) = 1;
            game.WriteVec(client + GL.playerState_s.origin, [100000f + distance, 100000f, 99992f]);
            game.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 8f;
            game.mem.U32(entities[i] + GE.client) = client;
        }
        try
        {
            rig.SetModes(0x10, 0);
            game.level_time = 3000;
            game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = float.PositiveInfinity;
            game.mem.U32(actor + 4) = entities[0]; game.mem.U32(actor + 8) = sentients[0];
            game.mem.U32(entities[0] + GL.gentity_t.actor) = actor;
            game.mem.I32(sentients[0] + 4) = 1;
            for (int i = 1; i < 4; ++i)
            {
                game.mem.I32(sentients[i] + 4) = 2;
                game.mem.F32(sentients[i] + 0x24) = 200f;
            }
            game.mem.I32(entities[0] + 0x22c) = 3000;
            game.mem.I32(actor + 0x240) = 3000;
            game.WriteVec(actor + 0x244, [100000f, 100000f, 100000f]);
            game.WriteVec(actor + 0x250, [1f, 0f, 0f]);
            game.mem.F32(actor + 0x400) = 40000f;
            Position(0, 0f); Position(1, 1000f); Position(2, 100f); Position(3, 50f);
            // The first candidate has the greatest native metric but exceeds
            // actual visibility distance policy. The next consumes a real world
            // trace; the final candidate must remain completely untouched.
            game.mem.I32(Info(1) + 4) = -1000000;
            game.mem.I32(Info(2) + 4) = -10000;
            byte[] third = game.mem.Bytes(Info(3), ActorSentientInfoSize).ToArray();
            game.Actor_UpdateSight(actor);
            rig.CheckEqual(game.mem.I32(actor + 0x430), 1, "whole Sight consumes exactly one actual world trace after policy rejection");
            rig.CheckEqual(game.mem.I32(Info(1) + 4), 3000, "distance-rejected first candidate publishes negative cache without consuming trace");
            rig.CheckEqual(game.mem.I32(Info(2) + 4), 3000, "second candidate reaches actual EntityEx trace/cache owner");
            rig.Check(game.mem.Bytes(Info(3), ActorSentientInfoSize).SequenceEqual(third), "one-trace exit leaves the later candidate's full record untouched");

            // Native UCOMISS/LAHF parity retains unordered distances. A cached
            // NaN candidate sorts ahead of the zero-metric cached finite one;
            // nearby's first unordered comparison ends the prefix.
            Position(1, BitConverter.UInt32BitsToSingle(0x7fc00000)); Position(2, 10f); Position(3, 0f);
            for (int i = 1; i < 4; ++i)
            {
                game.mem.Clear(Info(i), ActorSentientInfoSize);
                game.mem.I32(Info(i) + 4) = 3000;
            }
            game.mem.I32(actor + 0x430) = 0;
            game.mem.F32(actor + 0xa78) = 100f;
            game.Actor_UpdateSight(actor);
            rig.CheckEqual(game.mem.I32(actor + 0x430), 0, "cached unordered candidate performs no invalid trace");
            rig.CheckEqual(game.mem.I32(Info(2) + 0x10), 0, "retained unordered first candidate ends nearby prefix before finite candidate publication");
        }
        finally
        {
            game.mem.U32(entities[0] + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.Actor_ReleaseUnbound(actor);
            for (int i = 0; i < entities.Length; ++i)
            {
                game.mem.U32(entities[i] + GE.client) = 0;
                game.Sentient_Free(sentients[i]); game.G_FreeEntity(entities[i]);
            }
            for (int i = 0; i < clients.Length; ++i) clientBefore[i].CopyTo(game.mem.Bytes(clients[i], clientBefore[i].Length));
            game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = fog;
            rig.SetModes(session, mode);
        }
    }
}
