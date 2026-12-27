using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// The sound-system half the cgame weapon sounds (T6ClientWeaponSounds.cs) go through:
//
//   SND_PlayInternal / SND_Playback 007cc350 / 007cc5f0 -> SND_PlaySoundAlias 007c1b00 (snd.cpp:1275)
//   SND_ContinueLoopingSound        007c1540 (snd.cpp:122) with SND_ContinueLoopingSound_Internal 007c1280
//                                   (source_part123.cpp:2778)
//   SNDL_UpdateLoopingSounds        007cb2a0 (snd_local.cpp:1066)
//   SNDL_SetPlaybackPitch           007ca320 (snd_local.cpp:791), T6ClientAudioEngine.Ducks.cs
//   SND_COMMAND_STOP_ALIAS          StopSoundAliasesOnEnt (source_part123.cpp:2593)
//
// SND_PlaySoundAlias plays the alias' secondary first, then a looping alias (flags0 bit 0) that already has a voice on the
// entity continues that voice (its loop time, its fade for a non-zero fade time, its origin) instead of starting a second
// one. SNDL_UpdateLoopingSounds runs once a sound frame: a looping voice whose fade goal is not 0 and that nobody
// continued since the last frame stops when its alias has no fadeOut (SndAlias +0x52, the captured parameters' +30) or
// already faded once, else fades out over fadeOut ms. The loop time here is kept for the voices started through this
// path only; the other owners' loops (emitters, the entityState loopSoundId pump, music) keep their own lifetime.
internal sealed partial class T6ClientAudioEngine : T6ClientWeaponSounds.ISoundSink
{
    const float LoopFadeEpsilon = 9.99999975e-06f;   // EPSILON__00ab73f8

    sealed class ContinuedLoop
    {
        public required int Entity;
        public required uint AliasHash;
        public required int PlaybackId;
        public long LoopTime;
    }

    // The primary voices SND_PlaySoundAlias started through this path, by playback id.
    readonly Dictionary<int, ContinuedLoop> continuedLoops = [];
    long sndLoopTime;   // g_snd.looptime

    // The voice and its secondary chain (RetailVoiceState.SecondaryPlaybackId), at most the 0x44 voices.
    IEnumerable<ActiveVoice> LoopChainLocked(int playbackId)
    {
        activeVoices.TryGetValue(playbackId, out var voice);
        for (int guard = 0; voice != null && guard < 0x44; ++guard)
        {
            yield return voice;
            int next = voice.Retail.SecondaryPlaybackId;
            if (next == -1 || !activeVoices.TryGetValue(next, out voice)) yield break;
        }
    }

    // SND_PlayInternal(id, fadeMs, 1.0, sndEnt, origin, ...) for the cgame weapon sounds.
    int T6ClientWeaponSounds.ISoundSink.Play(uint alias, int entity, Vector3 origin, int fadeMs)
    {
        if (!IsAvailable || disposed || alias == 0) return -1;
        lock (gate)
        {
            // SND_ContinueLoopingSound: the voice of this alias on this entity whose alias loops.
            foreach (var loop in continuedLoops.Values)
            {
                if (loop.Entity != entity || loop.AliasHash != alias || !activeVoices.ContainsKey(loop.PlaybackId)) continue;
                foreach (var voice in LoopChainLocked(loop.PlaybackId))
                    ContinueLoopingVoiceLocked(voice, origin, fadeMs);
                loop.LoopTime = sndLoopTime;
                return loop.PlaybackId;
            }
        }
        int id = PlayAliasHash(alias, entity, origin, 1f, force2D: false, followEntity: false, isUi: false, depth: 0,
            fadeInMs: Math.Max(fadeMs, 0));
        if (id <= 0) return -1;
        lock (gate)
        {
            if (activeVoices.TryGetValue(id, out var started) && (started.Flags0 & 1) != 0)
            {
                continuedLoops[id] = new ContinuedLoop { Entity = entity, AliasHash = alias, PlaybackId = id, LoopTime = sndLoopTime };
                started.LoopHeld = true;   // EndLoopFrame owns its lifetime, not the general SNDL_UpdateLoopingSounds walk
            }
        }
        return id;
    }

    // ===== 007c1280: SND_ContinueLoopingSound_Internal (setScriptValues false), then the origin (snd.cpp:149) =====
    void ContinueLoopingVoiceLocked(ActiveVoice voice, Vector3 origin, int fadeTime)
    {
        if ((voice.Flags0 & 1) == 0) return;
        var state = voice.Retail;
        if (fadeTime < 0 && state.Fade.Goal != 0f)
        {
            float seconds = fadeTime * -0.001f;                                  // __real_ba83126f
            state.AliasFadeOut = true;
            state.Fade.Rate = seconds - LoopFadeEpsilon < 0f ? 0f : 1f / seconds;
            state.Fade.Goal = 0f;
            if (!(-MathF.Abs(state.Fade.Rate) < 0f)) state.Fade.Value = 0f;
        }
        if (0 < fadeTime && state.Fade.Goal != 1f)
        {
            float seconds = fadeTime * 0.001f;                                   // delta_min
            state.AliasFadeOut = false;
            state.Fade.Rate = 0f <= seconds - LoopFadeEpsilon ? 1f / seconds : 0f;
            state.Fade.Goal = 1f;
            if (!(-MathF.Abs(state.Fade.Rate) < 0f)) state.Fade.Value = 1f;
        }
        if (voice.Is3D && IsFiniteVector(origin) && Vector3.DistanceSquared(origin, voice.LastPosition) > 0.01f)
        {
            if (voice.Voice.SetPosition(origin) == Ferrite.Managed.AudioStatus.Success)
                voice.LastPosition = origin;
        }
        else if (!voice.Is3D)
            voice.LastPosition = origin;
    }

    // ===== 007cb2a0: SNDL_UpdateLoopingSounds, over the voices started through this path =====
    void T6ClientWeaponSounds.ISoundSink.EndLoopFrame()
    {
        if (!IsAvailable || disposed) return;
        lock (gate) EndWeaponLoopFrameLocked();
    }

    // Retail has one g_snd.looptime walk per sound frame for every voice. The weapon loops keep theirs here, run by the
    // weapon-sound owner at the end of its frame; UpdateFrame runs it when that owner skipped the frame (no client script
    // world or cgame yet, no owner bound), so a loop nobody requests still ends.
    bool weaponLoopFrameEnded;
    void EnsureWeaponLoopFrameLocked()
    {
        if (!weaponLoopFrameEnded) EndWeaponLoopFrameLocked();
        weaponLoopFrameEnded = false;
    }

    void EndWeaponLoopFrameLocked()
    {
        weaponLoopFrameEnded = true;
        {
            List<int>? gone = null;
            foreach (var loop in continuedLoops.Values)
            {
                if (!activeVoices.ContainsKey(loop.PlaybackId))
                {
                    (gone ??= []).Add(loop.PlaybackId);
                    continue;
                }
                if (loop.LoopTime == sndLoopTime) continue;
                foreach (var voice in LoopChainLocked(loop.PlaybackId).ToArray())
                {
                    var state = voice.Retail;
                    if ((voice.Flags0 & 1) == 0 || state.Fade.Goal == 0f) continue;
                    short fadeOut = BinaryPrimitives.ReadInt16LittleEndian(voice.Alias.Parameters.Span.Slice(30, 2));
                    if (fadeOut == 0 || state.AliasFadeOut)
                    {
                        StopVoiceLocked(voice, invokeComplete: false);
                        continue;
                    }
                    state.AliasFadeOut = true;
                    float seconds = fadeOut * 0.001f;                            // delta_min
                    state.Fade.Rate = 0f <= seconds - LoopFadeEpsilon ? 1f / seconds : 0f;
                    state.Fade.Goal = 0f;
                    if (!(-MathF.Abs(state.Fade.Rate) < 0f)) state.Fade.Value = 0f;
                }
            }
            if (gone != null)
                foreach (int id in gone) continuedLoops.Remove(id);
            ++sndLoopTime;
        }
    }

    // SND_COMMAND_STOP_ALIAS: StopSoundAliasesOnEnt(sndEnt, alias).
    void T6ClientWeaponSounds.ISoundSink.StopAlias(int entity, uint alias)
    {
        if (!IsAvailable || disposed || alias == 0) return;
        lock (gate)
        {
            StopEntitySoundsLocked(entity, alias);
            foreach (int id in continuedLoops.Keys.Where(id => !activeVoices.ContainsKey(id)).ToArray())
                continuedLoops.Remove(id);
        }
    }

    // SND_COMMAND_SET_PLAYBACK_PITCH: SNDL_SetPlaybackPitch (T6ClientAudioEngine.Ducks.cs).
    void T6ClientWeaponSounds.ISoundSink.SetPlaybackPitch(int playbackId, float pitch) => SetPlaybackPitch(playbackId, pitch);

    /// <summary>The cgame weapon sound owner bound to this engine (WalkingCharacter's listen client), or null.</summary>
    internal T6ClientWeaponSoundsLive? WeaponSounds { get; set; }
}
