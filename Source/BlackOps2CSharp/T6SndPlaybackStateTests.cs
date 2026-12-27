namespace T6.Game;

internal static class T6SndPlaybackStateTests
{
    [HudSuite("snd-playback-query")]
    static void Query(T6HudRig rig)
    {
        var state = new T6SndPlaybackState();
        rig.Check(state.IsPlaying(0), "paired zero matches unused playback record");
        rig.Check(!state.IsPlaying(1), "unpublished positive ID cannot report playing");
        state.Publish(271, 12345);
        rig.Check(state.IsPlaying(12345), "last of272 source playback IDs participates");
        rig.Check(!state.IsPlaying(12346), "different playback ID remains absent");
        state.Publish(271, 0);
        rig.Check(!state.IsPlaying(12345), "retired ID stops matching after source record clears");
        for (int i = 0; i < T6SndPlaybackState.Capacity; ++i) state.Publish(i, i + 1);
        rig.Check(!state.IsPlaying(0), "no special zero success when every record is occupied");
        rig.Check(state.IsPlaying(1) && state.IsPlaying(272), "first and last source records match");
        state.Publish(100, -7);
        rig.Check(state.IsPlaying(-7), "query preserves signed ID bits without range sanitizing");
    }
}
