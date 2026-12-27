using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// The source path_t is reverse ordered: point0 is the goal, pointLength-1
// is nearest the owner. The graph search may run forwards; publication reverses
// that route once so trimming, segment metadata and lookahead share source indices.
internal static partial class T6BotPath
{
    internal const int Length = 0x380, OriginalLength = 0x382, Negotiation = 0x386, Next = 0x388,
        FinalGoal = 0x390, Start = 0x39c, Direction = 0x3a8, LookPosition = 0x3b4,
        Distance = 0x3c0, Amount = 0x3c4, DistanceToNext = 0x3c8, MinNodes = 0x3cc,
        Flags = 0x3d0, CurrentLength = 0x3e0, CurrentPoint = 0x3e4;
    internal static int I(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadInt32LittleEndian(p[o..]);
    internal static int S(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadInt16LittleEndian(p[o..]);
    internal static float F(ReadOnlySpan<byte> p, int o) => BitConverter.Int32BitsToSingle(I(p, o));
    internal static Vector3 V(ReadOnlySpan<byte> p, int o) => new(F(p, o), F(p, o + 4), F(p, o + 8));
    internal static void I(Span<byte> p, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(p[o..], v);
    internal static void S(Span<byte> p, int o, int v) => BinaryPrimitives.WriteInt16LittleEndian(p[o..], checked((short)v));
    internal static void F(Span<byte> p, int o, float v) => I(p, o, BitConverter.SingleToInt32Bits(v));
    internal static void V(Span<byte> p, int o, Vector3 v) { F(p, o, v.X); F(p, o + 4, v.Y); F(p, o + 8, v.Z); }
    static float Projection(Vector3 direction, Vector3 delta, bool flying)
    {
        float projection = direction.Y * delta.Y + direction.X * delta.X;
        return flying ? projection + direction.Z * delta.Z : projection;
    }

    static float PathX87Copy(float value)
    {
        uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(value));
        if ((bits & 0x7f800000) == 0x7f800000 && (bits & 0x7fffff) != 0) bits |= 0x400000;
        return BitConverter.Int32BitsToSingle(unchecked((int)bits));
    }

    static Vector3 PathX87Copy(Vector3 value) => new(PathX87Copy(value.X), PathX87Copy(value.Y), PathX87Copy(value.Z));

    // Path_TrimCompletedPath0079e270 / unchanged client00900fb0. Projection is
    // horizontal on ground paths, not a proximity sphere around elevated nav nodes.
    internal static void Trim(Span<byte> p, Vector3 origin)
    {
        int oldLength = S(p, Length), index = oldLength - 2, negotiation = S(p, Negotiation);
        bool first = true, flying = (I(p, Flags) & 0x10000) != 0;
        Vector3 direction = V(p, Direction);
        float ahead = 0;
        if (negotiation > index) return;
        while (index >= negotiation)
        {
            ahead = Projection(direction, V(p, index * 28) - origin, flying);
            if (!(ahead <= 0f)) break;
            --index;
            first = false;
        }
        if (index < negotiation) return;
        float length = first ? F(p, CurrentLength) : F(p, index * 28 + 20);
        Vector3 current = first ? V(p, CurrentPoint) : V(p, (index + 1) * 28);
        float behind = Projection(direction, current - origin, flying);
        behind -= BitConverter.Int32BitsToSingle(0x38d1b717); // retail1e-4
        // Actual client00901144..00901152 keeps this subtraction/division on x87.
        float fraction = (float)((double)behind / ((double)behind - ahead));
        float travelled = fraction * length;
        int newLength;
        if (!(travelled >= length))
        {
            V(p, CurrentPoint, new Vector3(F(p, index * 28 + 12) * travelled + current.X,
                F(p, index * 28 + 16) * travelled + current.Y,
                (F(p, index * 28 + 8) - current.Z) * fraction + current.Z));
            F(p, CurrentLength, length - travelled);
            newLength = index + 2;
        }
        else if (negotiation < index)
        {
            V(p, CurrentPoint, PathX87Copy(V(p, index * 28)));
            F(p, CurrentLength, PathX87Copy(F(p, (index - 1) * 28 + 20)));
            newLength = index + 1;
        }
        else return;
        if (S(p, 0x384) >= 0) S(p, 0x384, Math.Max(0, S(p, 0x384) - oldLength + newLength));
        S(p, Length, newLength);
    }

    // Path_CalcLookahead0079eb50. Returns the proposed point and source segment
    // index/distance; the game owns the prediction trace and retained amount update.
    internal static (Vector3 Position, int Next, float Remaining, float Area, bool Completed)
        Calculate(Span<byte> p, Vector3 origin)
    {
        int length = S(p, Length), firstIndex = length - 2, negotiation = S(p, Negotiation);
        float area = 0, maxArea = F(p, Amount);
        bool first = true;
        for (int index = firstIndex; index >= negotiation; --index)
        {
            int point = index * 28;
            float dx = F(p, point + 12), dy = F(p, point + 16);
            float lateral = MathF.Abs((F(p, point + 4) - origin.Y) * dx - dy * (F(p, point) - origin.X));
            float segmentLength = first ? F(p, CurrentLength) : F(p, point + 20);
            float nextArea = segmentLength * lateral + area;
            if (I(p, MinNodes) == 2 && index + 3 == length && index > 0)
            {
                Vector3 chord = V(p, (index - 1) * 28) - V(p, (index + 1) * 28);
                float chordLength = MathF.Sqrt(chord.Y * chord.Y + chord.X * chord.X);
                float inverse = 1f / (-chordLength >= 0f ? 1f : chordLength);
                // Original00900879/7d normalizes each chord component first.
                // COMISS threshold,dot / JA rejects only ordered-below values.
                float normalizedX = chord.X * inverse, normalizedY = chord.Y * inverse;
                if (!(0.8660254f > normalizedY * F(p, (index - 1) * 28 + 16) + normalizedX * F(p, (index - 1) * 28 + 12)) &&
                    !(BitConverter.Int32BitsToSingle(0x3e3126e9) > F(p, (index - 1) * 28 + 12) * dx + F(p, (index - 1) * 28 + 16) * dy))
                    I(p, MinNodes, 3);
            }
            if (I(p, MinNodes) + index <= firstIndex && lateral > 0f && maxArea <= nextArea)
            {
                float remaining = Math.Min((nextArea - maxArea) / lateral, segmentLength);
                Vector3 from = first ? V(p, CurrentPoint) : V(p, (index + 1) * 28);
                Vector3 to = V(p, point);
                Vector3 position = new(to.X - dx * remaining, to.Y - dy * remaining,
                    to.Z - (to.Z - from.Z) * remaining / segmentLength);
                I(p, Flags, I(p, Flags) & ~0x41);
                return (position, index, remaining, nextArea, false);
            }
            first = false;
            area = nextArea;
        }
        I(p, Flags, I(p, Flags) | 0x41);
        return (negotiation == length - 1 ? V(p, CurrentPoint) : V(p, negotiation * 28), negotiation, 0, area, true);
    }

    // Path_UpdateLookaheadAmount0079da80 bot call profile: reduce0, restore0,
    // no actor dodge. A failed trace retains an existing nontrivial lookahead;
    // it does not substitute an unobstructed point or force a horizontal direction.
    internal static void Publish(Span<byte> p, Vector3 origin, Vector3 proposed, int next,
        float remaining, float totalArea, bool completed, bool traceClear)
    {
        int length = S(p, Length), oldNext = S(p, Next);
        if (oldNext >= length - 1)
        {
            oldNext = length - 1;
            S(p, Next, oldNext);
            F(p, DistanceToNext, 0f);
        }
        Vector3 look = proposed;
        if (traceClear)
        {
            V(p, LookPosition, proposed);
            float amount = Math.Min(F(p, Amount) * BitConverter.Int32BitsToSingle(0x3f969696) +
                BitConverter.Int32BitsToSingle(0x40cccccd), 65536f);
            F(p, Amount, amount);
            I(p, Flags, I(p, Flags) | ((I(p, Flags) & 2) != 0 ? 0x400 : 2));
        }
        else
        {
            Vector3 old = V(p, LookPosition), delta = origin - old;
            if ((old.X != 0 || old.Y != 0) && delta.X * delta.X + delta.Y * delta.Y > 1f) look = old;
            else V(p, LookPosition, Vector3.Zero);
            float segment = oldNext == length - 2 ? F(p, CurrentLength) : F(p, oldNext * 28 + 20);
            bool retainDirection = (I(p, Flags) & 2) != 0 && oldNext < length && F(p, DistanceToNext) <= segment;
            float scale = (I(p, Flags) & 0x1000) == 0 && S(p, 0x38c) == 0x3ff ? 0.8f :
                (I(p, Flags) & 0x1000) != 0 && (I(p, Flags) & 2) != 0 ? 0.75f : 0.5625f;
            F(p, Amount, Math.Max(F(p, Amount) * scale, 0.001f));
            I(p, Flags, I(p, Flags) & ~0x403);
            if (retainDirection)
            {
                if (completed) F(p, Amount, Math.Min(F(p, Amount), Math.Max(totalArea, 32768f)));
                return;
            }
        }
        SetDirection(p, origin, look, next, remaining);
        if (completed) F(p, Amount, Math.Min(F(p, Amount), Math.Max(totalArea, 32768f)));
    }

    internal static void SetDirection(Span<byte> p, Vector3 origin, Vector3 look, int next, float remaining)
    {
        Vector3 direction = look - origin;
        bool flying = (I(p, Flags) & 0x10000) != 0;
        float distance = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y + (flying ? direction.Z * direction.Z : 0f));
        float inverse = 1f / (distance > 0f ? distance : 1f);
        direction.X *= inverse;
        direction.Y *= inverse;
        direction.Z = !flying && distance == 0 ? 0f : direction.Z * inverse;
        V(p, Direction, direction);
        F(p, Distance, distance);
        F(p, DistanceToNext, remaining);
        S(p, Next, next);
    }
}
