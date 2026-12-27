using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole original ZM005c0830. Animation-driven movement consumes the same
    // reverse path as code movement; it never generates a replacement route.
    void Path_UpdateLookahead_NonCodeMove(uint path, Vector3 previous, Vector3 current)
    {
        Path_PrepareLookahead_NonCodeMove(path, previous, current);
        Path_UpdateLookahead(path, current, 0, 0, 0, 1);
    }

    // Prefix through005c09a5; the production caller always executes the actual
    // downstream lookahead owner after this original preparation sequence.
    void Path_PrepareLookahead_NonCodeMove(uint path, Vector3 previous, Vector3 current)
    {
        float dx = current.X - previous.X, dy = current.Y - previous.Y;
        // COMISS/JBE skips both small movement and unordered inputs.
        if (dy * dy + dx * dx > 1f)
        {
            int last = mem.I16(path + 0x380) - 1;
            int negotiation = mem.I16(path + 0x386);
            int first = Math.Max(last - 3, negotiation);
            for (int index = last; index >= first; --index)
            {
                uint point = unchecked(path + (uint)(index * 28));
                float x = mem.F32(point), y = mem.F32(point + 4);
                float fromPrevious = (y - previous.Y) * dy + (x - previous.X) * dx;
                // COMISS zero,dot / JBE accepts unordered as well as >= zero.
                if (fromPrevious < 0f) continue;
                float toY = y - current.Y, toX = x - current.X;
                float toZ = mem.F32(point + 8) - current.Z;
                // Each original JA rejects only ordered greater-than.
                if (!(toY * dy + toX * dx > 0f) &&
                    !(toY * toY + toX * toX > 65536f) &&
                    !(toZ * toZ > 2304f) && index > negotiation)
                {
                    mem.U32(path + 0x3e4) = mem.U32(point);
                    Actor_CopyPathX87Scalar(point + 4, path + 0x3e8);
                    Actor_CopyPathX87Scalar(point + 8, path + 0x3ec);
                    Actor_CopyPathX87Scalar(point - 8, path + 0x3e0);
                    Path_RemoveCompletedPathPoints(path, index - 1);
                }
                break;
            }
        }
        float amount = mem.F32(path + 0x3c4);
        // JAE retains ordered nonnegative difference; NaN clamps to 1024.
        if (!(amount - 1024f >= 0f)) amount = 1024f;
        mem.F32(path + 0x3c4) = amount;
    }

    void Actor_CopyPathX87Scalar(uint source, uint destination)
    {
        uint bits = mem.U32(source);
        if ((bits & 0x7f800000) == 0x7f800000 && (bits & 0x007fffff) != 0)
            bits |= 0x00400000;
        mem.U32(destination) = bits;
    }
}
