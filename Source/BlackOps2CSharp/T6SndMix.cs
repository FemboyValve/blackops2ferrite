using System.Buffers.Binary;
using Ferrite.Managed;

namespace T6.Game;

// The retail master mix (SD_MixMaster, t6mp 0064e680, sd_mix_client.cpp 559-602) on Ferrite's project bus graph
// (BlackOps2CSharp.femproj Audio.Buses), and the conversions from the retail driver-global / bank rows to the
// parameters of the Ferrite effects that stand in for the retail DSP. Pure functions; T6ClientAudioEngine.Mix.cs applies
// them through AudioEffect.SetParameter / SetBypass and the voice stage.
//
// Bus tree (femproj):
//   master [dyn2]                                  SND_DspCompressor(dyn2) after ui is summed
//     mix [gfutz (t6_futz, bypassed)]              SD_BusFutz(gfutz) on everything below
//       mix_eq [eq]                                SD_BusEq
//         mix_comp [dyn1]                          SD_BusCompressor(dyn1)
//           fx [voiceduck, sidechain voice]        SD_BusVoiceFilter(fx), after reverb is summed in
//             reverb (aux) [radverb]               the reverb bus, SND_DspSum(reverb, fx)
//           hdrfx [voiceduck]                      hdrfx when the master's hdrfxCompE != 0
//         hdrfx_post [voiceduck]                   hdrfx when hdrfxCompE == 0 (summed after dyn1, before the EQ)
//         voice                                    voiceCompE == 0 && voiceEqE != 0 (after dyn1, before the EQ)
//           pfutz (aux) [futz (t6_futz)]           SD_BusFutz(pfutz), summed into voice
//     ui (PreEffects)                              summed before dyn2
//     music, movie, vcs (PostEffects)              summed after dyn2
internal static class T6SndMix
{
    internal const string MasterBus = "master", Mix = "mix", MixEq = "mix_eq", MixComp = "mix_comp", Fx = "fx",
        Reverb = "reverb", Voice = "voice", PlayerFutz = "pfutz", HdrFx = "hdrfx", HdrFxPost = "hdrfx_post", Ui = "ui",
        Music = "music", Movie = "movie", VoiceChat = "vcs";
    internal const string Dyn1 = "dyn1", Dyn2 = "dyn2", MasterEq = "eq", VoiceDuck = "voiceduck", GlobalFutz = "gfutz",
        Futz = "futz", Radverb = "radverb";

    // SD_GetVoiceParam (server 007c79e0): the dspParams the voice's SND_DspFxSource reads.
    internal const float LpfRatio = 0.25f;          // DCONSTsnd_pitch_timescale
    internal const float RetailFrameRate = 48000f;  // __real_473b8000
    // -ln(SND_DSP_DECAY_LEVEL): retail rates reach the decay level (0.005623, -45 dB) in the given time.
    internal const float DecayTimeConstants = 5.18075f;
    // One retail mix block (SD_MIX_FRAMES 256 at 48 kHz): retail recomputes bus coefficients once per block.
    internal const float RetailBlockMs = 256f * 1000f / RetailFrameRate;

    // ===== retail bus of an alias: SndAlias.flags0 bits 11..14 (SD_GetVoiceParam: flags0 >> 0xb & 0xf) =====
    internal const int BusReverb = 0, BusFx = 1, BusVoice = 2, BusPlayerFutz = 3, BusHdrFx = 4, BusUi = 5, BusMusic = 6,
        BusMovie = 7, BusReference = 8;
    internal static int AliasBus(uint flags0) => (int)(flags0 >> 11 & 0xf);

    // The Ferrite bus a voice's dry signal goes to. Bus 0 (the reverb input) has no dry bus of its own: such a voice is sent
    // fully wet to the reverb aux and its dry level is 0 (VoiceStage). Bus 3 voices sum into the pfutz bus, which retail
    // sums into voice after its futz: their dry part goes to voice and the futz part is a send (VoiceStage). The retail
    // busScale table has 9 entries; a bus index beyond it (never authored) plays on fx.
    internal static string FerriteBus(int retailBus, bool hdrfxCompressed) => retailBus switch
    {
        BusVoice or BusPlayerFutz => Voice,
        BusHdrFx => hdrfxCompressed ? HdrFx : HdrFxPost,
        BusUi => Ui,
        BusMusic => Music,
        BusMovie => Movie,
        BusReference => VoiceChat,
        _ => Fx,
    };

    // ===== per-voice low-pass: SND_GetLpfLevel (dB) -> SND_OcclusionLpfCoef (t6mp 00435d11) =====
    // Retail filters y[n] = b0 x[n] + p y[n-1] with p = -a1 and b0 = g2 (1 - p): a one-pole whose pole matches the
    // (1 - ratio) share of the attenuation at 5 kHz, times the broadband gain g2 = 10^(ratio * att / 20) (its DC gain).
    // Ferrite's one-pole (Audio.VoiceFilter.Mode OnePole) is y += (1 - p)(x - y): the same pole at unity DC gain, so the
    // pole becomes the cutoff (at the retail 48 kHz rate the coefficient was designed for) and g2 a voice gain factor.
    internal readonly record struct VoiceLowPass(float CutoffHz, float Gain, float Pole);
    internal static VoiceLowPass LowPass(float lpfLevelDb)
    {
        // SND_DspFxSourceMono / Stereo filter only below -SND_DSP_EPSILON.
        if (!(-T6SndDsp.Epsilon > lpfLevelDb)) return new(0f, 1f, 0f);
        T6SndDsp.OcclusionCoef(lpfLevelDb, LpfRatio, RetailFrameRate, out float b0, out float a1);
        float pole = -a1;
        if (a1 == 0f && b0 == 1f) return new(0f, 1f, 0f);
        float att = MathF.Max(MathF.Min(lpfLevelDb, 0f), -80f);
        float broadband = (float)Math.Pow(10.0, (double)(LpfRatio * att * 0.05f));
        float hz = AudioFilterMath.OnePoleCutoffHz(pole, (uint)RetailFrameRate);
        return new(hz, broadband, pole);
    }

    // ===== bus scales: SD_GetMixParam (sd_api.cpp 41-89), busScale[i] = busXxxE ? busXxxG : 0, busScale[8] = 1 =====
    // SD_GetVoiceParam multiplies a voice's dry level by busScale[its bus] and its wet level by busScale[0].
    internal static float[] BusScales(Master? master)
    {
        var scales = new float[9];
        for (int i = 0; i < 8; ++i) scales[i] = master is null ? 1f : master.BusEnabled[i] != 0 ? master.BusGain[i] : 0f;
        scales[8] = 1f;
        return scales;
    }

    // SndMaster (ghidra_types.h, 240 bytes; the captured row's Numeric starts at +36 after name and id).
    internal sealed record Master(uint Id, Eq Eq, Dynamo Dyn1, Dynamo Dyn2, float[] BusGain, int[] BusEnabled,
        int HdrFxCompE, int VoiceEqE, int VoiceCompE)
    {
        internal static Master? From(T6SndDriverCapture.Row? row)
        {
            if (row is null || row.Numeric.Length < 204) return null;
            var n = row.Numeric;
            float RF(int o) => BinaryPrimitives.ReadSingleLittleEndian(n.Span.Slice(o, 4));
            int RI(int o) => BinaryPrimitives.ReadInt32LittleEndian(n.Span.Slice(o, 4));
            var eq = new T6SndMix.Eq(RI(0), RF(4), RF(8), RF(12), RI(16), RF(20), RF(24), RF(28), RI(32), RF(36), RF(40), RF(44),
                RI(48), RF(52), RF(56), RF(60), RF(64));
            var dyn1 = new T6SndMix.Dynamo(RI(68), RF(72), RF(76), RF(80), RF(84), RF(88), RF(92));
            var dyn2 = new T6SndMix.Dynamo(RI(96), RF(100), RF(104), RF(108), RF(112), RF(116), RF(120));
            var gains = new float[9];
            for (int i = 0; i < 9; ++i) gains[i] = RF(124 + i * 4);
            var enabled = new int[8];
            for (int i = 0; i < 8; ++i) enabled[i] = RI(160 + i * 4);
            return new Master(row.Id, eq, dyn1, dyn2, gains, enabled, RI(192), RI(196), RI(200));
        }
    }
    internal readonly record struct Eq(int LowE, float LowG, float LowF, float LowQ, int Peak1E, float Peak1G, float Peak1F,
        float Peak1Q, int Peak2E, float Peak2G, float Peak2F, float Peak2Q, int HiE, float HiG, float HiF, float HiQ, float EqG);
    // SndDspDynamoParam: E, PG (pre gain), MG (makeup), TH (linear threshold), R, TA / TR (seconds).
    internal readonly record struct Dynamo(int E, float PG, float MG, float TH, float R, float TA, float TR);
    // SndSidechainDuck numeric: g (dB), f (Hz), q, ta, tr (seconds), tf (threshold, a mean-square level).
    internal readonly record struct SidechainDuck(float G, float F, float Q, float TA, float TR, float TF)
    {
        internal static SidechainDuck? From(T6SndDriverCapture.Row? row)
        {
            if (row is null || row.Numeric.Length < 24) return null;
            var n = row.Numeric;
            float RF(int o) => BinaryPrimitives.ReadSingleLittleEndian(n.Span.Slice(o, 4));
            return new SidechainDuck(RF(0), RF(4), RF(8), RF(12), RF(16), RF(20));
        }
    }
    // SndFutz numeric (+36): bpfF bpfQ lsG lsF lsQ dist preG postG th tg clippre clippost blend startAlias stopAlias loopAlias.
    internal readonly record struct FutzRow(float BpfF, float BpfQ, float LsG, float LsF, float LsQ, float Dist, float PreG,
        float PostG, float Th, float Tg, float ClipPre, float ClipPost, float Blend)
    {
        internal static FutzRow? From(T6SndDriverCapture.Row? row)
        {
            if (row is null || row.Numeric.Length < 52) return null;
            var n = row.Numeric;
            float RF(int o) => BinaryPrimitives.ReadSingleLittleEndian(n.Span.Slice(o, 4));
            return new FutzRow(RF(0), RF(4), RF(8), RF(12), RF(16), RF(20), RF(24), RF(28), RF(32), RF(36), RF(40), RF(44), RF(48));
        }
    }

    internal readonly record struct EffectParam(string Effect, string Name, float Value, string? Choice = null);

    internal static float Db(float linear) => linear > 1e-6f ? 20f * MathF.Log10(linear) : -120f;

    // ===== SND_DspCompressor (t6mp 00594708) -> Ferrite Compressor =====
    // Retail: x *= PG; DC blocker (0.995); peak envelope with time constants TA / TR (SND_DspCompEnvCoef ~ 1 / (t fs));
    // gain = thresholdGain below TH, (env * TH)^(1/R - 1) / thresholdGain above, thresholdGain = TH^(1/R - 1); then * MG / 2.
    // In dB with T = 20 log10 TH: below T the gain is (1/R - 1) T, above it (1/R - 1) env_dB, i.e. a hard-knee compressor at
    // T with ratio R followed by a make-up of -(1 - 1/R) T dB (the curve pivots at 0 dBFS), plus 20 log10(MG / 2).
    // The retail "lookahead" ring returns the block it was just given (SND_DspDynamoLookahead), so there is no delay.
    internal static (bool Bypass, EffectParam[] Params) Compressor(string effect, Dynamo d)
    {
        bool bypass = d.E == 0;
        float ratio = d.R >= 1f && float.IsFinite(d.R) ? d.R : 1f;
        float threshold = Db(d.TH);
        float makeup = Db(d.MG * 0.5f) - (1f - 1f / ratio) * threshold;
        return (bypass,
        new EffectParam[]
        {
            new(effect, "PreGainDb", Db(d.PG)),
            new(effect, "ThresholdDb", threshold),
            new(effect, "Ratio", ratio),
            new(effect, "KneeDb", 0f),
            new(effect, "AttackMs", MathF.Max(d.TA, 1e-6f) * 1000f),
            new(effect, "ReleaseMs", MathF.Max(d.TR, 1e-6f) * 1000f),
            new(effect, "LookaheadMs", 0f),
            new(effect, "MakeupDb", makeup),
            new(effect, "Detector", 0f, "Peak"),
            new(effect, "DcBlock", 1f),
            new(effect, "Mix", 1f),
        });
    }

    // ===== SD_BusEq (sd_mix_client.cpp 526-551) -> Ferrite ParametricEq =====
    // eqG scales the bus (linear; retail applies it before the bands, a scalar commutes with them), then low shelf, two
    // peaks and the high shelf (RBJ, gain in dB, frequency, Q), each only when its enable is set.
    internal static EffectParam[] MasterEqParams(Eq eq)
    {
        const float Off = 0, Peak = 1, LowShelf = 2, HighShelf = 3;
        const string OffChoice = "Off", PeakChoice = "Peak", LowShelfChoice = "LowShelf", HighShelfChoice = "HighShelf";
        var list = new List<EffectParam>(17);
        void Band(int b, bool on, float type, string typeChoice, float g, float f, float q)
        {
            list.Add(new(MasterEq, $"Band{b}Type", on ? type : Off, on ? typeChoice : OffChoice));
            if (!on) return;
            list.Add(new(MasterEq, $"Band{b}Hz", f));
            list.Add(new(MasterEq, $"Band{b}Q", q));
            list.Add(new(MasterEq, $"Band{b}GainDb", g));
        }
        Band(0, eq.LowE != 0, LowShelf, LowShelfChoice, eq.LowG, eq.LowF, eq.LowQ);
        Band(1, eq.Peak1E != 0, Peak, PeakChoice, eq.Peak1G, eq.Peak1F, eq.Peak1Q);
        Band(2, eq.Peak2E != 0, Peak, PeakChoice, eq.Peak2G, eq.Peak2F, eq.Peak2Q);
        Band(3, eq.HiE != 0, HighShelf, HighShelfChoice, eq.HiG, eq.HiF, eq.HiQ);
        list.Add(new(MasterEq, "OutputGainDb", Db(eq.EqG)));
        return list.ToArray();
    }

    // ===== SND_DspVoiceFilter (t6mp 006e4fdf) keyed by SND_DspVoiceLevel (mean square of the voice bus) -> DynamicEq =====
    // Retail: a peaking band (g dB at f, q) switched on while the smoothed voice power exceeds tf; the power envelope moves
    // with rates that reach the decay level in ta (rising) / tr (falling) seconds; the band is redesigned once per 256-frame
    // block. Ferrite: the threshold in dB (10 log10 of the power), attack / release as time constants, a fade of one retail
    // block. A |g| below SND_DSP_EPSILON skips the filter (SD_BusVoiceFilter), so the effect is bypassed.
    internal static (bool Bypass, EffectParam[] Params) VoiceDuckParams(SidechainDuck d)
    {
        bool bypass = T6SndDsp.Epsilon > MathF.Abs(d.G);
        float threshold = d.TF > 1e-12f ? 10f * MathF.Log10(d.TF) : -90f;
        return (bypass,
        new EffectParam[]
        {
            new(VoiceDuck, "ThresholdDb", threshold),
            new(VoiceDuck, "AttackMs", MathF.Max(d.TA, 0f) * 1000f / DecayTimeConstants),
            new(VoiceDuck, "ReleaseMs", MathF.Max(d.TR, 0f) * 1000f / DecayTimeConstants),
            new(VoiceDuck, "Hz", d.F),
            new(VoiceDuck, "Q", d.Q),
            new(VoiceDuck, "GainDb", d.G),
            new(VoiceDuck, "FadeMs", RetailBlockMs),
        });
    }

    // ===== SND_DspFutzMono (t6mp 006f8a97) -> the t6_futz effect preset =====
    // Retail wet path: x * preG -> poly distortion (cos(a) x + sin(a) x^2, a = dist pi/2) -> clip(+-clippre) -> band-pass
    // (bpfF, bpfQ) -> low shelf (lsG dB, lsF, lsQ) -> squelch (th, tg) -> * postG; the wet part is mixed by blend with the
    // dry signal (the per-voice send / dry split, VoiceStage) and the sum clipped at +-clippost.
    //   drive:    Distortion Quadratic (the same curve), PreGainDb = dB(preG), Amount = dist.
    //   clip:     Distortion Quadratic Amount 0 (identity curve) between -dB(clippre) and +dB(clippre) with its clipper at
    //             +-1: a clip at +-clippre.
    //   bandpass / lowshelf: Filter biquads (RBJ, as retail).
    //   squelch:  retail gain 1 + (1 - max(|x|, th))^6 / th, smoothed over tg: an upward squelch (quiet input lifted by
    //             G0 = 1 + (1 - th)^6 / th, full scale unchanged). Ferrite has no upward expander: a compressor from th with
    //             make-up dB(G0) and the ratio that returns full scale to unity has the same end points.
    //   output:   Utility GainDb = dB(postG).
    internal static EffectParam[] FutzParams(string reference, FutzRow f)
    {
        string E(string inner) => reference + "." + inner;
        float clip = f.ClipPre > 1e-5f ? f.ClipPre : 1e-5f;
        var (squelchThreshold, squelchRatio, squelchMakeup, squelchTimeMs) = Squelch(f.Th, f.Tg);
        return
        [
            new(E("drive"), "PreGainDb", Db(f.PreG)),
            new(E("drive"), "Curve", 2f, "Quadratic"),
            new(E("drive"), "Amount", Math.Clamp(f.Dist, 0f, 1f)),
            new(E("clip"), "PreGainDb", -Db(clip)),
            new(E("clip"), "Amount", 0f),
            new(E("clip"), "PostGainDb", Db(clip)),
            new(E("bandpass"), "Type", 2f, "Bandpass"),
            new(E("bandpass"), "Hz", f.BpfF),
            new(E("bandpass"), "Q", f.BpfQ),
            new(E("lowshelf"), "Type", 4f, "LowShelf"),
            new(E("lowshelf"), "Hz", f.LsF),
            new(E("lowshelf"), "Q", f.LsQ),
            new(E("lowshelf"), "GainDb", f.LsG),
            new(E("squelch"), "ThresholdDb", squelchThreshold),
            new(E("squelch"), "Ratio", squelchRatio),
            new(E("squelch"), "MakeupDb", squelchMakeup),
            new(E("squelch"), "AttackMs", squelchTimeMs),
            new(E("squelch"), "ReleaseMs", squelchTimeMs),
            new(E("output"), "GainDb", Db(f.PostG)),
        ];
    }

    internal static (float ThresholdDb, float Ratio, float MakeupDb, float TimeMs) Squelch(float th, float tg)
    {
        // SND_DspSquelch: k = 0 when dt >= tg, else -ln(decay) dt / tg (a one-pole on the gain).
        float timeMs = MathF.Max(tg, 0f) * 1000f / DecayTimeConstants;
        if (!(th > 0f) || !(th < 1f)) return (0f, 1f, 0f, timeMs);
        float lift = 1f + MathF.Pow(1f - th, 6f) / th;
        float makeup = Db(lift);
        float threshold = Db(th);
        // Full scale back to unity: makeup + threshold (1 - 1/R) = 0.
        float ratio = makeup < -threshold ? 1f / (1f + makeup / threshold) : 30f;
        return (threshold, Math.Clamp(ratio, 1f, 30f), makeup, timeMs);
    }

    // ===== SndRadverb (bank rows, snd_radverb_client.cpp) -> Ferrite Reverb =====
    internal readonly record struct RadverbRow(uint Id, float Smoothing, float EarlyTime, float LateTime, float EarlyGain,
        float LateGain, float ReturnGain, float EarlyLpf, float LateLpf, float InputLpf, float DampLpf, float WallReflect,
        float DryGain, float EarlySize, float LateSize, float Diffusion, float ReturnHighpass);

    // Retail fields are not physical units: *Lpf are one-pole coefficients y = y lpf + x (1 - lpf); lateTime is the loop
    // gain per pass of a network whose mean loop is 28.24 ms x lateSize; earlyTime / earlyGain / returnGain are linear gains
    // (the return is * 3); wallReflect weights the early taps; returnHighpass h gives two stages (h^2 - 1)/(1 + h^2 z^-1).
    internal static EffectParam[] RadverbParams(RadverbRow r)
    {
        static float Lowpass(float c) => c <= 0f ? 20000f : Math.Clamp(-MathF.Log(c) * RetailFrameRate / (2f * MathF.PI), 20f, 20000f);
        float time = r.LateTime <= 0f ? 0.05f : r.LateTime >= 1f ? 30f
            : Math.Clamp(-3f * (0.02824f * r.LateSize) / MathF.Log10(r.LateTime), 0.05f, 30f);
        float w = r.WallReflect - 1f;
        float e0 = 0.70710677f, e1 = MathF.Max(w * 0.35355338f + 0.70710677f, 0f),
            e2 = MathF.Max(w * 0.70710677f + 0.70710677f, 0f), e3 = MathF.Max(w * 1.0606601f + 0.70710677f, 0f);
        float early = r.EarlyGain * r.EarlyTime * MathF.Sqrt(e0 * e0 + e1 * e1 + e2 * e2 + e3 * e3) / 1.41421356f;
        float h = r.ReturnHighpass * r.ReturnHighpass;
        float highpass = 0f;
        if (h > 0f)
        {
            float x = (MathF.Sqrt(2f) * (1f - h) * (1f - h) - 1f - h * h) / (2f * h);
            highpass = x >= 1f ? 0f : MathF.Min(MathF.Acos(MathF.Max(x, -1f)) * RetailFrameRate / (2f * MathF.PI), 2000f);
        }
        return
        [
            new(Radverb, "ReverbTimeLow", time),
            new(Radverb, "ReverbTimeMid", time),
            new(Radverb, "ReverbTimeHigh", time),
            new(Radverb, "Size", Math.Clamp((0.5274f * r.LateSize - 0.3f) / 0.7f, 0f, 1f)),
            new(Radverb, "EarlySize", Math.Clamp((21.02f * r.EarlySize - 6f) / 74f, 0f, 1f)),
            new(Radverb, "Diffusion", Math.Clamp(r.Diffusion, 0f, 1f)),
            new(Radverb, "PreDelayMs", 0f),
            new(Radverb, "EarlyDb", early > 1e-4f ? Db(early) : -80f),
            new(Radverb, "LateDb", r.LateTime <= 0f ? -80f : 0f),
            new(Radverb, "WetDb", Db(3f * r.ReturnGain)),
            new(Radverb, "InputLowpassHz", Lowpass(r.InputLpf)),
            new(Radverb, "EarlyLowpassHz", Lowpass(r.EarlyLpf)),
            new(Radverb, "DampingHz", Lowpass(r.DampLpf)),
            new(Radverb, "ReturnHighpassHz", highpass),
            new(Radverb, "Mix", 1f),
        ];
    }
    // smoothing: every parameter slews with k = (1 - smoothing) / (blocks per second * 0.1), a time constant of
    // 0.1 / (1 - smoothing) s; used as the ramp of a radverb change.
    internal static float RadverbRampSeconds(float smoothing) =>
        smoothing >= 1f ? 10f : Math.Clamp(0.1f / (1f - MathF.Max(smoothing, 0f)), 0f, 10f);

    // ===== SND_SetVoiceStartInfo (snd.cpp 1892-1932): a 3D alias with a futz patch plays through the player futz =====
    // len = distMin * 2 (an alias at or below snd_futz_min logs the error and takes 1401); the fraction of baseDistance past
    // snd_futz_min over (len - snd_futz_min), clamped 0..1, through sin(f pi / 2): any positive value sets futzBlend 1.
    internal static float StartFutzBlend(uint futzPatch, float scaledDistMin, float baseDistance, float futzMin,
        out bool invalidDistMin)
    {
        invalidDistMin = false;
        if (futzPatch == 0) return 0f;
        float length = scaledDistMin;
        if (length < futzMin) invalidDistMin = true;
        if (length <= futzMin) length = 1401f;   // __real_44af2000
        float range = length - futzMin;
        float d = Math.Clamp(baseDistance - futzMin, 0f, range);
        float fraction = Math.Clamp(d / range, 0f, 1f);
        float s = MathF.Min(MathF.Sin(fraction * 1.5707964f), 1f);
        return fraction > 0f && T6SndDsp.Epsilon < s ? 1f : 0f;
    }


    // ===== the voice stage of one voice: dry bus, dry level and sends =====
    // Retail SD_MixVoice (sd_mix_client.cpp 199-240): with futzBlend > epsilon the voice is panned at full level into the
    // pfutz bus and at (1 - futzBlend) into its own bus; a bus-3 voice's own bus is pfutz. SD_BusFutz then mixes the pfutz
    // bus as (1 - b) dry + b futz with b = futz.blend * g_snd.pfutzBlend, summed into voice. Ferrite's pfutz aux is fully
    // wet and sends reach aux buses only, so the split is per voice: a voice wholly in the pfutz path (bus 3, or futzBlend 1,
    // the only value SND_SetVoiceStartInfo sets) plays dry on voice at (1 - b) and sends b to the pfutz aux. A partial
    // futzBlend (never set by retail) keeps the pfutz path's dry part on the voice's own bus. A bus-0 voice goes fully wet
    // to the reverb aux. envDry is the env-effect dry level (SND_GetDryLevel's (g_snd.effect)->drylevel).
    internal readonly record struct Stage(string Bus, float Dry, AudioSend[] Sends);
    internal static Stage VoiceStage(int retailBus, bool hdrfxCompressed, float futzBlend, float pfutzBlend, float envDry)
    {
        string bus = FerriteBus(retailBus, hdrfxCompressed);
        float vb = Math.Clamp(futzBlend, 0f, 1f);
        if (!(vb > T6SndDsp.Epsilon)) vb = 0f;
        float b = Math.Clamp(pfutzBlend, 0f, 1f);
        float dry = Math.Clamp(envDry, 0f, 1f);
        float futzShare = retailBus == BusPlayerFutz ? 1f : vb;
        float ownShare = retailBus == BusPlayerFutz ? 0f : 1f - vb;
        var sends = new List<AudioSend>(2);
        float level;
        if (retailBus == BusReverb && ownShare > 0f)
        {
            // The reverb bus is the radverb input: the voice's own share is a full send.
            sends.Add(new(Reverb, Math.Clamp(ownShare * dry, 0f, 1f)));
            ownShare = 0f;
        }
        if (ownShare <= T6SndDsp.Epsilon && futzShare > 0f)
        {
            bus = Voice;
            level = futzShare * (1f - b);
        }
        else
            level = ownShare + futzShare * (1f - b);
        float toFutz = futzShare * b * dry;
        if (toFutz > 0f)
            sends.Add(new(PlayerFutz, Math.Clamp(toFutz, 0f, 1f)));
        return new(bus, Math.Clamp(level * dry, 0f, 1f), sends.ToArray());
    }
}
