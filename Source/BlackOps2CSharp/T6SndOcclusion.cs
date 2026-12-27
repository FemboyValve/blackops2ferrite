using System.Numerics;

namespace T6.Game;

// CG_SightTracePoint (cg_world.cpp 614-762) for the sound line-of-sight occlusion: true when the segment is blocked; the
// cache is the brush hint of the previous trace (in / out).
internal interface IT6SndSightTrace
{
    bool Blocked(ref int cache, Vector3 start, Vector3 end);
    // The same trace with trace_t.fraction (1 when nothing blocks).
    bool Blocked(ref int cache, Vector3 start, Vector3 end, out float fraction);
}

// The world sight trace CG_SightTracePointInternal runs: a point trace through the clip map tree with contents 0x31, no
// entities, no static models (cg_world.cpp 769-905).
// PORT-DIVERGENCE: CG_SightTracePoint splits the segment around the client script occlusion_overrides boxes
// (T6ClientScriptWorld.OcclusionOverrides); the split is not ported, the whole segment is traced.
internal sealed class T6SndWorldSightTrace(IT6ClientCollision game) : IT6SndSightTrace
{
    static readonly T6ServerGame.SightContext Context = new(0x31, StaticModels: false, Locational: false);

    internal bool Traces(IT6ClientCollision other) => ReferenceEquals(game, other);

    public bool Blocked(ref int cache, Vector3 start, Vector3 end)
    {
        Span<float> a = [start.X, start.Y, start.Z];
        Span<float> b = [end.X, end.Y, end.Z];
        cache = game.CM_SightTracePoint(cache, a, b, Context);
        return cache != 0;
    }

    public bool Blocked(ref int cache, Vector3 start, Vector3 end, out float fraction)
    {
        Span<float> a = [start.X, start.Y, start.Z];
        Span<float> b = [end.X, end.Y, end.Z];
        cache = game.CM_SightTracePoint(cache, a, b, Context, out fraction);
        return cache != 0;
    }
}

// snd_occlusion.cpp: the line-of-sight occlusion of a 3D voice, 0 (open) .. 1 (blocked).
internal static class T6SndOcclusion
{
    const float Epsilon = 1.52879e-05f;        // __real_37803e84
    const float SideDistance = 100f;           // __real_42c80000
    const float Step = 0.2f;                   // DCONSTshardShatterSizeLimitScale
    internal const float FaderRate = 6f;       // con_outputTextPad: SndVoice.losOcclusion.rate (per second)
    internal const int PhaseFrames = 4;        // SND_LosOcclusionUpdate: ((g_snd.frame + voice) & 3) == 0

    // SndVoice.traceCache[5]: centre, left, right, left trim, right trim.
    internal struct Cache
    {
        public int Centre, Left, Right, LeftTrim, RightTrim;
    }

    // SND_LosOcclusionUpdate's gather test (snd_occlusion.cpp 296-305): every 4th frame by lane, 3D aliases with an
    // occlusion level.
    internal static bool Traced(long frame, int lane, uint flags0, byte occlusionLevel) =>
        ((frame + lane) & (PhaseFrames - 1)) == 0 && (flags0 >> 1 & 1) != 0 &&
        Epsilon < occlusionLevel * BitConverter.UInt32BitsToSingle(0x3b808081);

    // ===== SND_LosOcclusionTrace (5-cache form, snd_occlusion.cpp 116-187) / SND_LosOcclusionDoTraces (13-107) =====
    internal static float Trace(IT6SndSightTrace trace, ref Cache cache, Vector3 listener, Vector3 playback)
    {
        if (!trace.Blocked(ref cache.Centre, listener, playback)) return 0f;
        Vector3 delta = listener - playback;
        float length = delta.Length();
        if (length < 1f) return 0f;
        Vector3 d = delta / length;
        int traces = 0;
        float left = SideTrace(trace, ref cache.LeftTrim, ref cache.Left, listener, playback,
            new Vector3(d.Y * SideDistance, -d.X * SideDistance, 0f), ref traces);
        if (left < Epsilon) return 0f;
        float right = SideTrace(trace, ref cache.RightTrim, ref cache.Right, listener, playback,
            new Vector3(-d.Y * SideDistance, d.X * SideDistance, -0f), ref traces);
        if (right < Epsilon) return 0f;
        return MathF.Min(left, right);
    }

    // ===== SND_Trace (snd_occlusion.cpp 462-533) =====
    // The trim ray from the listener sideways bounds how far the side rays may start; rays from listener + toRight * f
    // (f = 0.2, 0.4, ...) to the voice until one is clear, whose remaining steps then count as clear without a trace. The
    // result is the blocked share: 1 - clear / traces. A trim ray blocked before 0.2 is fully occluded.
    internal static float SideTrace(IT6SndSightTrace trace, ref int trimCache, ref int cache, Vector3 listener,
        Vector3 playback, Vector3 toRight, ref int totalTraces)
    {
        trimCache = 0;
        int traceCount = 1, clear = 0;
        float limit = 1f;
        if (trace.Blocked(ref trimCache, listener, listener + toRight, out float fraction))
        {
            limit = fraction;
            if (limit < Step) return 1f;
        }
        for (float f = Step; f <= limit && clear == 0; f += Step)
        {
            ++totalTraces;
            ++traceCount;
            if (!trace.Blocked(ref cache, listener + toRight * f, playback))
            {
                clear = 1;
                for (; f < limit; f += Step)
                {
                    ++traceCount;
                    ++clear;
                }
            }
        }
        return 1f - (float)clear / traceCount;
    }

    // SND_FaderUpdate (snd.cpp 606-641): value moves toward goal by at most rate * dt; a rate of 0 or less snaps.
    internal static float Fade(float value, float goal, float rate, float dt)
    {
        if (rate <= 0f) return goal;
        float step = rate * dt, diff = goal - value;
        return MathF.Abs(diff) <= step ? goal : value + MathF.Sign(diff) * step;
    }
}
