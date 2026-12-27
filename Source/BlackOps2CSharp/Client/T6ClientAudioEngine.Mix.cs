using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

// The retail mix on Ferrite's bus graph (T6SndMix has the tree and the conversions):
//   - SD_GetMixParam's master (SND_GetMasterCurrent), side-chain duck (g_snd.currentVoiceDuck), global futz
//     (SND_GetCurrentGfutzId), player futz (g_snd.pfutzId x pfutzBlend) and radverb (the current env effect's reverbId)
//     pushed to the femproj effects when the selected row changes;
//   - the env-effect priority slots (T6SndEnvEffects) of setreverb / deactivatereverb;
//   - the per-voice stage: busScale, SND_GetLpfLevel as the voice low-pass, the futz / env dry split, one voice batch per
//     frame;
//   - the line-of-sight occlusion (snd_occlusion.cpp) that feeds SND_GetLpfLevel.
// Every engine feature is checked: without it the old behaviour stays and the gap is logged once.
internal sealed partial class T6ClientAudioEngine
{
    // SND_GetMasterByConfig (server 007c97c0): the profile's snd_menu_presets index names the master row.
    static readonly string[] MasterPresetNames = ["treyarch_mix", "bass_boost", "high_boost", "super_crunch", "headphones"];
    const float SndFutzMin = 1400f;   // DCONSTsnd_futz_min (00aba2a4)

    /// <summary>CG_SightTracePoint for the sound occlusion; null leaves losOcclusion at 0 and the engine's own occlusion on.</summary>
    internal IT6SndSightTrace? SightTrace { get; set; }
    /// <summary>The profile's snd_menu_presets (GamerProfile PROFILE_SND_MENU_PRESETS); 0 = "treyarch_mix".</summary>
    internal int MasterPresetIndex { get; set; }

    readonly T6SndEnvEffects envEffects = new();
    float[] busScales = T6SndMix.BusScales(null);
    bool hdrfxCompressed;
    T6SndDriverCapture.Row? appliedMasterRow, appliedVoiceDuckRow, appliedGfutzRow, appliedPfutzRow;
    T6SndMix.RadverbRow? appliedRadverb;
    uint pfutzId = T6SndDuckSystem.DefaultHash;   // g_snd.pfutzId
    float pfutzBlend;                             // g_snd.pfutzBlend
    float pfutzMix;                               // SD_GetMixParam: pfutz.blend = row.blend * g_snd.pfutzBlend
    float appliedReverbBusDb = float.NaN;
    Vector3? mixListener;
    // The frame's driver globals (the distance curves), set with mixListener.
    T6SndDriverCapture.Driver? mixDriver;
    bool mixFrameOpen;
    readonly List<ActiveVoice> queuedVoices = [];
    readonly HashSet<string> reportedMix = new(StringComparer.Ordinal);
    readonly Dictionary<string, AudioEffect?> mixEffects = new(StringComparer.OrdinalIgnoreCase);
    AudioBus? reverbBus;
    bool reverbBusResolved;
    AudioStatus[] batchResults = new AudioStatus[32];
    BatchRecord[] batchRecords = new BatchRecord[32];
    readonly List<OcclusionRequest> occlusionRequests = [];
    readonly List<OcclusionRequest> occlusionResults = [];

    readonly record struct BatchRecord(ActiveVoice Voice, uint Fields);
    const uint FieldGain = 1, FieldPitch = 2, FieldLowPass = 4, FieldDry = 8, FieldSend = 16;
    sealed class OcclusionRequest
    {
        public required int PlaybackId;
        public required Vector3 Listener, Playback;
        public T6SndOcclusion.Cache Cache;
        public float Occlusion;
    }

    bool Has(AudioFeatures feature) => (capabilities.Features & feature) == feature;
    bool RetailLowPass => Has(AudioFeatures.VoiceFilter);
    bool RetailOcclusion => RetailLowPass && SightTrace != null;

    void ReportMixOnce(string key, string message)
    {
        bool first;
        lock (reportedMix) first = reportedMix.Add(key);
        if (first) log(message);
    }

    // ===== setreverb / deactivatereverb (CScr_SetReverb source_part38.cpp 1521-1599, CScr_DeactivateReverb
    // source_part35.cpp 142-197) -> SND_SetEnvironmentEffects / SND_DeactivateEnvironmentEffects =====
    // priority 1 = "snd_enveffectsprio_level", 2 = "snd_enveffectsprio_shellshock"; the room is SND_HashName'd; fade ms =
    // fade seconds * 1000.
    internal void SetReverb(int priority, string roomType, float dryLevel, float wetLevel, float fadeSeconds)
    {
        if (!IsAvailable || disposed) return;
        uint room = HashText(roomType ?? "");
        int fadeMs = float.IsFinite(fadeSeconds) ? (int)MathF.Round(fadeSeconds * 1000f) : 0;
        lock (gate) envEffects.Set(priority, room, dryLevel, wetLevel, fadeMs);
    }

    internal void DeactivateReverb(int priority, float fadeSeconds)
    {
        if (!IsAvailable || disposed) return;
        int fadeMs = float.IsFinite(fadeSeconds) ? (int)MathF.Round(fadeSeconds * 1000f) : 0;
        lock (gate) envEffects.Deactivate(priority, fadeMs);
    }

    internal uint CurrentReverbId { get { lock (gate) return envEffects.Current.ReverbId; } }

    // The reverbId SD_GetMixParam resolves (0 = the default row), read before the frame's gate (the session locks).
    uint ReverbIdForFrame()
    {
        uint id;
        lock (gate) id = envEffects.Current.ReverbId;
        return id == 0 ? T6SndDuckSystem.DefaultHash : id;
    }

    // ===== the mix half of SND_Update + SD_GetMixParam, before the voices update =====
    void UpdateMixLocked(T6SndDriverCapture.Driver? driver, bool inGame, T6SndMix.RadverbRow? radverb)
    {
        mixListener = ListenerPositionLocked();
        mixDriver = driver;
        // SND_UpdateRoomEffects(frametime) (snd.cpp 2865).
        envEffects.Update(unchecked(sndTime - sndPreviousTime));
        ApplyOcclusionResultsLocked();

        // SND_GetMasterCurrent (server 007c9830): the profile's preset while a client game runs, else the default row.
        uint masterId = inGame ? HashText(MasterPresetNames[Math.Clamp(MasterPresetIndex, 0, MasterPresetNames.Length - 1)])
                               : T6SndDuckSystem.DefaultHash;
        if (DriverRow(driver?.Masters, masterId) is { } masterRow && !ReferenceEquals(masterRow, appliedMasterRow))
            ApplyMasterLocked(masterRow);
        if (VoiceDuck(driver, currentVoiceDuck) is { } duckRow && !ReferenceEquals(duckRow, appliedVoiceDuckRow))
        {
            appliedVoiceDuckRow = duckRow;
            if (T6SndMix.SidechainDuck.From(duckRow) is { } duck)
            {
                var (bypass, parameters) = T6SndMix.VoiceDuckParams(duck);
                foreach (string bus in new[] { T6SndMix.Fx, T6SndMix.HdrFx, T6SndMix.HdrFxPost })
                {
                    PushEffectParamsLocked(bus, parameters);
                    BypassEffectLocked(bus, T6SndMix.VoiceDuck, bypass);
                }
            }
        }
        if (Futz(driver, CurrentGfutzIdLocked()) is { } gfutzRow && !ReferenceEquals(gfutzRow, appliedGfutzRow))
        {
            appliedGfutzRow = gfutzRow;
            if (T6SndMix.FutzRow.From(gfutzRow) is { } futz)
            {
                // SND_DspFutzMono returns at once below SND_DSP_EPSILON: the chain is bypassed.
                bool off = !(futz.Blend > T6SndDsp.Epsilon);
                if (!off)
                {
                    PushEffectParamsLocked(T6SndMix.Mix, T6SndMix.FutzParams(T6SndMix.GlobalFutz, futz));
                    if (futz.Blend < 1f - T6SndDsp.Epsilon)
                        ReportMixOnce("gfutz-blend", $"T6 audio: global futz {gfutzRow.Name} blends {futz.Blend:0.###} of the " +
                            "futz with the dry mix; a Ferrite bus chain has no whole-chain dry/wet, so it is applied fully wet.");
                }
                BypassEffectLocked(T6SndMix.Mix, T6SndMix.GlobalFutz, off);
            }
        }
        UpdatePlayerFutzLocked(driver);
        if (radverb is { } rv && !Equals(rv, appliedRadverb))
        {
            appliedRadverb = rv;
            PushEffectParamsLocked(T6SndMix.Reverb, T6SndMix.RadverbParams(rv), T6SndMix.RadverbRampSeconds(rv.Smoothing));
        }
        ApplyReverbBusGainLocked();
    }

    // SD_GetMixParam's master half: busScale, dyn1, the EQ, dyn2 and the hdrfx / voice routing flags.
    void ApplyMasterLocked(T6SndDriverCapture.Row row)
    {
        appliedMasterRow = row;
        if (T6SndMix.Master.From(row) is not { } master) return;
        busScales = T6SndMix.BusScales(master);
        hdrfxCompressed = master.HdrFxCompE != 0;   // live hdrfx voices move on their next update (WantVoiceStageLocked)
        if (master.VoiceCompE != 0 || master.VoiceEqE == 0)
            ReportMixOnce("voice-join:" + row.Name, $"T6 audio: master {row.Name} sums the voice bus " +
                (master.VoiceCompE != 0 ? "before dyn1" : "after the EQ") + "; the project bus tree sums it after dyn1 and " +
                "before the EQ (voiceCompE 0, voiceEqE 1), Ferrite bus parents being project data.");
        var (dyn1Bypass, dyn1) = T6SndMix.Compressor(T6SndMix.Dyn1, master.Dyn1);
        PushEffectParamsLocked(T6SndMix.MixComp, dyn1);
        BypassEffectLocked(T6SndMix.MixComp, T6SndMix.Dyn1, dyn1Bypass);
        PushEffectParamsLocked(T6SndMix.MixEq, T6SndMix.MasterEqParams(master.Eq));
        var (dyn2Bypass, dyn2) = T6SndMix.Compressor(T6SndMix.Dyn2, master.Dyn2);
        PushEffectParamsLocked(T6SndMix.MasterBus, dyn2);
        BypassEffectLocked(T6SndMix.MasterBus, T6SndMix.Dyn2, dyn2Bypass);
    }

    // SND_UpdateVoice (snd.cpp 2398-2402): a 3D voice playing through the futz takes g_snd.pfutzId (when it is still the
    // default) and sets g_snd.pfutzBlend 1; SND_Update (snd.cpp 2809-2832): with no such voice both reset.
    void UpdatePlayerFutzLocked(T6SndDriverCapture.Driver? driver)
    {
        bool any = false;
        foreach (var voice in activeVoices.Values)
        {
            if (voice.Retail is not { } state || !(T6SndDsp.Epsilon < state.FutzBlend) || (voice.Alias.Flags0 & 2) == 0) continue;
            any = true;
            if (pfutzId == T6SndDuckSystem.DefaultHash) pfutzId = voice.Alias.FutzPatch;
            pfutzBlend = 1f;
        }
        if (!any)
        {
            pfutzId = T6SndDuckSystem.DefaultHash;
            pfutzBlend = 0f;
        }
        var row = Futz(driver, pfutzId);
        var futz = T6SndMix.FutzRow.From(row);
        pfutzMix = futz is { } f ? f.Blend * pfutzBlend : 0f;
        if (row != null && futz is { } values && !ReferenceEquals(row, appliedPfutzRow))
        {
            appliedPfutzRow = row;
            PushEffectParamsLocked(T6SndMix.PlayerFutz, T6SndMix.FutzParams(T6SndMix.Futz, values));
        }
    }

    // SD_GetVoiceParam: wet = wetLevel x busScale[0]; SND_GetWetLevel x (g_snd.effect)->wetlevel. Both are common to every
    // voice, so they are the reverb aux's gain.
    void ApplyReverbBusGainLocked()
    {
        float db = Math.Clamp(T6SndMix.Db(busScales[0] * Math.Clamp(envEffects.Current.WetLevel, 0f, 1f)), -120f, 24f);
        if (MathF.Abs(db - appliedReverbBusDb) < 0.01f) return;
        if (!Has(AudioFeatures.BusControl))
        {
            ReportMixOnce("bus-control", "T6 audio: the engine has no bus gain control (AudioFeatures.BusControl); the " +
                "env-effect wet level and the master reverb bus scale are not applied.");
            appliedReverbBusDb = db;
            return;
        }
        if (!reverbBusResolved)
        {
            reverbBusResolved = true;
            var found = audio.Buses.TryGet(T6SndMix.Reverb);
            if (found.Succeeded) reverbBus = found.Value;
            else ReportMixOnce("bus:reverb", $"T6 audio: project bus {T6SndMix.Reverb}: {found.Status}.");
        }
        if (reverbBus?.SetGain(db) is AudioStatus.Success or null) appliedReverbBusDb = db;
    }

    AudioEffect? MixEffectLocked(string bus, string name)
    {
        string key = bus + "/" + name;
        if (mixEffects.TryGetValue(key, out var known)) return known;
        AudioEffect? found = null;
        if (!Has(AudioFeatures.BusEffects))
            ReportMixOnce("bus-effects", "T6 audio: the engine has no bus effects (AudioFeatures.BusEffects); the retail " +
                "master mix (dyn1, EQ, dyn2, futz, voice duck, radverb) is not rendered.");
        else if (audio.Buses.TryGet(bus) is { Succeeded: true } b)
        {
            var effect = b.Value.TryGetEffect(name);
            if (effect.Succeeded) found = effect.Value;
            else ReportMixOnce("effect:" + key, $"T6 audio: effect {name} of bus {bus}: {effect.Status}.");
        }
        else
            ReportMixOnce("bus:" + bus, $"T6 audio: project bus {bus} is missing.");
        mixEffects[key] = found;
        return found;
    }

    void PushEffectParamsLocked(string bus, T6SndMix.EffectParam[] parameters, float rampSeconds = -1f)
    {
        bool useNamedChoices = Has(AudioFeatures.MixDescribe);
        foreach (var p in parameters)
        {
            if (p.Choice is not null && useNamedChoices)
            {
                if (MixEffectLocked(bus, p.Effect) is not { } choiceEffect) continue;
                var choiceStatus = choiceEffect.SetParameter(p.Name, p.Choice, rampSeconds);
                if (choiceStatus != AudioStatus.Success)
                    ReportMixOnce($"param:{bus}/{p.Effect}/{p.Name}", $"T6 audio: {bus} {p.Effect}.{p.Name}: {choiceStatus}.");
                continue;
            }
            if (!float.IsFinite(p.Value)) continue;
            if (MixEffectLocked(bus, p.Effect) is not { } effect) continue;
            var status = effect.SetParameter(p.Name, p.Value, rampSeconds);
            if (status != AudioStatus.Success)
                ReportMixOnce($"param:{bus}/{p.Effect}/{p.Name}", $"T6 audio: {bus} {p.Effect}.{p.Name}: {status}.");
        }
    }

    void BypassEffectLocked(string bus, string effectName, bool bypass)
    {
        if (MixEffectLocked(bus, effectName) is not { } effect) return;
        var status = effect.SetBypass(bypass, T6SndMix.RetailBlockMs * 0.001f);
        if (status != AudioStatus.Success)
            ReportMixOnce($"bypass:{bus}/{effectName}", $"T6 audio: {bus} {effectName} bypass: {status}.");
    }

    // ===== SND_UpdateVoice's spatial half (snd.cpp 2395-2469, 2584-2598): baseDistance and the losOcclusion fader =====
    void UpdateVoiceSpatialStateLocked(ActiveVoice voice, float dt)
    {
        var state = voice.Retail;
        if (Positional(voice))
        {
            state.BaseDistance = mixListener is { } listener ? Vector3.Distance(voice.LastPosition, listener) : 0f;
            state.DistanceAttenuation = RetailDistanceAttenuation(voice.Alias, mixDriver, state.BaseDistance, state.FutzBlend);
            state.ReverbAttenuation = RetailReverbAttenuation(voice.Alias, mixDriver, state.BaseDistance, state.FutzBlend, is3D: true);
            state.LosOcclusion = T6SndOcclusion.Fade(state.LosOcclusion, state.LosOcclusionGoal, T6SndOcclusion.FaderRate, dt);
        }
        else
        {
            state.BaseDistance = 0f;
            state.DistanceAttenuation = 1f;
            state.ReverbAttenuation = RetailReverbAttenuation(voice.Alias, mixDriver, 0f, state.FutzBlend, is3D: false);
            state.LosOcclusion = state.LosOcclusionGoal = 0f;
        }
    }

    // SND_UpdateVoice (snd.cpp 2453-2458): distanceAttenuation = Snd_DistanceCurveEval(near volume curve (flags1 >> 14),
    // far volume curve (flags1 >> 2), distMin * 2, distMax * 2, baseDistance); a futz voice (futzBlend above epsilon) has
    // 1 (snd.cpp 2556). SND_GetDryLevel multiplies the base level by it. The engine's own distance falloff is neutral for
    // these voices (StartSample), so this is the only distance attenuation they get.
    static float RetailDistanceAttenuation(T6SndBank.Alias alias, T6SndDriverCapture.Driver? driver, float distance, float futzBlend)
    {
        if (futzBlend > RetailEpsilon || alias.Parameters.Length != 44) return 1f;
        var p = alias.Parameters.Span;
        float distMin = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(16, 2)) * RetailDistanceScale;
        float distMax = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(18, 2)) * RetailDistanceScale;
        if (driver != null && DriverCurve(driver, alias.Flags1 >> 14) is { } near && DriverCurve(driver, alias.Flags1 >> 2) is { } far)
            return Math.Clamp(T6SndSpatialPolicy.Distance(near, far, distMin, distMax, distance), 0f, 1f);
        // No captured driver curves: the default linear falloff from distMin to distMax.
        if (distance <= distMin) return 1f;
        return distMax > distMin ? Math.Clamp(1f - (distance - distMin) / (distMax - distMin), 0f, 1f) : 0f;
    }

    // SND_UpdateVoice (snd.cpp 2459-2466): reverbAttenuation = Snd_DistanceCurveEval(near reverb curve (flags1 >> 20), far
    // reverb curve (flags1 >> 8), distMin * 2, distReverbMax * 2, baseDistance) * reverbSend / 65535; a 2D voice has the
    // reverbSend alone (snd.cpp 2600). A futz voice sends nothing to the reverb (wetLevel = 0, snd.cpp 2578-2584).
    static float RetailReverbAttenuation(T6SndBank.Alias alias, T6SndDriverCapture.Driver? driver, float distance, float futzBlend,
        bool is3D)
    {
        if (futzBlend > RetailEpsilon || alias.Parameters.Length != 44) return 0f;
        var p = alias.Parameters.Span;
        float reverbSend = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(4, 2)) * BitConverter.UInt32BitsToSingle(0x37800080);
        if (!is3D) return Math.Clamp(reverbSend, 0f, 1f);
        float distMin = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(16, 2)) * RetailDistanceScale;
        float distReverbMax = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(20, 2)) * RetailDistanceScale;
        float curve;
        if (driver != null && DriverCurve(driver, alias.Flags1 >> 20) is { } near && DriverCurve(driver, alias.Flags1 >> 8) is { } far)
            curve = T6SndSpatialPolicy.Distance(near, far, distMin, distReverbMax, distance);
        else if (distance <= distMin)
            curve = 1f;
        else
            curve = distReverbMax > distMin ? 1f - (distance - distMin) / (distReverbMax - distMin) : 0f;
        return Math.Clamp(curve * reverbSend, 0f, 1f);
    }

    // SD_GetVoiceParam's dry / wet split on one voice: dry = the stage's own levels x dryScale (distance attenuation x
    // busScale[bus]), wet = reverbAttenuation into the reverb aux (whose bus gain carries busScale[0] and the env-effect
    // wet level). Ferrite sends do not depend on the dry level, so the voice gain takes the larger of the two and the dry
    // level and sends are relative to it; a voice past distMax but inside distReverbMax is then heard wet only. A voice on
    // the reverb bus (bus 0) already goes wholly to the reverb aux. Levels are rounded to 1/512 so a moving listener does not
    // resend unchanged sends every frame.
    // The wet level a voice sends to the reverb aux; none without voice sends (the dry level then stays the whole gain).
    float WetLevel(RetailVoiceState state) => Has(AudioFeatures.VoiceSends) ? state.ReverbAttenuation : 0f;

    internal static T6SndMix.Stage WithWetSend(in T6SndMix.Stage stage, float dryScale, float wet, out float gainScale)
    {
        static float Q(float v) => MathF.Round(Math.Clamp(v, 0f, 1f) * 512f) / 512f;
        bool reverbBus = false;
        foreach (var send in stage.Sends)
            if (string.Equals(send.Bus, T6SndMix.Reverb, StringComparison.OrdinalIgnoreCase)) reverbBus = true;
        if (reverbBus || !(wet > RetailEpsilon) || wet <= 0f)
        {
            gainScale = dryScale;
            return stage;
        }
        float k = MathF.Max(dryScale, wet);
        gainScale = k;
        float d = dryScale / k;
        var sends = new AudioSend[stage.Sends.Length + 1];
        for (int i = 0; i < stage.Sends.Length; ++i)
            sends[i] = stage.Sends[i] with { Level = Q(stage.Sends[i].Level * d) };
        sends[^1] = new(T6SndMix.Reverb, Q(wet / k));
        return new(stage.Bus, Q(stage.Dry * d), sends);
    }

    // ===== SND_SetVoiceStartInfo (snd.cpp 1816-1932): the start's baseDistance, losOcclusion and futzBlend =====
    void InitVoiceSpatialState(RetailVoiceState state, T6SndBank.Alias alias, bool is3D, Vector3 position,
        T6SndDriverCapture.Driver? driver)
    {
        // is3D here is "positional" (PlayAliasHash): the alias' 3D flag on a request with a position, any channel count.
        if (!is3D || (alias.Flags0 & 2) == 0)
        {
            state.ReverbAttenuation = RetailReverbAttenuation(alias, driver, 0f, state.FutzBlend, is3D: false);
            return;
        }
        Vector3? listener = ListenerPositionLocked();
        state.BaseDistance = listener is { } l ? Vector3.Distance(position, l) : 0f;
        float distMin = alias.Parameters.Length == 44 ? BinaryPrimitives.ReadUInt16LittleEndian(alias.Parameters.Span.Slice(16, 2)) : 0f;
        state.FutzBlend = T6SndMix.StartFutzBlend(alias.FutzPatch, distMin * RetailDistanceScale, state.BaseDistance, SndFutzMin,
            out bool invalidDistMin);
        if (invalidDistMin)
            log($"SOUND: Alias {alias.Name} had invalid dist min {distMin * RetailDistanceScale:0.000000}. needs to be > than {SndFutzMin:0.000000}");
        state.DistanceAttenuation = RetailDistanceAttenuation(alias, driver, state.BaseDistance, state.FutzBlend);
        state.ReverbAttenuation = RetailReverbAttenuation(alias, driver, state.BaseDistance, state.FutzBlend, is3D: true);
        if (!RetailOcclusion || listener is not { } at) return;
        byte level = alias.Parameters.Length == 44 ? alias.Parameters.Span[37] : (byte)0;
        float occlusionLevel = level * BitConverter.UInt32BitsToSingle(0x3b808081);
        if (!(T6SndDsp.Epsilon <= occlusionLevel)) return;
        float occlusion;
        if (state.BaseDistance > 2000f && (alias.Flags0 & 4) != 0)
            occlusion = occlusionLevel * 0.5f;
        else if (OcclusionCache(position) is { } cached)
            occlusion = cached;
        else
            occlusion = T6SndOcclusion.Trace(SightTrace!, ref state.TraceCache, at, position);
        state.LosOcclusion = state.LosOcclusionGoal = occlusion;
    }

    // SND_LosOcclusionCache (snd.cpp 1131-1171): the goal of a live occluding 3D voice within 10 units.
    float? OcclusionCache(Vector3 position)
    {
        lock (gate)
        {
            foreach (var other in activeVoices.Values)
            {
                if (!other.Is3D || other.Retail is not { } state || (other.Alias.Flags0 & 2) == 0) continue;
                byte level = other.Alias.Parameters.Length == 44 ? other.Alias.Parameters.Span[37] : (byte)0;
                if (!(T6SndDsp.Epsilon < level * BitConverter.UInt32BitsToSingle(0x3b808081))) continue;
                if (Vector3.DistanceSquared(other.LastPosition, position) < 100f) return state.LosOcclusionGoal;
            }
        }
        return null;
    }

    // ===== SND_LosOcclusionUpdate (snd_occlusion.cpp 214-429) =====
    // Gather (under the gate) the voices of this frame's phase; their traces run outside the gate and land on the next
    // sound frame, as retail's worker batch does.
    void GatherOcclusionLocked()
    {
        occlusionRequests.Clear();
        if (!RetailOcclusion || mixListener is not { } listener) return;
        foreach (var voice in activeVoices.Values)
        {
            if (!voice.Is3D || voice.Retail is not { } state) continue;
            byte level = voice.Alias.Parameters.Length == 44 ? voice.Alias.Parameters.Span[37] : (byte)0;
            if (!T6SndOcclusion.Traced(frameCounter, voice.VoiceIndex, voice.Alias.Flags0, level)) continue;
            occlusionRequests.Add(new OcclusionRequest
            {
                PlaybackId = voice.PlaybackId, Listener = listener, Playback = voice.LastPosition, Cache = state.TraceCache,
            });
        }
    }

    void TraceOcclusion()
    {
        if (SightTrace is not { } trace) return;
        OcclusionRequest[] requests;
        lock (gate)
        {
            if (occlusionRequests.Count == 0) return;
            requests = occlusionRequests.ToArray();
            occlusionRequests.Clear();
        }
        foreach (var r in requests)
            r.Occlusion = T6SndOcclusion.Trace(trace, ref r.Cache, r.Listener, r.Playback);
        lock (gate) occlusionResults.AddRange(requests);
    }

    // The apply half: losOcclusion.goal and traceCache of the voice the trace was for (value moves with the fader).
    void ApplyOcclusionResultsLocked()
    {
        foreach (var r in occlusionResults)
        {
            if (!activeVoices.TryGetValue(r.PlaybackId, out var voice) || voice.Retail is not { } state) continue;
            state.LosOcclusionGoal = r.Occlusion;
            state.TraceCache = r.Cache;
        }
        occlusionResults.Clear();
    }

    // ===== the voice stage wanted this frame =====
    void WantVoiceStageLocked(ActiveVoice voice, float baseLevel, float pitch)
    {
        var state = voice.Retail;
        state.AppliedGain = baseLevel;   // SndVoice base level (UpdateGlobalPriorityLocked)
        int bus = T6SndMix.AliasBus(voice.Alias.Flags0);
        var stage = WithWetSend(T6SndMix.VoiceStage(bus, hdrfxCompressed, state.FutzBlend, pfutzMix, envEffects.Current.DryLevel),
            state.DistanceAttenuation * busScales[Math.Min(bus, busScales.Length - 1)], WetLevel(state), out float levelScale);
        float gain = baseLevel * levelScale;
        float lowPass = 0f;
        if (RetailLowPass)
        {
            var lp = T6SndMix.LowPass(state.LpfLevel);
            lowPass = lp.CutoffHz;
            gain *= lp.Gain;
        }
        state.WantGain = gain;
        state.WantPitch = pitch;
        state.WantLowPass = lowPass;
        state.WantBus = stage.Bus;
        state.WantDry = stage.Dry;
        state.WantSends = stage.Sends;
        if (!state.Queued)
        {
            state.Queued = true;
            queuedVoices.Add(voice);
        }
    }

    // The stage of a new voice (SND_SetVoiceStartInfo's first SND_UpdateVoice): the start options' bus, low-pass, dry level
    // and sends, and the gain factor of busScale and the low-pass broadband gain.
    T6SndMix.Stage StartStage(RetailVoiceState state, out float gainScale, out float lowPassHz)
    {
        lock (gate)
        {
            int bus = T6SndMix.AliasBus(state.Alias.Flags0);
            var stage = WithWetSend(T6SndMix.VoiceStage(bus, hdrfxCompressed, state.FutzBlend, pfutzMix, envEffects.Current.DryLevel),
                state.DistanceAttenuation * busScales[Math.Min(bus, busScales.Length - 1)], WetLevel(state), out gainScale);
            lowPassHz = 0f;
            state.LpfLevel = T6SndDuckSystem.LpfLevel(state.Alias.Flags0, state.Alias.FutzPatch,
                state.Alias.Parameters.Length == 44 ? state.Alias.Parameters.Span[37] : (byte)0,
                ducks.FilterValue(state.DuckGroup), state.LosOcclusion, state.BaseDistance);
            if (RetailLowPass)
            {
                var lp = T6SndMix.LowPass(state.LpfLevel);
                lowPassHz = lp.CutoffHz;
                gainScale *= lp.Gain;
            }
            return stage;
        }
    }

    // The play options of a start: the stage features the engine advertises (a start asking for one it lacks would not
    // play), recorded as applied.
    AudioPlayOptions WithStartStage(AudioPlayOptions options, RetailVoiceState state, in T6SndMix.Stage stage, float lowPassHz)
    {
        string? bus = Has(AudioFeatures.VoiceBus) ? stage.Bus : null;
        float lowPass = Has(AudioFeatures.VoiceFilter) ? lowPassHz : 0f;
        bool sends = Has(AudioFeatures.VoiceSends);
        float? dry = sends && stage.Dry != 1f ? stage.Dry : null;
        AudioSend[]? list = sends && stage.Sends.Length > 0 ? stage.Sends : null;
        if (!Has(AudioFeatures.VoiceBus)) ReportMixOnce("voice-bus", "T6 audio: the engine has no voice bus routing " +
            "(AudioFeatures.VoiceBus); every voice plays on the default bus.");
        if (!sends) ReportMixOnce("voice-sends", "T6 audio: the engine has no voice sends (AudioFeatures.VoiceSends); the " +
            "player futz and the env-effect dry level are not applied.");
        if (!Has(AudioFeatures.VoiceFilter)) ReportMixOnce("voice-filter", "T6 audio: the engine has no voice filter " +
            "(AudioFeatures.VoiceFilter); SND_GetLpfLevel is not rendered.");
        state.AppliedBus = bus;
        state.AppliedLowPass = lowPass;
        state.AppliedDry = dry ?? 1f;
        state.AppliedSends = list ?? [];
        return options with { Bus = bus, LowPassHz = lowPass, DryLevel = dry, Sends = list };
    }

    // One engine call for the frame's queued voices: gain, pitch, low-pass, dry level and sends of 2D voices in the batch;
    // the low-pass, dry level and sends of emitter voices too, their gain and pitch with SetSpatial (the batch rule), and
    // the gain of voices with more than two channels with SetGain. Without VoiceBatch each control goes alone.
    void FlushVoiceUpdatesLocked()
    {
        if (queuedVoices.Count == 0) return;
        bool filter = RetailLowPass, sends = Has(AudioFeatures.VoiceSends), busRouting = Has(AudioFeatures.VoiceBus);
        bool batched = Has(AudioFeatures.VoiceBatch);
        if (!batched) ReportMixOnce("voice-batch", "T6 audio: the engine has no voice batch (AudioFeatures.VoiceBatch); " +
            "voice updates are sent one control at a time.");
        var batch = batched ? audio.BeginVoiceBatch() : default;
        int entries = 0;
        foreach (var voice in queuedVoices)
        {
            var s = voice.Retail;
            s.Queued = false;
            if (voice.Voice.IsDisposed) continue;
            if (busRouting && s.WantBus != null && !string.Equals(s.WantBus, s.AppliedBus, StringComparison.OrdinalIgnoreCase))
            {
                var status = voice.Voice.SetBus(s.WantBus);
                if (status != AudioStatus.Success)
                    ReportMixOnce("set-bus:" + s.WantBus, $"T6 audio: voice bus {s.WantBus}: {status}.");
                s.AppliedBus = s.WantBus;
            }
            bool gainChanged = float.IsFinite(s.WantGain) && s.WantGain >= 0f && s.WantGain != s.AppliedVoiceGain;
            bool pitchChanged = float.IsFinite(s.WantPitch) && s.WantPitch > 0f && s.WantPitch != s.AppliedPitch;
            bool lowPassChanged = filter && s.WantLowPass != s.AppliedLowPass;
            bool dryChanged = sends && s.WantDry != s.AppliedDry;
            bool sendsChanged = sends && !SameSends(s.WantSends, s.AppliedSends);
            bool gainsInBatch = GainsInBatch(batched, voice.Is3D, voice.Channels);
            if (!gainsInBatch && (gainChanged || pitchChanged))
                ApplyGainPitchDirect(voice, gainChanged, pitchChanged);
            if (!batched)
            {
                if (lowPassChanged && voice.Voice.SetLowPass(s.WantLowPass) == AudioStatus.Success) s.AppliedLowPass = s.WantLowPass;
                if (dryChanged && voice.Voice.SetDryLevel(s.WantDry) == AudioStatus.Success) s.AppliedDry = s.WantDry;
                if (sendsChanged)
                {
                    foreach (var (bus, level) in SendChanges(s.WantSends, s.AppliedSends))
                        voice.Voice.SetSend(bus, level);
                    s.AppliedSends = s.WantSends;
                }
                continue;
            }
            uint fields = BatchFields(gainsInBatch, gainChanged, pitchChanged, lowPassChanged, dryChanged);
            if (fields != 0)
            {
                var entry = batch.Add(voice.Voice);
                if ((fields & FieldGain) != 0) entry.Gain(s.WantGain);
                if ((fields & FieldPitch) != 0) entry.Pitch(s.WantPitch);
                if ((fields & FieldLowPass) != 0) entry.LowPass(s.WantLowPass);
                if ((fields & FieldDry) != 0) entry.Dry(s.WantDry);
                Record(ref entries, voice, fields);
            }
            if (sendsChanged)
            {
                // One send per entry: the voice is added again for each changed send (a dropped send goes to 0).
                foreach (var (bus, level) in SendChanges(s.WantSends, s.AppliedSends))
                {
                    batch.Add(voice.Voice).Send(bus, level);
                    Record(ref entries, voice, FieldSend);
                }
                s.AppliedSends = s.WantSends;
            }
        }
        queuedVoices.Clear();
        if (!batched || entries == 0) return;
        if (batchResults.Length < entries) Array.Resize(ref batchResults, Math.Max(entries, batchResults.Length * 2));
        var results = batchResults.AsSpan(0, entries);
        batch.Submit(results);
        for (int i = 0; i < entries; ++i)
        {
            var (voice, fields) = batchRecords[i];
            var s = voice.Retail;
            if (results[i] != AudioStatus.Success)
            {
                if (results[i] != AudioStatus.Stale)
                    ReportMixOnce("batch:" + results[i], $"T6 audio: voice batch entry: {results[i]}.");
                continue;
            }
            if ((fields & FieldGain) != 0) s.AppliedVoiceGain = s.WantGain;
            if ((fields & FieldPitch) != 0) s.AppliedPitch = s.WantPitch;
            if ((fields & FieldLowPass) != 0) s.AppliedLowPass = s.WantLowPass;
            if ((fields & FieldDry) != 0) s.AppliedDry = s.WantDry;
        }
        Array.Clear(batchRecords, 0, entries);
    }

    // The controls of a voice's main batch entry. Gain and pitch ride in the batch only for a 2D voice of one or two
    // channels (an emitter moves them with SetSpatial, a wider voice with SetGain); its sends are entries of their own.
    internal const uint BatchGain = FieldGain, BatchPitch = FieldPitch, BatchLowPass = FieldLowPass, BatchDry = FieldDry;
    internal static bool GainsInBatch(bool batched, bool is3D, uint channels) => batched && !is3D && channels <= 2;
    internal static uint BatchFields(bool gainsInBatch, bool gainChanged, bool pitchChanged, bool lowPassChanged, bool dryChanged)
    {
        uint fields = 0;
        if (gainsInBatch && gainChanged) fields |= FieldGain;
        if (gainsInBatch && pitchChanged) fields |= FieldPitch;
        if (lowPassChanged) fields |= FieldLowPass;
        if (dryChanged) fields |= FieldDry;
        return fields;
    }

    void Record(ref int entries, ActiveVoice voice, uint fields)
    {
        if (entries == batchRecords.Length) Array.Resize(ref batchRecords, batchRecords.Length * 2);
        batchRecords[entries++] = new BatchRecord(voice, fields);
    }

    // An emitter voice moves gain and pitch with SetSpatial; a voice of more than two channels (or every voice without the
    // batch) with SetGain / SetPitch.
    static void ApplyGainPitchDirect(ActiveVoice voice, bool gainChanged, bool pitchChanged)
    {
        var s = voice.Retail;
        if (voice.Is3D)
        {
            float gain = gainChanged ? s.WantGain : float.IsNaN(s.AppliedVoiceGain) ? s.WantGain : s.AppliedVoiceGain;
            float pitch = pitchChanged ? s.WantPitch : float.IsNaN(s.AppliedPitch) ? s.WantPitch : s.AppliedPitch;
            if (voice.Voice.SetSpatial(voice.LastPosition, pitch, gain) == AudioStatus.Success)
            {
                s.AppliedVoiceGain = gain;
                s.AppliedPitch = pitch;
            }
            return;
        }
        if (gainChanged && voice.Voice.SetGain(s.WantGain) == AudioStatus.Success) s.AppliedVoiceGain = s.WantGain;
        if (pitchChanged && voice.Voice.SetPitch(s.WantPitch) == AudioStatus.Success) s.AppliedPitch = s.WantPitch;
    }

    internal static bool SameSends(AudioSend[] a, AudioSend[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; ++i)
            if (!string.Equals(a[i].Bus, b[i].Bus, StringComparison.OrdinalIgnoreCase) || a[i].Level != b[i].Level) return false;
        return true;
    }

    // The send levels to set for want over applied: every wanted send that changed, and 0 for a send no longer wanted.
    internal static List<(string Bus, float Level)> SendChanges(AudioSend[] want, AudioSend[] applied)
    {
        var changes = new List<(string, float)>(want.Length + applied.Length);
        foreach (var w in want)
        {
            bool same = false;
            foreach (var a in applied)
                if (string.Equals(a.Bus, w.Bus, StringComparison.OrdinalIgnoreCase) && a.Level == w.Level) same = true;
            if (!same) changes.Add((w.Bus, w.Level));
        }
        foreach (var a in applied)
        {
            bool kept = false;
            foreach (var w in want)
                if (string.Equals(a.Bus, w.Bus, StringComparison.OrdinalIgnoreCase)) kept = true;
            if (!kept) changes.Add((a.Bus, 0f));
        }
        return changes;
    }

    // SNDL_GameReset: the env-effect slots return to the default room; the player futz state resets (snd.cpp 2830-2831).
    void ResetMixForGameReset()
    {
        lock (gate)
        {
            envEffects.Reset();
            pfutzId = T6SndDuckSystem.DefaultHash;
            pfutzBlend = 0f;
            occlusionRequests.Clear();
            occlusionResults.Clear();
        }
    }
}
