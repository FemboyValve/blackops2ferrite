using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace T6.Game;

// T6 FX math owns authored sample semantics. These values are never sent through
// Ferrite's Source particle evaluator (which has different size, atlas and orientation policy).
internal static class T6FxEvaluation
{
    internal readonly record struct FloatRange(float Base, float Amplitude)
    {
        internal float Sample(float random) => random * Amplitude + Base;
    }
    internal readonly record struct IntRange(int Base, int Amplitude)
    {
        internal int Sample(ushort random) => unchecked(((int)(unchecked((uint)random * (uint)(Amplitude + 1))) >> 16) + Base);
    }
    internal readonly record struct VectorRange(Vector3 Base, Vector3 Amplitude)
    {
        internal Vector3 Sample(Vector3 random) => new(random.X * Amplitude.X + Base.X,
            random.Y * Amplitude.Y + Base.Y, random.Z * Amplitude.Z + Base.Z);
    }
    internal readonly record struct Visual(uint Color, float RotationDelta, float RotationTotal, Vector2 Size, float Scale);
    internal readonly record struct VisualSample(Visual Base, Visual Amplitude);
    internal readonly record struct VelocityFrame(VectorRange Velocity, VectorRange TotalDelta);
    internal readonly record struct VelocitySample(VelocityFrame Local, VelocityFrame World);
    internal readonly record struct Atlas(byte Behavior, byte Index, byte Fps, byte LoopCount,
        byte ColumnBits, byte RowBits, ushort EntryCountAndIndexRange);
    internal readonly record struct TextureRect(float S, float T, float DS, float DT);
    internal readonly record struct Orientation(Vector3 Origin, Vector3 Forward, Vector3 Right, Vector3 Up)
    {
        internal static Orientation Identity => new(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        internal Vector3 Transform(Vector3 p) => new(Forward.X * p.X + Origin.X + Right.X * p.Y + Up.X * p.Z,
            Forward.Y * p.X + Origin.Y + Right.Y * p.Y + Up.Y * p.Z,
            Forward.Z * p.X + Origin.Z + Right.Z * p.Y + Up.Z * p.Z);
        internal Vector3 Rotate(Vector3 p) => new(Right.X * p.Y + Forward.X * p.X + Up.X * p.Z,
            Right.Y * p.Y + Forward.Y * p.X + Up.Y * p.Z,
            Right.Z * p.Y + Forward.Z * p.X + Up.Z * p.Z);
    }
    internal readonly record struct VisualResult(Vector2 Size, uint Color, float Rotation, float Scale,
        int SampleIndex, float SampleLerp);

    // FX_SpawnElem: the random index is not a mutable RNG stream. Integer draws
    // intentionally read the low ushort of the SAME float table record.
    internal static int Seed(ushort effectSeed, int sequence, int begin) =>
        (int)(unchecked((uint)effectSeed + (uint)(sequence & 255) * 0x128u + (uint)begin) % 0x1dfu);
    internal static int Begin(ushort effectSeed, int sequence, int played, IntRange delay)
    {
        int begin = unchecked(played + delay.Base);
        if (delay.Amplitude != 0)
        {
            int seed = (int)(unchecked((uint)sequence * 0x128u + effectSeed + (uint)begin) % 0x1dfu);
            begin = unchecked(begin + new IntRange(0, delay.Amplitude).Sample(T6FxRandom.Bits16(seed + 18)));
        }
        return begin;
    }
    internal static int Life(int seed, IntRange life, ushort maxWindStrength = 0, ushort lifespanAtMaxWind = 0, float windInterp = 0)
    {
        int result = life.Sample(T6FxRandom.Bits16(seed + 17));
        return maxWindStrength == 0 ? result : (int)((1f - windInterp) * result + lifespanAtMaxWind * windInterp);
    }
    internal static int VisualIndex(int seed, int count) => count == 1 ? 0 : (T6FxRandom.Bits16(seed + 21) * count) >> 16;
    internal static int OneShotCount(ushort effectSeed, IntRange count) => count.Sample(T6FxRandom.Bits16(effectSeed + 19));

    // FX_SetEffectRandomSeed. The caller owns retail's rand() source for visual
    // effects; gameplay-affecting graphs derive the seed from their begin time.
    internal static ushort EffectSeed(int begin, bool affectsGameplay, int crtRandom)
    {
        if (affectsGameplay)
            return (ushort)(((unchecked((uint)begin * 0x343fdu + 0x269ec3u) >> 17) * 0x1dfu) >> 15);
        int product = unchecked(crtRandom * 0x1df);
        return (ushort)(unchecked(product + (int)((uint)(product >> 31) & 0x7fff)) >> 15);
    }

    // FX_GetVelocityAtTime samples are authored normalized displacement per
    // interval. Interval count and the source millisecond-to-second multiplier
    // are deliberately retained rather than interpreted as generic speeds.
    internal static Vector3 Velocity(ReadOnlySpan<VelocitySample> samples, int intervals, uint flags,
        Orientation orientation, int seed, float life, float elapsed, Vector3 baseVelocity)
    {
        float point = (elapsed / life) * intervals;
        int index = (int)MathF.Floor(point);
        if (index < 0 || index + 1 >= samples.Length) throw new InvalidDataException("FX velocity draw sample is outside its authored table.");
        float b = (point - index) * intervals, a = intervals - b;
        var first = samples[index]; var next = samples[index + 1];
        Vector3 random = new(T6FxRandom.Float(seed), T6FxRandom.Float(seed + 1), T6FxRandom.Float(seed + 2));
        static Vector3 Blend(Vector3 first, Vector3 next, float a, float b) => new(next.X * b + first.X * a,
            next.Y * b + first.Y * a, next.Z * b + first.Z * a);
        Vector3 result = baseVelocity;
        if ((flags & 0x2000000) != 0)
        {
            var value = Blend(first.World.Velocity.Sample(random), next.World.Velocity.Sample(random), a, b);
            result = new(value.X * 1000 + result.X, value.Y * 1000 + result.Y, value.Z * 1000 + result.Z);
        }
        if ((flags & 0x1000000) != 0)
        {
            var value = orientation.Rotate(Blend(first.Local.Velocity.Sample(random), next.Local.Velocity.Sample(random), a, b));
            result = new(value.X * 1000 + result.X, value.Y * 1000 + result.Y, value.Z * 1000 + result.Z);
        }
        return result;
    }

    // FX_DrawElement_Setup / FX_InterpolateColor4b / FX_GenSpriteVerts_Internal.
    internal static VisualResult Evaluate(ReadOnlySpan<VisualSample> samples, int intervalCount, uint flags,
        int seed, float normTime, float life, FloatRange initialRotation, float distanceFade = 1,
        float occlusionVisibility = 1, FloatRange occlusionSize = default)
    {
        float point = intervalCount * normTime;
        int index = Math.Min((int)MathF.Floor(point), Math.Max(intervalCount - 1, 0));
        if (index < 0 || index >= samples.Length) throw new InvalidDataException("FX visual sample interval is outside the authored table.");
        VisualSample a = samples[index], b = samples[Math.Min(index + 1, samples.Length - 1)];
        float lerp = point - index, inverse = 1 - lerp;
        float rx = T6FxRandom.Float(seed + 26), ry = T6FxRandom.Float(seed + 27);
        float sx = (b.Amplitude.Size.X * rx + b.Base.Size.X) * lerp +
            (a.Amplitude.Size.X * rx + a.Base.Size.X) * inverse;
        float sy = (flags & 0x10000000) == 0 ? sx :
            (b.Amplitude.Size.Y * ry + b.Base.Size.Y) * lerp +
            (a.Amplitude.Size.Y * ry + a.Base.Size.Y) * inverse;
        float occlusionFade = 1;
        if ((flags & 0x8000) != 0)
        {
            float scale = occlusionSize.Sample(occlusionVisibility);
            sx *= scale; sy *= scale; occlusionFade = occlusionVisibility;
        }
        Vector4 rgba = InterpolateColor(a.Base.Color, a.Amplitude.Color, b.Base.Color, b.Amplitude.Color,
            T6FxRandom.Float(seed + 23), lerp);
        uint color = 0;
        for (int lane = 0; lane < 4; ++lane)
        {
            float c = rgba[lane];
            if (lane == 3) c = (occlusionFade * distanceFade) * c;
            color |= (uint)(int)Math.Clamp(c, 0, 255) << (lane * 8);
        }
        float rr = T6FxRandom.Float(seed + 25), halfSquare = lerp * lerp * .5f;
        float rotation = (((a.Amplitude.RotationDelta * rr + a.Base.RotationDelta) * (lerp - halfSquare) +
            a.Amplitude.RotationTotal * rr + a.Base.RotationTotal +
            (b.Amplitude.RotationDelta * rr + b.Base.RotationDelta) * halfSquare) * life) +
            initialRotation.Sample(T6FxRandom.Float(seed + 24));
        float rs = T6FxRandom.Float(seed + 28);
        float modelScale = (b.Amplitude.Scale * rs + b.Base.Scale) * lerp +
            (a.Amplitude.Scale * rs + a.Base.Scale) * inverse;
        return new(new(sx, sy), color, rotation, modelScale, index, lerp);
    }

    // FX_InterpolateColor4b actualclient0080e640. Color "amplitude" is
    // the random alternate endpoint; numeric graph amplitudes are additive.
    internal static Vector4 InterpolateColor(uint base0, uint alternate0, uint base1, uint alternate1, float random, float t)
    {
        float randomInverse = 1 - random, inverse = 1 - t;
        Vector4 result = default;
        for (int lane = 0; lane < 4; ++lane)
        {
            float c0 = (((alternate0 >> (lane * 8)) & 255) * random +
                ((base0 >> (lane * 8)) & 255) * randomInverse) * inverse;
            float c1 = (((alternate1 >> (lane * 8)) & 255) * random +
                ((base1 >> (lane * 8)) & 255) * randomInverse) * t;
            result[lane] = c0 + c1;
        }
        return result;
    }

    // FX_GetSpriteTexCoords 00549570. Entry count is a bit-mask domain, not a
    // generic rectangular atlas animation with clamped frame indices.
    internal static TextureRect TexCoords(Atlas atlas, int seed, int sequence, float elapsed, float life)
    {
        uint count = (uint)atlas.EntryCountAndIndexRange & 0x1ff;
        if (count == 1) return new(0, 0, 1, 1);
        // g_AtlasBitsInvScale has 7 entries: wider bits read past it in retail.
        if (atlas.ColumnBits > 6 || atlas.RowBits > 6)
            throw new InvalidDataException("Invalid T6 authored atlas dimensions.");
        // A count of 0 is not refused by retail: count - 1 wraps (uint), so the frame mask keeps every bit.
        int mode = atlas.Behavior & 3;
        uint range = count;
        uint frame = mode switch
        {
            0 => atlas.Index,
            1 => (uint)((T6FxRandom.Bits16(seed + 22) * count) >> 16),
            2 => (count - 1) & (uint)sequence,
            _ => 0
        };
        if (mode == 3) range = (uint)atlas.EntryCountAndIndexRange >> 9;
        // Only mode 3 divides by the range (retail #DE); elsewhere a zero range only scales the life-based advance.
        if (mode == 3 && range == 0) throw new InvalidDataException("T6 authored atlas index range is zero.");
        if ((atlas.Behavior & 4) != 0) frame = unchecked(frame + (uint)(int)((elapsed / life) * range));
        else if (atlas.Fps != 0) frame = unchecked(frame + (uint)(unchecked(atlas.Fps * (int)elapsed) / 1000));
        if (mode == 3)
        {
            if ((atlas.Behavior & 8) != 0 && (int)(atlas.LoopCount * range) <= (int)frame) frame = range - 1;
            frame = unchecked(frame + atlas.Index - (uint)((int)frame / (int)range) * range);
        }
        else if ((atlas.Behavior & 8) != 0 && (int)(atlas.LoopCount * count) <= (int)frame) frame = count - 1;
        frame &= unchecked(count - 1);
        float ds = 1f / (1 << atlas.ColumnBits), dt = 1f / (1 << atlas.RowBits);
        // g_AtlasOffsetAsFloat[128] holds 0..127: retail reads past it for a larger column or row offset (only a
        // count-0 atlas whose frame grows can get there).
        uint column = frame & (uint)((1 << atlas.ColumnBits) - 1), row = (uint)((int)frame >> atlas.ColumnBits);
        if (column >= 128 || row >= 128)
            throw new InvalidDataException($"T6 authored atlas frame {frame} reads past g_AtlasOffsetAsFloat (count {count}).");
        return new(column * ds, row * dt, ds, dt);
    }

    internal static float DistanceFade(FloatRange fadeIn, FloatRange fadeOut, Vector3 camera, Vector3 position)
    {
        if (fadeIn.Amplitude == 0 && fadeOut.Amplitude == 0) return 1;
        float dy = position.Y - camera.Y, dx = position.X - camera.X, dz = position.Z - camera.Z;
        float distance = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        static float Fade(FloatRange range, float distance)
        {
            float delta = distance - range.Base;
            return delta < 0 ? 1 : range.Amplitude > delta ? 1 - delta / range.Amplitude : 0;
        }
        float a = fadeIn.Amplitude == 0 ? 1 : Fade(fadeIn, distance);
        float b = fadeOut.Amplitude == 0 ? 1 : 1 - Fade(fadeOut, distance);
        return !(b - a >= 0) ? b : a;
    }
    internal static float OcclusionFade(int delta, float current, float target, int fadeInTime, int fadeOutTime)
    {
        delta = Math.Max(delta, 0);
        if (current < target) return fadeInTime <= 0 ? target : Math.Min(current + (float)delta / fadeInTime, target);
        if (target < current) return fadeOutTime <= 0 ? target : Math.Max(current - (float)delta / fadeOutTime, target);
        return current;
    }

    // FX_ApplyLightingFrac: source sprite RGB is half-range, including the
    // zero-lighting branch. Keep actual rsqrtps rather than replacing it with
    // sqrt(), which alters authored light-grid tinting and its zero/NaN rules.
    internal static uint ApplyLighting(uint color, byte fraction, Vector3 lightGridColor, float linearExposure)
    {
        if (fraction == 0) return (color & 0xff000000u) | ((color & 0x00fefefeu) >> 1);
        if (!Sse.IsSupported) return ApplyLightingPortable(color, fraction, lightGridColor, linearExposure);
        var over255 = Vector128.Create(BitConverter.UInt32BitsToSingle(0x3b808081));
        var original = Sse.Multiply(Vector128.Create((float)(color & 255), (float)((color >> 8) & 255),
            (float)((color >> 16) & 255), (float)(color >> 24)), over255);
        var lit = Sse.Multiply(original, original);
        lit = Sse.Multiply(lit, Vector128.Create(lightGridColor.X, lightGridColor.Y, lightGridColor.Z, 1f));
        lit = Sse.Multiply(lit, Vector128.Create(linearExposure));
        lit = Sse.Multiply(Sse.ReciprocalSqrt(lit), lit);
        lit = Sse.Add(lit, Vector128.Create(BitConverter.UInt32BitsToSingle(0x80000000)));
        if (fraction != 255)
            lit = Sse.Add(Sse.Multiply(Vector128.Create(fraction * BitConverter.UInt32BitsToSingle(0x3b808081)),
                Sse.Subtract(lit, original)), original);
        var tint = Sse.Min(Sse.Max(Sse.Multiply(Vector128.Create(.5f), lit), Vector128<float>.Zero), Vector128.Create(1f));
        uint result = color & 0xff000000u;
        for (int lane = 0; lane < 3; ++lane)
        {
            float value = tint.GetElement(lane) * 255 + .5f;
            result |= (uint)(int)Math.Clamp(value, 0, 255) << (lane * 8);
        }
        return result;
    }

    // Preserve operation order and SSE min/max's NaN-to-second-operand behavior on ARM.
    // The rounded reciprocal sqrt is portable; it does not reproduce x86 estimate bits.
    static uint ApplyLightingPortable(uint color, byte fraction, Vector3 lightGridColor, float linearExposure)
    {
        float over255 = BitConverter.UInt32BitsToSingle(0x3b808081);
        uint result = color & 0xff000000u;
        for (int lane = 0; lane < 3; ++lane)
        {
            float original = ((color >> (lane * 8)) & 255) * over255;
            float lit = original * original;
            lit *= lane == 0 ? lightGridColor.X : lane == 1 ? lightGridColor.Y : lightGridColor.Z;
            lit *= linearExposure;
            lit = (1f / MathF.Sqrt(lit)) * lit;
            lit += BitConverter.UInt32BitsToSingle(0x80000000);
            if (fraction != 255) lit = (fraction * over255) * (lit - original) + original;
            float tint = lit * .5f;
            tint = float.IsNaN(tint) ? 0 : Math.Clamp(tint, 0, 1);
            result |= (uint)(int)(tint * 255 + .5f) << (lane * 8);
        }
        return result;
    }

    // Exact source-order endpoint/cumulative integrals, FX_IntegrateVelocity
    // (t6mp008186e0). Numerical stepping through segments changes this result.
    internal static Vector3 Integrate(ReadOnlySpan<VelocitySample> samples, int intervals, uint flags,
        Orientation orientation, int seed, float life, float begin, float end, ref Vector3 local)
    {
        if (end <= begin) return orientation.Transform(local);
        if (intervals < 1 || samples.Length < intervals + 1) throw new InvalidDataException("Invalid FX velocity sample table.");
        int first = intervals == 1 ? 0 : (int)MathF.Floor(intervals * begin);
        int last = intervals == 1 ? 0 : (int)MathF.Ceiling(intervals * end) - 1;
        float a = intervals == 1 ? begin : intervals * begin - first;
        float b = intervals == 1 ? end : intervals * end - last;
        if (first < 0 || last < first || last >= intervals) throw new InvalidDataException("FX velocity integration is outside authored lifespan.");
        Vector3 random = new(T6FxRandom.Float(seed), T6FxRandom.Float(seed + 1), T6FxRandom.Float(seed + 2));
        float s0, s1, e0, e1;
        if (first == last)
        {
            e1 = (b * b - a * a) * life * .5f; e0 = (b - a) * life - e1;
            s0 = s1 = 0;
        }
        else
        {
            s0 = -(a * life); s1 = a * .5f * s0; s0 -= s1;
            e1 = b * .5f * b * life; e0 = b * life - e1;
        }
        if ((flags & 0x1000000) != 0)
            local = FrameIntegral(samples, first, last, false, random, life, s0, s1, e0, e1, local);
        Vector3 result = orientation.Transform(local);
        if ((flags & 0x2000000) != 0)
            result = FrameIntegral(samples, first, last, true, random, life, s0, s1, e0, e1, result);
        return result;
    }
    static Vector3 FrameIntegral(ReadOnlySpan<VelocitySample> samples, int first, int last, bool world,
        Vector3 random, float life, float s0, float s1, float e0, float e1, Vector3 result)
    {
        VelocityFrame a = world ? samples[first].World : samples[first].Local;
        VelocityFrame an = world ? samples[first + 1].World : samples[first + 1].Local;
        VelocityFrame b = world ? samples[last].World : samples[last].Local;
        VelocityFrame bn = world ? samples[last + 1].World : samples[last + 1].Local;
        static Vector3 Add(Vector3 p, Vector3 v, float factor) => new(v.X * factor + p.X, v.Y * factor + p.Y, v.Z * factor + p.Z);
        if (first != last) result = Add(result, b.TotalDelta.Sample(random), life);
        result = Add(result, b.Velocity.Sample(random), e0);
        result = Add(result, bn.Velocity.Sample(random), e1);
        if (first != last)
        {
            result = Add(result, a.TotalDelta.Sample(random), -life);
            result = Add(result, a.Velocity.Sample(random), s0);
            result = Add(result, an.Velocity.Sample(random), s1);
        }
        return result;
    }
}
