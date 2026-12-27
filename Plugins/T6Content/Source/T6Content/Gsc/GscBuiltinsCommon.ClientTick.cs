namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    static void RegisterClientTick()
    {
        // Paired007bdaa0/007bdb90 use instance1 parameter readers and the
        // identical SSE multiply/add/sqrt/divide order of server840900/8409f0.
        // Normalize retains the real Scr_AddVector nonfinite-output sanitizer.
        GscNatives.Register(0x007bdaa0, GScr_VectorDot);
        GscNatives.Register(0x007bdb90, GScr_VectorNormalize);
    }
}
