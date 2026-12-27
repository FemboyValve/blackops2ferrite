namespace T6.Game;

// SD_DecodePitchMono 00896bf0 / SD_DecodePitchStereo 00896de0. Source ownership;
// the engine receives already processed blocks and must not resample these voices.
internal static class T6SdPitch
{
    internal const int Frames = 256, RingShorts = 8192;
    internal sealed class DecoderOutput
    {
        internal uint Head, Count, Starving, Priming;
    }
    internal sealed class Scratch
    {
        internal readonly short[] Sx = new short[512], Sy = new short[512], St = new short[512];
        internal readonly float[] U = new float[512], X = new float[512], Y = new float[512], T = new float[512];
    }

    internal static void Decode(DecoderOutput state, ReadOnlySpan<short> ring, int channels,
        float pitch, ref float fraction, Span<float> output, uint frames, Scratch scratch)
    {
        // Admission precedes mutation. These bounds are native source scratch/ring capacities.
        if (channels is not (1 or 2) || ring.Length != RingShorts || output.Length < Frames * channels ||
            frames > Frames || !float.IsFinite(pitch) || pitch <= 0 || pitch * 32768f > uint.MaxValue ||
            (uint)(long)(pitch * 32768f) == 0 || !float.IsFinite(fraction) || fraction < 0 || fraction >= 1)
            throw new ArgumentException("Invalid source pitch decoder buffers or fixed-point step.");
        int samples = Frames * channels;
        Array.Clear(scratch.Sx, 0, samples); Array.Clear(scratch.Sy, 0, samples); Array.Clear(scratch.St, 0, samples);
        uint mask = channels == 1 ? 0x1fffu : 0xfffu;
        uint count = state.Count, i0 = unchecked(state.Head - count) & mask, i1 = (i0 + 1) & mask;
        uint step = (uint)(long)(pitch * 32768f), f = (uint)(long)(fraction * 32768f);
        uint available = unchecked(count << 15) / step;
        if (available <= 4) { state.Count = 0; return; }
        if (channels == 1 && available < frames) return;
        if (channels == 2 && available <= frames) frames = available;
        for (uint n = 0; n != frames; ++n)
        {
            for (int channel = 0; channel < channels; ++channel)
            {
                int dst = channel * Frames + (int)n;
                scratch.Sx[dst] = ring[(int)i0 * channels + channel];
                scratch.Sy[dst] = ring[(int)i1 * channels + channel];
                scratch.St[dst] = unchecked((short)f);
            }
            f = unchecked(f + step); uint advance = f >> 15;
            count = unchecked(count - advance); i0 = (i0 + advance) & mask; i1 = (i1 + advance) & mask;
            f &= 0x7fff; state.Count = count;
        }
        if (state.Count <= 2 || state.Count > mask + 1) state.Count = 0;
        fraction = (float)((double)f * (double)3.0517578e-05f);
        for (int i = 0; i < samples; ++i)
        {
            scratch.X[i] = scratch.Sx[i] * 3.05185094e-05f;
            scratch.Y[i] = scratch.Sy[i] * 3.05185094e-05f;
            scratch.T[i] = scratch.St[i] * 3.05185094e-05f;
        }
        for (int i = 0; i < samples; ++i) scratch.U[i] = 1f - scratch.T[i];
        for (int i = 0; i < samples; ++i)
        {
            scratch.X[i] = scratch.U[i] * scratch.X[i];
            scratch.Y[i] = scratch.T[i] * scratch.Y[i];
        }
        for (int i = 0; i < samples; ++i) output[i] = scratch.Y[i] + scratch.X[i];
    }
}
