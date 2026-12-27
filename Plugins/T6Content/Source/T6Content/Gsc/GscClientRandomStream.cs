namespace T6.Content.Gsc;

// The client cgame sound scheduler and script random builtins call the same
// 0056b250 owner. Keep its stream separate from the server's 00d51934.
public static class GscClientRandomStream
{
    public static int NextInt(int min, int max) => GscBuiltinsCommon.SoundRandomInt(min, max);
}

internal static partial class GscBuiltinsCommon
{
    internal static int SoundRandomInt(int min, int max) => ClientRandomInt(min, max);
}
