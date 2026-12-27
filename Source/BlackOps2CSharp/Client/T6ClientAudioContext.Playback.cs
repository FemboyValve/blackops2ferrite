using T6.Content.Gsc;

namespace T6.Game;

// The SND command consumer of the client playback-control, duck, side-chain and futz builtins. Each retail publisher
// (SND_SetPlaybackAttenuation 007cc880 and the rest, snd_public_async.cpp) returns before queueing anything while g_snd.init
// is zero; with the sound system up the command reaches the playback owner (T6ClientAudioEngine.Ducks.cs).
internal sealed partial class T6ClientAudioContext
{
    internal IT6SndPlaybackControl? PlaybackControl { get; set; }

    // null while g_snd.init is zero; the bound consumer otherwise (an initialized context without one is a port fault).
    internal IT6SndPlaybackControl? Playback(uint address)
    {
        if (!initialized()) return null;
        return PlaybackControl ?? throw new GscTrapException(address,
            "initialized source audio context requires its playback command consumer");
    }
}
