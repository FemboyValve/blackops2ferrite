using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The retail memory pool the destructible pieces use (type 2: a sorted free list inside the caller's buffer), transcribed from t6mp.exe:
//
//   create  0040f160 -> type table (00d64260 + 20 * type) -> 005ad5e0   the pool header and the one free block
//   alloc   005ce710 -> 005a5e30                                         first fit, split, the 0xdeadbeef marker
//   free    0068d100 -> 004ad630                                         insert in address order, merge with both neighbours
//
// Pool header (the first 0x28 bytes of the buffer):
//   +0 type  +4 flags (create ORs in 2; 0x10 adds a lock at +0x20 / +0x24)  +8 name  +0xc  +0x10 size  +0x14 the first free block
//   +0x18 -1  +0x1c bytes in use (starts at the header's 0x28)
// A free block: +0 the next free block (0: last), +4 its size. An allocated block: +0 0xdeadbeef, +4 its size; the pointer handed out
// is the aligned address at least 12 bytes into it, and the word before the pointer holds the block's address.
//
// Behaviours of the retail routines kept as they are (replayed against t6mp.exe by Tests/WeaponOracle/pool_oracle.py, the "pool"
// rows of `BlackOps2CSharpTests projectile-oracle`): the LAST free block is never used up (an allocation that would leave it 16 bytes
// or less fails: NULL); a freed block that lies after every free block is not put back on the list (it stays in use); a block whose
// first word is not 0xdeadbeef (freed twice) is ignored. The global critical section the routines enter (EnterCriticalSection of
// s_critSect[0x40], 00453100 / 00524a70) has no meaning in the single-threaded server.
// ============================================================================

internal static class T6PiecePool
{
    const uint Marker = 0xdeadbeef;
    const uint FirstFree = 0x14, Used = 0x1c;

    // ===== t6mp 0040f160 -> 005ad5e0: Pool_Create(pool, size, type, flags, arg5, name, arg7) =====
    internal static uint Create(XMemory z, uint pool, uint size, uint type, uint flags, uint name, uint arg7)
    {
        if (type != 2)
            throw new InvalidOperationException($"pool type {type}: only the free-list pool (type 2) is ported (t6mp 0040f160)");
        flags |= 2;                                                                             // 0040f16b
        z.W32(pool + 8, name);
        z.W32(pool + 0xc, arg7);
        z.W32(pool + 0x10, size);
        z.W32(pool, type);
        uint first = pool + 0x28;
        z.W32(pool + 4, flags);
        z.W32(pool + FirstFree, first);
        z.W32(pool + 0x18, 0xffffffff);
        z.W32(first, 0);
        z.W32(first + 4, size - 0x28);
        z.W32(pool + Used, 0x28);
        if ((flags & 0x10) != 0)
        {
            z.W32(pool + 0x20, 0);
            z.W32(pool + 0x24, 0);
        }
        return pool;
    }

    // ===== t6mp 005ce710 -> 005a5e30: Pool_Alloc(pool, size, align) =====  (NULL: no block fits)
    internal static uint Alloc(XMemory z, uint pool, int size, uint align)
    {
        if (z.U32(pool) != 2)
            throw new InvalidOperationException("pool type is not the free-list pool (t6mp 005ce710)");
        uint prev = 0;
        uint blk = z.U32(pool + FirstFree);
        uint header = 0;
        int need = 0;
        for (; blk != 0; prev = blk, blk = z.U32(blk))
        {
            header = ((align + blk + 0xb) & ~(align - 1)) - blk;                                // 005a5e70..005a5e76
            need = (int)header + size;                                                          // 005a5e78
            if (z.I32(blk + 4) >= need)                                                         // 005a5e7b
                break;
        }
        if (blk == 0)
            return 0;                                                                           // 005a5e8a
        uint next = z.U32(blk);
        uint user = header + blk;                                                               // 005a5ead
        int remainder = z.I32(blk + 4) - need;
        if (next == 0 && remainder <= 0x10)
            return 0;                                                                           // 005a5eb9: the last block is never used up
        if (remainder > 0x10)
        {
            uint split = blk + (uint)need;                                                      // 005a5ee9
            z.W32(split, next);
            z.W32(split + 4, (uint)remainder);
            z.W32(blk, split);
            z.W32(blk + 4, (uint)need);
        }
        if (prev == 0)
            z.W32(pool + FirstFree, z.U32(blk));                                                // 005a5f03
        else
            z.W32(prev, z.U32(blk));                                                            // 005a5f0a
        z.W32(blk, Marker);                                                                     // 005a5f0e
        z.W32(user - 4, blk);                                                                   // 005a5f14
        z.W32(pool + Used, z.U32(pool + Used) + z.U32(blk + 4));                                // 005a5f1b
        return user;
    }

    // ===== t6mp 0068d100 -> 004ad630: Pool_Free(pool, ptr) =====
    internal static void Free(XMemory z, uint pool, uint ptr)
    {
        if (ptr == 0)
            return;                                                                             // 004ad637
        if (z.U32(pool) != 2)
            throw new InvalidOperationException("pool type is not the free-list pool (t6mp 0068d100)");
        uint blk = z.U32(ptr - 4);                                                              // 004ad660
        uint first = z.U32(pool + FirstFree);
        if (z.U32(blk) != Marker)
            return;                                                                         // 004ad669: not an allocated block
        z.W32(pool + Used, z.U32(pool + Used) - z.U32(blk + 4));                               // 004ad694
        uint node = first, prev = 0;
        if (node == 0)
            return;                                                                             // 004ad699
        while (node <= blk)                                                                     // 004ad6a0 ja
        {
            prev = node;
            node = z.U32(node);
            if (node == 0)
                return;                                                                         // 004ad6aa: after every free block: not put back
        }
        if (prev == 0)
        {
            z.W32(blk, first);                                                                  // 004ad6ce
            z.W32(pool + FirstFree, blk);
        }
        else
        {
            z.W32(blk, node);                                                                   // 004ad6d5
            uint prevSize = z.U32(prev + 4);
            z.W32(prev, blk);
            if (prevSize + prev == blk)                                                         // 004ad6df: merge into the block before
            {
                z.W32(prev + 4, z.U32(blk + 4) + prevSize);
                z.W32(prev, z.U32(blk));
                blk = prev;
            }
        }
        uint following = z.U32(blk);                                                            // 004ad6f1
        if (following != 0)
        {
            uint size = z.U32(blk + 4);
            if (size + blk == following)                                                        // 004ad6fd: merge the block after
            {
                z.W32(blk + 4, z.U32(following + 4) + size);
                z.W32(blk, z.U32(following));
            }
        }
    }
}
