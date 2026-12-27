using System.Runtime.InteropServices;

namespace T6.Game;

// Client four-line feedback delay network. Source-owned, never an engine effect.
internal static unsafe class T6SdRadverb
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct Param
    {
        internal float frameRate, smoothing, earlyTime, lateTime, earlyGain, lateGain;
        internal fixed float lateGainProx[4];
        internal float returnGain, earlyLpf, lateLpf, inputLpf, dampLpf;
        internal fixed float wallReflect[4];
        internal float dryGain, earlySize, lateSize, diffusion, angle;
        internal uint delayMatrix;
        internal float returnHighpass;
        internal fixed byte padding[8];
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct State
    {
        internal fixed float earlyCoefs[16]; internal fixed uint earlyDelays[16];
        internal fixed float lateCoefs[16]; internal fixed uint lateDelays[16];
        internal fixed float inputState[4]; internal fixed float earlyState[4];
        internal fixed float lateState[4]; internal fixed float dampState[4];
        internal fixed float hpf1[4]; internal fixed float hpf2[4];
        internal Param param;
        internal fixed uint earlyBase[16]; internal fixed uint lateBase[16];
        internal uint delayIndex, timeUsec, cacheAccesses, cacheMisses;
    }
    internal const int DelayFloats = 131072;
    static float Clamp(float x, float lo, float hi) { float upper = x - hi < 0 ? x : hi; return lo - x < 0 ? upper : lo; }
    internal static void Validate(Param* p)
    {
        p->smoothing = Clamp(p->smoothing, 0, 1); p->earlyTime = Clamp(p->earlyTime, 0, 1); p->lateTime = Clamp(p->lateTime, 0, 1);
        p->earlyGain = Clamp(p->earlyGain, 0, 4); p->lateGain = Clamp(p->lateGain, 0, 4); p->returnGain = Clamp(p->returnGain, 0, 4);
        p->earlyLpf = Clamp(p->earlyLpf, 0, 1); p->lateLpf = Clamp(p->lateLpf, 0, 1); p->inputLpf = Clamp(p->inputLpf, 0, 1); p->dampLpf = Clamp(p->dampLpf, 0, 1);
        for (int i = 0; i < 4; ++i) p->wallReflect[i] = Clamp(p->wallReflect[i], 0, 1);
        p->dryGain = Clamp(p->dryGain, 0, 1); p->earlySize = Clamp(p->earlySize, .1f, 16); p->lateSize = Clamp(p->lateSize, .1f, 16);
        p->diffusion = Clamp(p->diffusion, 0, 1); p->returnHighpass = Clamp(Clamp(p->returnHighpass, .01f, 1), .01f, 1);
    }
    internal static void FrameParam(Param* p, State* state, uint frames)
    {
        Validate(p); Param* s = &state->param; s->frameRate = p->frameRate;
        float k = (float)((1 - (double)p->smoothing) / (((double)p->frameRate / (double)frames) * (double).1f)), keep = 1 - k;
        s->earlyTime = p->earlyTime * k + s->earlyTime * keep; s->lateTime = p->lateTime * k + keep * s->lateTime;
        s->earlyGain = p->earlyGain * k + s->earlyGain * keep; s->lateGain = p->lateGain * k + keep * s->lateGain;
        s->returnHighpass = p->returnHighpass * k + keep * s->returnHighpass; s->returnGain = p->returnGain * k + keep * s->returnGain;
        s->earlyLpf = p->earlyLpf * k + s->earlyLpf * keep; s->lateLpf = p->lateLpf * k + keep * s->lateLpf;
        s->inputLpf = p->inputLpf * k + keep * s->inputLpf; s->dampLpf = p->dampLpf * k + keep * s->dampLpf;
        for (int i = 0; i < 3; ++i) s->wallReflect[i] = p->wallReflect[i] * k + keep * s->wallReflect[i];
        s->wallReflect[3] = p->wallReflect[3] * k + s->wallReflect[3] * keep;
        s->dryGain = p->dryGain * k + keep * s->dryGain; s->diffusion = p->diffusion * k + keep * s->diffusion;
        s->earlySize = p->earlySize * k + keep * s->earlySize; s->lateSize = p->lateSize * k + s->lateSize * keep; s->delayMatrix = p->delayMatrix;
        ReadOnlySpan<uint> eb = p->delayMatrix != 0 ? [587,1439,1373,643,1493,373,911,1091,1201,773,521,1637,997,1297,1579,439] : [941,149,673,277,211,797,421,577,751,349,1009,173,499,613,239,877];
        ReadOnlySpan<uint> lb = p->delayMatrix != 0 ? [293,479,0,0,1051,1237,0,0,0,0,1169,1663,0,0,113,607] : [1103,1283,0,0,1439,1619,0,0,0,0,1759,1949,0,0,751,941];
        for (int i = 0; i < 16; ++i) { state->earlyBase[i] = eb[i]; state->lateBase[i] = lb[i]; }
        float angle = s->diffusion * 1.5707964f, c = MathF.Cos(angle), sn = MathF.Sin(angle);
        ReadOnlySpan<float> late = [c,sn,0,0, sn,-c,0,0, 0,0,-c,sn, 0,0,sn,c];
        for (int i = 0; i < 16; ++i) state->lateCoefs[i] = late[i];
        float e0 = (s->wallReflect[0] - 1) * 0 + .70710677f, e1 = (s->wallReflect[1] - 1) * .35355338f + .70710677f,
            e2 = (s->wallReflect[2] - 1) * .70710677f + .70710677f, e3 = (s->wallReflect[3] - 1) * 1.0606601f + .70710677f;
        if (-e0 >= 0) e0 = 0; if (-e1 >= 0) e1 = 0; if (-e2 >= 0) e2 = 0; if (-e3 >= 0) e3 = 0;
        ReadOnlySpan<float> early = [e0,e3,e2,e1, e3,e0,e1,e2, e2,e1,e0,e3, e1,e2,e3,e0];
        for (int i = 0; i < 16; ++i) { state->earlyCoefs[i] = early[i]; state->earlyDelays[i] = (uint)(long)((double)state->earlyBase[i] * (double)p->earlySize); state->lateDelays[i] = (uint)(long)((double)state->lateBase[i] * (double)p->lateSize); }
    }
    internal static void Init(State* state, float* delay)
    {
        new Span<byte>(state, sizeof(State)).Clear(); new Span<float>(delay, DelayFloats).Clear();
        Param* s = &state->param; s->smoothing = .5f; s->diffusion = .5f; s->earlySize = 1; s->lateSize = 1; s->earlyTime = .8f; s->lateTime = .8f;
        s->earlyGain = 1; s->lateGain = 1; s->returnGain = 1; for (int i = 0; i < 4; ++i) s->wallReflect[i] = .5f; s->frameRate = 48000;
        FrameParam(s, state, 256);
    }
    static float TapDot(float* coefs, uint* delays, float* line, uint index)
    {
        float p0 = coefs[0] * line[(index + 0x8000 - delays[0]) & 0x7fff], p1 = coefs[1] * line[0x8000 + ((index + 0x8000 - delays[1]) & 0x7fff)],
            p2 = coefs[2] * line[0x10000 + ((index + 0x8000 - delays[2]) & 0x7fff)], p3 = coefs[3] * line[0x18000 + ((index + 0x8000 - delays[3]) & 0x7fff)];
        return (p1 + p3) + (p0 + p2);
    }
    internal static void Frame(Param* p, State* state, float* delay, uint frames, float* fl, float* fr, float* rl, float* rr)
    {
        FrameParam(p, state, frames); Param* s = &state->param;
        float inputKeep = 1 - s->inputLpf, lateKeep = 1 - s->lateLpf, retGain = s->returnGain * 3,
            earlyIn = (1 - s->earlyLpf) * s->earlyTime, dampIn = (1 - s->dampLpf) * s->lateTime, hp2 = s->returnHighpass * s->returnHighpass, hpMinus1 = hp2 - 1;
        uint index = state->delayIndex; float* e = stackalloc float[4]; float* l = stackalloc float[4]; float* mix = stackalloc float[4]; float* input = stackalloc float[4];
        for (uint i = 0; i < frames; ++i)
        {
            input[0] = fl[i]; input[1] = rr[i]; input[2] = fr[i]; input[3] = rl[i];
            for (int row = 0; row < 4; ++row) { e[row] = TapDot(state->earlyCoefs + row * 4, state->earlyDelays + row * 4, delay, index); l[row] = TapDot(state->lateCoefs + row * 4, state->lateDelays + row * 4, delay, index); }
            for (int j = 0; j < 4; ++j) { state->dampState[j] = state->dampState[j] * s->dampLpf + l[j] * dampIn; state->earlyState[j] = e[j] * earlyIn + state->earlyState[j] * s->earlyLpf; }
            mix[0] = (state->dampState[3] * 1 + state->dampState[2]) * .70710677f;
            mix[1] = (state->dampState[2] * -1 + state->dampState[3]) * .70710677f;
            mix[2] = (state->dampState[1] * -1 + state->dampState[0]) * .70710677f;
            mix[3] = (state->dampState[1] * 1 + state->dampState[0]) * .70710677f;
            for (int j = 0; j < 4; ++j)
            {
                state->inputState[j] = input[j] * inputKeep + state->inputState[j] * s->inputLpf;
                delay[j * 0x8000 + index] = mix[j] + state->inputState[j];
                state->lateState[j] = mix[j] * lateKeep + state->lateState[j] * s->lateLpf;
                float wet = (state->inputState[j] * s->dryGain + state->lateState[j]) + state->earlyState[j] * s->earlyGain;
                state->hpf1[j] = (wet * retGain) * hpMinus1 - state->hpf1[j] * hp2;
                state->hpf2[j] = state->hpf1[j] * hpMinus1 - state->hpf2[j] * hp2;
            }
            rl[i] = state->hpf2[0]; fr[i] = state->hpf2[1]; rr[i] = state->hpf2[2]; fl[i] = state->hpf2[3]; index = (index + 1) & 0x7fff;
        }
        state->delayIndex = index;
    }
}
