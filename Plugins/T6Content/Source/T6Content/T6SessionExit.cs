namespace T6.Content;

// The owner token prevents callbacks from a retired game from ending its replacement.
// World flags are sampled only in an admitted viewport callback: native rendering
// suppresses OnPaint until pending world transition/retirement postwork has drained.
internal sealed class T6SessionExit
{
    // Read without a lock by the viewport's per-frame check (T6ContentPlugin.ProcessSessionExit); every write is on the client thread.
    object? owner;
    internal object? Owner { get => Volatile.Read(ref owner); private set => Volatile.Write(ref owner, value); }
    internal string Reason { get; private set; } = "";
    internal bool DisconnectSubmitted { get; private set; }
    internal bool ServerStopped { get; private set; }
    ulong generation;

    internal bool Request(object owner, string reason)
    {
        if (Owner is not null) return ReferenceEquals(Owner, owner);
        Owner = owner;
        Reason = string.IsNullOrEmpty(reason) ? "EXE_SERVERKILLED" : reason;
        return true;
    }

    internal void SubmitDisconnect(ulong worldGeneration)
    {
        if (Owner is null || DisconnectSubmitted) throw new InvalidOperationException("No new session exit to submit.");
        generation = worldGeneration;
        DisconnectSubmitted = true;
    }

    internal void ServerReleased(object owner)
    {
        if (ReferenceEquals(Owner, owner)) ServerStopped = true;
    }

    internal bool CanRestart(bool hasWorld, ulong worldGeneration) =>
        Owner is not null && DisconnectSubmitted && ServerStopped && !hasWorld && worldGeneration != generation;

    internal void Reset()
    {
        Owner = null;
        Reason = "";
        DisconnectSubmitted = ServerStopped = false;
        generation = 0;
    }
}
