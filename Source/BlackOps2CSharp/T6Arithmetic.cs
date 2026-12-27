namespace T6.Game;

/// <summary>
/// Which retail executable's compiled arithmetic the pmove and angle math follows. The game that ships runs the t6mp client
/// (listen server in the same process), so <see cref="Client"/> is the authority and the default; <see cref="Server"/> is the
/// dedicated-server image (CoDMPServer_s_PC.exe), which the original ports were read from and which stays as a cross-check and
/// for dedicated-server parity. The two compile the same source differently (x87 53-bit chains and CRT calls in the server,
/// SSE float and inlined floors in t6mp), so single routines differ by a few float ulps; Docs/PmoveParity.md measures it.
/// Each form is verified bit for bit by its own unicorn oracle (Tests/LaneHOracle: h_oracle.py server, t6mp_oracle.py client).
/// </summary>
internal enum T6ArithmeticImage
{
    Server,
    Client,
}

internal static class T6Arithmetic
{
    /// <summary>The image the math follows. Set once at startup (or by a test); read on every call.</summary>
    internal static T6ArithmeticImage Image = T6ArithmeticImage.Client;

    internal static bool IsClient => Image == T6ArithmeticImage.Client;
}
