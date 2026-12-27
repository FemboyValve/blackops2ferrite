using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ClientAudioContext
{
    // CG_PlaySoundOnEntity reads evaluated centity.pose.origin. The renderer /
    // packet owner must publish that exact pose; trajectory bases do not qualify.
    internal Func<int, Vector3>? CaptureEvaluatedSoundPose { get; set; }
    // The cgame pose resolver of the context's script world (T6ClientScriptWorld.CentPose), when no presentation
    // owner is bound.
    internal Func<int, Vector3>? ResolvedSoundPose { get; set; }

    internal Vector3 SoundPose(int entity)
    {
        if ((uint)entity >= 1024)
            throw new GscTrapException(0x007be5a0, "source sound centity index exceeds its actual1024-slot allocation");
        // The reserved world-sound entity is source-allocated and zero-cleared;
        // it is never an admitted packet entity or evaluated player DObj.
        if (entity == 1022) return Vector3.Zero;
        if ((CaptureEvaluatedSoundPose ?? ResolvedSoundPose) is { } pose) return pose(entity);
        throw new GscTrapException(0x007be5a0, "entity sound requires its evaluated cgame centity pose owner");
    }

    internal readonly record struct OneShot(int LocalClient, int Entity, uint Alias,
        Vector3 Position, short FadeMilliseconds, float Volume);

    internal Func<OneShot, int>? PlayOneShotHandler { get; set; }

    internal int PlayOneShot(OneShot request)
    {
        // CG_PlaySoundWithHandle rejects hash0 before playback, and genuine
        // SND_Playback005e57b0 returns -1 when SND_IsInitialized00673ff0 is0.
        if (request.Alias == 0 || !initialized()) return -1;
        if (PlayOneShotHandler is { } handler) return handler(request);
        throw new GscTrapException(0x007be400,
            "initialized source one-shot playback requires its real playback/voice/DSP owner");
    }

    internal static float SoundVolume(float value)
    {
        // Actual x87 fsub/fcompi then sign-bit xor/comiss. NaN follows the
        // unordered branches retain the original NaN; signed-zero input
        // becomes positive0 through the explicit zero store.
        if (float.IsNaN(value)) return value;
        if (value <= 0) return 0;
        return value >= 1 ? 1 : value;
    }

    internal static short SoundFade(float seconds)
    {
        float milliseconds = seconds * 1000f;
        int value = !float.IsFinite(milliseconds) || milliseconds < int.MinValue || milliseconds >= 2147483648f
            ? int.MinValue : (int)MathF.Truncate(milliseconds);
        return unchecked((short)value);
    }
}
