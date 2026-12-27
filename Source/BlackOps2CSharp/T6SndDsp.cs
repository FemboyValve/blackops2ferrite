using System.Runtime.InteropServices;

namespace T6.Game;

// Client snd_dsp.obj. All structures retain the source layout for whole-image fixtures.
internal static unsafe class T6SndDsp
{
    internal const float Epsilon = 1.52879e-05f;
    const double DecayLevel = 0.005623413249850273;
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct Coef { internal fixed float s[5]; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct BiquadState { internal fixed float y[4]; internal fixed float x[4]; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct DynamoParam { internal int E; internal float PG, MG, TH, R, TA, TR; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct DynamoState { internal uint offset; internal float yfilter, gfilter, g, dcx, dcy; internal fixed int padding[26]; internal fixed float lookahead[512]; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct SquelchParam { internal float tg, th; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct SquelchState { internal float l, g; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct FutzParam { internal float blend, bpfF, bpfQ, lsG, lsF, lsQ, distortion, pregain, postgain, preclip, postclip; internal SquelchParam squelch; internal fixed float padding[3]; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct FutzState { internal BiquadState bpf, ls; internal SquelchState squelch; internal fixed float padding[2]; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct MasterEqParam { internal int lowE; internal float lowG, lowF, lowQ; internal int peak1E; internal float peak1G, peak1F, peak1Q; internal int peak2E; internal float peak2G, peak2F, peak2Q; internal int hiE; internal float hiG, hiF, hiQ, eqG; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct Meters { internal float p, vu, dyn1Gain, dyn1Level, dyn2Gain, dyn2Level, cf; internal uint padding; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct SourceParam { internal float frameRate, lpfAttenuation, lpfRatio; internal FutzParam futz; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct SourceState { internal float lpfy; internal FutzState futz; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct VoiceFilterParam { internal float f, g, q, t, ta, tr; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct VoiceFilterState { internal float f0, q, g, gain, gfilter, fadeTime, f; internal BiquadState filter; }
    static float Max(float a, float b) => a - b < 0 ? b : a;
    static float Min(float a, float b) => b - a < 0 ? b : a;
    static float Abs(float x) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) & 0x7fffffff);
    // Scalar SSE min/max select the second operand for unordered comparisons.
    static float SseMin(float a, float b) => a < b ? a : b;
    static float SseMax(float a, float b) => a > b ? a : b;
    static int Rounded4(uint n) => checked((int)((n + 3) & ~3u));
    internal static void Scale(uint count, float scale, float* buffer) { for (int i = 0; i < Rounded4(count); ++i) buffer[i] *= scale; }
    internal static void Scale(uint count, float scale, float* input, float* output) { for (int i = 0; i < Rounded4(count); ++i) output[i] = input[i] * scale; }
    internal static void Sum(uint count, float* input, float* output) { for (int i = 0; i < Rounded4(count); ++i) output[i] = input[i] + output[i]; }
    internal static void Square(uint count, float* input, float* output) { for (int i = 0; i < Rounded4(count); ++i) output[i] = input[i] * input[i]; }
    internal static void Fabs(uint count, float* buffer) { for (int i = 4; i < Rounded4(count); ++i) buffer[i] = SseMax(0f - buffer[i], buffer[i]); }
    internal static void Clip(uint count, float* buffer, float lo, float hi) { for (int i = 0; i < Rounded4(count); ++i) buffer[i] = SseMin(hi, buffer[i]); for (int i = 0; i < Rounded4(count); ++i) buffer[i] = SseMax(lo, buffer[i]); }
    internal static void ScaleSum(uint count, float scale, float* input, float* temp, float* output) { Scale(count, scale, input, temp); Sum(count, temp, output); }
    internal static void PanMono(uint count, uint channels, float* input, float* temp, float* output, float* pan) { for (uint c = 0; c < channels; ++c, output += count) if (pan[c] > Epsilon) ScaleSum(count, pan[c], input, temp, output); }
    internal static void PanStereo(uint count, uint channels, float* input, float* temp, float* output, float* pan) { for (uint c = 0; c < channels; ++c, output += count) { if (pan[c] > Epsilon) ScaleSum(count, pan[c], input, temp, output); if (pan[channels + c] > Epsilon) ScaleSum(count, pan[channels + c], input + count, temp, output); } }
    internal static void Interleave(uint channels, uint count, float* input, float* output) { for (uint c = 0; c < channels; ++c) for (uint i = 0; i < count; ++i) output[i * channels + c] = input[c * count + i]; }
    internal static void PolyDistortion(uint count, float amount, float* buffer, float* temp) { amount = Max(Min(amount, 1), 0); Square(count, buffer, temp); float a = amount * 1.5707964f; Scale(count, MathF.Cos(a), buffer); Scale(count, MathF.Sin(a), temp); Sum(count, temp, buffer); }
    internal static void OnePole(uint count, float* buffer, float b0, float a1, float* state) { buffer[0] = buffer[0] * b0 - *state * a1; for (uint i = 1; i < count; ++i) buffer[i] = buffer[i] * b0 - buffer[i - 1] * a1; *state = buffer[count - 1]; }
    internal static void OcclusionCoef(float attenuation, float ratio, float frameRate, out float b0, out float a1)
    {
        float att = Max(Min(attenuation, 0), -80);
        if (-1e-6 > (double)att) { float r = Max(Min(ratio, .99f), 0); float g = (float)Math.Pow(10, (double)((1 - r) * att * .1f)); float c = MathF.Cos(31415.927f / frameRate); float cg = c * g; float rad = (1 - c) * (g * 2) - (1 - c * c) * (g * g); float p = ((1 - cg) - MathF.Sqrt(rad)) / (1 - g); float g2 = (float)Math.Pow(10, (double)(r * att * .05f)); b0 = g2 * (1 - p); a1 = -p; } else { b0 = 1; a1 = 0; }
    }
    internal static void SourceMono(SourceParam* p, SourceState* s, uint count, float* buffer) { if (-Epsilon > p->lpfAttenuation) { OcclusionCoef(p->lpfAttenuation, p->lpfRatio, p->frameRate, out float b0, out float a1); OnePole(count, buffer, b0, a1, &s->lpfy); } }
    internal static void SourceStereo(SourceParam* p, SourceState* l, SourceState* r, uint count, float* left, float* right) { if (-Epsilon > p->lpfAttenuation) { OcclusionCoef(p->lpfAttenuation, p->lpfRatio, p->frameRate, out float b0, out float a1); OnePole(count, left, b0, a1, &l->lpfy); OnePole(count, right, b0, a1, &r->lpfy); } }
    internal static void Biquad(Coef* coef, BiquadState* state, uint count, float* buffer)
    {
        float b0 = coef->s[0], c0 = coef->s[1], c1 = coef->s[2], c2 = -coef->s[3], c3 = -coef->s[4];
        float x1 = state->y[0], x2 = state->y[1], y1 = state->y[2], y2 = state->y[3];
        for (uint i = 0; i < count; i += 4) for (int k = 0; k < 4; ++k) { float x = buffer[i + k]; for (int n = 0; n < k; ++n) x += 2.3283064e-10f; float h = (x2 * c1 + y2 * c3) + (x1 * c0 + y1 * c2); float y = h + x * b0; x2 = x1; x1 = x + 2.3283064e-10f; y2 = y1; y1 = y; buffer[i + k] = y; }
        state->y[0] = x1; state->y[1] = x2; state->y[2] = y1; state->y[3] = y2;
    }
    static float W(float rate, float frequency) => (float)((double)Max(frequency / rate * 2, 1e-6f) * (double)3.14159274f);
    static float A(float gain) => (float)Math.Pow(10, (double)(gain * .025f));
    internal static void LowShelf(float rate, float gain, float frequency, float q, Coef* o)
    {
        float a = A(gain), w = W(rate, frequency), alpha = MathF.Sin(w) / (q * 2), c = MathF.Cos(w), beta = MathF.Sqrt(a) * 2 * alpha;
        float am1 = a - 1, ap1 = a + 1, am1c = am1 * c, t3 = ap1 - am1c, n0 = (beta + t3) * a, n2 = (t3 - beta) * a, ap1c = ap1 * c, n1 = (am1 - ap1c) * (a * 2), t4 = am1c + ap1, inv = 1 / (t4 + beta), n4 = t4 - beta, n3 = (ap1c + am1) * -2;
        o->s[0] = inv * n0; o->s[1] = inv * n1; o->s[2] = inv * n2; o->s[3] = inv * n3; o->s[4] = inv * n4;
    }
    internal static void HighShelf(float rate, float gain, float frequency, float q, Coef* o)
    {
        float a = A(gain), w = W(rate, frequency), alpha = MathF.Sin(w) / (q * 2), c = MathF.Cos(w), am1 = a - 1, beta = MathF.Sqrt(a) * 2 * alpha, ap1 = a + 1, am1c = am1 * c, t4 = ap1 + am1c, n0 = (beta + t4) * a, n2 = (t4 - beta) * a, ap1c = ap1 * c, n1 = (ap1c + am1) * (a * -2), n3 = (am1 - ap1c) * 2, t3 = ap1 - am1c, inv = 1 / (t3 + beta), n4 = t3 - beta;
        o->s[0] = inv * n0; o->s[1] = inv * n1; o->s[2] = inv * n2; o->s[3] = inv * n3; o->s[4] = inv * n4;
    }
    internal static void Peak(float rate, float gain, float frequency, float q, Coef* o) { float a = A(gain), w = W(rate, frequency), alpha = MathF.Sin(w) / (q * 2), cm2 = MathF.Cos(w) * -2, aa = alpha * a, aoa = alpha / a, inv = 1 / (aoa + 1); o->s[0] = inv * (aa + 1); o->s[1] = inv * cm2; o->s[2] = inv * (1 - aa); o->s[3] = inv * cm2; o->s[4] = inv * (1 - aoa); }
    internal static void BandPass(float rate, float frequency, float q, Coef* o) { float w = W(rate, frequency), alpha = MathF.Sin(w) / (q * 2), neg = -alpha, a0 = alpha + 1, cm2 = MathF.Cos(w) * -2, inv = 1 / a0; o->s[0] = inv * alpha; o->s[1] = inv * 0f; o->s[2] = inv * neg; o->s[3] = inv * cm2; o->s[4] = inv * (1 - alpha); }
    internal static void Squelch(SquelchParam* p, SquelchState* s, float rate, uint count, float* b) { float dt = 1 / rate, k = dt >= p->tg ? 0 : -(((float)Math.Log(DecayLevel) * dt) / p->tg), omk = 1 - k, invTh = 1 / p->th; for (uint i = 0; i < count; ++i) { float x = b[i]; double m = Max(Abs(x), p->th), u = 1 - m, u5 = (((u * u) * u) * u) * u, gain = u * u5 * (double)invTh + 1; float g = (float)(gain * (double)k + (double)s->g * (double)omk); s->g = g; b[i] = g * x; } }
    internal static void Futz(FutzParam* p, FutzState* s, float rate, uint count, float* buffer, float* t0, float* t1)
    {
        if (Epsilon > p->blend) return; Coef coef;
        Scale(count, p->pregain, buffer, t0); PolyDistortion(count, p->distortion, t0, t1); Clip(count, t0, -p->preclip, p->preclip);
        BandPass(rate, p->bpfF, p->bpfQ, &coef); Biquad(&coef, &s->bpf, count, t0); LowShelf(rate, p->lsG, p->lsF, p->lsQ, &coef); Biquad(&coef, &s->ls, count, t0);
        Squelch(&p->squelch, &s->squelch, rate, count, t0); Scale(count, p->postgain * p->blend, t0); Scale(count, 1 - p->blend, buffer); Sum(count, t0, buffer); Clip(count, buffer, -p->postclip, p->postclip);
    }
    internal static float EnvCoef(float time, float rate) { float t = 1e-6 > (double)time ? 1e-6f : time, y = t * rate; y *= y; double root = Math.Sqrt((double)y * 4 + 1); return (float)((root - 1) / ((double)y + (double)y)); }
    internal static float DbToLinear(float db) { float v = (float)Math.Pow(10, (double)(db * .05f)); return Epsilon > v ? 0 : v; }
    internal static float LinearToDb(float linear) { if (Epsilon > linear) linear = Epsilon; return (float)(Math.Log10((double)linear) * 20); }
    internal static void Compressor(uint count, float rate, DynamoParam* p, DynamoState* s, float* buffer, float* meter)
    {
        if (p->E == 0) return; Scale(count, p->PG, buffer); float attack = EnvCoef(p->TA, rate), release = EnvCoef(p->TR, rate), thDb = LinearToDb(p->TH), invRatio = 1 / p->R, thGain = DbToLinear(invRatio * thDb - thDb), invThGain = 1 / thGain, exponent = invRatio - 1;
        float dcx = s->dcx, dcy = s->dcy; for (uint i = 0; i < count; ++i) { float x = buffer[i]; dcy = (x - dcx) + dcy * .995f; buffer[i] = dcy; dcx = x; } s->dcx = dcx; s->dcy = dcy;
        float* delayed = s->lookahead + s->offset; for (uint i = 0; i < count; ++i) delayed[i] = buffer[i]; s->offset = (uint)(unchecked((ushort)count + (ushort)s->offset) & 0x1ff);
        float gain = s->gfilter, level = s->yfilter, minGain = 1000000; Fabs(count, buffer);
        for (uint i = 0; i < count; ++i) { float over = buffer[i] - level; if (!(over >= 0)) over = 0; float next = ((over * attack + level) - level * release) + 2.3283064e-10f; if ((i & 0x1f) == 0 || next > level + Epsilon) gain = p->TH > next ? thGain : MathF.Pow(next * p->TH, exponent) * invThGain; buffer[i] = delayed[i] * gain; minGain = Min(gain, minGain); level = next; }
        s->gfilter = gain; *meter = invThGain * minGain; s->yfilter = level; Scale(count, p->MG * .5f, buffer);
    }
    internal static float VoiceLevel(uint count, float* input, float* temp) { Square(count, input, temp); float sum = 0; for (uint i = 0; i < count; ++i) sum = temp[i] + sum; return (float)((double)sum / (double)count); }
    internal static void VoiceFilter(uint count, uint rate, VoiceFilterParam* p, VoiceFilterState* s, float level, float* buffer)
    {
        float r = (float)(double)rate, dt = (float)((double)count / (double)r), smooth = dt >= .1f ? 0 : (float)Math.Log(DecayLevel) * dt * -10;
        float attack = dt >= p->ta ? 0 : -(((float)Math.Log(DecayLevel) * dt) / p->ta), release = dt >= p->tr ? 0 : -(((float)Math.Log(DecayLevel) * dt) / p->tr), key = level + 2.3283064e-10f, current = DbToLinear(s->g), keep = 1 - smooth, gainDb = LinearToDb(keep * current + p->g * smooth); s->g = gainDb;
        float frequency = p->f * smooth + s->f * keep, q = p->q * smooth + s->q * keep; s->f = frequency; s->q = q; float k = s->gfilter > key ? release : attack, gf = (1 - k) * s->gfilter + k * key; s->gfilter = gf;
        float gain = gf > p->t ? gainDb : 0; s->gain = gain; if (!(Epsilon > Abs(gain))) { Coef coef; Peak(r, gain, frequency, q, &coef); Biquad(&coef, &s->filter, count, buffer); }
    }
}
