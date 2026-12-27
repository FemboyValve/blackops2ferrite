namespace T6.Game;

/// <summary>Source clientSnapshot_t retained send/ack timestamps, not presentation time.</summary>
internal sealed class T6ClientLatency
{
    internal const int PacketBackupCount = 16; // MP SV_AllocateClientMemory, server0068f260.
    internal struct Frame { public int Sent, Acked; }
    internal readonly Frame[] Frames = new Frame[PacketBackupCount];
    internal int Ping, Minimum, Maximum;
    // The original reducer's accidental client-index probe can address an
    // unrelated unported client_t field for slots >=16. Never fabricate it.
    internal int? Unacknowledged;
    internal int OutgoingSequence = 1, LastAcknowledgedSequence;
    readonly int[] frameSequences = new int[PacketBackupCount];

    internal void Reset()
    {
        Array.Clear(Frames); Array.Clear(frameSequences);
        Ping = Minimum = Maximum = 0; Unacknowledged = 0;
        OutgoingSequence = 1; LastAcknowledgedSequence = 0;
    }

    internal int Sent(int milliseconds)
    {
        int sequence = OutgoingSequence;
        OutgoingSequence = unchecked(sequence + 1);
        int index = sequence & (PacketBackupCount - 1);
        frameSequences[index] = sequence;
        Frames[index] = new Frame { Sent = milliseconds, Acked = -1 };
        return sequence;
    }

    // Packet validation rejects stale/unsent message numbers before the
    // source SV_UserMove timestamp store. Repeated valid ACKs preserve it.
    internal bool Acknowledge(int sequence, int milliseconds)
    {
        if (sequence <= 0 || sequence >= OutgoingSequence || sequence < LastAcknowledgedSequence)
            return false;
        int index = sequence & (PacketBackupCount - 1);
        if (frameSequences[index] != sequence) return false;
        LastAcknowledgedSequence = sequence;
        if (Frames[index].Acked < 1) Frames[index].Acked = milliseconds;
        return true;
    }

    /// <summary>Unchanged arithmetic of paired client SV_CalcPings004b50d0.</summary>
    internal void Calculate(int state, bool hasEntity, int addressType, int? quirkSentProbe)
    {
        if (state != 5 || !hasEntity) { Ping = 999; return; }
        int sum = 0, count = 0, minimum = 999, maximum = 0, unacknowledged = 0;
        foreach (Frame frame in Frames)
        {
            if (frame.Acked < 1)
            {
                if (quirkSentProbe > 0) ++unacknowledged;
                continue;
            }
            int elapsed = unchecked(frame.Acked - frame.Sent);
            minimum = Math.Min(minimum, elapsed);
            maximum = Math.Max(maximum, elapsed);
            ++count; sum = unchecked(sum + elapsed);
        }
        Ping = count == 0 ? (addressType == 0 ? 0 : 999) : Math.Min(999, sum / count);
        Minimum = minimum; Maximum = maximum;
        Unacknowledged = quirkSentProbe.HasValue ? unacknowledged : null;
    }
}

internal sealed partial class T6ServerGame
{
    internal int SV_GetClientPing(int slot)
    {
        if ((uint)slot >= (uint)level_maxclients) throw new ArgumentOutOfRangeException(nameof(slot));
        return svs_clients[slot].latency.Ping;
    }

    internal void SV_AcknowledgeClientMessage(int slot, int sequence)
    {
        if ((uint)slot >= (uint)level_maxclients) throw new ArgumentOutOfRangeException(nameof(slot));
        svs_clients[slot].latency.Acknowledge(sequence, env_.Sys_Milliseconds());
    }

    internal void SV_CalcPings()
    {
        for (int slot = 0; slot < level_maxclients; ++slot)
        {
            client_t client = svs_clients[slot];
            bool entity = client.gameEntity != 0;
            int? probe = slot < T6ClientLatency.PacketBackupCount ? client.latency.Frames[slot].Sent : null;
            client.latency.Calculate(client.state, entity, client.isLocalAddress ? 0 : 3, probe);
        }
    }
}
