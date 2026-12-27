using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSoundPlayingBuiltin
{
    internal static void Register()
    {
        GscNatives.Register(0x007bf510, (GscBuiltinFunction)(instance =>
        {
            var runtime = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x007bf510, "soundplaying has no cgame owner");
            runtime.World.RequireGameplayPhase();
            int playbackId = GscVm.Scr_GetInt(instance, 0);
            GscVm.Scr_AddInt(instance, runtime.World.SoundPlaybacks.IsPlaying(playbackId) ? 1 : 0);
        }));
    }
}
