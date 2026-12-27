namespace T6.Content.LuiCod;

// Persistent cgame owners written by CG_Respawn / CG_ResetFullscreenFX. They
// deliberately do not alias predictedPlayerState.holdBreathTimer or global FX.
internal sealed partial class LuiCodCgame
{
    internal int respawnTeam;
    internal int holdBreathTime, holdBreathInTime, holdBreathDelay;
    internal float holdBreathFrac;
    internal bool bThirdPerson;
    internal int healthOverlayPulseTime, healthOverlayPulsePhase;
    internal bool healthOverlayHurt;
    internal float healthOverlayToAlpha, poisonFxAmount, poisonFxTarget;
    internal int screenBurnStartTime, screenBurnEndTime, screenBurnLocalClient;
    internal bool flameFxEnabled, waterSheetingFxEnabled;
    internal int flameFxDuration, flameFxStartMSec, flameFxCurrentTime;
    internal string visionNameNaked = "";
    internal readonly byte[] visionSetCurrent = new byte[480];
    internal int visionNakedLerpStyle;
}

internal static class LuiCodEntityFootstepState
{
    internal sealed class State { internal int StepSound; internal byte SurfaceOverride; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LuiCodCEntity, State> states = new();
    internal static State For(LuiCodCEntity entity) => states.GetValue(entity, static _ => new());
}
