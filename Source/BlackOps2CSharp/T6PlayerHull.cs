namespace T6.Game;

/// <summary>
/// The player collision hull and the stance view heights, as the retail server image stores them. One home for the
/// numbers set_stance, PM_CheckDuck, BG_CheckProne and the host's collision mirror all use.
/// </summary>
internal static class T6PlayerHull
{
    /// <summary>playerMins.x / .y (server 0x00ab6c50) and -playerMins: the hull half-width.</summary>
    internal const float Radius = 15f;                  // ACTOR_TEAMMOVE_WAIT_TIME+8 @0x00abcc88 = 15, playerMins.x = -15
    /// <summary>playerMaxs.z (0x00ab6c64): the standing hull height above ps.origin.</summary>
    internal const float StandMaxsZ = 70f;
    /// <summary>The crouched hull height (0x00ab6ae4).</summary>
    internal const float CrouchMaxsZ = 50f;
    /// <summary>The prone hull height (0x00ea2960, gunnerXYradius).</summary>
    internal const float ProneMaxsZ = 30f;

    /// <summary>The spectator hull PM_CheckDuck gives pm_type 5: mins -8 (0x00b8656c), maxs 8 (0x00ad15a0), maxs.z 16 (0x00ad3e70).</summary>
    internal const float SpectatorMins = -8f, SpectatorMaxsXY = 8f, SpectatorMaxsZ = 16f;

    /// <summary>The hull top for a stance index (<see cref="T6Prone.EffectiveStance"/>: 0 stand, 1 prone, 2 crouch).</summary>
    internal static float MaxsZ(int effectiveStance) => effectiveStance switch
    {
        1 => ProneMaxsZ,
        2 => CrouchMaxsZ,
        _ => StandMaxsZ,
    };

    /// <summary>The standing hull set_stance (server 0x00851020) and PM_CheckDuck start from.</summary>
    internal static void SetStanding(T6Pmove pm)
    {
        pm.Mins = new(-Radius, -Radius, 0f);
        pm.Maxs = new(Radius, Radius, StandMaxsZ);
    }
}
