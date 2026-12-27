using System.Runtime.InteropServices;
using System.Buffers.Binary;

namespace T6.Game;

// SD_MixMaster 0064e680: source game bus policy. No dry or stereo bypass.
internal static unsafe class T6SdMasterMix
{
    internal const int Frames = 256, Channels = 6, BusFloats = 1536, BusCount = 9;
    internal enum Bus { Reverb, Fx, Voice, PlayerFutz, HdrFx, Ui, Music, Movie, VoiceChat }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct BusParam
    {
        internal float reverbG, fxG, voiceG, pfutzG, hdrfxG, uiG, musicG, movieG, vcsG, referenceG;
        internal int reverbE, fxE, voiceE, pfutzE, hdrfxE, uiE, musicE, movieE, hdrfxCompE, voiceEqE, voiceCompE;
    }
    [StructLayout(LayoutKind.Explicit, Size = 512, Pack = 1)] internal struct Param
    {
        [FieldOffset(0)] internal T6SdRadverb.Param radverb;
        [FieldOffset(0x70)] internal int state;
        [FieldOffset(0x74)] internal BusParam bus;
        [FieldOffset(0xc8)] internal T6SndDsp.DynamoParam dyn1;
        [FieldOffset(0xe4)] internal T6SndDsp.DynamoParam dyn2;
        [FieldOffset(0x100)] internal T6SndDsp.MasterEqParam eq;
        [FieldOffset(0x144)] internal T6SndDsp.VoiceFilterParam voiceFilter;
        [FieldOffset(0x15c)] internal T6SndDsp.FutzParam gfutz;
        [FieldOffset(0x19c)] internal T6SndDsp.FutzParam pfutz;
    }
    internal sealed class State
    {
        internal readonly byte[] Image = new byte[0x7080];
        internal readonly byte[] MeterImage = new byte[Channels * 32];
        internal State() => BinaryPrimitives.WriteUInt32LittleEndian(Image, 0x12345678);
    }
    internal static void Process(Span<float> buses, Span<float> output, Span<float> planar, ref Param param, State state)
    {
        if (buses.Length != BusCount * BusFloats || output.Length != BusFloats || planar.Length != BusFloats || state.Image.Length != 0x7080 ||
            buses.Overlaps(output) || buses.Overlaps(planar) || output.Overlaps(planar))
            throw new ArgumentException("Source master requires nine separate six-channel 256-frame planar buses and complete output buffers.");
        fixed (float* b = buses, o = output, p = planar)
        fixed (byte* s = state.Image)
        fixed (byte* m = state.MeterImage)
        fixed (Param* mp = &param)
        {
            float* temp = stackalloc float[BusFloats];
            float* levels = stackalloc float[Channels];
            Mix(b, o, p, temp, mp, s, (T6SndDsp.Meters*)m, levels);
        }
    }
    internal static void Mix(float* buses, float* output, float* planar, float* temp, Param* param, byte* state, T6SndDsp.Meters* meters, float* levels)
    {
        float* reverb = buses, fx = buses + BusFloats, voice = buses + 2 * BusFloats, pfutz = buses + 3 * BusFloats, hdr = buses + 4 * BusFloats;
        T6SndDsp.Sum(BusFloats, reverb, fx);
        BusFutz(&param->pfutz, (T6SndDsp.FutzState*)(state + 0x6e30), pfutz, temp);
        T6SndDsp.Sum(BusFloats, pfutz, voice);
        if (!(T6SndDsp.Epsilon > MathF.Abs(param->voiceFilter.g)))
            for (int c = 0; c < Channels; ++c) if (c != 3) levels[c] = T6SndDsp.VoiceLevel(Frames, voice + c * Frames, temp);
        BusVoiceFilter(&param->voiceFilter, (T6SndDsp.VoiceFilterState*)(state + 0x6980), levels, fx);
        BusVoiceFilter(&param->voiceFilter, (T6SndDsp.VoiceFilterState*)(state + 0x6ae8), levels, hdr);
        if (param->bus.voiceCompE != 0) T6SndDsp.Sum(BusFloats, voice, fx);
        if (param->bus.hdrfxCompE != 0) T6SndDsp.Sum(BusFloats, hdr, fx);
        BusCompressor(&param->dyn1, (T6SndDsp.DynamoState*)(state + 0x80), meters, fx, true);
        if (param->bus.voiceCompE == 0 && param->bus.voiceEqE != 0) T6SndDsp.Sum(BusFloats, voice, fx);
        if (param->bus.hdrfxCompE == 0) T6SndDsp.Sum(BusFloats, hdr, fx);
        BusEq(&param->eq, (T6SndDsp.BiquadState*)(state + 0x6680), fx);
        if (param->bus.voiceCompE == 0 && param->bus.voiceEqE == 0) T6SndDsp.Sum(BusFloats, voice, fx);
        BusFutz(&param->gfutz, (T6SndDsp.FutzState*)(state + 0x6c50), fx, temp);
        T6SndDsp.Sum(BusFloats, buses + 5 * BusFloats, fx);
        BusCompressor(&param->dyn2, (T6SndDsp.DynamoState*)(state + 0x3380), meters, fx, false);
        T6SndDsp.Sum(BusFloats, buses + 6 * BusFloats, fx);
        T6SndDsp.Sum(BusFloats, buses + 7 * BusFloats, fx);
        T6SndDsp.Sum(BusFloats, buses + 8 * BusFloats, fx);
        new ReadOnlySpan<float>(fx, BusFloats).CopyTo(new Span<float>(planar, BusFloats));
        T6SndDsp.Interleave(Channels, Frames, planar, output);
    }
    static void BusFutz(T6SndDsp.FutzParam* p, T6SndDsp.FutzState* s, float* b, float* temp)
    { if (!(p->blend > T6SndDsp.Epsilon)) return; for (int c = 0; c < Channels; ++c) if (c != 3) T6SndDsp.Futz(p, s + c, 48000, Frames, b + c * Frames, temp, temp + Frames); }
    static void BusVoiceFilter(T6SndDsp.VoiceFilterParam* p, T6SndDsp.VoiceFilterState* s, float* levels, float* b)
    { if (T6SndDsp.Epsilon > MathF.Abs(p->g)) return; for (int c = 0; c < Channels; ++c) if (c != 3) T6SndDsp.VoiceFilter(Frames, 48000, p, s + c, levels[c], b + c * Frames); }
    static void BusCompressor(T6SndDsp.DynamoParam* p, T6SndDsp.DynamoState* s, T6SndDsp.Meters* m, float* b, bool first)
    { if (p->E == 0) return; for (int c = 0; c < Channels; ++c) if (c != 3) T6SndDsp.Compressor(Frames, 48000, p, s + c, b + c * Frames, first ? &m[c].dyn1Gain : &m[c].dyn2Gain); }
    static void BusEq(T6SndDsp.MasterEqParam* p, T6SndDsp.BiquadState* s, float* b)
    {
        T6SndDsp.Scale(BusFloats, p->eqG, b); T6SndDsp.Coef coef;
        for (int band = 0; band < 4; ++band)
        {
            int enabled = band switch { 0 => p->lowE, 1 => p->peak1E, 2 => p->peak2E, _ => p->hiE };
            var bs = s + band * Channels;
            if (enabled == 0) { new Span<byte>(bs, Channels * sizeof(T6SndDsp.BiquadState)).Clear(); continue; }
            switch (band) { case 0: T6SndDsp.LowShelf(48000, p->lowG, p->lowF, p->lowQ, &coef); break; case 1: T6SndDsp.Peak(48000, p->peak1G, p->peak1F, p->peak1Q, &coef); break; case 2: T6SndDsp.Peak(48000, p->peak2G, p->peak2F, p->peak2Q, &coef); break; default: T6SndDsp.HighShelf(48000, p->hiG, p->hiF, p->hiQ, &coef); break; }
            for (int c = 0; c < Channels; ++c) if (c != 3) T6SndDsp.Biquad(&coef, bs + c, Frames, b + c * Frames);
        }
    }
}
