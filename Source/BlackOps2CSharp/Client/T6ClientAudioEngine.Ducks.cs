using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// The retail per-voice level path and the systems around it:
//   - SND_GetBaseLevel (server 007c3120, snd.cpp 718) and SND_GetPitch (007c2fe0, snd.cpp 980) re-evaluated every frame
//     as SND_UpdateVoice (snd.cpp 2268) does, over the voice's fade / script_fade / script_pitch faders and the duck value
//     g_snd.duckAttenuationValueLinear[alias.duckGroup];
//   - the duck system (T6SndDuck.cs) driven by SND_Update's SND_DuckUpdate before the voices update;
//   - the game-side duck callers (CG_SoundUpdateListeners, CG_UpdatePerkSounds, the shellshock and hold-breath ducks,
//     the script snapshots) and the script playback controls (SND_SetPlaybackAttenuation / Pitch and their rates,
//     SNDL_StopPlayback), the side-chain duck and the global futz.
// Server addresses are the recovered CoDMPServer build's (I:\github\BlackOps2); t6mp addresses are marked.
internal sealed partial class T6ClientAudioEngine : IT6SndPlaybackControl
{
    const float RetailEpsilon = 1.52879e-05f;      // __real_37803e84 (0x37803e84)
    const float FadeEpsilon = 9.99999975e-06f;     // EPSILON__00ab73f8 (0x3727c5ac)
    const float VoiceDtCeiling = 0.25f;            // DCONSTsnd_pitch_timescale: SND_Update clamps SND_UpdateVoice's dt
    const float ScriptFadeDefaultRate = 10f;       // con_outputBarSize, SND_SetVoiceStartFades' default script_fade.rate
    const float ScriptPitchDefaultRate = 4f;       // con_screenPadding, SND_SetVoiceStartFades' default script_pitch.rate
    const float FadeDefaultRate = 5f;              // originCorrection, the fade rate of a start without a fade time

    // Per-voice retail state. Level / pitch inputs are the SND_SetVoiceStartInfo values the voice keeps.
    internal sealed class RetailVoiceState
    {
        internal required T6SndBank.Alias Alias;
        internal required float VolumeSeed, VolumeStart, GroupScalar, PitchSeed;
        internal required int Category;
        internal required T6SndVoiceMath.VolumeScales Scales;
        internal bool PitchShift;
        internal T6SndFader Fade = new(1f, 1f, FadeDefaultRate);
        internal T6SndFader ScriptFade = new(1f, 1f, ScriptFadeDefaultRate);
        internal T6SndFader ScriptPitch = new(1f, 1f, ScriptPitchDefaultRate);
        internal bool AliasFadeOut;
        internal int SecondaryPlaybackId = -1;
        internal int TotalMsec;
        // SndVoice.startTime (g_snd.time) and startFrame (g_snd.frame) for SND_GetPlayingInfo.
        internal int StartTime;
        internal long StartFrame;
        internal readonly T6SndDuckSystem.VoiceLink Duck = new();
        internal float AppliedGain = float.NaN, AppliedPitch = float.NaN;
        // SND_GetLpfLevel's result (dB), sent to the voice filter as the retail one-pole (T6SndMix.LowPass).
        internal float LpfLevel;
        // SndVoice.losOcclusion (fader, rate T6SndOcclusion.FaderRate), baseDistance, traceCache and futzBlend.
        internal float LosOcclusion, LosOcclusionGoal, BaseDistance, FutzBlend;
        // SndVoice.distanceAttenuation (SND_UpdateVoice's Snd_DistanceCurveEval of the volume curves), 1 for a 2D voice.
        internal float DistanceAttenuation = 1f;
        // SndVoice.reverbAttenuation (the reverb curves x alias reverbSend; reverbSend alone for a 2D voice, 0 for futz).
        internal float ReverbAttenuation;
        internal T6SndOcclusion.Cache TraceCache;
        // The voice stage last sent (T6ClientAudioEngine.Mix.cs) and the one wanted this frame.
        internal float AppliedVoiceGain = float.NaN, AppliedLowPass, AppliedDry = 1f;
        internal AudioSend[] AppliedSends = [];
        internal string? AppliedBus;
        internal float WantGain, WantPitch, WantLowPass, WantDry = 1f;
        internal string? WantBus;
        internal AudioSend[] WantSends = [];
        internal bool Queued;
        internal int DuckGroup => Alias.Parameters.Length == 44 ? Alias.Parameters.Span[43] : 0;
    }

    T6SndDuckSystem? duckSystem;
    T6SndDuckSystem ducks => duckSystem ??= new(log);
    readonly HashSet<string> reportedMissingDucks = new(StringComparer.OrdinalIgnoreCase);
    // g_snd.time (SND_Update: platform::MonotonicMilliseconds - sys_timeBase) and its previous frame.
    readonly long sndTimeBase = Environment.TickCount64;
    int sndTime, sndPreviousTime;
    bool sndTimeStarted;
    // g_snd.currentVoiceDuck (SND_COMMAND_SET_SIDE_CHAIN_DUCK), g_snd.gfutzIds[2] and g_snd.gfutzLoopId.
    uint currentVoiceDuck = T6SndDuckSystem.DefaultHash;
    readonly uint[] gfutzIds = [NoGfutzHash, NoGfutzHash];
    int gfutzLoopId = -1;
    static readonly uint NoGfutzHash = T6SndEmitterCommands.HashName("no_gfutz"u8);
    // Shellshock duck owner of UpdateShellShockSound / EndShellShockSound (the snapshot of the active shock).
    bool shellshockDuckActive;

    internal uint CurrentVoiceDuck { get { lock (gate) return currentVoiceDuck; } }
    internal uint CurrentGfutzId { get { lock (gate) return CurrentGfutzIdLocked(); } }

    static readonly uint PlrStanceHash = T6SndEmitterCommands.HashName("plr_stance"u8);

    // SND_HashName of a managed name without a per-call byte array (the per-frame duck callers).
    static uint HashText(string name)
    {
        if (name.Length > 256) return T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(name));
        Span<byte> bytes = stackalloc byte[name.Length];
        Encoding.Latin1.GetBytes(name, bytes);
        return T6SndEmitterCommands.HashName(bytes);
    }

    int SndTimeNow() => unchecked((int)(Environment.TickCount64 - sndTimeBase));

    RetailVoiceState NewRetailVoiceState(T6SndBank.Alias alias, float volumeSeed, float volumeStart, float groupScalar,
        int category, T6SndVoiceMath.VolumeScales scales, float pitchSeed, bool pitchShift, int secondaryId,
        AudioSampleDescription description, int fadeInMs)
    {
        var state = new RetailVoiceState
        {
            Alias = alias, VolumeSeed = volumeSeed, VolumeStart = volumeStart, GroupScalar = groupScalar,
            PitchSeed = pitchSeed, Category = category, Scales = scales, PitchShift = pitchShift,
            SecondaryPlaybackId = secondaryId,
            StartTime = sndTime,
            StartFrame = frameCounter,
            // SndVoice.totalMsec of a non-looping voice: the asset length (SND_AssetBankGetLengthMs, frames * 1000 / rate).
            TotalMsec = description.SampleRate == 0 ? 0 : unchecked((int)(description.Frames * 1000UL / description.SampleRate)),
        };
        // SND_SetVoiceStartInfo (snd.cpp 1782-1790): alias.fadeIn when non-zero, else the request's fade time (ms).
        short aliasFadeIn = alias.Parameters.Length == 44 ? BinaryPrimitives.ReadInt16LittleEndian(alias.Parameters.Span.Slice(28, 2)) : (short)0;
        SetVoiceStartFades(state, aliasFadeIn != 0 ? aliasFadeIn : fadeInMs);
        return state;
    }

    // ===== SND_SetVoiceStartFades (server 007bfb90, source_part124.cpp 968), the setScriptValues == false arm =====
    static void SetVoiceStartFades(RetailVoiceState state, float fadeTime)
    {
        state.AliasFadeOut = false;
        if (fadeTime <= RetailEpsilon)
        {
            state.Fade = new(1f, 1f, FadeDefaultRate);
            state.Fade.SetGoal(1f);
        }
        else
        {
            float seconds = fadeTime * 0.001f;
            state.Fade = new(0f, 0f, 0f <= seconds - FadeEpsilon ? 1f / seconds : 0f);
            state.Fade.SetGoal(1f);
            state.Fade.Update(0f);
        }
        state.ScriptFade = new(1f, 1f, 0f);
        state.ScriptFade.SetGoal(1f);
        state.ScriptFade.Rate = ScriptFadeDefaultRate;
        state.ScriptPitch = new(1f, 1f, 0f);
        state.ScriptPitch.SetGoal(1f);
        state.ScriptPitch.Rate = ScriptPitchDefaultRate;
    }

    // SND_GetBaseLevel over the voice's current faders and duck. The port's older linear gain ramp (CurrentGain over
    // BaseGain, used by the loop-state attenuation) enters as a further fade^2 factor; it is 1 for every other voice.
    float RetailLevelLocked(RetailVoiceState state, float legacyRatio)
    {
        float duck = ducks.AttenuationLinear(state.DuckGroup);
        float fade = state.Fade.Value * MathF.Sqrt(MathF.Max(legacyRatio, 0f));
        return T6SndVoiceMath.BaseLevel(state.Alias, state.VolumeSeed, T6ClientAudioContext.SoundVolume(state.VolumeStart),
            state.GroupScalar, duck, fade, state.ScriptFade.Value, state.Category, gameScales);
    }

    float StartGain(RetailVoiceState state)
    {
        lock (gate) return RetailLevelLocked(state, 1f);
    }

    // The SD_StartAlias half of a new voice: SND_SetVoiceStartInfo's voice.duck = SND_GetDuckById(alias.duck) (snd.cpp
    // 1808-1815), then the SND_UpdateVoice(voice, 0) it runs (SND_UpdateVoiceDuck).
    void StartVoiceRetailLocked(ActiveVoice voice, T6SndDuck? aliasDuck, float startGain)
    {
        var state = voice.Retail;
        state.Duck.Duck = aliasDuck;
        state.Duck.ActiveDuck = null;
        ducks.UpdateVoice(state.Duck, voiceLoaded: true, is3D: (voice.Alias.Flags0 & 2) != 0,
            looping: (voice.Alias.Flags0 & 1) != 0, state.TotalMsec, voice.LastPosition, voice.Alias.Name, sndTime);
        state.AppliedGain = startGain;
        state.AppliedPitch = voice.CurrentPitch;
    }

    // ===== SND_UpdateVoice's level half (server 007c3640, snd.cpp 2268-2400) =====
    // fade (only with dt > 0; a voice whose fade value and goal are both below epsilon stops), script_fade and
    // script_pitch (SND_FaderUpdate inlined), SND_UpdateVoiceDuck, then the base level and pitch sent to Ferrite.
    // Returns true when the voice must stop.
    bool UpdateVoiceRetailLocked(ActiveVoice voice, float dt)
    {
        var state = voice.Retail;
        if (0f < dt)
        {
            state.Fade.Update(dt);
            if ((state.Fade.Value <= RetailEpsilon && RetailEpsilon != state.Fade.Value) &&
                (state.Fade.Goal <= RetailEpsilon && RetailEpsilon != state.Fade.Goal))
                return true;
        }
        state.ScriptFade.Update(dt);
        state.ScriptPitch.Update(dt);
        ducks.UpdateVoice(state.Duck, voiceLoaded: true, is3D: (voice.Alias.Flags0 & 2) != 0,
            looping: (voice.Alias.Flags0 & 1) != 0, state.TotalMsec, voice.LastPosition, voice.Alias.Name, sndTime);
        UpdateVoiceSpatialStateLocked(voice, dt);
        ApplyRetailLevelLocked(voice);
        return false;
    }

    // The level, pitch and voice stage of SND_UpdateVoice / SD_GetVoiceParam: SND_GetBaseLevel x busScale[bus] x the
    // low-pass broadband gain, SND_GetPitch, SND_GetLpfLevel as the one-pole cutoff, and the bus / dry / send split of the
    // futz and env-effect dry level. Queued for the frame's voice batch (FlushVoiceUpdatesLocked); a call outside the
    // frame (SetEntityLoopState) is sent at once.
    void ApplyRetailLevelLocked(ActiveVoice voice)
    {
        var state = voice.Retail;
        float ratio = voice.BaseGain > 0f ? voice.CurrentGain / voice.BaseGain : 1f;   // a level-0 start has no legacy ramp
        float gain = RetailLevelLocked(state, ratio);
        bool shift = state.PitchShift;
        float pitch = T6SndVoiceMath.Pitch(state.Alias, state.PitchSeed, session.Timescale, state.ScriptPitch.Value, 0f, ref shift);
        state.PitchShift = shift;
        if (voice.BasePitch > 0f) pitch *= voice.CurrentPitch / voice.BasePitch;
        state.LpfLevel = T6SndDuckSystem.LpfLevel(state.Alias.Flags0, state.Alias.FutzPatch,
            state.Alias.Parameters.Length == 44 ? state.Alias.Parameters.Span[37] : (byte)0,
            ducks.FilterValue(state.DuckGroup), state.LosOcclusion, state.BaseDistance);
        WantVoiceStageLocked(voice, gain, pitch);
        if (!mixFrameOpen) FlushVoiceUpdatesLocked();
    }

    // The SND_DuckUpdate call of SND_Update (snd.cpp 2888), before the voices update. Advances g_snd.time.
    void DuckFrameLocked(Vector3? listener, T6SndDriverCapture.Driver? driver)
    {
        int now = SndTimeNow();
        sndPreviousTime = sndTimeStarted ? sndTime : now;
        sndTimeStarted = true;
        sndTime = now;
        // frametime = (now - sys_timeBase) - g_snd.time; dt = frametime * delta_min.
        float dt = unchecked(now - sndPreviousTime) * 0.001f;
        int listeners = listener.HasValue ? 1 : 0;
        duckListener = listener;
        ducks.Update(dt, sndTime, paused: sndPaused, listeners, (uint)(driver?.DuckGroups.Count ?? 0),
            duckListenerDistanceSq ??= NearestListenerDistanceSq);
    }

    // SND_GetListenerIndexNearestToOrigin's minimum squared distance over Ferrite's single listener (FLT_MAX without one).
    Vector3? duckListener;
    Func<Vector3, float>? duckListenerDistanceSq;
    float NearestListenerDistanceSq(Vector3 origin) =>
        duckListener is { } at ? Vector3.DistanceSquared(at, origin) : float.MaxValue;

    // SND_UpdateVoice's dt: SND_Update passes min(frame dt, DCONSTsnd_pitch_timescale), 0 for a negative frame.
    float VoiceDtLocked()
    {
        float dt = unchecked(sndTime - sndPreviousTime) * 0.001f;
        if (dt - VoiceDtCeiling >= 0f) dt = VoiceDtCeiling;
        if (0f <= -dt) dt = 0f;
        return dt;
    }

    void ReleaseVoiceDuckLocked(ActiveVoice voice)
    {
        if (voice.Retail is { } state) ducks.ReleaseVoice(state.Duck, paused: sndPaused, sndTime);
    }

    // SND_BankUnload's SND_StopDuck pass, for the banks retired since the last frame. The bank registry is asked outside the
    // engine gate (the session takes its own lock).
    void StopRetiredBankDucks()
    {
        HashSet<long> incarnations = [];
        lock (gate)
            foreach (var slot in ducks.Slots)
                if (slot.InUse != 0 && slot.Duck is { } row) incarnations.Add(row.Incarnation);
        if (incarnations.Count == 0) return;
        incarnations.RemoveWhere(session.BankIncarnationLive);
        if (incarnations.Count == 0) return;
        lock (gate) ducks.StopBankDucks(incarnations.Contains);
    }

    // ===== SND_SetDuck (server 007cc940, snd_public_async.cpp 506) -> SND_COMMAND_DUCK -> SNDL_SetDuck (007ca500) =====
    // Nothing without g_snd.init. An empty name is "default"; an unknown duck prints the error and queues the default.
    // PORT-DIVERGENCE: retail prints the error on every call; the per-frame callers would repeat it each frame, so each
    // unknown name is printed once.
    internal void SetDuck(T6SndDuckCategory category, string? name, float amount)
    {
        if (!IsAvailable || disposed || !session.SourceInitialized) return;
        if (string.IsNullOrEmpty(name)) name = "default";
        uint id = HashText(name);
        var duck = session.ResolveDuck(id);
        if (duck == null)
        {
            lock (gate)
                if (reportedMissingDucks.Add(name)) log($"SOUND: Could not find duck {name}");
            id = T6SndDuckSystem.DefaultHash;
            duck = session.ResolveDuck(id);
        }
        if (duck == null) return;   // SNDL_SetDuck: no duck row, nothing.
        lock (gate)
            ducks.SetDuckByCategory(category, id, duck, amount, sndTime);
    }

    // ===== SND_SetSideChainDuck (server 007cc9c0) -> SND_COMMAND_SET_SIDE_CHAIN_DUCK (source_part123.cpp 2740) =====
    // g_snd.currentVoiceDuck names the driver-globals SndSidechainDuck SD_GetMixParam (sd_api.cpp 33) hands the mixer: the
    // voiceduck DynamicEq of fx / hdrfx / hdrfx_post keyed by the voice bus takes its values on the next sound frame
    // (UpdateMixLocked, T6ClientAudioEngine.Mix.cs).
    internal void SetSideChainDuck(string? name)
    {
        if (!IsAvailable || disposed || !session.SourceInitialized) return;
        if (string.IsNullOrEmpty(name)) name = "default";
        uint id = HashText(name);
        var driver = session.ResolveDriverGlobals();
        if (VoiceDuck(driver, id) == null)
        {
            log($"SOUND: Could not find side chain duck {name}");
            id = T6SndDuckSystem.DefaultHash;
        }
        // The command: currentVoiceDuck = id when SND_GetVoiceDuck(id) (with its default fallback) finds a row.
        if (VoiceDuck(driver, id) != null)
            lock (gate) currentVoiceDuck = id;
    }

    // SND_GetVoiceDuck (server 007c98a0, snd_globals.cpp 140): the id, else the default row.
    static T6SndDriverCapture.Row? VoiceDuck(T6SndDriverCapture.Driver? driver, uint id) => DriverRow(driver?.VoiceDucks, id);
    // SND_GetFutz (server 007c98f0, snd_globals.cpp 10): the id, else the default row.
    static T6SndDriverCapture.Row? Futz(T6SndDriverCapture.Driver? driver, uint id) => DriverRow(driver?.Futzes, id);

    static T6SndDriverCapture.Row? DriverRow(IReadOnlyList<T6SndDriverCapture.Row>? rows, uint id)
    {
        if (rows == null) return null;
        while (true)
        {
            foreach (var row in rows)
                if (row.Id == id) return row;
            if (id == T6SndDuckSystem.DefaultHash) return null;
            id = T6SndDuckSystem.DefaultHash;
        }
    }

    // ===== SND_GetCurrentGfutzId (server 007c4ea0, snd.cpp 772) =====
    uint CurrentGfutzIdLocked()
    {
        if (gfutzIds[0] != 0 && gfutzIds[0] != NoGfutzHash) return gfutzIds[0];
        if (gfutzIds[1] != 0 && gfutzIds[1] != NoGfutzHash) return gfutzIds[1];
        return NoGfutzHash;
    }

    // ===== SND_SetGlobalFutz(name, location) (server 007ccc90) -> SND_COMMAND_SET_GLOBAL_FUTZ -> SND_SetGlobalFutz(id,
    // location) (server 007c4f00, snd.cpp 1584) =====
    // With fewer than two listeners: the location's id changes and, when the current futz row changes, the old row's stop
    // alias plays, the global futz loop stops, and the new row's loop and start aliases play, all 2D on handle 0x80ffe.
    // SndFutz (ghidra_types.h 54614): startAliasId / stopAliasId / loopAliasId at +88 / +92 / +96 (+52 / +56 / +60 of the
    // captured row tail). The futz filter itself (bpfF..blend, applied by SD_GetMixParam) is the gfutz chain on the mix
    // bus: UpdateMixLocked (T6ClientAudioEngine.Mix.cs) pushes the current row's values and bypasses it at blend 0.
    internal void SetGlobalFutz(string? name, int callLocation)
    {
        if (!IsAvailable || disposed || !session.SourceInitialized) return;
        var driver = session.ResolveDriverGlobals();
        uint id = string.IsNullOrEmpty(name) ? 0 : HashText(name);
        if (Futz(driver, id) == null)
        {
            log($"sound: nonexistant gfutz patch {name}");
            id = NoGfutzHash;
        }
        if ((uint)callLocation > 1) return;
        T6SndDriverCapture.Row? previous, next;
        int stopLoop;
        lock (gate)
        {
            previous = Futz(driver, CurrentGfutzIdLocked());
            gfutzIds[callLocation] = id;
            next = Futz(driver, CurrentGfutzIdLocked());
            if (next == null || previous == null || previous.Id == next.Id) return;
            stopLoop = gfutzLoopId;
            gfutzLoopId = -1;
        }
        static uint Word(T6SndDriverCapture.Row row, int offset) =>
            row.Numeric.Length >= offset + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(row.Numeric.Span.Slice(offset, 4)) : 0;
        uint stopAlias = Word(previous, 56), loopAlias = Word(next, 60), startAlias = Word(next, 52);
        if (stopAlias != 0) PlayFutzAlias(stopAlias);
        if (stopLoop != -1) StopPlayback(stopLoop);
        if (loopAlias != 0)
        {
            int loop = PlayFutzAlias(loopAlias);
            lock (gate) gfutzLoopId = loop;
        }
        if (startAlias != 0) PlayFutzAlias(startAlias);
    }

    int PlayFutzAlias(uint aliasId) => PlayAliasHash(aliasId, FrontendMusicEntityNum, Vector3.Zero, 1f, force2D: true,
        followEntity: false, isUi: false, depth: 0);

    // ===== SND_Limit (server 007c1990, source_part124.cpp 418) over SND_GetPlayingInfo (server 007c17c0, 252) =====
    // Of the lanes playing this alias id (and, for the entity limit, on this entity): a lane of this entity started in this
    // g_snd.frame rejects at once; with count >= limitCount, OLDEST stops the earliest-started lane, REJECT rejects, and
    // PRIORITY stops the lowest-priority lane only when the request beats it by more than snd_playing_priority_boost.
    // The request priority is Snd_GetGlobalPriority over Snd_GetGlobalPriorityVolume at the origin (snd.cpp 1356-1357).
    bool LimitLocked(T6SndBank.Alias alias, uint aliasHash, int entity, bool force2D, Vector3 position)
    {
        uint aliasType = alias.Flags0 >> 25 & 3, entityType = alias.Flags0 >> 27 & 3;
        if (aliasType == 0 && entityType == 0) return true;
        Vector3? listener = ListenerPositionLocked();
        float priority = T6SndSpatialPolicy.Priority(alias,
            PriorityVolumeLocked(alias, force2D ? listener ?? position : position, listener));
        var p = alias.Parameters.Span;
        if (aliasType != 0 && !Limit(aliasType, p.Length == 44 ? p[41] : 0, useEntity: false)) return false;
        if (entityType != 0 && !Limit(entityType, p.Length == 44 ? p[42] : 0, useEntity: true)) return false;
        return true;

        bool Limit(uint type, int limitCount, bool useEntity)
        {
            int count = 0, oldest = -1, lowest = -1, oldestTime = int.MaxValue;
            float lowestPriority = 1000000f;   // 0x49742400
            bool sameFrame = false;
            for (int i = 0; i < RetailVoiceCount; ++i)
            {
                if (voiceLanes[i] is not { } voice || voice.Alias.Id != alias.Id) continue;   // g_snd.voiceAliasHash = alias->id
                if (useEntity)
                {
                    if (voice.Entity != entity) continue;
                    if (voice.Retail is { } r && r.StartFrame == frameCounter) sameFrame = true;
                }
                ++count;
                int start = voice.Retail?.StartTime ?? 0;
                if (start < oldestTime) { oldest = i; oldestTime = start; }
                if (voice.GlobalPriority < lowestPriority) { lowest = i; lowestPriority = voice.GlobalPriority; }
            }
            if (sameFrame) return false;
            if (limitCount > count) return true;
            switch (type)
            {
                case 2: return false;                                                   // SND_LIMIT_REJECT
                case 1:                                                                 // SND_LIMIT_OLDEST
                    if (oldest >= 0) StopVoiceLocked(voiceLanes[oldest]!, invokeComplete: false);
                    return true;
                default:                                                                // SND_LIMIT_PRIORITY
                    if (lowest < 0) return false;
                    if (priority <= voiceLanes[lowest]!.GlobalPriority + T6SndSpatialPolicy.PlayingPriorityBoost) return false;
                    StopVoiceLocked(voiceLanes[lowest]!, invokeComplete: false);
                    return true;
            }
        }
    }

    // ===== SNDL_StopPlayback (server 007ca410, snd_local.cpp 965) =====
    // For the playback's voice and each secondary voice after it: an alias without a fade-out stops at once, else the voice
    // fades out over alias.fadeOut ms (fade.goal 0, rate 1 / seconds; a fade time below epsilon snaps the value to 0).
    public void StopPlayback(int playbackId)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
        {
            activeVoices.TryGetValue(playbackId, out var voice);
            for (int guard = 0; voice != null && guard < 0x44; ++guard)
            {
                short fadeOut = voice.Alias.Parameters.Length == 44
                    ? BinaryPrimitives.ReadInt16LittleEndian(voice.Alias.Parameters.Span.Slice(30, 2)) : (short)0;
                var state = voice.Retail;
                if (fadeOut == 0)
                    StopVoiceLocked(voice, invokeComplete: false);
                else
                {
                    state.AliasFadeOut = true;
                    float seconds = fadeOut * 0.001f;
                    state.Fade.Rate = 0f <= seconds - FadeEpsilon ? 1f / seconds : 0f;
                    state.Fade.Goal = 0f;
                    if (!(-MathF.Abs(state.Fade.Rate) < 0f)) state.Fade.Value = 0f;
                }
                if (state.SecondaryPlaybackId == -1) break;
                activeVoices.TryGetValue(state.SecondaryPlaybackId, out voice);
            }
        }
    }

    // ===== SNDL_SetPlaybackAttenuation (server 007ca290, snd_local.cpp 761) =====
    // script_fade.goal = clamp(attenuation, 0, 1); it snaps when the rate is zero.
    public void SetPlaybackAttenuation(int playbackId, float attenuation)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
        {
            if (!activeVoices.TryGetValue(playbackId, out var voice)) return;
            float goal = attenuation - 1f < 0f ? attenuation : 1f;
            if (0f <= -attenuation) goal = 0f;
            voice.Retail.ScriptFade.SetGoal(goal);
        }
    }

    // SND_CommandProcess SND_COMMAND_SET_PLAYBACK_ATTENUATION_RATE (server 007cdcbc): script_fade.rate = the float as is.
    public void SetPlaybackAttenuationRate(int playbackId, float rate)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
            if (activeVoices.TryGetValue(playbackId, out var voice)) voice.Retail.ScriptFade.Rate = rate;
    }

    // ===== SNDL_SetPlaybackPitch (server 007ca320, snd_local.cpp 794) =====
    // script_pitch.goal = clamp(pitch, MINIMUM_Z_NEAR_DEPTHHACK 0.1, DCONSTcg_hudLegacySplitscreenScale 2.0).
    public void SetPlaybackPitch(int playbackId, float pitch)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
        {
            if (!activeVoices.TryGetValue(playbackId, out var voice)) return;
            float goal = pitch;
            if (0f <= pitch - 2f) goal = 2f;
            if (0f <= 0.1f - pitch) goal = 0.1f;
            voice.Retail.ScriptPitch.SetGoal(goal);
        }
    }

    // SND_CommandProcess SND_COMMAND_SET_PLAYBACK_PITCH_RATE (server 007cdcec): script_pitch.rate = the float as is.
    public void SetPlaybackPitchRate(int playbackId, float rate)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
            if (activeVoices.TryGetValue(playbackId, out var voice)) voice.Retail.ScriptPitch.Rate = rate;
    }

    public void SetDuck(int category, string? name, float amount) => SetDuck((T6SndDuckCategory)category, name, amount);
    void IT6SndPlaybackControl.SetSideChainDuck(string? name) => SetSideChainDuck(name);
    void IT6SndPlaybackControl.SetGlobalFutz(string? name, int callLocation) => SetGlobalFutz(name, callLocation);

    // ===== CG_SoundUpdateListeners' duck and context half (server 0049eb90, cg_sound.cpp 1606-1662) =====
    // ADS: "cod_ads" once predictedPlayerState.fWeaponPosFrac > 0.1 (MINIMUM_Z_NEAR_DEPTHHACK), else "default". MENU:
    // "cod_menu" while clientUIActives[0].keyCatchers has bit 3 and the current menu is UIMENU_INGAME (3). The plr_stance
    // context is prone (eFlags bit 3), crouch (bit 2) or stand.
    // ===== CG_UpdatePerkSounds (server 00469c20, source_part26.cpp 464) =====
    // ENEMIES: "cod_mpl_combat_awareness" with perk 0x26 (perks[1] bit 6, or the viewmodel weapon's), else "default".
    void UpdateGameDucks(T6PlayerState ps, IT6WeaponDefs? weaponDefs)
    {
        SetDuck(T6SndDuckCategory.Ads, ps.FWeaponPosFrac <= 0.1f ? "default" : "cod_ads", 1f);
        var engine = T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine;
        bool menu = engine != null && (engine.keyCatchers & 8) != 0 && engine.currentMenuType == 3;
        SetDuck(T6SndDuckCategory.Menu, menu ? "cod_menu" : "default", 1f);
        string stance = (ps.EFlags & 8) != 0 ? "prone" : (ps.EFlags & 4) != 0 ? "crouch" : "stand";
        // SND_SetContext("plr_stance", value) (server 007ccae0): the unknown-value error is printed by the caller.
        if (!session.SetContext(PlrStanceHash, HashText(stance)))
            lock (gate)
                if (reportedMissingDucks.Add("plr_stance:" + stance))
                    log($"SOUND: Unknown sound context value {stance} for type plr_stance");
        if (weaponDefs != null)
        {
            bool perk = ((ps.Perks1 >> 6) & 1) != 0 || LuiCod.VisWeaponHasPerk(T6BgWeaponsPs.GetViewmodelWeapon(weaponDefs, ps), 0x26);
            SetDuck(T6SndDuckCategory.Enemies, perk ? "cod_mpl_combat_awareness" : "default", 1f);
        }
    }

    // UpdateShellShockSound (server 00498280, source_part131.cpp 171 / 183) sets the SHELLSHOCK duck to the shock's
    // sound.snapshot (shellshock_parms_t +0x20 sound, snapshot at +0x180) while it is active and affects sound, and
    // EndShellShockSound (server 004981a0, source_part51.cpp 574) returns it to "default".
    void SetShellshockDuck(byte[]? parms)
    {
        if (parms is { Length: >= 0x1c0 } && parms[0x20] != 0)
        {
            SetDuck(T6SndDuckCategory.Shellshock, ReadCString(parms, 0x180, 64), 1f);
            shellshockDuckActive = true;
        }
        else if (shellshockDuckActive)
        {
            SetDuck(T6SndDuckCategory.Shellshock, "default", 1f);
            shellshockDuckActive = false;
        }
    }

    // ===== SNDL_GameReset's duck half (server 007caed0, snd_local.cpp 186-258) =====
    // SND_DuckReset, then AMBIENT, SCRIPT, SHELLSHOCK, ADS and BREATH set to the default duck; currentVoiceDuck = default;
    // both gfutz ids "no_gfutz" and the global futz loop stopped.
    void ResetDucksForGameReset()
    {
        var defaultDuck = session.ResolveDuck(T6SndDuckSystem.DefaultHash);
        int stopLoop;
        lock (gate)
        {
            ducks.Reset();
            if (defaultDuck != null)
                foreach (var category in new[] { T6SndDuckCategory.Ambient, T6SndDuckCategory.Script,
                    T6SndDuckCategory.Shellshock, T6SndDuckCategory.Ads, T6SndDuckCategory.Breath })
                    ducks.SetDuckByCategory(category, T6SndDuckSystem.DefaultHash, defaultDuck, 1f, sndTime);
            if (VoiceDuck(session.ResolveDriverGlobals(), T6SndDuckSystem.DefaultHash) != null)
                currentVoiceDuck = T6SndDuckSystem.DefaultHash;
            gfutzIds[0] = gfutzIds[1] = NoGfutzHash;
            stopLoop = gfutzLoopId;
            gfutzLoopId = -1;
            shellshockDuckActive = false;
        }
        if (stopLoop != -1) StopPlayback(stopLoop);
    }
}

// The SND command consumers of the client script sound builtins (SND_COMMAND_STOP_PLAYBACK, SET_PLAYBACK_ATTENUATION[_RATE],
// SET_PLAYBACK_PITCH[_RATE], DUCK, SET_SIDE_CHAIN_DUCK, SET_GLOBAL_FUTZ).
internal interface IT6SndPlaybackControl
{
    void StopPlayback(int playbackId);
    void SetPlaybackAttenuation(int playbackId, float attenuation);
    void SetPlaybackAttenuationRate(int playbackId, float rate);
    void SetPlaybackPitch(int playbackId, float pitch);
    void SetPlaybackPitchRate(int playbackId, float rate);
    void SetDuck(int category, string? name, float amount);
    void SetSideChainDuck(string? name);
    void SetGlobalFutz(string? name, int callLocation);
}
