using System.Buffers.Binary;

namespace T6.Game;

// Retail t6mp Bot_AddGoal 00597340 / Bot_GetCurrentGoal 0081d590.
// Four 0x20-byte goals at bot_t +4. Keep their native representation so path/combat code shares the same state.
internal static class T6BotGoals
{
    internal const int Count = 4, Size = 0x20, Start = 4;
    internal static int I(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b[o..]);
    internal static ushort U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);
    internal static float F(ReadOnlySpan<byte> b, int o) => BitConverter.Int32BitsToSingle(I(b, o));
    internal static void W(Span<byte> b, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(b[o..], v);
    internal static void WF(Span<byte> b, int o, float v) => W(b, o, BitConverter.SingleToInt32Bits(v));

    internal static int Find(ReadOnlySpan<byte> record, ushort notify)
    {
        for (int i = 0; i < Count; ++i)
        {
            int o = Start + i * Size;
            if (I(record, o + 0x1c) != 0 && U16(record, o + 0x18) == notify)
                return o;
        }
        return -1;
    }

    internal static int Current(ReadOnlySpan<byte> record)
    {
        int best = -1;
        for (int i = 0; i < Count; ++i)
        {
            int o = Start + i * Size;
            int priority = I(record, o + 0x1c);
            if (best < 0 ? priority != 0 : priority > I(record, best + 0x1c) ||
                priority == I(record, best + 0x1c) && I(record, o + 0x14) < I(record, best + 0x14))
                best = o;
        }
        return best;
    }

    internal static bool Add(Span<byte> record, ReadOnlySpan<float> position, uint node, float radius,
        int priority, ushort notify, int time, Action<ushort> failed)
    {
        // Matching the notify includes UNUSED slots (including notify zero), and does not refresh the age.
        int chosen = -1;
        bool update = false;
        for (int i = 0; i < Count; ++i)
        {
            int o = Start + i * Size;
            if (U16(record, o + 0x18) == notify) { chosen = o; update = true; break; }
        }
        if (chosen < 0)
            for (int i = 0; i < Count; ++i)
            {
                int o = Start + i * Size;
                if (I(record, o + 0x1c) == 0) { chosen = o; break; }
            }
        if (chosen < 0)
            for (int i = 0; i < Count; ++i)
            {
                int o = Start + i * Size;
                if (priority > I(record, o + 0x1c)) { chosen = o; break; }
            }
        if (chosen < 0) return false;
        if (!update && I(record, chosen + 0x1c) > 0 && U16(record, chosen + 0x18) != 0)
            failed(U16(record, chosen + 0x18));
        for (int a = 0; a < 3; ++a) WF(record, chosen + a * 4, position[a]);
        W(record, chosen + 0xc, unchecked((int)node));
        WF(record, chosen + 0x10, radius);
        W(record, chosen + 0x1c, priority);
        if (!update)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(record[(chosen + 0x18)..], notify);
            W(record, chosen + 0x14, time);
        }
        return true;
    }

    internal static bool At(ReadOnlySpan<byte> record, ushort notify, ReadOnlySpan<float> origin)
    {
        int o = notify == 0 ? Current(record) : Find(record, notify);
        if (o < 0) return false;
        float dx = F(record, o) - origin[0], dy = F(record, o + 4) - origin[1], dz = F(record, o + 8) - origin[2];
        float radius = F(record, o + 0x10);
        return radius * radius > (dy * dy + dx * dx) + dz * dz;
    }

    internal static void Cancel(Span<byte> record, ushort notify, Action clearPath, Action<ushort> failed)
    {
        for (int i = 0; i < Count; ++i)
        {
            int o = Start + i * Size;
            if (U16(record, o + 0x18) != notify || I(record, o + 0x1c) == 0) continue;
            if (Current(record) == o) clearPath();
            if (notify != 0) failed(notify);
            W(record, o + 0x1c, 0);
        }
    }
}
