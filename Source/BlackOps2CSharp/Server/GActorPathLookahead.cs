using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole ZM004fcde0 dispatch. Every caller supplies its actual path_t,
    // including actor+540; no client/bot record is synthesized for actor paths.

    void Path_UpdateLookahead(uint path, Vector3 origin, int reduceLookaheadAmount,
        int trimAmount, int allowBacktrack, int allowRestore)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        // Original MinNodes2 can consume a point before path_t at length3.
        // The shared bounded span owner cannot establish those preceding bytes.
        // Reject before flag/trim/refill publication rather than skip that read.
        if (T6BotPath.I(p, T6BotPath.MinNodes) == 2 &&
            T6BotPath.S(p, T6BotPath.Length) == 3 && T6BotPath.S(p, T6BotPath.Negotiation) == 0)
            throw Trap(0x00900730, "Path_CalcLookahead: preceding point ownership for MinNodes2 length3 is not ported");
        T6BotPath.I(p, T6BotPath.Flags, T6BotPath.I(p, T6BotPath.Flags) & ~0x8020);
        int length = T6BotPath.S(p, T6BotPath.Length);
        if (T6BotPath.S(p, T6BotPath.Negotiation) == length - 1)
        {
            Path_SetLookaheadDirection(p, origin, T6BotPath.V(p, T6BotPath.CurrentPoint),
                T6BotPath.S(p, T6BotPath.Negotiation), 0);
            T6BotPath.I(p, T6BotPath.Flags, T6BotPath.I(p, T6BotPath.Flags) | 0x41);
            return;
        }
        Vector3 direction = T6BotPath.V(p, T6BotPath.Direction);
        Vector3 delta = T6BotPath.V(p, T6BotPath.CurrentPoint) - origin;
        float projection = direction.Y * delta.Y + delta.X * direction.X;
        if ((T6BotPath.I(p, T6BotPath.Flags) & 0x10000) != 0) projection += direction.Z * delta.Z;
        if (!(projection <= 0))
        {
            if (allowBacktrack != 0 && T6BotPath.F(p, T6BotPath.Amount) >= 64f)
                T6BotPath.Backtrack(p, origin);
        }
        else
        {
            if ((Path_CurrentLinkDisconnected(path) || (T6BotPath.I(p, T6BotPath.Flags) & 4) != 0 && length < 9)
                && Path_RefillPath(path, origin)) return;
            if ((T6BotPath.I(p, T6BotPath.Flags) & 2) != 0 || 16384f >= T6BotPath.F(p, T6BotPath.Amount))
                T6BotPath.Trim(p, origin);
            if (trimAmount != 0) T6BotPath.SubtractTrimmedAmount(p, origin);
        }
        Path_CalcLookahead(path, origin, reduceLookaheadAmount, allowRestore);
    }

    // Original00900730 consumes reduce; the retained restore ABI argument is
    // forwarded but00900390 never reads it in this image.
    void Path_CalcLookahead(uint path, Vector3 origin, int reduce, int restore)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        // 00900748: the amount the walk measures against (maxArea) is read before the walk. A point found on the path
        // passes that amount to 00900390 (009009ba: its fifth argument is [esp+1c], not the accumulated area), so a
        // failed prediction scales the existing amount (008ff510); only the completed walk (009009ec) passes its total.
        float maxArea = T6BotPath.F(p, T6BotPath.Amount);
        var look = T6BotPath.Calculate(p, origin);
        Path_UpdateLookaheadAmount(path, origin, look.Position, reduce, restore,
            look.Next, look.Remaining, look.Completed ? look.Area : maxArea);
        if (look.Completed)
        {
            float clamp = look.Area;
            if (!(clamp - 32768f >= 0f)) clamp = 32768f;
            if (clamp - T6BotPath.F(p, T6BotPath.Amount) >= 0f) clamp = T6BotPath.F(p, T6BotPath.Amount);
            T6BotPath.F(p, T6BotPath.Amount, clamp);
        }
    }

    // Whole original00900390 plus its actual amount leaves008ff510/008ff590.
    void Path_UpdateLookaheadAmount(uint path, Vector3 origin, Vector3 proposed, int reduce,
        int restore, int next, float remaining, float area)
    {
        Span<byte> p = mem.Bytes(path, 0x414);
        int length = T6BotPath.S(p, T6BotPath.Length), oldNext = T6BotPath.S(p, T6BotPath.Next);
        if (oldNext >= length - 1)
        {
            oldNext = length - 1;
            T6BotPath.S(p, T6BotPath.Next, oldNext);
            T6BotPath.F(p, T6BotPath.DistanceToNext, 0);
        }
        Vector3 look = proposed;
        if (reduce != 0)
        {
            Path_ReduceLookaheadAmount(p, area);
            T6BotPath.V(p, T6BotPath.LookPosition, Vector3.Zero);
        }
        else if (!Path_LookaheadPredictionTrace(path, origin, proposed))
        {
            Vector3 old = T6BotPath.V(p, T6BotPath.LookPosition), delta = origin - old;
            if ((old.X != 0 || old.Y != 0) && delta.Y * delta.Y + delta.X * delta.X > 1f) look = old;
            else T6BotPath.V(p, T6BotPath.LookPosition, Vector3.Zero);
            float segment = oldNext == length - 2 ? T6BotPath.F(p, T6BotPath.CurrentLength) : T6BotPath.F(p, oldNext * 28 + 20);
            bool retainDirection = (T6BotPath.I(p, T6BotPath.Flags) & 2) != 0 && oldNext < length && segment >= T6BotPath.F(p, T6BotPath.DistanceToNext);
            Path_ReduceLookaheadAmount(p, area);
            if (retainDirection) return;
        }
        else
        {
            for (uint component = 0; component < 12; component += 4)
            {
                uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(component == 0 ? proposed.X : component == 4 ? proposed.Y : proposed.Z));
                if ((bits & 0x7f800000) == 0x7f800000 && (bits & 0x7fffff) != 0) bits |= 0x400000;
                mem.U32(path + 0x3b4 + component) = bits;
            }
            int owner = mem.I32(path + 0x408);
            bool speciesOne = false;
            if (owner < 1022)
            {
                uint actor = mem.U32(T6GameMemory.Ent(owner) + GL.gentity_t.actor);
                speciesOne = actor != 0 && mem.I32(actor + 0xc) == 1;
            }
            float amount = T6BotPath.F(p, T6BotPath.Amount) * BitConverter.Int32BitsToSingle(speciesOne ? 0x40169696 : 0x3f969696);
            amount += BitConverter.Int32BitsToSingle(0x40cccccd);
            if (!(65536f - amount >= 0f)) amount = 65536f;
            T6BotPath.F(p, T6BotPath.Amount, amount);
            int flags = T6BotPath.I(p, T6BotPath.Flags);
            T6BotPath.I(p, T6BotPath.Flags, flags | ((flags & 2) != 0 ? 0x400 : 2));
        }
        Path_SetLookaheadDirection(p, origin, look, next, remaining);
    }

    static void Path_ReduceLookaheadAmount(Span<byte> p, float area)
    {
        int flags = T6BotPath.I(p, T6BotPath.Flags);
        float scale = (flags & 0x1000) != 0 && (flags & 2) != 0 ? .75f :
            (flags & 0x1000) == 0 && T6BotPath.S(p, 0x38c) == 1023 ? .8f : .5625f;
        float amount = area * scale;
        if (.001f > amount) amount = .001f;
        T6BotPath.F(p, T6BotPath.Amount, amount);
        T6BotPath.I(p, T6BotPath.Flags, flags & ~0x403);
    }

    static void Path_SetLookaheadDirection(Span<byte> p, Vector3 origin, Vector3 look, int next, float remaining)
    {
        Vector3 d = look - origin;
        bool flying = (T6BotPath.I(p, T6BotPath.Flags) & 0x10000) != 0;
        float squared = d.X * d.X + d.Y * d.Y;
        if (flying) squared += d.Z * d.Z;
        float distance = MathF.Sqrt(squared);
        float divisor = -distance >= 0f ? 1f : distance;
        float inverse = 1f / divisor;
        d.X *= inverse; d.Y *= inverse;
        d.Z = flying ? d.Z * inverse : distance == 0f ? 0f : d.Z / distance;
        T6BotPath.V(p, T6BotPath.Direction, d);
        T6BotPath.F(p, T6BotPath.Distance, distance);
        T6BotPath.F(p, T6BotPath.DistanceToNext, remaining);
        T6BotPath.S(p, T6BotPath.Next, next);
    }
}
