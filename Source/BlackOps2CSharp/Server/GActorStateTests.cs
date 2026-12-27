using System.Security.Cryptography;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-state-transitions")]
    static void ZombiesActorStateRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        int oldTime = game.level_time;
        void Seed()
        {
            for (uint i = 0; i < ActorSize; ++i)
                game.mem.U8(actor + i) = unchecked((byte)(i * 17 + 3));
        }
        string Hash() => Convert.ToHexString(SHA256.HashData(game.mem.Bytes(actor, ActorSize)));
        uint Rejected(Action action)
        {
            try { action(); return 0; }
            catch (T6GameTrap trap) { return trap.Address; }
        }
        try
        {
            foreach (var oracle in T6ActorStateOracle.Simplify)
            {
                Seed();
                game.mem.I32(actor + 0xb4) = 2;
                game.mem.I32(actor + 0x1bc8) = oracle.Enabled;
                game.mem.I32(actor + 0x4c) = oracle.Previous;
                game.mem.I32(actor + 0x50) = 7;
                game.mem.I32(actor + 0x54) = oracle.Latest;
                game.mem.I32(actor + 0x58) = 8;
                game.Actor_SimplifyStateTransitions(actor);
                rig.CheckEqual(Hash(), oracle.Hash,
                    $"whole retail reduction record enabled{oracle.Enabled}/{oracle.Previous}->{oracle.Latest}");
            }
            for (int scripted = 0; scripted < 2; ++scripted)
            {
                Seed();
                game.mem.I32(actor + 0x198) = scripted;
                game.Actor_ZombieExposedFinish(actor);
                rig.CheckEqual(Hash(), T6ActorStateOracle.Finish[scripted],
                    $"whole retail exposed Finish record scripted{scripted}");
            }
            foreach (var oracle in T6ActorStateOracle.Cascade)
            {
                Seed();
                game.mem.I32(actor + 0xb4) = oracle.Commands.Length;
                game.mem.I32(actor + 0x1bc8) = oracle.Enabled;
                for (uint i = 0; i < oracle.Commands.Length; ++i)
                {
                    game.mem.I32(actor + 0x4c + i * 8) = oracle.Commands[i];
                    game.mem.I32(actor + 0x50 + i * 8) = 7 + (int)i;
                }
                game.Actor_SimplifyStateTransitions(actor);
                rig.CheckEqual(Hash(), oracle.Hash,
                    $"actual multi-command native cascade [{string.Join(',', oracle.Commands)}]/enabled{oracle.Enabled}");
            }
            for (uint depth = 0; depth < 6; ++depth)
            {
                Seed();
                game.mem.U32(actor + 0x40) = depth;
                game.mem.I32(actor + 0xb4) = 0;
                game.Actor_ThinkStateTransitions(actor);
                rig.CheckEqual(Hash(), T6ActorStateOracle.Empty[depth],
                    $"empty queue synchronizes actual simulated stack at depth{depth}");
            }
            foreach (var oracle in T6ActorStateOracle.Set)
            {
                Seed();
                game.mem.I32(actor + 0xb4) = oracle.Previous == 0 ? 0 : 1;
                game.mem.I32(actor + 0x1bc8) = oracle.Enabled;
                game.mem.I32(actor + 0xd0) = oracle.Depth;
                game.mem.I32(actor + 0x4c) = oracle.Previous;
                game.mem.I32(actor + 0x50) = 7;
                game.Actor_SetState(actor, 4);
                rig.CheckEqual(Hash(), oracle.Hash,
                    $"whole retail SET producer record enabled{oracle.Enabled}/prior{oracle.Previous}/depth{oracle.Depth}");
            }
            game.level_time = 1234;
            foreach (var oracle in T6ActorStateOracle.Consume)
            {
                Seed();
                game.mem.I32(actor + 0x40) = oracle.Depth;
                game.mem.I32(actor + 0xb4) = 1;
                game.mem.I32(actor + 0xc) = 2;
                game.mem.I32(actor + 0x10 + (uint)oracle.Depth * 4) = 1;
                game.mem.I32(actor + 0x4c) = 1;
                game.mem.I32(actor + 0x50) = 1;
                game.mem.I32(actor + 0x198) = oracle.Scripted;
                game.Actor_ThinkStateTransitions(actor);
                rig.CheckEqual(Hash(), oracle.Hash,
                    $"unchanged complete real SET callbacks depth{oracle.Depth}/scripted{oracle.Scripted}");
            }
            // PUSH exposed over exposed is inside the selected species2 callback domain
            // (0067cfb0: Suspend 00607570 dispatches the current exposed Finish, then exposed
            // Start at the advanced physical depth). It is executed, never refused.
            {
                Seed();
                game.mem.I32(actor + 0xc) = 2;
                game.mem.I32(actor + 0x40) = 0;
                game.mem.I32(actor + 0x10) = 1;
                game.mem.I32(actor + 0xb4) = 2;
                game.mem.I32(actor + 0x4c) = game.mem.I32(actor + 0x50) = 1;
                game.mem.I32(actor + 0x54) = 2;
                game.mem.I32(actor + 0x58) = 1;
                int stateTime = game.mem.I32(actor + 0x44);
                rig.CheckEqual(Rejected(() => game.Actor_ThinkStateTransitions(actor)), 0u,
                    "selected PUSH exposed over exposed is admitted");
                rig.Check(game.mem.U32(actor + 0x40) == 1 && game.mem.I32(actor + 0x10) == 1 &&
                    game.mem.I32(actor + 0x14) == 1 && game.mem.I32(actor + 0x2c) == 100 &&
                    game.mem.U32(actor + 0xb4) == 0 && game.mem.U32(actor + 0xd0) == 1 &&
                    game.mem.I32(actor + 0xb8) == 1 && game.mem.I32(actor + 0xbc) == 1 &&
                    game.mem.I32(actor + 0x44) == game.level_time && stateTime != game.level_time,
                    "SET then PUSH exposed: root SET stamps state time, PUSH advances depth and starts substate100");
            }
            // 0067cfb0 executes the queue in order; state 4 (AIS_BADPLACE_FLEE) is ported, an unpopulated species2 state
            // (e.g. 5) traps at the table owner when its turn comes, and a POP below the bottom of the stack traps at 0067cfe4.
            foreach ((int command, int state, uint trap) in new[] { (1, 4, 0u), (2, 4, 0u), (1, 5, 0x00d663e4u), (2, 5, 0x00d663e4u), (3, 1, 0x0067cfe4u) })
            {
                Seed();
                game.mem.I32(actor + 0xc) = 2;
                game.mem.I32(actor + 0x40) = 0;
                game.mem.I32(actor + 0x10) = 1;
                game.mem.I32(actor + 0xb4) = 2;
                game.mem.I32(actor + 0x4c) = game.mem.I32(actor + 0x50) = 1;
                game.mem.I32(actor + 0x54) = command;
                game.mem.I32(actor + 0x58) = state;
                rig.CheckEqual(Rejected(() => game.Actor_ThinkStateTransitions(actor)), trap,
                    $"command{command}/state{state} reaches its own unported or invalid owner");
            }
            Seed();
            game.mem.I32(actor + 0xb4) = 13;
            game.mem.I32(actor + 0xd0) = 0;
            string fullQueue = Hash();
            rig.CheckEqual(Rejected(() => game.Actor_SetState(actor, 1)), 0x0040b0c0u,
                "full native transition queue rejects before corrupting its adjacent count field");
            rig.CheckEqual(Hash(), fullQueue, "full queue rejection leaves all actor bytes untouched");
        }
        finally
        {
            game.level_time = oldTime;
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
