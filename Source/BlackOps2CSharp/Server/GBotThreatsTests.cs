namespace T6.Game;

internal static class GBotThreatsTests
{
    [HudSuite("botthreats")]
    static void OriginalThreatTransactions(T6HudRig rig)
    {
        // Literal identity sequences from unchanged sort4ca7e0/comparator81d990.
        int[][] orders =
        [
            [3,0,4,1,2],
            [12,9,6,3,15,0,13,5,4,1,11,10,2,16,8,7,14],
            [27,12,9,21,6,18,24,3,30,15,0,20,13,5,29,26,19,25,4,11,32,17,1,10,31,23,2,16,22,8,7,14,28],
            [33,9,27,6,12,18,39,3,24,30,15,36,0,21,20,13,5,4,25,17,1,19,26,32,2,23,16,37,29,34,40,11,31,10,38,22,8,7,28,14,35],
            [33,6,48,27,12,54,18,60,39,24,45,3,9,30,51,0,21,15,36,57,42,63,13,41,20,5,40,61,32,4,25,53,52,17,37,1,49,34,62,55,26,19,47,11,46,38,10,31,59,44,2,23,16,58,8,64,29,50,43,22,14,7,28,35,56],
        ];
        T6BotThreats.Entry[] Inputs(int count) => Enumerable.Range(0, count).Select(i => new T6BotThreats.Entry(
            (uint)i, i % 3 == 0 ? 1 : 0, (float)((i % 7) * 0.1), i % 4 == 0 ? 3025 : i % 4 == 1 ? 100 : 5000)).ToArray();
        foreach (int[] order in orders)
        {
            var input = Inputs(order.Length);
            T6BotThreats.Sort(input);
            rig.Check(input.Select(x => (int)x.Entity).SequenceEqual(order), $"native complete threat sort transaction size{order.Length}");
        }
        var heap = Inputs(33);
        T6BotThreats.SortWithBudget(heap, 0);
        int[] heapOrder = [9,6,27,12,18,24,21,3,30,15,0,20,13,5,19,4,25,32,17,31,16,1,29,26,11,10,23,2,8,22,7,28,14];
        rig.Check(heap.Select(x => (int)x.Entity).SequenceEqual(heapOrder), "native exhausted sort budget enters exact heap transaction");

        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint bot = T6GameMemory.Ent(0), ps = game.mem.U32(bot + GE.client);
        const uint actor = 0x7ff65000, sentient = actor + 0x100;
        game.mem.MapGlobal(actor, 0x200, "native bot actor/sentient fixture input");
        void Setup()
        {
            game.level_num_entities = 4;
            game.mem.Clear(bot + GE.r_currentOrigin, 12);
            game.mem.Clear(ps + GL.playerState_s.viewangles, 12);
            game.mem.I32(ps + GC.sess_cs + GL.clientState_s.team) = 1;
            game.mem.U8(bot + GL.gentity_t.takedamage) = 0;
            game.mem.Clear(actor, 0x200);
            for (int i = 1; i < 4; ++i)
            {
                uint e = T6GameMemory.Ent(i);
                game.mem.Clear(e, GL.gentity_t.Size);
                game.mem.I32(e + GE.s_number) = i;
                game.mem.U8(e + GE.r_inuse) = 1;
                game.mem.U8(e + GL.gentity_t.takedamage) = 1;
                game.mem.I32(e + GE.health) = 100;
                game.mem.U16(e + GE.classname) = 0;
                game.mem.U16(e + GE.s_lerp + GL.LerpEntityState.faction) = 0x3ff2;
                game.mem.F32(e + GE.r_currentOrigin) = i * 100;
            }
        }
        uint one = T6GameMemory.Ent(1);
        void Check(int[] expected, string message, float fov = -1) => rig.Check(
            game.TestBotGetThreats(bot, fov).Select(e => game.mem.I32(e + GE.s_number)).SequenceEqual(expected), message);
        Setup(); Check([1,2,3], "real entity scan includes eligible nonplayers");
        Setup(); game.mem.U32(one + GL.gentity_t.destructible) = actor; Check([2,3], "destructible exclusion is distinct from actor");
        Setup(); game.mem.U32(one + GL.gentity_t.actor) = actor; Check([1,2,3], "actor without sentient uses packed faction owner");
        Setup(); game.mem.U32(one + GL.gentity_t.actor) = actor; game.mem.U32(actor + 8) = sentient;
        game.mem.I32(sentient + 4) = 1; Check([2,3], "actual actor sentient team excludes friendly");
        game.mem.I32(sentient + 4) = 2; Check([1,2,3], "actual actor sentient enemy remains eligible");
        game.mem.U16(sentient + 8) = 1; Check([2,3], "one based sentient script owner excludes own actor");
        Setup(); game.mem.U16(one + GE.s_lerp + GL.LerpEntityState.faction) = 2; Check([2,3], "packed faction owner excludes own nonplayer");
        Setup(); game.mem.F32(one + GE.r_currentOrigin) = 10; game.mem.F32(one + GE.r_currentOrigin + 4) = 10;
        Check([1,2,3], "native nearby facing threshold is0.7, independent of requested0.9", .9f);
        game.mem.F32(one + GE.r_currentOrigin) = -10; game.mem.F32(one + GE.r_currentOrigin + 4) = 1;
        Check([2,3], "nearby behind target is rejected rather than accepting dot greater than minus one", .9f);
    }
}
