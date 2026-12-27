using System.Buffers.Binary;
using static T6.Content.Gsc.GscSys;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_memorytree: the script memory tree, a buddy allocator over 65536 nodes of 0x18 bytes (MemoryNode: prev, next,
// padding[5]) with one free tree per block size 2^0 .. 2^16 nodes (head[17]). Script strings (RefString), vectors and
// saved thread stacks live in it and are addressed by node index (Docs/T6GscVmContract.md, "Memory model"). One tree for
// both script instances (MT_Init points gScrMemTreePub.mt_buffer and gScrMemTreeGlob.nodes at the same array).
//
// Transcribed from t6mp (the retail client differs from the reference's dedicated build: its MT_GetSize / MT_AllocIndex
// report failures inline, without MT_DumpTree): MT_Init 00579780, MT_InitBits 008f1e00, MT_GetSize 008f2360,
// MT_AllocIndex 00586400, MT_Alloc 0059f9a0, MT_FreeIndex 0043f0d0, MT_AddMemoryNode 008f1e70, MT_RemoveMemoryNode
// 008f2030, MT_RemoveHeadMemoryNode 008f21e0, MT_Realloc 005f0450. Server names / addresses from the BlackOps2
// reference (cscr_memorytree.obj 007708b0 ...). t6mp globals: gScrMemTreeGlob 02c22b00 (nodes +0x00, leftBits +0x80,
// numBits +0x180, logBits +0x280, head +0x380), gScrMemTreePub.mt_buffer 02c22aa4, the head array 02c22a80, the node
// array 02c22f80.
//
// A "slot" is where a free-tree link lives: a head[size] entry or a node's prev / next word. Retail passes it as a
// ushort* (and reads MemoryNode::prev through it); the port encodes it as an int: >= 0 the byte offset of the word in
// the node array, < 0 the head entry -(size + 1).
// ============================================================================

internal sealed class GscMemoryTree
{
    public const int MEMORY_NODE_COUNT = 0x10000;
    public const int MEMORY_NODE_BITS = 16;
    public const int NODE_SIZE = 0x18;

    /// <summary>gScrMemTreeGlob.nodes = gScrMemTreePub.mt_buffer: MemoryNode[65536] (prev +0, next +2, padding +4..+0x17).</summary>
    public readonly byte[] nodes = new byte[MEMORY_NODE_COUNT * NODE_SIZE];

    /// <summary>gScrMemTreeGlob.head: the root of the free tree of blocks of 2^size nodes.</summary>
    public readonly ushort[] head = new ushort[MEMORY_NODE_BITS + 1];

    public readonly byte[] leftBits = new byte[256];
    public readonly byte[] numBits = new byte[256];
    public readonly byte[] logBits = new byte[256];

    /// <summary>Sys_IsServerThread (t6mp 004dc360: the caller is threadId[THREAD_CONTEXT_SERVER], 0287f9c8). The host
    /// says which of its threads runs the server; a failed allocation asks it (MT_GetSize / MT_AllocIndex).</summary>
    public Func<bool>? Sys_IsServerThread;

    /// <summary>The terminal script error a failed allocation raises on the server thread (t6mp 006cfd90 (0, msg):
    /// the error message, Scr_DumpScriptThreads, terminal_error, Scr_ErrorInternal). Registered by the VM.</summary>
    public Action<ScriptInstance, string>? Scr_TerminalError;

    static int Offset(int node) => node * NODE_SIZE;
    static int PrevSlot(int node) => node * NODE_SIZE;
    static int NextSlot(int node) => node * NODE_SIZE + 2;
    static int HeadSlot(int size) => -(size + 1);

    ushort Read(int slot) => slot >= 0 ? BinaryPrimitives.ReadUInt16LittleEndian(nodes.AsSpan(slot)) : head[-slot - 1];

    void Write(int slot, int value)
    {
        if (slot >= 0)
            BinaryPrimitives.WriteUInt16LittleEndian(nodes.AsSpan(slot), (ushort)value);
        else
            head[-slot - 1] = (ushort)value;
    }

    ushort Prev(int node) => Read(PrevSlot(node));
    ushort Next(int node) => Read(NextSlot(node));

    // The whole 0x18-byte MemoryNode, as the retail movq triples copy it.
    void CopyNode(int dst, int src) => Buffer.BlockCopy(nodes, Offset(src), nodes, Offset(dst), NODE_SIZE);

    /// <summary>The bytes of node <paramref name="index"/> onwards (an allocation of <paramref name="numBytes"/>).</summary>
    public Span<byte> Bytes(int index, int numBytes) => nodes.AsSpan(Offset(index), numBytes);

    // The score both tree walks compare (inlined in t6mp at every use): for m = 0x10000 - node, bits = leftBits[m & 0xff]
    // (+ leftBits[(m >> 8) & 0xff] when the low byte is 0); score = (1 << bits) + m - numBits[(m >> 8) & 0xff]
    // - numBits[m & 0xff]. (MT_GetScore in the dedicated build's symbols.)
    int Score(int node)
    {
        int m = MEMORY_NODE_COUNT - node;
        int hi = (m >> 8) & 0xff;
        int lo = m & 0xff;
        int bits = leftBits[lo];
        if (lo == 0)
            bits += leftBits[hi];
        return (1 << (bits & 0x1f)) + (m - numBits[hi] - numBits[lo]);
    }

    // ===== t6mp 008f1e00: MT_InitBits (server 00770380) =====
    public void MT_InitBits()
    {
        for (int i = 0; i < 0x100; ++i)
        {
            int count = 0;
            for (int v = i; v != 0; v >>= 1)
            {
                if ((v & 1) != 0)
                    ++count;
            }
            numBits[i] = (byte)count;

            int left = 8;
            if ((byte)i != 0)
            {
                do
                    --left;
                while ((i & ((1 << left) - 1)) != 0);
            }
            leftBits[i] = (byte)left;

            int log = 0;
            for (int v = i; v != 0; v >>= 1)
                ++log;
            logBits[i] = (byte)log;
        }
    }

    // ===== t6mp 00579780: MT_Init (server 007708b0) =====
    // mt_buffer = nodes = 02c22f80, head = 02c22a80; MT_InitBits; head[0..16] = 0; nodes[0] = {prev 0, next 0}; then
    // MT_AddMemoryNode(1 << size, size) for size 0..15: the whole tree but node 0 is free.
    public void MT_Init()
    {
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        try
        {
            MT_InitBits();
            for (int size = 0; size <= MEMORY_NODE_BITS; ++size)
                head[size] = 0;
            Write(PrevSlot(0), 0);
            Write(NextSlot(0), 0);
            uint newNode = 1;
            for (int size = 0; size < MEMORY_NODE_BITS; ++size)
            {
                MT_AddMemoryNode((int)newNode, size);
                newNode = uint.RotateLeft(newNode, 1);
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        }
    }

    // ===== t6mp 008f2360: MT_GetSize (server 007709e0) =====
    // numBytes >= 0x10000: on the server thread the terminal script error "failed memory allocation for script usage"
    // (006cfd90(0, ...)), elsewhere Com_Error(ERR_DROP, "\x15%s: failed allocation of %d bytes for script usage",
    // "MT_GetSize: max allocation exceeded", numBytes); returns 0. Else n = (numBytes + 0x17) / 0x18 - 1:
    // logBits[n] for n <= 0xff, logBits[n >> 8] + 8 above.
    public int MT_GetSize(int numBytes)
    {
        if (numBytes >= MEMORY_NODE_COUNT)
        {
            AllocationFailed("MT_GetSize: max allocation exceeded", numBytes);
            return 0;
        }
        int n = (numBytes + 0x17) / 0x18 - 1;
        if (n < 0)
            return numBits[0x100 + n];   // logBits[-1]: the byte before it, numBits[255] (numBytes 0)
        return n <= 0xff ? logBits[n] : logBits[n >> 8] + 8;
    }

    // The failure arm t6mp inlines in MT_GetSize (008f239b) and MT_AllocIndex (0058643d).
    void AllocationFailed(string funcName, int numBytes)
    {
        Func<bool> isServerThread = Sys_IsServerThread ?? throw new GscTrapException(0x004dc360,
            "Sys_IsServerThread: the host did not say which thread runs the server");
        if (isServerThread())
        {
            Action<ScriptInstance, string> terminal = Scr_TerminalError ?? throw new GscTrapException(0x006cfd90,
                "the terminal script error (the VM is not registered)");
            terminal(ScriptInstance.SCRIPTINSTANCE_SERVER, "failed memory allocation for script usage");
            return;
        }
        Com_Error(ERR_DROP, $"\x15{funcName}: failed allocation of {numBytes} bytes for script usage");
    }

    // ===== t6mp 00586400: MT_AllocIndex (server 00770a40) =====
    // (numBytes, type): the second argument is not read. The smallest free block of at least MT_GetSize(numBytes);
    // none up to size 16: the failure arm with "MT_AllocIndex" (outside the critical section), returns 0. The block is
    // taken from its free tree (MT_RemoveHeadMemoryNode) and its upper halves returned down to the requested size.
    public ushort MT_AllocIndex(int numBytes, int type)
    {
        int size = MT_GetSize(numBytes);
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        int newSize = size;
        ushort nodeNum;
        while (true)
        {
            if (newSize > MEMORY_NODE_BITS)
            {
                Sys_LeaveCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
                AllocationFailed("MT_AllocIndex", numBytes);
                return 0;
            }
            nodeNum = head[newSize];
            if (nodeNum != 0)
                break;
            ++newSize;
        }
        try
        {
            MT_RemoveHeadMemoryNode(newSize);
            uint half = uint.RotateLeft(1u, newSize);
            while (newSize != size)
            {
                --newSize;
                half = uint.RotateRight(half, 1);
                MT_AddMemoryNode((int)(half + nodeNum), newSize);
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        }
        return nodeNum;
    }

    // ===== t6mp 0059f9a0: MT_Alloc (server 00770b40) =====
    // mt_buffer + MT_AllocIndex(numBytes, type) * 0x18: the port returns the node index (Bytes() reads it).
    public ushort MT_Alloc(int numBytes, int type) => MT_AllocIndex(numBytes, type);

    // ===== t6mp 0043f0d0: MT_FreeIndex (server 00770ad0) =====
    // Merge with the free buddy while there is one (MT_RemoveMemoryNode), then add the merged block.
    public void MT_FreeIndex(int nodeNum, int numBytes)
    {
        int size = MT_GetSize(numBytes);
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        try
        {
            int lowBit = 1 << size;
            while (size != MEMORY_NODE_BITS)
            {
                if (!MT_RemoveMemoryNode(lowBit ^ nodeNum, size))
                    break;
                nodeNum &= ~lowBit;
                ++size;
                lowBit = 1 << size;
            }
            MT_AddMemoryNode(nodeNum, size);
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_MEMORY_TREE);
        }
    }

    // ===== t6mp 005f0450: MT_Realloc =====
    // True when the old allocation's block already holds the new size: MT_GetSize(oldNumBytes) >= MT_GetSize(newNumBytes).
    public bool MT_Realloc(int oldNumBytes, int newNumBytes) => MT_GetSize(oldNumBytes) >= MT_GetSize(newNumBytes);

    // ===== t6mp 008f1e70: MT_AddMemoryNode (server 007703f0) =====
    // (eax = size, newNode on the stack). Walk the free tree of this size from its head, choosing prev / next by the
    // node number against the running midpoint; where a node scores below the new one, the new node takes its place
    // and the displaced nodes are pushed down one level each (each takes the record of the node it displaces).
    public void MT_AddMemoryNode(int newNode, int size)
    {
        int slot = HeadSlot(size);
        int node = Read(slot);
        if (node != 0)
        {
            int newScore = Score(newNode);
            int level = MEMORY_NODE_COUNT;
            int nodeNum = 0;
            do
            {
                if (Score(node) < newScore)
                {
                    Write(slot, newNode);
                    CopyNode(newNode, node);
                    int cur = newNode;
                    while (node != 0)
                    {
                        level >>= 1;
                        if (node < nodeNum)
                        {
                            slot = PrevSlot(cur);
                            nodeNum -= level;
                        }
                        else
                        {
                            slot = NextSlot(cur);
                            nodeNum += level;
                        }
                        int next = Read(slot);
                        Write(slot, node);
                        CopyNode(node, next);
                        cur = node;
                        node = next;
                    }
                    return;
                }
                level >>= 1;
                if (newNode < nodeNum)
                {
                    slot = PrevSlot(node);
                    nodeNum -= level;
                }
                else
                {
                    slot = NextSlot(node);
                    nodeNum += level;
                }
                node = Read(slot);
            }
            while (node != 0);
        }
        Write(slot, newNode);
        Write(PrevSlot(newNode), 0);
        Write(NextSlot(newNode), 0);
    }

    // ===== t6mp 008f2030: MT_RemoveMemoryNode (server 00770580) =====
    // (eax = size, oldNode on the stack). Find oldNode in the free tree of this size (false when the walk reaches a
    // null link or the running midpoint equals oldNode first), then unlink it as MT_RemoveHeadMemoryNode unlinks a head.
    public bool MT_RemoveMemoryNode(int oldNode, int size)
    {
        int slot = HeadSlot(size);
        int node = Read(slot);
        int nodeNum = 0;
        int level = MEMORY_NODE_COUNT;
        while (true)
        {
            if (node == 0)
                return false;
            if (oldNode == node)
                break;
            if (oldNode == nodeNum)
                return false;
            level >>= 1;
            if (oldNode < nodeNum)
            {
                slot = PrevSlot(node);
                nodeNum -= level;
            }
            else
            {
                slot = NextSlot(node);
                nodeNum += level;
            }
            node = Read(slot);
        }
        Unlink(slot, oldNode);
        return true;
    }

    // ===== t6mp 008f21e0: MT_RemoveHeadMemoryNode (server 00770730) =====
    public void MT_RemoveHeadMemoryNode(int size)
    {
        int slot = HeadSlot(size);
        Unlink(slot, Read(slot));
    }

    // The unlink loop both removals share (t6mp 008f209d.. / 008f2210..): the record of the removed node travels down
    // (xmm0..2); at each level the parent slot takes the child that stays (the only one, or the higher-scoring of two:
    // prev unless score(prev) < score(next)), the carried record replaces that child's record, and the child's old
    // record is carried on, until the carried record has no children.
    void Unlink(int slot, int removed)
    {
        Span<byte> carried = stackalloc byte[NODE_SIZE];
        Span<byte> swap = stackalloc byte[NODE_SIZE];
        nodes.AsSpan(Offset(removed), NODE_SIZE).CopyTo(carried);
        while (true)
        {
            int prev = BinaryPrimitives.ReadUInt16LittleEndian(carried);
            int next = BinaryPrimitives.ReadUInt16LittleEndian(carried[2..]);
            int child;
            if (prev == 0)
            {
                Write(slot, next);
                if (next == 0)
                    return;
                child = next;
                slot = NextSlot(next);
            }
            else if (next == 0)
            {
                Write(slot, prev);
                child = prev;
                slot = PrevSlot(prev);
            }
            else if (Score(prev) < Score(next))
            {
                Write(slot, next);
                child = next;
                slot = NextSlot(next);
            }
            else
            {
                Write(slot, prev);
                child = prev;
                slot = PrevSlot(prev);
            }
            Span<byte> record = nodes.AsSpan(Offset(child), NODE_SIZE);
            record.CopyTo(swap);
            carried.CopyTo(record);
            swap.CopyTo(carried);
        }
    }
}
