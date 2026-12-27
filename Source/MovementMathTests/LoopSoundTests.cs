using T6.Game;

// The looping-voice lifetime (T6SndLoopLifetime.cs): SND_ContinueLoopingSound's match, SNDL_UpdateLoopingSounds' expiry
// and SD_StartAlias' decoder loop. A looping alias played once (playsound, an event, a notetrack) must end after the frame
// nobody continued it; before this rule it looped for ever.
static class LoopSoundTests
{
    const uint Looping = 1, Loaded = 0x8000, Streamed = 0x10000;

    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"LoopSoundTests: {label}");
        }

        // SNDL_UpdateLoopingSounds: only a looping alias, with a live fade, not continued this loop time, off the 0xffe slot.
        Check("oneshot alias never expires", T6SndLoopLifetime.Expire(Loaded, 1f, 0, 1, 5, 200, false) == T6SndLoopLifetime.Expiry.Keep);
        Check("continued loop is kept", T6SndLoopLifetime.Expire(Loaded | Looping, 1f, 7, 7, 5, 200, false) == T6SndLoopLifetime.Expiry.Keep);
        Check("loop fading to 0 is left to its fade", T6SndLoopLifetime.Expire(Loaded | Looping, 0f, 0, 1, 5, 200, false) == T6SndLoopLifetime.Expiry.Keep);
        Check("snd_playLocal slot 0xffe is exempt",
            T6SndLoopLifetime.Expire(Loaded | Looping, 1f, 0, 1, 0x80ffe | 1 << 17, 200, false) == T6SndLoopLifetime.Expiry.Keep);
        Check("world handle 0x80fff is not exempt",
            T6SndLoopLifetime.Expire(Loaded | Looping, 1f, 0, 1, 0x80fff, 200, false) == T6SndLoopLifetime.Expiry.FadeOut);
        Check("uncontinued loop fades over alias fadeOut", T6SndLoopLifetime.Expire(Loaded | Looping, 1f, 0, 1, 5, 200, false) == T6SndLoopLifetime.Expiry.FadeOut);
        Check("uncontinued loop without fadeOut stops", T6SndLoopLifetime.Expire(Loaded | Looping, 1f, 0, 1, 5, 0, false) == T6SndLoopLifetime.Expiry.Stop);
        Check("a loop that already faded once stops", T6SndLoopLifetime.Expire(Loaded | Looping, 0.5f, 0, 1, 5, 200, true) == T6SndLoopLifetime.Expiry.Stop);
        Check("fade-out rate is 1 / seconds", MathF.Abs(T6SndLoopLifetime.FadeOutRate(250) - 4f) < 1e-5f);
        Check("fade-out rate below epsilon is 0", T6SndLoopLifetime.FadeOutRate(0) == 0f);

        // The frame sequence: a voice started at loop time L survives the update of its own frame (L == L, then L+1) and
        // expires at the next update unless its owner continued it in between.
        long loopTime = 10, voiceTime = loopTime;
        var first = T6SndLoopLifetime.Expire(Loaded | Looping, 1f, voiceTime, loopTime, 5, 300, false);
        ++loopTime;
        var second = T6SndLoopLifetime.Expire(Loaded | Looping, 1f, voiceTime, loopTime, 5, 300, false);
        Check("a played-once loop lives through its start frame", first == T6SndLoopLifetime.Expiry.Keep);
        Check("a played-once loop expires the next frame", second == T6SndLoopLifetime.Expiry.FadeOut);
        voiceTime = loopTime;   // SND_ContinueLoopingSound_Internal: voice.looptime = g_snd.looptime
        Check("a continued loop survives", T6SndLoopLifetime.Expire(Loaded | Looping, 1f, voiceTime, loopTime, 5, 300, false) == T6SndLoopLifetime.Expiry.Keep);

        // SND_ContinueLoopingSound: same alias id, same sound entity, looping alias.
        Check("continue matches alias and entity", T6SndLoopLifetime.Continues(0x1234, 7, Loaded | Looping, 0x1234, 7));
        Check("continue needs the same entity", !T6SndLoopLifetime.Continues(0x1234, 8, Loaded | Looping, 0x1234, 7));
        Check("continue needs the same alias", !T6SndLoopLifetime.Continues(0x1235, 7, Loaded | Looping, 0x1234, 7));
        Check("a oneshot voice is never continued", !T6SndLoopLifetime.Continues(0x1234, 7, Loaded, 0x1234, 7));

        // SD_StartAlias: the decoder loops on the entry byte; a streamed alias must agree with its entry.
        Check("entry looping byte loops the decoder", T6SndLoopLifetime.DecoderLoops(1));
        Check("entry without looping plays once", !T6SndLoopLifetime.DecoderLoops(0));
        Check("streamed loop alias on looping entry plays", !T6SndLoopLifetime.StreamedLoopMismatch(Streamed | Looping, 1));
        Check("streamed loop alias on oneshot entry is refused", T6SndLoopLifetime.StreamedLoopMismatch(Streamed | Looping, 0));
        Check("streamed oneshot alias on looping entry is refused", T6SndLoopLifetime.StreamedLoopMismatch(Streamed, 1));

        // g_snd.paused: only flags0 bit 5 aliases pause; the loop walk (expiry and looptime) waits for the unpause.
        Check("bit 5 alias pauses with the game", T6SndLoopLifetime.PausesWithGame(Loaded | Looping | 0x20));
        Check("an alias without bit 5 keeps playing", !T6SndLoopLifetime.PausesWithGame(Loaded | Looping));
        Check("loop walk is skipped while paused", !T6SndLoopLifetime.LoopWalkRuns(paused: true));
        Check("loop walk runs unpaused", T6SndLoopLifetime.LoopWalkRuns(paused: false));
        {
            // A loop not continued during a pause survives it: no walk, no looptime advance, so on unpause it is judged on
            // the loop time it had.
            long pauseLoopTime = 40, pauseVoiceTime = 40;
            for (int frame = 0; frame < 5; ++frame)
                if (T6SndLoopLifetime.LoopWalkRuns(paused: true)) ++pauseLoopTime;
            Check("a pumped loop is not expired by a pause",
                T6SndLoopLifetime.Expire(Loaded | Looping, 1f, pauseVoiceTime, pauseLoopTime, 5, 300, false) == T6SndLoopLifetime.Expiry.Keep);
        }
        Check("unpause moves a duck start time", T6SndLoopLifetime.ShiftDuckTime(1000, 250) == 1250);
        Check("unpause keeps an untimed duck end at 0", T6SndLoopLifetime.ShiftDuckTime(0, 250) == 0);

        // stoploopsound without a fade only stops the pump: the released loop is judged uncontinued at the next walk and
        // fades over the alias fadeOut (stops only when the alias has none).
        long releasedAt = 50, walkTime = 51;   // ReleaseLoopLocked: voice.LoopTime = looptime - 1
        Check("a released loop with a fadeOut fades",
            T6SndLoopLifetime.Expire(Loaded | Looping, 1f, releasedAt, walkTime, 5, 400, false) == T6SndLoopLifetime.Expiry.FadeOut);
        Check("a released loop without fadeOut stops",
            T6SndLoopLifetime.Expire(Loaded | Looping, 1f, releasedAt, walkTime, 5, 0, false) == T6SndLoopLifetime.Expiry.Stop);
        Check("a released forced loop (non-looping alias) still expires",
            T6SndLoopLifetime.Expire(Loaded | Looping /* LoopForced */, 1f, releasedAt, walkTime, 5, 400, false) == T6SndLoopLifetime.Expiry.FadeOut);
        // StopEntityLoop without a loop entry touches only uncontinued looping voices of that alias: a oneshot on the
        // entity is never a candidate.
        Check("a oneshot on the entity is not a loop to stop", !T6SndLoopLifetime.Continues(0x77, 9, Loaded, 0x77, 9));

        Console.WriteLine($"LoopSoundTests: {checks} checks passed");
    }
}
