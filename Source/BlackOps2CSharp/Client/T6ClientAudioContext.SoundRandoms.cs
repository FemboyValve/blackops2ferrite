using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ClientAudioContext
{
    internal void CreateRandom(Vector3 position, uint alias, float minSeconds, float maxSeconds,
        int time, Func<int, int, int>? random = null)
    {
        // 007bf200 writes past the allocation if scripts exceed their declared
        // count. Preserve allocation ownership and reject that undefined path.
        if (RandomPool == null || RandomCount >= RandomPool.Length / 32)
            throw new GscTrapException(0x007bf200, "sound random exceeds its allocated cgame pool");
        int index = ++RandomCount;
        Write(index, 0, unchecked((int)alias));
        Write(index, 4, BitConverter.SingleToInt32Bits(position.X));
        Write(index, 8, BitConverter.SingleToInt32Bits(position.Y));
        Write(index, 12, BitConverter.SingleToInt32Bits(position.Z));
        Write(index, 16, Milliseconds(minSeconds));
        Write(index, 20, Milliseconds(maxSeconds));
        ScheduleRandom(index, time, random ?? GscClientRandomStream.NextInt);
    }

    // The client uses fistp qword with chop, reads its low dword, then imul1000.
    // An invalid x87 integer conversion writes 0x8000000000000000 (low32=0).
    internal static int Milliseconds(float value)
    {
        double number = value;
        long whole = !double.IsFinite(number) || number < long.MinValue || number >= 9223372036854775808.0
            ? long.MinValue : (long)Math.Truncate(number);
        return unchecked((int)whole * 1000);
    }

    internal void ScheduleRandom(int index, int time, Func<int, int, int> random)
    {
        Write(index, 28, 0);
        int nextTime = unchecked(time + random(Read(index, 16), Read(index, 20)));
        Write(index, 24, nextTime);
        int head = RandomListHead;
        if (head == 0) { RandomListHead = index; return; }
        int prior = 0, current = head;
        // This is the actual 007bf160 linked-list transaction, including its
        // peculiar terminal replacement branch; do not substitute List.Sort.
        if (Read(head, 28) != 0)
        {
            do
            {
                if (Read(current, 24) > nextTime) break;
                prior = current;
                current = Read(current, 28);
            } while (Read(current, 28) != 0);
            if (prior != 0)
            {
                if (Read(current, 28) == 0) Write(current, 28, index);
                else { Write(index, 28, Read(prior, 28)); Write(prior, 28, index); }
                return;
            }
        }
        if (nextTime > Read(head, 24)) Write(head, 28, index);
        else { Write(index, 28, head); RandomListHead = index; }
    }

    internal void RunRandoms(int time, Func<int, int, int>? random = null,
        Action<uint, Vector3>? publish = null)
    {
        var due = new List<int>();
        while (RandomListHead != 0)
        {
            int item = RandomListHead;
            if (time < Read(item, 24)) break;
            // CG_PlaySound returns through its uninitialized source driver;
            // an admitted driver requires its actual shared sound publisher.
            if (unchecked(time - Read(item, 24)) < 250 && initialized())
            {
                if (publish == null)
                    throw new GscTrapException(0x007bf160, "random sound playback requires the initialized source sound consumer");
                publish(unchecked((uint)Read(item, 0)), new(
                    BitConverter.Int32BitsToSingle(Read(item, 4)),
                    BitConverter.Int32BitsToSingle(Read(item, 8)),
                    BitConverter.Int32BitsToSingle(Read(item, 12))));
            }
            RandomListHead = Read(item, 28);
            Write(item, 28, 0);
            due.Add(item);
        }
        // Reinsert only after extracting the whole due prefix. A zero delay
        // therefore does not loop forever within a single source frame.
        foreach (int item in due) ScheduleRandom(item, time, random ?? GscClientRandomStream.NextInt);
    }

    internal int RandomWord(int index, int offset) => Read(index, offset);
    int Read(int index, int offset) => BinaryPrimitives.ReadInt32LittleEndian(RandomPool!.AsSpan((index - 1) * 32 + offset));
    void Write(int index, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(RandomPool!.AsSpan((index - 1) * 32 + offset), value);
}
