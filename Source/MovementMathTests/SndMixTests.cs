using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Game;

// The retail master mix on Ferrite's bus graph (T6SndMix.cs, T6ClientAudioEngine.Mix.cs): the alias bus mapping, the
// SND_GetLpfLevel -> voice low-pass conversion against SND_OcclusionLpfCoef, the futz chain from a SndFutz row, the
// compressor / duck / radverb conversions, the per-voice stage, the batch composition and the occlusion side rays.
static class SndMixTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"SndMixTests: {label}");
        }
        static bool Near(float a, float b, float tolerance) => MathF.Abs(a - b) <= tolerance;
        static float Param(T6SndMix.EffectParam[] list, string effect, string name)
        {
            foreach (var p in list)
                if (p.Effect == effect && p.Name == name) return p.Value;
            throw new Exception($"SndMixTests: no {effect}.{name}");
        }
        static string? Choice(T6SndMix.EffectParam[] list, string effect, string name)
        {
            foreach (var p in list)
                if (p.Effect == effect && p.Name == name) return p.Choice;
            throw new Exception($"SndMixTests: no {effect}.{name}");
        }

        // ===== alias bus: flags0 bits 11..14 -> project bus =====
        static uint Flags(int bus) => (uint)bus << 11 | 0x2u;
        Check("bus field", T6SndMix.AliasBus(Flags(4) | 0x8000_0000u | 0x400u) == 4);
        Check("bus 0 reverb plays on fx (fully wet)", T6SndMix.FerriteBus(T6SndMix.AliasBus(Flags(0)), false) == "fx");
        Check("bus 1 fx", T6SndMix.FerriteBus(1, false) == "fx");
        Check("bus 2 voice", T6SndMix.FerriteBus(2, false) == "voice");
        Check("bus 3 pfutz sums into voice", T6SndMix.FerriteBus(3, false) == "voice");
        Check("bus 4 hdrfx after dyn1", T6SndMix.FerriteBus(4, false) == "hdrfx_post");
        Check("bus 4 hdrfx compressed", T6SndMix.FerriteBus(4, true) == "hdrfx");
        Check("bus 5 ui", T6SndMix.FerriteBus(5, false) == "ui");
        Check("bus 6 music", T6SndMix.FerriteBus(6, false) == "music");
        Check("bus 7 movie", T6SndMix.FerriteBus(7, false) == "movie");
        Check("bus 8 reference -> vcs", T6SndMix.FerriteBus(8, false) == "vcs");
        Check("bus 15 (no busScale entry) -> fx", T6SndMix.FerriteBus(15, false) == "fx");

        // ===== SND_GetLpfLevel dB -> one-pole cutoff and broadband gain (SND_OcclusionLpfCoef, ratio 0.25, 48 kHz) =====
        var open = T6SndMix.LowPass(0f);
        Check("0 dB is no filter", open.CutoffHz == 0f && open.Gain == 1f);
        Check("above -epsilon is no filter", T6SndMix.LowPass(-1e-6f).CutoffHz == 0f);
        foreach (float att in new[] { -1f, -6f, -17.5f, -35f, -60f, -80f, -120f })
        {
            var lp = T6SndMix.LowPass(att);
            // The retail formula, independently in double precision.
            double a = Math.Clamp(att, -80.0, 0.0);
            double g = Math.Pow(10, (1 - 0.25) * a * 0.1);
            double c = Math.Cos(2 * Math.PI * 5000.0 / 48000.0);
            double p = ((1 - c * g) - Math.Sqrt((1 - c) * (g * 2) - (1 - c * c) * (g * g))) / (1 - g);
            double broadband = Math.Pow(10, 0.25 * a * 0.05);
            Check($"{att} dB pole", Math.Abs(lp.Pole - p) < 2e-5);
            Check($"{att} dB broadband gain", Math.Abs(lp.Gain - broadband) < 1e-5);
            Check($"{att} dB cutoff = -ln(p) fs / 2pi", Math.Abs(lp.CutoffHz - Math.Max(-Math.Log(lp.Pole) * 48000 / (2 * Math.PI), 10)) < 0.01);
            // The one-pole at that cutoff (Ferrite's y += (1 - p)(x - y)) loses (1 - r) att dB of power at 5 kHz. Below
            // 10 Hz (about -55 dB at 5 kHz) the engine holds its minimum cutoff (AudioFilterMath.MinCutoffHz).
            double pf = Math.Exp(-2 * Math.PI * lp.CutoffHz / 48000.0);
            double power = (1 - pf) * (1 - pf) / (1 - 2 * pf * c + pf * pf);
            if (lp.CutoffHz > 10.5f)
                Check($"{att} dB magnitude match at 5 kHz", Math.Abs(10 * Math.Log10(power) - 0.75 * a) < 0.01);
            T6SndDsp.OcclusionCoef(att, 0.25f, 48000f, out float b0, out float a1);
            Check($"{att} dB b0 = gain (1 - p)", Near(b0, lp.Gain * (1f + a1), 1e-5f));
        }

        // ===== the start futz blend (SND_SetVoiceStartInfo): past snd_futz_min (1400) a futz alias plays through pfutz =====
        Check("no futz patch, no futz", T6SndMix.StartFutzBlend(0, 4000f, 3000f, 1400f, out _) == 0f);
        Check("inside futz min, no futz", T6SndMix.StartFutzBlend(7, 4000f, 1300f, 1400f, out _) == 0f);
        Check("past futz min, futz", T6SndMix.StartFutzBlend(7, 4000f, 1500f, 1400f, out bool bad) == 1f && !bad);
        Check("dist min below futz min is reported", T6SndMix.StartFutzBlend(7, 1000f, 1500f, 1400f, out bool bad2) == 1f && bad2);

        // ===== SndFutz row -> the t6_futz chain =====
        var futzBytes = new byte[64];
        void W(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(futzBytes.AsSpan(offset, 4), value);
        W(0, 1800f); W(4, 2.5f); W(8, -6f); W(12, 300f); W(16, 0.8f); W(20, 0.4f); W(24, 2f); W(28, 0.5f);
        W(32, 0.1f); W(36, 0.05f); W(40, 0.5f); W(44, 0.9f); W(48, 0.75f);
        var futzRow = new T6SndDriverCapture.Row("radio", 1u, futzBytes);
        var futz = T6SndMix.FutzRow.From(futzRow)!.Value;
        Check("futz row fields", futz.BpfF == 1800f && futz.LsG == -6f && futz.Dist == 0.4f && futz.Blend == 0.75f &&
            futz.ClipPre == 0.5f && futz.ClipPost == 0.9f && futz.Th == 0.1f && futz.Tg == 0.05f);
        var chain = T6SndMix.FutzParams("futz", futz);
        Check("drive pre gain dB", Near(Param(chain, "futz.drive", "PreGainDb"), 6.0206f, 1e-3f));
        Check("drive quadratic curve", Param(chain, "futz.drive", "Curve") == 2f && Choice(chain, "futz.drive", "Curve") == "Quadratic" && Param(chain, "futz.drive", "Amount") == 0.4f);
        Check("clip at +-clippre", Near(Param(chain, "futz.clip", "PreGainDb"), 6.0206f, 1e-3f) &&
            Near(Param(chain, "futz.clip", "PostGainDb"), -6.0206f, 1e-3f) && Param(chain, "futz.clip", "Amount") == 0f);
        Check("band-pass", Param(chain, "futz.bandpass", "Type") == 2f && Choice(chain, "futz.bandpass", "Type") == "Bandpass" && Param(chain, "futz.bandpass", "Hz") == 1800f &&
            Param(chain, "futz.bandpass", "Q") == 2.5f);
        Check("low shelf", Param(chain, "futz.lowshelf", "Type") == 4f && Choice(chain, "futz.lowshelf", "Type") == "LowShelf" && Param(chain, "futz.lowshelf", "Hz") == 300f &&
            Param(chain, "futz.lowshelf", "Q") == 0.8f && Param(chain, "futz.lowshelf", "GainDb") == -6f);
        Check("post gain", Near(Param(chain, "futz.output", "GainDb"), -6.0206f, 1e-3f));
        // Squelch end points: quiet input lifted by G0 = 1 + (1 - th)^6 / th, full scale back at unity.
        float lift = 20f * MathF.Log10(1f + MathF.Pow(0.9f, 6f) / 0.1f);
        float sqT = Param(chain, "futz.squelch", "ThresholdDb"), sqR = Param(chain, "futz.squelch", "Ratio"),
            sqM = Param(chain, "futz.squelch", "MakeupDb");
        Check("squelch lift", Near(sqM, lift, 1e-3f) && Near(sqT, -20f, 1e-3f));
        Check("squelch unity at full scale", sqR >= 30f || Near(sqM + sqT * (1f - 1f / sqR), 0f, 1e-3f));
        Check("squelch time", Near(Param(chain, "futz.squelch", "AttackMs"), 50f / 5.18075f, 1e-3f));
        Check("gfutz addresses the mix chain", T6SndMix.FutzParams("gfutz", futz)[0].Effect == "gfutz.drive");

        // ===== SND_DspCompressor -> Compressor =====
        var (off, _) = T6SndMix.Compressor("dyn1", new T6SndMix.Dynamo(0, 1, 2, 0.5f, 4, 0.01f, 0.2f));
        Check("disabled compressor is bypassed", off);
        var (on, comp) = T6SndMix.Compressor("dyn1", new T6SndMix.Dynamo(1, 2f, 2f, 0.5f, 4f, 0.01f, 0.2f));
        float thDb = 20f * MathF.Log10(0.5f);
        Check("compressor enabled", !on);
        Check("compressor threshold / ratio", Near(Param(comp, "dyn1", "ThresholdDb"), thDb, 1e-4f) && Param(comp, "dyn1", "Ratio") == 4f);
        Check("compressor pivots at 0 dBFS", Near(Param(comp, "dyn1", "MakeupDb"), -(1f - 0.25f) * thDb, 1e-4f));
        Check("compressor times", Near(Param(comp, "dyn1", "AttackMs"), 10f, 1e-4f) && Near(Param(comp, "dyn1", "ReleaseMs"), 200f, 1e-3f));
        Check("compressor without delay", Param(comp, "dyn1", "LookaheadMs") == 0f && Param(comp, "dyn1", "DcBlock") == 1f);
        Check("compressor peak detector choice", Param(comp, "dyn1", "Detector") == 0f && Choice(comp, "dyn1", "Detector") == "Peak");

        // ===== SD_BusEq -> ParametricEq named band type choices =====
        var eqParams = T6SndMix.MasterEqParams(new T6SndMix.Eq(1, 2f, 100f, 0.7f, 1, -3f, 800f, 1.2f, 0, 0f, 2000f, 1f, 1, 1.5f, 8000f, 0.7f, 1f));
        Check("master eq band choices",
            Choice(eqParams, T6SndMix.MasterEq, "Band0Type") == "LowShelf" &&
            Choice(eqParams, T6SndMix.MasterEq, "Band1Type") == "Peak" &&
            Choice(eqParams, T6SndMix.MasterEq, "Band2Type") == "Off" &&
            Choice(eqParams, T6SndMix.MasterEq, "Band3Type") == "HighShelf");

        // ===== SndSidechainDuck -> DynamicEq =====
        var (duckOff, _) = T6SndMix.VoiceDuckParams(new T6SndMix.SidechainDuck(0f, 1000f, 1f, 0.1f, 0.5f, 0.01f));
        Check("0 dB duck is bypassed", duckOff);
        var (duckOn, duck) = T6SndMix.VoiceDuckParams(new T6SndMix.SidechainDuck(-6f, 2500f, 1.4f, 0.1f, 0.5f, 0.01f));
        Check("duck on", !duckOn);
        Check("duck threshold is a power level", Near(Param(duck, "voiceduck", "ThresholdDb"), -20f, 1e-4f));
        Check("duck band", Param(duck, "voiceduck", "GainDb") == -6f && Param(duck, "voiceduck", "Hz") == 2500f &&
            Param(duck, "voiceduck", "Q") == 1.4f);

        // ===== SndRadverb -> Reverb =====
        var rv = T6SndMix.RadverbParams(new T6SndMix.RadverbRow(1, 0.5f, 0.8f, 0.8f, 1f, 1f, 1f, 0f, 0f, 0.5f, 0f, 0.5f, 0f,
            1f, 1f, 0.5f, 0f));
        Check("lpf 0 is open", Param(rv, "radverb", "EarlyLowpassHz") == 20000f && Param(rv, "radverb", "DampingHz") == 20000f);
        Check("lpf coefficient -> Hz", Near(Param(rv, "radverb", "InputLowpassHz"), -MathF.Log(0.5f) * 48000f / (2f * MathF.PI), 0.5f));
        Check("late time is an RT60", Near(Param(rv, "radverb", "ReverbTimeMid"), -3f * 0.02824f / MathF.Log10(0.8f), 1e-3f));
        Check("return gain x3", Near(Param(rv, "radverb", "WetDb"), 20f * MathF.Log10(3f), 1e-3f));
        Check("radverb ramp", Near(T6SndMix.RadverbRampSeconds(0.5f), 0.2f, 1e-5f));

        // ===== bus scales =====
        var masterBytes = new byte[204];
        for (int i = 0; i < 9; ++i) BinaryPrimitives.WriteSingleLittleEndian(masterBytes.AsSpan(124 + i * 4, 4), 0.5f + i * 0.1f);
        for (int i = 0; i < 8; ++i) BinaryPrimitives.WriteInt32LittleEndian(masterBytes.AsSpan(160 + i * 4, 4), i == 3 ? 0 : 1);
        BinaryPrimitives.WriteInt32LittleEndian(masterBytes.AsSpan(192, 4), 1);
        var master = T6SndMix.Master.From(new T6SndDriverCapture.Row("default", 2u, masterBytes))!;
        var scales = T6SndMix.BusScales(master);
        Check("bus scale = gain when enabled", Near(scales[1], 0.6f, 1e-6f) && Near(scales[6], 1.1f, 1e-6f));
        Check("bus scale 0 when disabled", scales[3] == 0f);
        Check("bus scale 8 is 1", scales[8] == 1f);
        Check("hdrfxCompE read", master.HdrFxCompE == 1);

        // ===== the per-voice stage: futz split, env dry level, reverb input =====
        var plain = T6SndMix.VoiceStage(1, false, 0f, 0.5f, 1f);
        Check("plain fx voice", plain.Bus == "fx" && plain.Dry == 1f && plain.Sends.Length == 0);
        var envDry = T6SndMix.VoiceStage(1, false, 0f, 0f, 0.25f);
        Check("env dry level scales the dry signal", envDry.Dry == 0.25f);
        var futzing = T6SndMix.VoiceStage(1, false, 1f, 0.75f, 1f);
        Check("a futzing fx voice plays dry on voice at (1 - b)", futzing.Bus == "voice" && futzing.Dry == 0.25f);
        Check("a futzing fx voice sends b to pfutz", futzing.Sends.Length == 1 && futzing.Sends[0] == new AudioSend("pfutz", 0.75f));
        var partial = T6SndMix.VoiceStage(1, false, 0.5f, 0.5f, 1f);
        Check("a partial futz keeps its own bus", partial.Bus == "fx" && partial.Dry == 0.75f && partial.Sends.Length == 1 &&
            partial.Sends[0] == new AudioSend("pfutz", 0.25f));
        var pfutzBus = T6SndMix.VoiceStage(3, false, 0f, 0.75f, 1f);
        Check("a bus-3 voice: dry part on voice, futz part sent", pfutzBus.Bus == "voice" && pfutzBus.Dry == 0.25f &&
            pfutzBus.Sends.Length == 1 && pfutzBus.Sends[0] == new AudioSend("pfutz", 0.75f));
        var reverbInput = T6SndMix.VoiceStage(0, false, 0f, 0f, 1f);
        Check("a bus-0 voice is fully wet", reverbInput.Dry == 0f && reverbInput.Sends.Length == 1 &&
            reverbInput.Sends[0] == new AudioSend("reverb", 1f));

        // ===== batch composition =====
        Check("2D stereo gains ride in the batch", T6ClientAudioEngine.GainsInBatch(true, false, 2));
        Check("emitter gains do not (SetSpatial)", !T6ClientAudioEngine.GainsInBatch(true, true, 1));
        Check("wide voice gains do not (SetGain)", !T6ClientAudioEngine.GainsInBatch(true, false, 6));
        Check("no batch, no batch gains", !T6ClientAudioEngine.GainsInBatch(false, false, 1));
        Check("2D entry: gain, pitch, low-pass, dry", T6ClientAudioEngine.BatchFields(true, true, true, true, true) ==
            (T6ClientAudioEngine.BatchGain | T6ClientAudioEngine.BatchPitch | T6ClientAudioEngine.BatchLowPass | T6ClientAudioEngine.BatchDry));
        Check("emitter entry: low-pass and dry only", T6ClientAudioEngine.BatchFields(false, true, true, true, true) ==
            (T6ClientAudioEngine.BatchLowPass | T6ClientAudioEngine.BatchDry));
        Check("nothing changed, no entry", T6ClientAudioEngine.BatchFields(true, false, false, false, false) == 0);
        var changes = T6ClientAudioEngine.SendChanges([new("pfutz", 0.5f), new("voice", 0.5f)], [new("pfutz", 0.5f), new("reverb", 1f)]);
        Check("send entries: changed sends and released ones", changes.Count == 2 && changes[0] == ("voice", 0.5f) &&
            changes[1] == ("reverb", 0f));
        Check("same sends", T6ClientAudioEngine.SameSends([new("pfutz", 0.5f)], [new("PFUTZ", 0.5f)]));

        // ===== occlusion (SND_LosOcclusionTrace / SND_Trace) with a wall across x = 50 =====
        // CG_SightTracePoint answers true when blocked (CG_SightTracePointInternal: *hitNum != 0); SND_Trace counts the
        // clear side rays, so losOcclusion 1 = blocked (SND_GetLpfLevel: -35 * level * los; SND_GetDryLevel: 1 - los).
        var cache = new T6SndOcclusion.Cache();
        var wideWall = new Wall(50f, 1000f);
        Check("open line, no occlusion", T6SndOcclusion.Trace(wideWall, ref cache, new Vector3(0, 0, 0), new Vector3(40, 0, 0)) == 0f);
        float blocked = T6SndOcclusion.Trace(wideWall, ref cache, new Vector3(0, 0, 0), new Vector3(200, 0, 0));
        Check("wall across the whole side span is fully occluded", blocked == 1f);
        // A wall whose edges are at |y| = 40: from the listener, side rays start at y = 20, 40, 60 (x 0.75 at the wall: 15, 30,
        // 45). The third is clear, so it and the two remaining steps count clear: 1 - 3 / (1 trim + 3 traced + 2) = 0.5.
        float partlyBlocked = T6SndOcclusion.Trace(new Wall(50f, 40f), ref cache, new Vector3(0, 0, 0), new Vector3(200, 0, 0));
        Check("partly blocked side span", MathF.Abs(partlyBlocked - 0.5f) < 1e-6f);
        var trimmed = new T6SndOcclusion.Cache();
        Check("a side wall closer than 0.2 of the side span is fully occluding",
            T6SndOcclusion.Trace(new SideWall(50f, 10f), ref trimmed, new Vector3(0, 0, 0), new Vector3(200, 0, 0)) == 1f);
        Check("phase: one frame in four per lane", T6SndOcclusion.Traced(4, 0, 2, 255) && !T6SndOcclusion.Traced(5, 0, 2, 255) &&
            T6SndOcclusion.Traced(5, 3, 2, 255) && !T6SndOcclusion.Traced(4, 0, 0, 255) && !T6SndOcclusion.Traced(4, 0, 2, 0));
        Check("fader moves 6 per second", Near(T6SndOcclusion.Fade(0f, 1f, 6f, 0.1f), 0.6f, 1e-6f) &&
            T6SndOcclusion.Fade(0.9f, 1f, 6f, 0.1f) == 1f);

        Console.WriteLine($"SndMixTests: {checks} checks passed");
    }

    // A wall in the plane x = X spanning |y| <= halfWidth: a segment crossing it there is blocked (true = hit, as
    // CG_SightTracePoint answers).
    sealed class Wall(float x, float halfWidth) : IT6SndSightTrace
    {
        public bool Blocked(ref int cache, Vector3 start, Vector3 end) => Blocked(ref cache, start, end, out _);
        public bool Blocked(ref int cache, Vector3 start, Vector3 end, out float fraction)
        {
            fraction = 1f;
            if ((start.X - x) * (end.X - x) > 0f || start.X == end.X) return false;
            float t = (x - start.X) / (end.X - start.X);
            float y = start.Y + (end.Y - start.Y) * t;
            if (MathF.Abs(y) > halfWidth) return false;
            fraction = t;
            cache = 1;
            return true;
        }
    }

    // The wall of Wall plus walls in the planes y = +-sideY (blocking the listener's sideways trim rays near it).
    sealed class SideWall(float x, float sideY) : IT6SndSightTrace
    {
        readonly Wall wall = new(x, 1000f);
        public bool Blocked(ref int cache, Vector3 start, Vector3 end) => Blocked(ref cache, start, end, out _);
        public bool Blocked(ref int cache, Vector3 start, Vector3 end, out float fraction)
        {
            fraction = 1f;
            foreach (float y in new[] { sideY, -sideY })
            {
                if ((start.Y - y) * (end.Y - y) > 0f || start.Y == end.Y) continue;
                fraction = (y - start.Y) / (end.Y - start.Y);
                cache = 1;
                return true;
            }
            return wall.Blocked(ref cache, start, end, out fraction);
        }
    }
}
