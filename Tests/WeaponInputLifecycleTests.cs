using T6.Game;
using T6.Content.LuiCod;

// The client weapon lifecycle through the real delivery seam: server -> LoopbackSnapshotTransport (the transport T6ListenServer
// uses) -> T6ClientDelivery.Deliver -> authenticated CG_SetNextSnap decision owner -> builder consumers.
// This isolates the source input consumers; complete listen admission/replay is exercised by the game suites.
// Retail contract (client image t6mp.exe, RETAIL_EVIDENCE.md):
//   * weaponSelect is seeded only by the first snapshot of a level (0052f670) and moved by the user paths and by the server
//     commands 'h' (CG_ServerCommand 007d09a1, against cg.nextSnap->ps) and 0x5c (equipped offhand, 007d0d7d);
//   * CG_Respawn (0045c3d0, called from CG_PredictPlayerState 00649657 when ps.stats[3] of the next snapshot differs from the
//     current one, and on the first prediction) resets equippedOffHand from the new playerState and the stance to stand;
//   * commands run in sequence order up to the snapshot's serverCommandSequence (CG_ExecuteNewServerCommands).
// Needs the whole game source (T6ClientDelivery, LoopbackSnapshotTransport), so it runs in the full validation project.
static class WeaponInputLifecycleTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception("WeaponInputLifecycle: " + label);
        }

        var defs = new WeaponInputTests.StubDefs();
        var admissionActions = new List<(int Time, string Kind, int Mode)>();

        T6PlayerState Player(uint weapon, uint offhand, params uint[] held)
        {
            var ps = new T6PlayerState { WeaponData = weapon, OffHandWeaponData = offhand, ClientNum = 0, OtherFlags = 2 };
            for (int i = 0; i < held.Length; ++i)
                ps.HeldWeapons[i].Weapon = held[i];
            return ps;
        }

        ServerSnapshot Snapshot(int time, int commandSequence, int spawnCounter)
        {
            var bytes = new byte[GL.playerState_s.Size];
            BitConverter.GetBytes(spawnCounter).CopyTo(bytes, GL.playerState_s.stats + 12);
            return new ServerSnapshot
            {
                ServerTime = time,
                ServerCommandSequence = commandSequence,
                PlayerState = bytes,
                MatchState = [],
                ClientStates = [],
            };
        }

        (LoopbackSnapshotTransport Transport, T6UserCmdBuilder Builder, T6ClientDelivery Delivery, Dictionary<int, T6PlayerState> States) NewClient()
        {
            var transport = new LoopbackSnapshotTransport();
            var builder = new T6UserCmdBuilder();
            var states = new Dictionary<int, T6PlayerState>();
            T6PlayerState? previous = null;
            int previousCounter = 0;
            admissionActions.Clear();
            T6ClientDelivery? delivery = null;
            delivery = new T6ClientDelivery(builder, 0, () => defs)
            {
                AcceptSnapshot = snapshot => states[snapshot.ServerTime],
                OnGamestate = (_, _) => { previous = null; previousCounter = 0; },
                OnSnapshot = snapshot =>
                {
                    T6PlayerState current = states[snapshot.ServerTime];
                    bool initial = previous is null;
                    if (initial)
                    {
                        // Actual CG_SetInitialSnapshot -> CG_Respawn(mode0).
                        builder.InitialSnapshot(current); builder.Respawn(current);
                        admissionActions.Add((snapshot.ServerTime, "initial", 0));
                    }
                    delivery!.ExecuteSnapshotCommands(snapshot, current);
                    admissionActions.Add((snapshot.ServerTime, "commands", 0));
                    int counter = T6ClientDelivery.SpawnCounter(snapshot);
                    var old = previous ?? current;
                    var decision = LuiCodSnapshotTransition.Evaluate(
                        new(old.ClientNum, old.PmType, old.OtherFlags, initial ? counter : previousCounter),
                        new(current.ClientNum, current.PmType, current.OtherFlags, counter),
                        new(false, false, false, false, !initial, old.EFlags, current.EFlags));
                    if (decision.ResetEntityMode is int reset)
                        admissionActions.Add((snapshot.ServerTime, "entity-reset", reset));
                    if (decision.RespawnMode is int mode)
                    {
                        builder.Respawn(current);
                        admissionActions.Add((snapshot.ServerTime, "respawn", mode));
                    }
                    previous = current.Clone(); previousCounter = counter;
                    admissionActions.Add((snapshot.ServerTime, "admitted", 0));
                },
            };
            transport.SendGamestate(0, [], 0, 0, new T6ClientFieldLayout(0x13579bdf, 4));
            delivery.Deliver(transport);
            return (transport, builder, delivery, states);
        }

        // ---- connect as a spectator, then the gametype spawns the player ----
        {
            var (transport, builder, delivery, states) = NewClient();
            states[100] = Player(0, 0);
            transport.SendSnapshot(0, Snapshot(100, 0, 0));
            delivery.Deliver(transport);
            Check("a weapon-zero first snapshot seeds nothing", builder.Weapons.WeaponSelect == 0 && builder.Weapons.EquippedOffHand == 0);

            // The player had a prone preference (the stance machine's, never the server's) before the spawn.
            builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, true), 110, false);
            Check("precondition: the client prefers prone", builder.PreferredStance == T6Stance.Prone);

            // The gametype's spawn: setspawnweapon -> G_SelectWeapon 'h 1', the equipped offhand '\ 5', then the snapshot of the
            // spawned player (spawn counter 1).
            transport.SendServerCommand(0, $"{(char)0x68} 1");
            transport.SendServerCommand(0, $"{(char)0x5c} 5");
            states[150] = Player(1, 5, 1, 2, 5);
            transport.SendSnapshot(0, Snapshot(150, 2, 1));
            delivery.Deliver(transport);
            Check("the spawn's 'h' selects the spawned weapon", builder.Weapons.WeaponSelect == 1u);
            Check("CG_Respawn / 0x5c: the equipped offhand is the spawned one", builder.Weapons.EquippedOffHand == 5u);
            Check("CG_Respawn returns the stance to stand", builder.PreferredStance == T6Stance.Stand);
            T6UserCmd cmd = builder.Build(default, 160, false, states[150], defs);
            Check("the usercmd asks for the spawned weapon and offhand", cmd.WeaponData == 1u && cmd.OffHandWeapon == 5u);

            // The player picks weapon 2 and weapon-one snapshots (the server lags) keep arriving: the choice stays.
            Check("the user's selection", builder.Weapons.SelectWeapon(2u, states[150], defs) && builder.Weapons.WeaponSelect == 2u);
            for (int time = 200; time <= 400; time += 50)
            {
                states[time] = Player(1, 5, 1, 2, 5);
                transport.SendSnapshot(0, Snapshot(time, 2, 1));
            }
            delivery.Deliver(transport);
            Check("ordinary delayed snapshots never overwrite the user's selection", builder.Weapons.WeaponSelect == 2u);
            Check("nor the offhand", builder.Weapons.EquippedOffHand == 5u);
            Check("queued snapshots retain admission order without fabricated counter resets",
                admissionActions.Where(a => a.Time >= 200 && a.Time <= 400).SequenceEqual(
                    Enumerable.Range(0, 5).SelectMany(i => new[] { (200 + i * 50, "commands", 0), (200 + i * 50, "admitted", 0) })));

            // Death and respawn with a different loadout: counter 2, no offhand any more, the new weapon arrives as 'h 3'.
            states[450] = Player(3, 0, 3);
            transport.SendServerCommand(0, $"{(char)0x68} 3");
            transport.SendSnapshot(0, Snapshot(450, 3, 2));
            delivery.Deliver(transport);
            Check("a respawn with a new loadout: 'h' selects the new weapon", builder.Weapons.WeaponSelect == 3u);
            Check("a respawn clears the stale offhand", builder.Weapons.EquippedOffHand == 0u);

            // A respawn that carries no 'h' leaves the select (retail's CG_Respawn does not write weaponSelect).
            states[500] = Player(3, 0, 3);
            transport.SendSnapshot(0, Snapshot(500, 3, 3));
            delivery.Deliver(transport);
            Check("a respawn without 'h' does not touch weaponSelect", builder.Weapons.WeaponSelect == 3u);
            Check("source respawn executes after acknowledged commands and before final admission",
                admissionActions.Where(a => a.Time == 500).SequenceEqual(new[] {
                    (500, "commands", 0), (500, "entity-reset", 1), (500, "respawn", 1), (500, "admitted", 0) }));
        }

        // The source pm_type5 branch resets the entity but does not respawn,
        // even when the spawn counter changes. A counter-only reset is wrong.
        {
            var (transport, builder, delivery, states) = NewClient();
            states[100] = Player(1, 5, 1, 5);
            transport.SendSnapshot(0, Snapshot(100, 0, 1)); delivery.Deliver(transport);
            builder.Build(new T6InputSample(0,0,0,0,false,false,false,false,false,false,true),110,false);
            states[150] = Player(1,0,1); states[150].OtherFlags = 0; states[150].PmType = 5;
            transport.SendSnapshot(0, Snapshot(150,0,2)); delivery.Deliver(transport);
            Check("authenticated pm_type5 does not apply a fabricated counter-based offhand/stance reset",
                builder.Weapons.EquippedOffHand == 5 && builder.PreferredStance == T6Stance.Prone &&
                admissionActions.Where(a=>a.Time==150).SequenceEqual(new[] {
                    (150,"commands",0), (150,"entity-reset",1), (150,"admitted",0) }));
        }

        // ---- command sequence ordering and the snapshot the command is judged against ----
        {
            var (transport, builder, delivery, states) = NewClient();
            states[100] = Player(1, 0, 1, 2);
            transport.SendSnapshot(0, Snapshot(100, 0, 1));
            delivery.Deliver(transport);
            Check("the first snapshot with a weapon seeds the select (0052f670)", builder.Weapons.WeaponSelect == 1u);

            // A command that arrived but is not yet acknowledged by the snapshot (sequence 1 > 0) waits.
            transport.SendServerCommand(0, $"{(char)0x68} 2");
            states[150] = Player(1, 0, 1, 2);
            transport.SendSnapshot(0, Snapshot(150, 0, 1));
            delivery.Deliver(transport);
            Check("an unacknowledged command does not run yet", builder.Weapons.WeaponSelect == 1u);
            states[200] = Player(1, 0, 1, 2);
            transport.SendSnapshot(0, Snapshot(200, 1, 1));
            delivery.Deliver(transport);
            Check("the snapshot that acknowledges it runs it", builder.Weapons.WeaponSelect == 2u);
            states[250] = Player(1, 0, 1, 2);
            transport.SendSnapshot(0, Snapshot(250, 1, 1));
            delivery.Deliver(transport);
            Check("and it runs once", builder.Weapons.WeaponSelect == 2u);

            // The held check is against the snapshot that carries the command, not an older one: weapon 3 only exists in B.
            transport.SendServerCommand(0, $"{(char)0x68} 3");
            states[300] = Player(2, 0, 1, 2, 3);
            transport.SendSnapshot(0, Snapshot(300, 2, 1));
            delivery.Deliver(transport);
            Check("'h' is judged against the acknowledging snapshot's playerState", builder.Weapons.WeaponSelect == 3u);
            transport.SendServerCommand(0, $"{(char)0x68} 9");
            states[350] = Player(3, 0, 1, 2, 3);
            transport.SendSnapshot(0, Snapshot(350, 3, 1));
            delivery.Deliver(transport);
            Check("'h' for a weapon that snapshot does not hold is ignored", builder.Weapons.WeaponSelect == 3u);
        }

        // ---- joining mid-game and reconnecting ----
        {
            var (transport, builder, delivery, states) = NewClient();
            states[100] = Player(2, 5, 1, 2, 5);
            transport.SendSnapshot(0, Snapshot(100, 0, 4));
            delivery.Deliver(transport);
            Check("the first snapshot of a level seeds the weapon and the first prediction's respawn the offhand",
                builder.Weapons.WeaponSelect == 2u && builder.Weapons.EquippedOffHand == 5u);
            states[150] = Player(1, 5, 1, 2, 5);
            transport.SendSnapshot(0, Snapshot(150, 0, 4));
            delivery.Deliver(transport);
            Check("later snapshots with another ps weapon do not re-seed", builder.Weapons.WeaponSelect == 2u);

            delivery.Reset();
            builder.ResetInput();
            transport.SendGamestate(0, [], 7, 0, new T6ClientFieldLayout(0x13579bdf, 4));
            states[200] = Player(1, 0, 1, 2);
            transport.SendSnapshot(0, Snapshot(200, 7, 9));
            delivery.Deliver(transport);
            Check("a reconnect starts the lifecycle again (new first snapshot)", builder.Weapons.WeaponSelect == 1u &&
                builder.Weapons.EquippedOffHand == 0u);
        }

        Console.WriteLine($"Weapon input lifecycle: PASS ({checks} checks; transport -> authenticated snapshot admission -> input consumers).");
    }
}
