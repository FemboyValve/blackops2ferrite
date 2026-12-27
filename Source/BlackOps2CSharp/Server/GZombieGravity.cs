namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired ZM00585b81..00585ba6: pmove gravity byte, integer override,
    // otherwise Dvar_GetFloat + __ftol2_sse. MP retains its existing conversion.
    // Script set/clearplayergravity link to their Zombies handlers (GZombieAfterlife.cs),
    // not the shared MP empty-stub key.
    int ClientGravity(int clientNum, float globalGravity)
    {
        if ((SessionModeStateForPmove & 0x10) == 0)
            return T6PmoveMath.Cvttss2si(globalGravity);
        T6Pmove pm = g_pmove[clientNum];
        return pm.HasGravityOverride ? pm.GravityOverride : T6PmoveMath.Ftol(globalGravity);
    }

    [HudSuite("zombies-player-gravity")]
    static void ZombiePlayerGravityRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        rig.SetModes(0x10, 0);
        rig.CheckEqual(game.ClientGravity(0, 800.75f), 800, "unmodified Zombies context uses truncation of bg_gravity");
        game.g_pmove[0].HasGravityOverride = true;
        game.g_pmove[0].GravityOverride = -42;
        rig.CheckEqual(game.ClientGravity(0, 800f), -42, "native override is an integer, without sign clamp");
        rig.CheckEqual(game.ClientGravity(1, 800f), 800, "other client context retains its own gravity");
        rig.SetModes(0, 0);
        rig.CheckEqual(game.ClientGravity(0, 800f), 800, "MP uses its global gravity arm");
    }
}
