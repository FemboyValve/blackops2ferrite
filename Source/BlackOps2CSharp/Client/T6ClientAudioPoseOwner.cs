using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// CG_PlaySoundOnEntity's centity.pose.origin. A player's is the pose the presentation last drew (the rendered death
// pose included); a player it has not drawn, and every other entity, has the cgame pose resolver's
// (T6ClientScriptWorld.CentPose), which never fails.
internal sealed class T6ClientAudioPoseOwner : IDisposable
{
    readonly T6ClientAudioContext audio;
    readonly LuiCodCgame cgame;
    readonly Func<int, Vector3> ordinaryPose;
    readonly Func<int, Vector3> capture;
    bool disposed;

    internal T6ClientAudioPoseOwner(T6ClientAudioContext audio, LuiCodCgame cgame,
        Func<int, Vector3> ordinaryPose)
    {
        this.audio = audio;
        this.cgame = cgame;
        this.ordinaryPose = ordinaryPose;
        capture = Capture;
        audio.CaptureEvaluatedSoundPose = capture;
    }

    Vector3 Capture(int entity)
    {
        if (disposed)
            throw new GscTrapException(0x007be5a0, "sound presentation pose owner is retired");
        if ((uint)entity < cgame.clientEntities.Length)
        {
            var player = cgame.clientEntities[entity];
            if (player.poseOriginValid) return player.poseOrigin;
        }
        return ordinaryPose(entity);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (ReferenceEquals(audio.CaptureEvaluatedSoundPose, capture))
            audio.CaptureEvaluatedSoundPose = null;
    }
}
