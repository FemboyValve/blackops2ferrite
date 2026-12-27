namespace T6.Game;

// The lifetime of a looping voice in the retail sound system (t6mp):
//
//   SND_SetVoiceStartInfo (snd.cpp:1714)          a new voice takes the current g_snd.looptime.
//   SND_PlaySoundAlias 007c1b00 (snd.cpp:1337)    a request of an alias whose flags0 bit 0 is set first continues the voice
//                                                 that already plays that alias id on that sound entity
//                                                 (SND_ContinueLoopingSound 007c1540, snd.cpp:122, which writes the voice's
//                                                 looptime in SND_ContinueLoopingSound_Internal, source_part123.cpp:2864);
//                                                 only when none does it starts a voice.
//   SNDL_UpdateLoopingSounds 007cb2a0             once a sound frame, every voice whose alias loops, whose fade goal is not 0,
//     (snd_local.cpp:1066)                        whose looptime is not g_snd.looptime and whose sound entity slot is not 0xffe
//                                                 (the snd_playLocal debug handle, snd_init_client.cpp:140) stops when its
//                                                 alias has no fadeOut or it already faded once, else fades out over the
//                                                 alias fadeOut; then g_snd.looptime++. The futz loops (g_snd.pfutzLoops,
//                                                 g_snd.gfutzLoopId) are refreshed first.
//   SD_StartAlias (sd_api.cpp:463-520)            the decoder loops when the asset bank entry's looping byte (+0x12) is set
//                                                 (SD_VoiceAllocateRam 007c8630 / SD_VoiceAllocateStream 007c86f0); a
//                                                 streamed alias whose flags0 bit 0 disagrees with its entry is refused
//                                                 ("ERROR: sound mismatched loop %s %d %s %d").
//
// So a looping alias lives only while some owner requests it every sound frame (the entity loop sounds, the static loop and
// line emitters, the weapon loops); a looping alias played once (playsound, an entity event, a notetrack, an effect) fades
// out after one frame. Without this rule such a voice loops for ever.
internal static class T6SndLoopLifetime
{
    internal enum Expiry { Keep, Stop, FadeOut }

    const float FadeEpsilon = 9.99999975e-06f;   // EPSILON__00ab73f8
    const float MsToSeconds = 0.001f;            // delta_min

    internal static bool IsLoopingAlias(uint flags0) => (flags0 & 1) != 0;

    // SND_ContinueLoopingSound's voice test: voiceAliasHash == aliasId, the same sndEnt, the voice alias loops and its id is
    // the request's.
    internal static bool Continues(uint voiceAliasId, int voiceEntity, uint voiceFlags0, uint aliasId, int entity) =>
        voiceAliasId == aliasId && voiceEntity == entity && IsLoopingAlias(voiceFlags0);

    // SNDL_UpdateLoopingSounds' test of one voice.
    internal static Expiry Expire(uint flags0, float fadeGoal, long voiceLoopTime, long loopTime, int soundEntity,
        short aliasFadeOutMs, bool alreadyFadingOut)
    {
        if (!IsLoopingAlias(flags0) || fadeGoal == 0f || voiceLoopTime == loopTime || (soundEntity & 0xfff) == 0xffe)
            return Expiry.Keep;
        return aliasFadeOutMs == 0 || alreadyFadingOut ? Expiry.Stop : Expiry.FadeOut;
    }

    // The fade.rate SNDL_UpdateLoopingSounds gives a loop it fades out: 1 / (fadeOut * 0.001), 0 below the epsilon (the fade
    // value then snaps to 0).
    internal static float FadeOutRate(short aliasFadeOutMs)
    {
        float seconds = aliasFadeOutMs * MsToSeconds;
        return 0f <= seconds - FadeEpsilon ? 1f / seconds : 0f;
    }

    // SND_PauseSounds (007c2230) / SND_SetVoiceStartInfo (snd.cpp:1715): a voice whose alias has flags0 bit 5 pauses while
    // g_snd.paused; the others keep playing.
    internal static bool PausesWithGame(uint flags0) => (flags0 >> 5 & 1) != 0;

    // SNDL_UpdateLoopingSounds (snd_local.cpp:1084): with g_snd.paused nothing expires and g_snd.looptime does not advance.
    internal static bool LoopWalkRuns(bool paused) => !paused;

    // SND_UnpauseSounds (007c22c0): a non-zero duck start or end time moves by the paused milliseconds; 0 stays 0.
    internal static int ShiftDuckTime(int time, int pausedMs) => time != 0 ? unchecked(time + pausedMs) : 0;

    // SD_VoiceAllocateRam / SD_VoiceAllocateStream: source.looping is the asset entry's looping byte.
    internal static bool DecoderLoops(byte entryLooping) => entryLooping != 0;

    // SD_StartAlias' streamed arm (voice index below 10): the alias loop bit must equal the entry's.
    internal static bool StreamedLoopMismatch(uint flags0, byte entryLooping) => IsLoopingAlias(flags0) != (entryLooping != 0);
}
