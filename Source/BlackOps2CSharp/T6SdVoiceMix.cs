using System.Runtime.InteropServices;

namespace T6.Game;

// SD_MixVoice 00897290 and SD_DecoderRead 00897040, source game ownership.
internal static unsafe class T6SdVoiceMix
{
    [StructLayout(LayoutKind.Explicit, Size = 384, Pack = 1)] internal struct Voice
    {
        [FieldOffset(0)] internal int state; [FieldOffset(4)] internal int done;
        [FieldOffset(16)] internal long position; [FieldOffset(24)] internal float pitchFraction;
        [FieldOffset(72)] internal int eos; [FieldOffset(76)] internal uint decoderIdentity;
        [FieldOffset(80)] internal uint decoderDataIdentity; [FieldOffset(84)] internal uint head;
        [FieldOffset(88)] internal uint count; [FieldOffset(92)] internal uint starving; [FieldOffset(96)] internal uint priming;
        [FieldOffset(100)] internal T6SndDsp.SourceState left;
        [FieldOffset(184)] internal T6SndDsp.SourceState right;
        [FieldOffset(268)] internal uint channels; [FieldOffset(272)] internal int shutdownDueToStarvation;
        [FieldOffset(276)] internal uint starvedThisFrame;
    }
    [StructLayout(LayoutKind.Explicit, Size = 256, Pack = 1)] internal struct Param
    {
        [FieldOffset(8)] internal uint bus; [FieldOffset(12)] internal T6SndDsp.SourceParam dsp;
        [FieldOffset(88)] internal fixed float dryPan[12]; [FieldOffset(136)] internal fixed float wetPan[12];
        [FieldOffset(184)] internal float pitch; [FieldOffset(188)] internal int paused;
        [FieldOffset(192)] internal int startPaused; [FieldOffset(196)] internal int doPitch;
    }
    internal sealed class Scratch
    {
        internal readonly float[] Decoded = new float[512], Pan = new float[1536];
        internal readonly T6SdPitch.Scratch Pitch = new();
        internal readonly T6SdPitch.DecoderOutput Output = new();
        internal void Clear()
        {
            Array.Clear(Decoded); Array.Clear(Pan);
            Array.Clear(Pitch.Sx); Array.Clear(Pitch.Sy); Array.Clear(Pitch.St);
            Array.Clear(Pitch.U); Array.Clear(Pitch.X); Array.Clear(Pitch.Y); Array.Clear(Pitch.T);
        }
    }
    internal static bool Mix(Voice* voice, Param* param, Span<float> buses, ReadOnlySpan<short> ring, Scratch scratch)
    {
        // Validate owned storage before reading the voice. Numeric fields in a
        // free, paused or unprimed voice are not active mixer parameters.
        if (voice == null || scratch == null) throw new ArgumentNullException(voice == null ? nameof(voice) : nameof(scratch));
        if (buses.Length != 9 * 1536 || ring.Length != 8192)
            throw new ArgumentException("Invalid source mixer ring/bus capacities.");
        if (voice->state != 2 || voice->done != 0 || param == null || param->paused != 0 || param->startPaused != 0) return false;
        if (voice->position == 0 && voice->count < 512 && voice->eos == 0) return false;
        // Only an eligible voice reaches these source reads (008972eb onward).
        // Reject unsupported active values before clearing scratch or mutating
        // decoder state, source DSP state, or any bus image.
        if (voice->channels is not (1 or 2) || param->bus >= 9 || !float.IsFinite(param->pitch) || param->pitch <= 0 ||
            param->pitch * 32768f > uint.MaxValue || (uint)(long)(param->pitch * 32768f) == 0)
            throw new ArgumentException("Invalid active source mixer channels, bus or pitch.");
        scratch.Clear();
        if (!Read(voice, param->doPitch != 0, param->pitch, ring, scratch))
        { if (voice->starving > 5) voice->shutdownDueToStarvation = 1; return true; }
        voice->position = unchecked(voice->position + 256);
        fixed (float* decoded = scratch.Decoded, pan = scratch.Pan, b = buses)
        {
            if (voice->channels == 1) T6SndDsp.SourceMono(&param->dsp, &voice->left, 256, decoded);
            else T6SndDsp.SourceStereo(&param->dsp, &voice->left, &voice->right, 256, decoded, decoded + 256);
            float* bus = b + param->bus * 1536, pfutz = b + 3 * 1536;
            if (voice->channels == 1)
            {
                if (param->dsp.futz.blend > T6SndDsp.Epsilon) { T6SndDsp.PanMono(256, 6, decoded, pan, pfutz, param->dryPan); T6SndDsp.Scale(256, 1 - param->dsp.futz.blend, decoded); }
                T6SndDsp.PanMono(256, 6, decoded, pan, bus, param->dryPan); T6SndDsp.PanMono(256, 6, decoded, pan, b, param->wetPan);
            }
            else
            {
                if (param->dsp.futz.blend > T6SndDsp.Epsilon) { T6SndDsp.PanStereo(256, 6, decoded, pan, pfutz, param->dryPan); T6SndDsp.Scale(256, 1 - param->dsp.futz.blend, decoded); }
                T6SndDsp.PanStereo(256, 6, decoded, pan, bus, param->dryPan); T6SndDsp.PanStereo(256, 6, decoded, pan, b, param->wetPan);
            }
        }
        return true;
    }
    internal static bool Read(Voice* v, bool doPitch, float pitch, ReadOnlySpan<short> ring, Scratch scratch)
    {
        uint frames = 256, step = (uint)(long)(pitch * 32768f), available = unchecked(v->count << 15) / step;
        if (available >= 256) v->starving = 0;
        else { if (v->position == 0) return false; if (v->decoderIdentity != 0) { v->starvedThisFrame = 1; v->starving = unchecked(v->starving + 1); } frames = available; }
        v->priming = 0;
        if (doPitch)
        {
            var o = scratch.Output; o.Head = v->head; o.Count = v->count; o.Starving = v->starving; o.Priming = v->priming;
            float fraction = v->pitchFraction;
            T6SdPitch.Decode(o, ring, (int)v->channels, pitch, ref fraction, scratch.Decoded, frames, scratch.Pitch);
            v->count = o.Count; v->pitchFraction = fraction; return true;
        }
        v->starving = 0; uint ringFrames = 8192 / v->channels, written = 0;
        while (frames != 0)
        {
            uint offset = unchecked(v->head - v->count + ringFrames) % ringFrames, chunk = Math.Min(frames, ringFrames - offset);
            for (uint i = 0; i < chunk; ++i)
                for (uint c = 0; c < v->channels; ++c)
                    scratch.Decoded[c * 256 + written + i] = ring[(int)((offset + i) * v->channels + c)] * 3.05185094e-05f;
            written += chunk; v->count -= chunk; frames -= chunk;
        }
        return true;
    }
}
