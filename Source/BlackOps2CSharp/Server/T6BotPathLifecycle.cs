using System.Numerics;

namespace T6.Game;

internal static partial class T6BotPath
{
    static float Lateral(ReadOnlySpan<byte> p, int point, Vector3 origin) => MathF.Abs(
        F(p, point * 28 + 12) * (F(p, point * 28 + 4) - origin.Y) -
        F(p, point * 28 + 16) * (F(p, point * 28) - origin.X));

    // Path_AddTrimmedAmount0079ad70: retain area from the closest original
    // segment, including points removed from the current active prefix.
    internal static void AddTrimmedAmount(Span<byte> p, Vector3 origin)
    {
        int length = S(p, Length), original = S(p, OriginalLength), index = length - 1;
        if (S(p, Negotiation) >= index) return;
        Vector3 delta = origin - V(p, (index - 1) * 28);
        float closest = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X), area = 0, closestArea = 0;
        while (true)
        {
            delta = V(p, index * 28) - origin;
            float distance = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X);
            if (distance <= closest) { closestArea = area; closest = distance; }
            if (index + 1 >= original) break;
            area += Lateral(p, index, origin) * F(p, index * 28 + 20);
            ++index;
            if (area > 32768f) break;
        }
        F(p, Amount, (F(p, (length - 2) * 28 + 20) - F(p, CurrentLength)) *
            Lateral(p, length - 2, origin) + closestArea + F(p, Amount));
    }

    internal static void SubtractTrimmedAmount(Span<byte> p, Vector3 origin)
    {
        int length = S(p, Length), original = S(p, OriginalLength);
        if (length == original) return;
        float area = (F(p, (length - 2) * 28 + 20) - F(p, CurrentLength)) * Lateral(p, length - 2, origin);
        for (int i = length - 1; i < original - 1; ++i) area += Lateral(p, i, origin) * F(p, i * 28 + 20);
        float amount = F(p, Amount) - area;
        if (!(amount - 64f >= 0f)) amount = 64f;
        F(p, Amount, amount);
    }

    static void AddBacktrackArea(Span<byte> p, float area, bool uncertain, bool fallback = false)
    {
        if (area <= 0) return;
        if ((I(p, Flags) & 2) == 0) area *= .75f;
        if (uncertain) area *= .75f;
        float amount = F(p, Amount) + area;
        // Original fallback JBE preserves unordered; ordinary completed-path
        // publication clamps unordered through its subtraction/COMISS test.
        if (fallback ? amount > 65536f : !(65536f - amount >= 0f)) amount = 65536f;
        F(p, Amount, amount);
    }

    // Path_BacktrackCompletedPath0079e550, including retained original-length
    // restoration. Ordinary bot updates disable this; refill transfer enables it.
    internal static void Backtrack(Span<byte> p, Vector3 origin)
    {
        int index = S(p, Length) - 1, negotiation = S(p, Negotiation);
        float targetArea = F(p, Amount) * BitConverter.Int32BitsToSingle(0x3e34b4b2);
        float lateral = Lateral(p, index - 1, origin), area = -lateral * F(p, CurrentLength);
        Vector3 direction = V(p, Direction), current = V(p, index * 28);
        int previous = index - 1;
        while (true)
        {
            Vector3 delta = current - origin;
            if (delta.X * delta.X + delta.Y * delta.Y > 65536f || MathF.Abs(delta.Z) > 48f) break;
            float projected = delta.Y * direction.Y + delta.X * direction.X;
            float fraction;
            if (!(projected > 0))
            {
                Vector3 prior = V(p, previous * 28) - origin;
                float priorProjection = prior.Y * direction.Y + prior.X * direction.X;
                // Original008ffc25 jumps directly to the fallback copy;
                // only the out-of-range arm008ffb0e increments this index.
                if (!(priorProjection > 0)) goto fallback;
                fraction = projected / (projected - priorProjection);
            }
            else
            {
                float segmentArea = F(p, previous * 28 + 20) * lateral;
                area += segmentArea;
                if (!(area >= targetArea))
                {
                    ++index;
                    if (index >= S(p, OriginalLength))
                    {
                        F(p, CurrentLength, PathX87Copy(F(p, previous * 28 + 20)));
                        V(p, CurrentPoint, PathX87Copy(current));
                        I(p, Flags, I(p, Flags) | 0x8000);
                        S(p, Length, S(p, OriginalLength));
                        AddBacktrackArea(p, area, false); return;
                    }
                    lateral = Lateral(p, index - 1, origin);
                    previous = index - 1;
                    current = V(p, index * 28); continue;
                }
                fraction = (area - targetArea) / segmentArea;
                area -= segmentArea;
            }
            float segment = F(p, previous * 28 + 20), travelled = segment * fraction;
            if (!(travelled >= segment))
            {
                float remaining = segment - travelled;
                F(p, CurrentLength, remaining); area += remaining * lateral;
                V(p, CurrentPoint, new(F(p, previous * 28 + 12) * travelled + current.X,
                    F(p, previous * 28 + 16) * travelled + current.Y,
                    (1f - fraction) * current.Z + F(p, previous * 28 + 8) * fraction));
                S(p, Length, index + 1);
            }
            else
            {
                if (index - 1 <= negotiation) return;
                V(p, CurrentPoint, PathX87Copy(V(p, previous * 28)));
                F(p, CurrentLength, PathX87Copy(F(p, (index - 2) * 28 + 20)));
                S(p, Length, index);
            }
            I(p, Flags, I(p, Flags) | 0x8000);
            AddBacktrackArea(p, area, false); return;
        }
        ++index;
        I(p, Flags, I(p, Flags) | 0x20);
    fallback:
        V(p, CurrentPoint, PathX87Copy(V(p, previous * 28)));
        F(p, CurrentLength, negotiation + 1 < index ? F(p, (index - 2) * 28 + 20) : 0f);
        S(p, Length, index);
        if ((I(p, Flags) & 0x4000) == 0)
            AddBacktrackArea(p, F(p, previous * 28 + 20) * lateral + area, (I(p, Flags) & 0x20) != 0, fallback: true);
    }

    // Path_TransferLookahead0079b1e0 decides whether to trim transferred area.
    // The game owns the actual SetLookaheadToStart/UpdateLookahead calls.
    internal static (bool Crossing, bool Trim, float ClosestArea) TransferDecision(ReadOnlySpan<byte> p, Vector3 origin)
    {
        if (F(p, Distance) == 0) return (false, false, 0);
        Vector3 direction = V(p, Direction), delta = V(p, CurrentPoint) - origin;
        float distance = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X);
        float inverse = 1f / (distance > 0 ? distance : 1f);
        float x = delta.X * inverse, y = delta.Y * inverse;
        float closestDot = y * direction.Y + direction.X * x;
        float lastCross = (y * direction.X - direction.Y * x) * distance;
        float area = 0, closestArea = 0;
        int length = S(p, Length);
        for (int i = length - 2; i >= S(p, Negotiation); --i)
        {
            delta = V(p, i * 28) - origin;
            float dx = F(p, i * 28 + 12), dy = F(p, i * 28 + 16);
            float lateral = dx * delta.Y - dy * delta.X;
            float cross = delta.Y * direction.X - delta.X * direction.Y;
            if ((dx * direction.Y - dy * direction.X) * lateral > 0 && cross * lastCross < 0)
                return (true, true, closestArea);
            area += MathF.Abs(lateral) * (i == length - 2 ? F(p, CurrentLength) : F(p, i * 28 + 20));
            if (F(p, Amount) <= area)
            {
                float remaining = -(area - F(p, Amount)) / MathF.Abs(lateral);
                float tx = dx * remaining + delta.X, ty = dy * remaining + delta.Y;
                float norm = MathF.Sqrt(ty * ty + tx * tx); inverse = 1f / (norm > 0 ? norm : 1f);
                return (false, ty * inverse * direction.Y + tx * inverse * direction.X < closestDot, closestArea);
            }
            distance = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X); inverse = 1f / (distance > 0 ? distance : 1f);
            float dot = delta.Y * inverse * direction.Y + delta.X * inverse * direction.X;
            if (closestDot <= dot) { closestArea = area; closestDot = dot; }
            lastCross = cross;
        }
        return (false, closestArea != area, closestArea);
    }
}
