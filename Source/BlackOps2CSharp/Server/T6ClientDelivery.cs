namespace T6.Game;

/// <summary>
/// The local client's receive side of the loopback transport (CL_ParseGamestate / CL_ParseServerMessage /
/// CG_ProcessSnapshots) as far as the weapon-input client is concerned. It drains one client's queue in arrival order and, per
/// snapshot, retains its image for the ordered cgame admission. That owner calls
/// ExecuteSnapshotCommands at CG_ExecuteNewServerCommands: 'h' selects the server weapon and 0x5c equips the offhand,
/// both against this admitted snapshot. The authenticated snapshot lifecycle owns initial/respawn actions;
/// transport arrival does not supply a second counter-based reset authority.
/// </summary>
internal sealed class T6ClientDelivery(T6UserCmdBuilder commands, int slot, Func<IT6WeaponDefs?> weaponDefs)
{
    /// <summary>The playerState.stats[3] spawn counter of a snapshot (GClient ClientSpawn increments it; byte +580 of the t6mp playerState).</summary>
    internal static int SpawnCounter(ServerSnapshot snapshot) =>
        BitConverter.ToInt32(snapshot.PlayerState, GL.playerState_s.stats + 12);

    readonly List<(int Sequence, string Text)> pending = [];
    int commandBase, commandCount;
    internal int MessageAcknowledgment { get; private set; }
    /// <summary>clc.serverCommandSequence: the newest reliable server command received (the commands are numbered from the gamestate's sequence).</summary>
    internal int ReliableAcknowledgment => commandBase + commandCount;
    /// <summary>What CL_WritePacket tells the server about the stream: the newest message parsed, the newest command held.</summary>
    internal T6ClientAck Acknowledgment => new(MessageAcknowledgment, ReliableAcknowledgment);
    internal T6ClientFieldLayout? ClientFieldLayout { get; private set; }

    /// <summary>The CL_ParseGamestate hook (the HUD receiver's).</summary>
    public Action<IReadOnlyList<string>, int>? OnGamestate { get; init; }
    /// <summary>Every reliable server command as it arrives (the HUD receiver's).</summary>
    public Action<string>? OnServerCommand { get; init; }
    /// <summary>
    /// Takes a snapshot into the prediction (CG_PredictPlayerState_Internal after CG_SetNextSnap) and returns the snapshot's
    /// playerState, the one the server commands and the lifecycle read (cg.nextSnap->ps).
    /// </summary>
    public required Func<ServerSnapshot, T6PlayerState> AcceptSnapshot { get; init; }
    /// <summary>The snapshot reached the cgame (the HUD receiver's).</summary>
    public Action<ServerSnapshot>? OnSnapshot { get; init; }

    /// <summary>A new connection: no snapshot seen, no commands pending.</summary>
    public void Reset()
    {
        pending.Clear();
        commandBase = 0;
        commandCount = 0;
        MessageAcknowledgment = 0;
        ClientFieldLayout = null;
    }

    /// <summary>Drains the client's queue in arrival order.</summary>
    public void Deliver(LoopbackSnapshotTransport transport)
    {
        while (transport.TryReceive(slot, out LoopbackSnapshotTransport.Message? message))
        {
            switch (message)
            {
                case LoopbackSnapshotTransport.Gamestate g:
                    ClientFieldLayout = g.ClientFields;
                    // clc.serverCommandSequence: the commands queued after the gamestate are numbered from it.
                    commandBase = g.ServerCommandSequence;
                    commandCount = 0;
                    pending.Clear();
                    OnGamestate?.Invoke(g.Configstrings, g.ServerCommandSequence);
                    MessageAcknowledgment = Math.Max(MessageAcknowledgment, g.TransportSequence);
                    break;
                case LoopbackSnapshotTransport.ServerCommand c:
                    pending.Add((commandBase + ++commandCount, c.Text));
                    OnServerCommand?.Invoke(c.Text);
                    break;
                case LoopbackSnapshotTransport.Snapshot s:
                    _ = AcceptSnapshot(s.Value);
                    OnSnapshot?.Invoke(s.Value);
                    MessageAcknowledgment = Math.Max(MessageAcknowledgment, s.Value.TransportSequence);
                    break;
            }
        }
    }

    // CG_ExecuteNewServerCommands is driven by the actual ordered cgame
    // admission, before its player transition. Arrival alone never resets
    // stance/offhand or starts a second spawn-counter authority.
    internal void ExecuteSnapshotCommands(ServerSnapshot snapshot, T6PlayerState ps) =>
        ExecuteCommands(snapshot.ServerCommandSequence, ps);

    // CG_ServerCommand (t6mp 007d0960, switch on the first character): 'h' = G_SelectWeapon's select (007d09a1), 0x5c = the
    // equipped offhand (007d0d7d); each carries one integer. Only the commands up to the snapshot's sequence run.
    void ExecuteCommands(int upToSequence, T6PlayerState snapshotPs)
    {
        int ran = 0;
        foreach (var (sequence, text) in pending)
        {
            if (sequence > upToSequence)
                break;
            ++ran;
            if (text.Length < 3 || text[1] != ' ' || (text[0] != 'h' && text[0] != (char)0x5c) ||
                !int.TryParse(text.AsSpan(2), out int weapon))
                continue;
            IT6WeaponDefs defs = weaponDefs() ??
                throw new T6WeaponTrap(0x007d09a1, "weapon server command before the weapon definitions exist");
            if (text[0] == 'h')
                commands.Weapons.ServerSelectWeapon((uint)weapon, snapshotPs, defs);
            else
                commands.Weapons.ServerEquipOffHand((uint)weapon, defs);
        }
        pending.RemoveRange(0, ran);
    }
}
