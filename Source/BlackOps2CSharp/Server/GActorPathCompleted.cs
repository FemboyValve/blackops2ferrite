namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole original ZM008ff640. Completed points are at the reverse path's
    // start-side tail; this adjusts counts without moving points or releasing
    // negotiation references. The caller owns current-point and refill work.
    void Path_RemoveCompletedPathPoints(uint path, int completedIndex)
    {
        short next = mem.I16(path + 0x384);
        short length = unchecked((short)(completedIndex + 2));
        if (next >= 0)
        {
            // Both original SUB and ADD are WORD operations. Preserve wrap
            // before the final signed test; a negative incoming sentinel stays.
            next = unchecked((short)(next - mem.I16(path + 0x380)));
            next = unchecked((short)(next + length));
            mem.I16(path + 0x384) = next < 0 ? (short)0 : next;
        }
        mem.I16(path + 0x380) = length;
    }
}
