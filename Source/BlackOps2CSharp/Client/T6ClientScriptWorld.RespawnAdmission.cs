namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    internal void RequireRespawnSnapshot(ServerSnapshot source)
    {
        RequireGameplayPhase();
        if (!ReferenceEquals(snapshot, source))
            throw new InvalidOperationException("Respawn notify requires this transaction's completed CSC entity admission.");
    }
}
