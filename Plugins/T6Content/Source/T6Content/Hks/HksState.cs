using System.Runtime.CompilerServices;

namespace T6.Content.Hks;

// ============================================================================
// HavokScript state creation, allocator, GC entry points: the C# transcription of the BlackOps2 reconstruction's
// Game/Client/Executable/modules/hks_pc/hks_state.cpp (t6mp.exe addresses in every banner; hks_types.h for layouts,
// reached here through HL). The collector itself (hks::GarbageCollector::increment 004bd870 and its callees) is the
// GC unit (hks_gc.cpp). Where t6mp disagrees with the reference C++, t6mp wins and the banner says so
// ("RETAIL FIX").
//
// Port conventions shared by every hks_pc file:
//   * Every VM object lives in the emulated 32-bit address space of its VM (HksMemory); a pointer is a uint address.
//     The address space a call works in is the current VM's (HksVm.Current, Hks.M); one VM runs on one
//     thread at a time, as retail's single LUI state does.
//   * An HksObject passed BY VALUE in C# (HksObject struct) is a `const HksObject *` the callee only reads; one the
//     callee writes or whose address matters stays a uint address.
//   * C locals that retail keeps on the C stack and that other code reaches by pointer (the bytecode reader the GC
//     walks, lua_Debug records) live on the emulated main-thread stack (Hks.CStackAlloc).
//   * Function pointers stored in VM memory are t6mp retail addresses (HksNatives).
// ============================================================================

/// <summary>An HksObject (hks_types.h): u32 tag word, then the 4-byte value union. Tags are tested with <c>&amp; 0xf</c>.</summary>
internal struct HksObject(uint t, uint v)
{
    public uint t = t;
    public uint v = v;

    public readonly int Tag => (int)(t & 0xf);
    public readonly float n => BitConverter.UInt32BitsToSingle(v);

    public static HksObject Nil => default;
    public static HksObject Number(float f) => new(Hks.HKS_TNUMBER, BitConverter.SingleToUInt32Bits(f));
    public static HksObject Bool(bool b) => new(Hks.HKS_TBOOLEAN, b ? 1u : 0u);
    public static HksObject Of(uint tag, uint pointer) => new(tag, pointer);

    public override readonly string ToString() => $"{{t={t:x}, v={v:x8}}}";
}

/// <summary>
/// One HavokScript VM (T6HksPortContract.md, "Decisions after the foundation landed"): its <see cref="HksMemory"/>,
/// its main lua_State, the collector the write barrier queues on (retail reaches it through ECX; the reference keeps
/// it in a file static because t6mp has exactly one HavokScript state) and the emulated main-thread C stack.
/// <see cref="Current"/> is the ambient VM of the calling thread: the host sets it around every entry into the VM
/// (frame, event, require) with <see cref="Enter"/>, and every transcribed function reads memory through it.
/// </summary>
internal sealed class HksVm
{
    [ThreadStatic] static HksVm? current_;

    /// <summary>The VM the calling thread is running (set by <see cref="Enter"/>).</summary>
    public static HksVm Current
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => current_ ?? throw new InvalidOperationException("no HavokScript VM is current on this thread (HksVm.Enter)");
    }

    /// <summary>The current VM, or null.</summary>
    public static HksVm? CurrentOrNull => current_;

    public readonly HksMemory Memory;

    /// <summary>The main lua_State (hksi_lua_newstate's result), 0 before the state exists.</summary>
    public uint MainState;

    /// <summary>&amp;g-&gt;gc of the state (hks_state.cpp hks_currentCollector).</summary>
    public uint Collector;

    /// <summary>The emulated main-thread stack pointer (grows down from <see cref="Hks.CStackTop"/>).</summary>
    public uint CStackPointer = Hks.CStackTop;

    /// <summary>Optional sink for the state's log callback (retail FUN_00909e90 is an empty function).</summary>
    public Action<string>? LogSink;

    /// <summary>A VM over <paramref name="memory"/>; maps the emulated main-thread stack
    /// [<see cref="Hks.CStackBase"/>, <see cref="Hks.CStackTop"/>) into it.</summary>
    public HksVm(HksMemory memory)
    {
        Memory = memory;
        memory.Map(Hks.CStackBase, Hks.CStackTop - Hks.CStackBase, "t6mp main thread stack (HKS C locals)");
    }

    /// <summary>Makes this VM current on the calling thread until the returned scope is disposed (nests).</summary>
    public Scope Enter()
    {
        var previous = current_;
        current_ = this;
        return new Scope(previous);
    }

    public readonly struct Scope(HksVm? previous) : IDisposable
    {
        public void Dispose() => current_ = previous;
    }
}

/// <summary>hks_Alloc / out-of-memory / log callbacks the state stores by t6mp address and that have no lua_State
/// C-function shape.</summary>
internal delegate void HksOutOfMemoryFunction(uint L, uint size);

/// <summary>The state's log callback, <c>void (*)(lua_State *L, const char *fmt, ...)</c>; the text is formatted
/// with the retail printf semantics before the body sees it.</summary>
internal delegate void HksLogFunction(uint L, string text);

/// <summary>
/// HksStateSettings (hks_types.h, 0x5c bytes = 23 words; ctor t6mp 00470bf0). The settings block only lives on its
/// creator's C stack until hksi_lua_newstate copies it out, so it is a managed object here; function-pointer words
/// hold t6mp addresses exactly as retail's, and the state name is the byte string retail's pointer names.
/// </summary>
internal sealed class HksStateSettings
{
    public int gcPause;                  // [0]
    public int gcStepMul;                // [1]
    public int gcEmergencySize;          // [2]
    public uint outOfMemory;             // [3]
    public uint alloc;                   // [4]
    public uint allocUd;                 // [5]
    public uint panic;                   // [6]
    public uint logFn;                   // [7]
    public byte[] stateName = [];        // [8]
    public int registrySizeArray;        // [9]
    public int registrySizeHash;         // [10]
    public int globalsSizeHash;          // [11]
    public int stringTableSize;          // [12]
    public readonly int[] compilerSettings = new int[5]; // [13..17]
    public int w18;                      // [18]
    public int w19;                      // [19]
    public uint gcTrigger;               // [20]
    public int executeMode;              // [21]
    public int w22;                      // [22]

    public HksStateSettings() => Hks.HksStateSettings_ctor(this);
}

internal static partial class Hks
{
    // ---- type tags (hks_types.h HksType) -------------------------------------------------------------------------
    public const uint HKS_TNIL = 0;
    public const uint HKS_TBOOLEAN = 1;
    public const uint HKS_TLIGHTUSERDATA = 2;
    public const uint HKS_TNUMBER = 3;
    public const uint HKS_TSTRING = 4;
    public const uint HKS_TTABLE = 5;
    public const uint HKS_TFUNCTION = 6;
    public const uint HKS_TUSERDATA = 7;
    public const uint HKS_TTHREAD = 8;
    public const uint HKS_TIFUNCTION = 9;
    public const uint HKS_TCFUNCTION = 10;
    public const uint HKS_TUI64 = 11;
    public const uint HKS_TSTRUCT = 12;
    public const int HKS_NUM_TYPES = 13;

    // ---- pseudo-indices (index2adr 005d2c70) ---------------------------------------------------------------------
    public const int HKS_REGISTRYINDEX = -10000;
    public const int HKS_ENVIRONINDEX = -10001;
    public const int HKS_GLOBALSINDEX = -10002;
    public static int hks_upvalueindex(int i) => HKS_GLOBALSINDEX - i;

    // ---- object header / string flags ----------------------------------------------------------------------------
    public const uint HKS_GCH_MARKED = 1;
    public const uint HKS_STR_FIXED = 0x80000000;
    public const uint HKS_STR_INREADER = 0x40000000;

    // ---- metamethod events (HksTM) -------------------------------------------------------------------------------
    public const int HKS_TM_MODE = 0, HKS_TM_INDEX = 1, HKS_TM_NEWINDEX = 2, HKS_TM_ADD = 3, HKS_TM_SUB = 4,
        HKS_TM_MUL = 5, HKS_TM_DIV = 6, HKS_TM_MOD = 7, HKS_TM_POW = 8, HKS_TM_CONCAT = 9, HKS_TM_LEN = 10,
        HKS_TM_UNM = 11, HKS_TM_LE = 12, HKS_TM_EQ = 13, HKS_TM_LT = 14, HKS_TM_GC = 15, HKS_TM_CALL = 16,
        HKS_TM_VIZ = 17, HKS_TM_SELF = 18, HKS_TM_N = 19;

    // ---- t6mp addresses of the functions this file stores as pointers --------------------------------------------
    public const uint T6_hks_defaultAllocator = HksHeap.hks_defaultAllocator_Address;
    public const uint T6_hksDefaultPanic = 0x009642a0;
    public const uint T6_hks_emptyLog = 0x00909e90;          // FUN_00909e90: `ret`
    public const uint T6_hks_compilerDefaultHook = 0x009343e0; // LAB_009343e0, never called on the bytecode path
    public const uint T6_hks_constructionTrigger = 0x005d5fa0; // `mov eax, 1; ret`: the GC trigger while the state is built
    public const uint T6_str_MainState = 0x00be7590;         // "Main State"

    // =============================================================================================================
    // The ambient VM
    // =============================================================================================================

    /// <summary>The current VM (<see cref="HksVm.Current"/>).</summary>
    public static HksVm Vm
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => HksVm.Current;
    }

    /// <summary>The current VM's address space.</summary>
    public static HksMemory M
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => HksVm.Current.Memory;
    }

    // ---- the emulated main-thread stack ---------------------------------------------------------------------------
    // Retail runs LUI on the main thread; C locals the VM reaches by pointer (the BytecodeReader f_parser keeps on its
    // stack and links at g+0xd0, lua_Debug records) get addresses in this 1 MB region. Placement follows the Win32
    // main-thread stack of a 0x00400000-based image (reserve below the image); no VM value is hashed by these
    // addresses.
    public const uint CStackBase = 0x00100000;
    public const uint CStackTop = 0x00200000;

    /// <summary>The current emulated stack pointer (pass to <see cref="CStackRelease"/>).</summary>
    public static uint CStackMark() => Vm.CStackPointer;

    /// <summary>Reserves <paramref name="size"/> zeroed bytes of emulated C stack (16-byte aligned).</summary>
    public static uint CStackAlloc(uint size)
    {
        var vm = Vm;
        uint sp = (vm.CStackPointer - size) & ~0xfu;
        if (sp < CStackBase || sp > vm.CStackPointer)
            throw new HksTrapException(0, "emulated C stack overflow");
        vm.CStackPointer = sp;
        vm.Memory.Fill(sp, 0, (int)size);
        return sp;
    }

    /// <summary>Pops the emulated C stack back to <paramref name="mark"/>.</summary>
    public static void CStackRelease(uint mark) => Vm.CStackPointer = mark;

    // =============================================================================================================
    // HksObject accessors
    // =============================================================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static HksObject getobj(uint address)
    {
        var m = M;
        return new HksObject(m.U32(address), m.U32(address + 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void setobj(uint address, HksObject o)
    {
        var m = M;
        m.W32(address, o.t);
        m.W32(address + 4, o.v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint L_G(uint L) => M.U32(L + HL.lua_State.l_G);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint L_top(uint L) => M.U32(L + HL.lua_State.top);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void L_settop(uint L, uint top) => M.W32(L + HL.lua_State.top, top);

    /// <summary>*L->top++ = o (the inline push every caller repeats; no stack check, as retail).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void L_push(uint L, HksObject o)
    {
        var m = M;
        uint top = m.U32(L + HL.lua_State.top);
        m.W32(top, o.t);
        m.W32(top + 4, o.v);
        m.W32(L + HL.lua_State.top, top + 8);
    }

    // g->gc.state == 1 (write barriers active), read through g+0x2c+0x54.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool GcPropagating(uint L) => M.I32(L_G(L) + HL.global_State.gc + HL.HksGarbageCollector.state) == 1;

    // =============================================================================================================
    // Callback registries for the non-lua_CFunction pointer shapes the state holds
    // =============================================================================================================

    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, HksOutOfMemoryFunction> outOfMemoryFns_ = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, HksLogFunction> logFns_ = new();

    /// <summary>Registers an out-of-memory handler body (HksStateSettings[3], LUI: LAB_0049e650).</summary>
    public static void RegisterOutOfMemory(uint t6mpAddress, HksOutOfMemoryFunction fn) => outOfMemoryFns_[t6mpAddress] = fn;

    /// <summary>Registers a log-callback body (HksStateSettings[7]).</summary>
    public static void RegisterLog(uint t6mpAddress, HksLogFunction fn) => logFns_[t6mpAddress] = fn;

    /// <summary>g->logFn(L, fmt, ...) with the retail printf semantics.</summary>
    public static void hks_log(uint L, ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        uint fn = M.U32(L_G(L) + HL.global_State.logFn);
        if (fn == 0)
            throw new HksTrapException(0, "call through a null log callback");
        var body = logFns_.TryGetValue(fn, out var f) ? f
            : throw new HksTrapException(fn, "call of a log callback with no registered body");
        body(L, System.Text.Encoding.Latin1.GetString(hks_sprintf(fmt, args)));
    }

    static int nativesRegistered_;

    /// <summary>Registers the bodies of the retail functions this file's state stores by address. Idempotent.</summary>
    static void RegisterStateNatives()
    {
        if (Interlocked.Exchange(ref nativesRegistered_, 1) != 0)
            return;
        HksHeap.RegisterNatives();   // hks_defaultAllocator 00436f90 and the fixed heap
        HksNatives.Register(T6_hksDefaultPanic, hksDefaultPanic, "hksDefaultPanic");
        HksNatives.Register(T6_hks_constructionTrigger, hks_constructionTrigger, "GarbageCollector construction trigger");
        // t6mp 00909e90 is `ret`: the text goes nowhere in retail. The port offers it to the VM's optional sink.
        RegisterLog(T6_hks_emptyLog, static (L, text) => Vm.LogSink?.Invoke(text));
    }

    // t6mp 005d5fa0: `mov eax, 1; ret`. hksi_lua_newstate passes it to the collector ctor as the trigger, so any
    // collection attempted while the state is being built is vetoed; newstate then stores settings[20].
    static int hks_constructionTrigger(uint L) => 1;

    // =============================================================================================================
    // Allocation
    // =============================================================================================================

    // t6mp 00436f90 (hks_defaultAllocator, hks_state.cpp's hks_default_alloc in the reference) is HksHeap's
    // (HksHeap.hks_default_alloc, registered with the fixed-heap functions).

    /// <summary>g->alloc(g->ud, ptr, osize, nsize).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint hks_gAlloc(uint g, uint ptr, uint osize, uint nsize)
    {
        var m = M;
        return HksNatives.GetAlloc(m.U32(g + HL.global_State.alloc))(m, m.U32(g + HL.global_State.ud), ptr, osize, nsize);
    }

    // t6mp 00477980 / 00521070: per-category byte counters at DAT_03271498 (the 0x98-byte block LUI_Init zeroes).
    // Category indices as the callers pass them (0 table, 1 hash part, 2 array part, 3 C closure, 4 L closure,
    // 5 proto, 6 constants, 0xa code, 0xb protos, 0xc reader buffers, 0xe thread, 0xf stack, 0x10 CallInfo,
    // 0x12 upvalue, 0x17 GC, 0x19/0x1a barrier lists, 0x1b userdata, 0x1c strings, 0x1d string table, 0x1e load
    // state, 0x1f reader fixed-string pages, 0x22 jump-target map, 0x24 compiler, 0x25 debug).
    public static readonly int[] g_hksMemCategory = new int[0x26];

    // t6mp 00477980
    public static void hksM_countAlloc(int category, int size) => g_hksMemCategory[category] += size;

    // t6mp 00521070
    public static void hksM_countFree(int category, int size) => g_hksMemCategory[category] -= size;

    // The inline "totalbytes += n; peak = max(peak, total)" sequence every caller repeats.
    public static void hksM_account(uint g, int size)
    {
        var m = M;
        uint t = m.U32(g + HL.global_State.totalbytes) + (uint)size;
        m.W32(g + HL.global_State.totalbytes, t);
        uint peak = m.U32(g + HL.global_State.peakbytes);
        m.W32(g + HL.global_State.peakbytes, t < peak ? peak : t);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0052dd10: hks::GarbageCollector::checkStep. `this` = &g->gc, arguments (L, n). Decrements the allocation
    // credit; when total bytes exceed the threshold (unsigned) and the credit is spent, runs one increment unless
    // stopped or the trigger callback says no.
    // ---------------------------------------------------------------------------
    public static void hksC_checkGC(uint g, uint L, int n)
    {
        var m = M;
        uint gc = g + HL.global_State.gc;
        int credit = m.I32(gc + HL.HksGarbageCollector.credit) - n;
        m.W32(gc + HL.HksGarbageCollector.credit, credit);
        uint gcg = m.U32(gc + HL.HksGarbageCollector.g);
        if (m.U32(gc + HL.HksGarbageCollector.threshold) < m.U32(gcg + HL.global_State.totalbytes) && credit < 1 &&
            m.U8(gc + HL.HksGarbageCollector.stopped) == 0)
        {
            m.W32(gc + HL.HksGarbageCollector.credit, 0x13d);
            uint trigger = m.U32(gc + HL.HksGarbageCollector.trigger);
            if (trigger != 0 && HksNatives.Call(trigger, m.U32(gc + HL.HksGarbageCollector.L)) != 0)
                return;
            m.W32(gc + HL.HksGarbageCollector.debt,
                  m.I32(gc + HL.HksGarbageCollector.stepmul) * m.I32(gc + HL.HksGarbageCollector.avgsize) * 0x13d);
            hksC_increment(gc, L);
        }
    }

    // t6mp 0041f850: push an object onto the GC barrier list (grows by doubling from 0x20 entries, category 0x19).
    static void hksC_pushBarrier(uint gc, HksObject v)
    {
        var m = M;
        int cap = m.I32(gc + HL.HksGarbageCollector.barrierCap);
        if (m.I32(gc + HL.HksGarbageCollector.barrierCount) == cap)
        {
            uint old = m.U32(gc + HL.HksGarbageCollector.barrierList);
            uint g = m.U32(gc + HL.HksGarbageCollector.g);
            uint buf;
            cap = cap == 0 ? 0x20 : cap * 2;
            int bytes = cap * 8;
            for (; ; )
            {
                buf = hks_gAlloc(g, 0, 0, (uint)bytes);
                if (buf != 0)
                {
                    hksM_countAlloc(0x19, bytes);
                    hksM_account(g, bytes);
                }
                m.W32(gc + HL.HksGarbageCollector.barrierList, buf);
                if (buf != 0)
                    break;
                hksM_outOfMemory(m.U32(gc + HL.HksGarbageCollector.L), (uint)bytes);
            }
            if (old != 0)
            {
                int oldBytes = m.I32(gc + HL.HksGarbageCollector.barrierCap) * 8;
                m.Copy(buf, old, oldBytes);
                hksM_countFree(0x19, oldBytes);
                m.W32(g + HL.global_State.totalbytes, m.U32(g + HL.global_State.totalbytes) - (uint)oldBytes);
                hks_gAlloc(g, old, (uint)oldBytes, 0);
            }
            m.W32(gc + HL.HksGarbageCollector.barrierCap, cap);
        }
        int count = m.I32(gc + HL.HksGarbageCollector.barrierCount);
        uint slot = m.U32(gc + HL.HksGarbageCollector.barrierList) + (uint)count * 8;
        m.W32(slot, v.t);
        m.W32(slot + 4, v.v);
        m.W32(gc + HL.HksGarbageCollector.barrierCount, count + 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006b8c00: write barrier on storing `v` into `owner` while the GC is propagating. Collectable tags are
    // 4..10; strings are only marked, other objects are also queued (on the collector of the owner's state: ECX in
    // retail, the address space's collector here).
    // ---------------------------------------------------------------------------
    public static void hksC_barrier(uint owner, HksObject v)
    {
        var m = M;
        uint tag = v.t & 0xf;
        if (tag - 4 < 7 && (m.U32(owner) & HKS_GCH_MARKED) != 0 &&
            (tag != HKS_TSTRING || (m.U32(v.v + HL.HksString.lenflags) & HKS_STR_FIXED) == 0))
        {
            uint w = m.U32(v.v);
            if ((w & HKS_GCH_MARKED) == 0)
            {
                m.W32(v.v, w | HKS_GCH_MARKED);
                if (tag != HKS_TSTRING)
                    hksC_pushBarrier(Vm.Collector, v);
            }
        }
    }

    // t6mp 005bd4b0: back barrier for a table that was already marked when its array part grew (4-byte entries,
    // doubling from 8, category 0x1a).
    public static void hksC_barrierback(uint owner, uint L)
    {
        var m = M;
        uint gc = L_G(L) + HL.global_State.gc;
        int cap = m.I32(gc + HL.HksGarbageCollector.tableListCap);
        if (m.I32(gc + HL.HksGarbageCollector.tableListCount) == cap)
        {
            uint old = m.U32(gc + HL.HksGarbageCollector.tableList);
            uint g = m.U32(gc + HL.HksGarbageCollector.g);
            uint buf;
            cap = cap == 0 ? 8 : cap * 2;
            int bytes = cap * 4;
            for (; ; )
            {
                buf = hks_gAlloc(g, 0, 0, (uint)bytes);
                if (buf != 0)
                {
                    hksM_countAlloc(0x1a, bytes);
                    hksM_account(g, bytes);
                }
                m.W32(gc + HL.HksGarbageCollector.tableList, buf);
                if (buf != 0)
                    break;
                hksM_outOfMemory(m.U32(gc + HL.HksGarbageCollector.L), (uint)bytes);
            }
            if (old != 0)
            {
                int oldBytes = m.I32(gc + HL.HksGarbageCollector.tableListCap) * 4;
                m.Copy(buf, old, oldBytes);
                hksM_countFree(0x1a, oldBytes);
                m.W32(g + HL.global_State.totalbytes, m.U32(g + HL.global_State.totalbytes) - (uint)oldBytes);
                hks_gAlloc(g, old, (uint)oldBytes, 0);
            }
            m.W32(gc + HL.HksGarbageCollector.tableListCap, cap);
        }
        int count = m.I32(gc + HL.HksGarbageCollector.tableListCount);
        m.W32(m.U32(gc + HL.HksGarbageCollector.tableList) + (uint)count * 4, owner);
        m.W32(gc + HL.HksGarbageCollector.tableListCount, count + 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0061a5b0: out-of-memory. Clears the second pinned root (g+0xc4), calls the settings' handler (g+0x300),
    // pushes the fixed "Error: Out of memory." string and throws HKS_ERRMEM.
    // ---------------------------------------------------------------------------
    public static void hksM_outOfMemory(uint L, uint size)
    {
        var m = M;
        uint g = L_G(L);
        m.W32(g + HL.global_State.gc + HL.HksGarbageCollector.pinnedValue2, 0u);
        uint handler = m.U32(g + HL.global_State.outOfMemory);
        if (handler != 0)
        {
            var body = outOfMemoryFns_.TryGetValue(handler, out var f) ? f
                : throw new HksTrapException(handler, "call of an out-of-memory handler with no registered body");
            body(L, size);
        }
        L_push(L, getobj(g + HL.global_State.fixedStrings + 2 * 8));
        hksD_throw(L, HKS_ERRMEM);
    }

    // The retry loop shared by 006d1110 / 005a4630 / 00413f10 / 005e1c00: three attempts; between attempts the
    // emergency collection (hksC_emergencyCollect: release the reserve g+0x7c, one full increment with debtLimit
    // 0x80000000, re-create the reserve); after the third failure report out-of-memory (which throws).
    static uint hksM_allocLoop(uint L, uint size, int category)
    {
        uint g = L_G(L);
        int left = 3;
        for (; ; )
        {
            --left;
            uint p = hks_gAlloc(g, 0, 0, size);
            if (p != 0)
            {
                hksM_countAlloc(category, (int)size);
                hksM_account(g, (int)size);
                return p;
            }
            if (left == 0)
            {
                hksM_outOfMemory(L, size);
                left = 3;
            }
            hksC_emergencyCollect(L_G(L), L);
        }
    }

    // t6mp 006d1110 (also 005a4630): raw allocation with category accounting, no header.
    public static uint hksM_alloc(uint L, uint size, int category)
    {
        if (size == 0)
            return 0;
        hksC_checkGC(L_G(L), L, 1);
        return hksM_allocLoop(L, size, category);
    }

    // t6mp 005e1c00: allocate a collectable object: header word = (size << 8 | category) << 2 | currentwhite, linked
    // at the head of g->rootgc.
    public static uint hksM_newobject(uint L, uint size, int category)
    {
        var m = M;
        uint g = L_G(L);
        if (size == 0)
            return 0;
        hksC_checkGC(g, L, 1);
        uint o = hksM_allocLoop(L, size, category);
        m.W32(o + HL.HksGCHeader.gch, ((size << 8) | (uint)category) * 4 | m.U32(g + HL.global_State.currentwhite));
        m.W32(o + HL.HksGCHeader.next, m.U32(g + HL.global_State.rootgc));
        m.W32(g + HL.global_State.rootgc, o);
        return o;
    }

    // The inline free sequence (FUN_00521070 + totalbytes -= size + alloc(ptr, size, 0)).
    public static void hksM_free(uint L, uint ptr, uint size, int category)
    {
        var m = M;
        uint g = L_G(L);
        hksM_countFree(category, (int)size);
        m.W32(g + HL.global_State.totalbytes, m.U32(g + HL.global_State.totalbytes) - size);
        hks_gAlloc(g, ptr, size, 0);
    }

    // =============================================================================================================
    // State creation
    // =============================================================================================================

    // Process-wide compiler defaults DAT_03270738.. and their init guard DAT_0327074c.
    static int s_hksCompilerDefaultsInit;
    static readonly int[] s_hksCompilerDefaults = new int[5];

    // ---------------------------------------------------------------------------
    // t6mp 00470bf0: HksStateSettings::HksStateSettings. RETAIL FIX: [7] is FUN_00909e90 (the empty log function)
    // and [8] the "Main State" literal; the reference stores 0 and substitutes a thunk later.
    // ---------------------------------------------------------------------------
    public static void HksStateSettings_ctor(HksStateSettings s)
    {
        RegisterStateNatives();
        s.compilerSettings[4] = (int)T6_hks_compilerDefaultHook;
        s.compilerSettings[1] = 0;
        s.compilerSettings[2] = 0;
        s.compilerSettings[3] = 0;
        s.compilerSettings[0] = 1;
        s.alloc = T6_hks_defaultAllocator;
        s.allocUd = 0;
        s.gcPause = 100;
        s.gcStepMul = 10;
        s.panic = T6_hksDefaultPanic;
        s.logFn = T6_hks_emptyLog;
        s.outOfMemory = 0;
        s.gcEmergencySize = 0x8000;
        s.stateName = "Main State"u8.ToArray();   // 00be7590
        s.registrySizeArray = 8;
        s.registrySizeHash = 0;
        s.globalsSizeHash = 8;
        s.stringTableSize = 0x80;
        s.w19 = -1;
        s.w18 = 0;
        if ((s_hksCompilerDefaultsInit & 1) == 0)
        {
            s_hksCompilerDefaultsInit |= 1;
            s_hksCompilerDefaults[0] = 1;
            s_hksCompilerDefaults[1] = 0;
            s_hksCompilerDefaults[2] = 0;
            s_hksCompilerDefaults[3] = 0;
            s_hksCompilerDefaults[4] = (int)T6_hks_compilerDefaultHook;
        }
        s_hksCompilerDefaults.CopyTo(s.compilerSettings, 0);
        s.gcTrigger = 0;
        s.executeMode = 0;
        s.w22 = 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005d7520: GarbageCollector::GarbageCollector (this = &g->gc), arguments (L, pause, stepmul, emergency,
    // trigger) as it reads them ([esp+8]..[esp+0x18]).
    // ---------------------------------------------------------------------------
    static void hksC_ctor(uint gc, uint L, int pause, int stepmul, int emergency, uint trigger)
    {
        var m = M;
        m.Fill(gc, 0, 0xe0);
        m.W32(gc + HL.HksGarbageCollector.costUdataFree, 0x54);
        m.W32(gc + HL.HksGarbageCollector.costUdataFinalize, 0x78);
        m.W32(gc + HL.HksGarbageCollector.costThreadDead, 0x18);
        m.W32(gc + HL.HksGarbageCollector.costStringVisit, 3);
        m.W32(gc + HL.HksGarbageCollector.costSweepFree, 0xc0);
        m.W32(gc + HL.HksGarbageCollector.costStringFree, 0x3c);
        m.W32(gc + HL.HksGarbageCollector.costWeakClear, 0x3c);
        m.W32(gc + HL.HksGarbageCollector.costUdataKeep, 4);
        m.W32(gc + HL.HksGarbageCollector.costThreadLive, 4);
        m.W32(gc + HL.HksGarbageCollector.costWeakTable, 4);
        m.W32(gc + HL.HksGarbageCollector.costMark, 0xc);
        m.W32(gc + HL.HksGarbageCollector.costSweepKeep, 0xc);
        int sum = m.I32(gc + HL.HksGarbageCollector.costSweepKeep) + m.I32(gc + HL.HksGarbageCollector.costSweepFree) +
                  4 + 4 + 4 + m.I32(gc + HL.HksGarbageCollector.costStringVisit) + m.I32(gc + HL.HksGarbageCollector.costMark) +
                  m.I32(gc + HL.HksGarbageCollector.costWeakClear) + m.I32(gc + HL.HksGarbageCollector.costThreadDead) +
                  m.I32(gc + HL.HksGarbageCollector.costUdataFinalize) + m.I32(gc + HL.HksGarbageCollector.costUdataFree) +
                  m.I32(gc + HL.HksGarbageCollector.costStringFree);
        int avgsize = sum / 0x33;
        m.W32(gc + HL.HksGarbageCollector.avgsize, avgsize);
        m.W32(gc + HL.HksGarbageCollector.L, L);
        m.W32(gc + HL.HksGarbageCollector.debtLimit, unchecked((((stepmul <= 0 ? 1u : 0u) - 1u) & 0x80000001u) + 0x80000000u));
        m.W32(gc + HL.HksGarbageCollector.g, L_G(L));
        m.W32(gc + HL.HksGarbageCollector.stepmul, stepmul);
        m.W32(gc + HL.HksGarbageCollector.debt, avgsize * stepmul);
        m.W32(gc + HL.HksGarbageCollector.debtReset, avgsize * stepmul);
        m.W32(gc + HL.HksGarbageCollector.trigger, trigger);
        m.W8(gc + HL.HksGarbageCollector.stopped, 1);
        m.W32(gc + HL.HksGarbageCollector.state, 6);
        m.W32(gc + HL.HksGarbageCollector.pause, pause);
        m.W32(gc + HL.HksGarbageCollector.credit, 0x13d);
        m.W32(gc + HL.HksGarbageCollector.emergencyBuffer, 0u);
        m.W32(gc + HL.HksGarbageCollector.emergencySize, emergency);
        hksC_resetEmergencyMemoryReserve(gc);   // 006e1060
        hksC_initVisitStack(gc);                // 00610110
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095a0e0: stack and CallInfo initialisation. RETAIL FIX: two arguments: the allocating state (the pushed
    // argument, [esp+8]) and the state being initialised (ESI); newthread allocates through its parent.
    // 0x1b8-byte stack = 55 slots, stack_last = stack + 400; 0x80-byte CallInfo array (not cleared), ci = base_ci - 1.
    // ---------------------------------------------------------------------------
    static void hks_stack_init(uint Lalloc, uint L)
    {
        var m = M;
        uint stack = hksM_alloc(Lalloc, 0x1b8, 0xf);
        m.Fill(stack, 0, 0x1b8);
        m.W32(L + HL.lua_State.stack_last, stack + 400);
        m.W32(L + HL.lua_State.@base, stack);
        m.W32(L + HL.lua_State.top, stack);
        m.W32(L + HL.lua_State.stack, stack);
        uint ci = hksM_alloc(Lalloc, 0x80, 0x10);
        m.W32(L + HL.lua_State.base_ci, ci);
        m.W32(L + HL.lua_State.end_ci, ci + 0x80);
        m.W32(L + HL.lua_State.ci, ci - 0x10);
        m.W32(L + HL.lua_State.w20, -2);
    }

    // t6mp 005a6ad0: string table init (this = &g->strt). Also zeroes strt+0xc (g+0x118).
    static void hks_strt_init(uint strt, uint L, int size)
    {
        var m = M;
        uint g = L_G(L);
        int bytes = size * 4;
        m.W32(strt + HL.HksStringTable.nuse, 0u);
        m.W32(strt + HL.HksStringTable.mask, (uint)(size - 1));
        uint p = hks_gAlloc(g, 0, 0, (uint)bytes);
        if (p != 0)
        {
            hksM_countAlloc(0x1d, bytes);
            hksM_account(g, bytes);
        }
        m.W32(strt + HL.HksStringTable.hash, p);
        m.Fill(p, 0, bytes);
        m.W32(strt + 0xc, 0u);
    }

    // ---------------------------------------------------------------------------
    // The static HksString records in t6mp's .data that the VM interns AS THEY ARE (prebuilt strings: their
    // addresses become the string pointers, and so the pointer-hash keys of "__index" and friends). Each record is
    // 0x2c bytes {gch 0, lenflags 0x80000000 | len, hash, char data[0x20]} filled by the C++ initialisers 00b51360
    // (metamethod names) and 00b51690 (fixed strings, type names) with strcpy_s(data, 0x1e, literal) and the
    // immediates below; the first record of each initialiser has its lenflags/hash in the image's .data. The hashes
    // are t6mp's constants (hks_hashstring reproduces every one: HksCoreCommand).
    // ---------------------------------------------------------------------------
    public const uint T6_hksStaticStrings = 0x0104f328;      // first record (__mode)
    public const uint T6_hksStaticStringsEnd = 0x010506a0;   // one past the last record (struct)
    const uint StaticRecordSize = 0x2c;

    /// <summary>(t6mp record address, text, retail hash) of every static HksString record.</summary>
    public static readonly (uint Record, string Text, uint Hash)[] hks_staticStringRecords = BuildStaticStringRecords();

    static (uint, string, uint)[] BuildStaticStringRecords()
    {
        // 0104f32c..: the 19 metamethod names (luaT_init 0058c2c0 walks esi = record + 4 from 0104f32c to 0104f670).
        (string, uint)[] tm =
        [
            ("__mode", 0x2b2c634e), ("__index", 0xf6fa1f49), ("__newindex", 0x0b62369c), ("__add", 0x9d679cbf),
            ("__sub", 0x33cd504b), ("__mul", 0x146aac39), ("__div", 0x065b334c), ("__mod", 0x83fefdb8),
            ("__pow", 0x613c2ca1), ("__concat", 0x80a05bf3), ("__len", 0xf20d5abd), ("__unm", 0xfa71ddb8),
            ("__le", 0xe0ca2e36), ("__eq", 0xb3f92b90), ("__lt", 0x9cbc9a2b), ("__gc", 0xa9c1d5bc),
            ("__call", 0xee42e51f), ("__viz", 0x487a8256), ("__self", 0x5ab21669),
        ];
        // 0105038c..: "arg", "n", "Error: Out of memory.", "KoreInternal_GCFinalizerState" (0095b870 first loop),
        // then 01050440..: the 14 type names (second loop, index = tag + 1).
        (string, uint)[] rest =
        [
            ("arg", 0xa549bb93), ("n", 0xd7939498), ("Error: Out of memory.", 0xc8adcef2),
            ("KoreInternal_GCFinalizerState", 0xb91a1df1),
            ("no value", 0x55e3312d), ("nil", 0x6b8ba168), ("boolean", 0x002c3ac6), ("userdata", 0xcbd10a3f),
            ("number", 0x0cf453f2), ("string", 0xc536ee64), ("table", 0x419d59b7), ("function", 0x1accfe46),
            ("userdata", 0xcbd10a3f), ("thread", 0xa15d5cda), ("function", 0x1accfe46), ("function", 0x1accfe46),
            ("ui64", 0x39022129), ("struct", 0xde375174),
        ];
        var records = new List<(uint, string, uint)>();
        for (int i = 0; i < tm.Length; ++i)
            records.Add((T6_hksStaticStrings + (uint)i * StaticRecordSize, tm[i].Item1, tm[i].Item2));
        const uint restBase = 0x01050388;
        for (int i = 0; i < rest.Length; ++i)
            records.Add((restBase + (uint)i * StaticRecordSize, rest[i].Item1, rest[i].Item2));
        return [.. records];
    }

    // Maps the static records into the address space (once) with the contents the C++ initialisers leave.
    static void hks_mapStaticStrings()
    {
        var m = M;
        if (m.IsMapped(T6_hksStaticStrings, 4))
            return;
        m.Map(T6_hksStaticStrings, T6_hksStaticStringsEnd - T6_hksStaticStrings, "t6mp .data 0104f328 (HKS static string records)");
        foreach (var (record, text, hash) in hks_staticStringRecords)
        {
            m.W32(record + HL.HksString.gch, 0u);
            m.W32(record + HL.HksString.lenflags, HKS_STR_FIXED | (uint)text.Length);
            m.W32(record + HL.HksString.hash, hash);
            m.Write(record + HL.HksString.data, System.Text.Encoding.Latin1.GetBytes(text));
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095b870 (this = g+0x130), with luaT_init 0058c2c0 inlined as its first call. RETAIL FIX: the reference
    // allocates heap copies; t6mp interns the static records themselves (prebuilt), stores the RECORD in g->tmname
    // and g->fixedStrings (the intern result is ignored) and the intern RESULT in g->typeName (so the repeated
    // "userdata"/"function" records resolve to their first instance). The records are already fixed.
    // ---------------------------------------------------------------------------
    static void hks_intern_fixed(uint L, uint g)
    {
        var m = M;
        hks_mapStaticStrings();
        var records = hks_staticStringRecords;
        int k = 0;
        for (int i = 0; i < HKS_TM_N; ++i, ++k)                                  // 0058c2c0
        {
            uint record = records[k].Record;
            hksS_intern(L, record, m.Bytes(record + HL.HksString.data, records[k].Text.Length),
                        m.U32(record + HL.HksString.hash));
            m.W32(g + HL.global_State.tmname + (uint)i * 4, record);
        }
        for (int i = 0; i < 4; ++i, ++k)
        {
            uint record = records[k].Record;
            setobj(g + HL.global_State.fixedStrings + (uint)i * 8, HksObject.Of(HKS_TSTRING, record));
            hksS_intern(L, record, m.Bytes(record + HL.HksString.data, records[k].Text.Length),
                        m.U32(record + HL.HksString.hash));
        }
        for (int i = 0; i < 14; ++i, ++k)
        {
            uint record = records[k].Record;
            uint s = hksS_intern(L, record, m.Bytes(record + HL.HksString.data, records[k].Text.Length),
                                 m.U32(record + HL.HksString.hash));
            setobj(g + HL.global_State.typeName + (uint)i * 8, HksObject.Of(HKS_TSTRING, s));
        }
    }

    // t6mp 00519210: sets L->name (hashed with the string hash; the |1 mark when the GC is propagating and the state
    // is marked).
    public static void hks_setStateName(uint L, ReadOnlySpan<byte> name)
    {
        var m = M;
        uint s = hksS_intern(L, 0, name, hks_hashstring(name));
        m.W32(L + HL.lua_State.name, s);
        if (m.I32(L_G(L) + HL.global_State.gc + HL.HksGarbageCollector.state) == 1 && (m.U32(L) & 1) != 0 &&
            (m.U32(s + HL.HksString.lenflags) & HKS_STR_FIXED) == 0 && (m.U32(s) & 1) == 0)
            m.W32(s, m.U32(s) | 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00680920: hksi_lua_newstate. RETAIL FIX: the collector is constructed with the trigger 005d5fa0 (veto
    // every collection while the state is built) and settings[20] is stored after; the log callback is copied as is.
    // ---------------------------------------------------------------------------
    public static uint hksi_lua_newstate(HksStateSettings s)
    {
        RegisterStateNatives();
        var m = M;
        var alloc = HksNatives.GetAlloc(s.alloc);
        uint g = alloc(m, s.allocUd, 0, 0, 0x308);
        m.Fill(g, 0, 0x308);
        m.W32(g + HL.global_State.w2f4, s.w19);
        m.W32(g + HL.global_State.logFn, s.logFn);
        m.W32(g + HL.global_State.panic, s.panic);
        m.W32(g + HL.global_State.outOfMemory, s.outOfMemory);
        for (int i = 0; i < 5; ++i)
            m.W32(g + HL.global_State.compilerSettings + (uint)i * 4, s.compilerSettings[i]);
        m.W32(g + HL.global_State.executeMode, s.executeMode);
        m.W32(g + HL.global_State.w304, s.w22);
        m.Fill(g, 0, 0x2c);
        m.W32(g + HL.global_State.alloc, s.alloc);
        m.W32(g + HL.global_State.ud, s.allocUd);
        m.W32(g + HL.global_State.totalbytes, 0x308u);
        m.W32(g + HL.global_State.peakbytes, 0x308u);
        uint L = alloc(m, s.allocUd, 0, 0, 0x80);
        if (L != 0)
        {
            m.W32(g + HL.global_State.totalbytes, m.U32(g + HL.global_State.totalbytes) + 0x80);
            m.W32(g + HL.global_State.peakbytes, m.U32(g + HL.global_State.peakbytes) + 0x80);
            m.W32(g + HL.global_State.mainthread, L);
            m.W32(L + HL.lua_State.gch, m.U32(g + HL.global_State.currentwhite) | 0x20038);
            m.W32(L + HL.lua_State.next, m.U32(g + HL.global_State.rootgc));
            m.W32(g + HL.global_State.rootgc, L);
        }
        m.Fill(L + 8, 0, 0x78);
        m.W32(g + HL.global_State.mainthread2, L);
        m.W32(L + HL.lua_State.l_G, g);
        m.W32(L + HL.lua_State.status, 2);
        uint gc = g + HL.global_State.gc;
        Vm.Collector = gc;
        Vm.MainState = L;
        hksC_ctor(gc, L, s.gcPause, s.gcStepMul, s.gcEmergencySize, T6_hks_constructionTrigger);
        hks_stack_init(L, L);
        hks_strt_init(g + HL.global_State.strt, L, s.stringTableSize);
        uint registry = hksH_new(L, s.registrySizeHash, s.registrySizeArray);
        setobj(g + HL.global_State.registry, HksObject.Of(HKS_TTABLE, registry));
        uint globals = hksH_new(L, 0, s.globalsSizeHash);
        setobj(L + HL.lua_State.gt, HksObject.Of(HKS_TTABLE, globals));
        hks_intern_fixed(L, g);
        hks_setStateName(L, s.stateName);
        m.W32(gc + HL.HksGarbageCollector.trigger, s.gcTrigger);
        m.W8(gc + HL.HksGarbageCollector.stopped, 0);
        if (m.U32(gc + HL.HksGarbageCollector.finalizerState) == 0)
            hks_createFinalizerState(gc);   // 005a5ad0
        return L;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006f74e0: hksi_lua_newthread. 0x80 bytes, category 0xe; inherits the globals and the +0x68..+0x7f block;
    // pushes the thread and initialises its stack through the parent. RETAIL FIX: the new thread's name is g+0x200
    // (= g->typeName[9].v, the "thread" type-name string), not 0.
    // ---------------------------------------------------------------------------
    public static uint hksi_lua_newthread(uint L)
    {
        var m = M;
        uint L1 = hksM_newobject(L, 0x80, 0xe);
        m.Fill(L1 + 8, 0, 0x78);
        m.W32(L1 + HL.lua_State.name, m.U32(L_G(L) + 0x200));
        setobj(L1 + HL.lua_State.gt, getobj(L + HL.lua_State.gt));
        m.W32(L1 + HL.lua_State.l_G, L_G(L));
        m.Copy(L1 + HL.lua_State.w68, L + HL.lua_State.w68, 0x18);   // +0x68..+0x7f
        m.W32(L1 + HL.lua_State.status, 1);
        uint main = m.U32(L_G(L) + HL.global_State.mainthread2);
        m.W32(L1 + HL.lua_State.nextThread, m.U32(main + HL.lua_State.nextThread));
        m.W32(main + HL.lua_State.nextThread, L1);
        L_push(L, HksObject.Of(HKS_TTHREAD, L1));
        hks_stack_init(L, L1);
        return L1;
    }

    // t6mp 0053d980: lua_atpanic.
    public static uint hks_lua_atpanic(uint L, uint panic)
    {
        var m = M;
        uint g = L_G(L);
        uint old = m.U32(g + HL.global_State.panic);
        m.W32(g + HL.global_State.panic, panic);
        return old;
    }

    // t6mp 00583b50: hksi_lua_gc (case 7 calls 00470fb0).
    public static int hks_lua_gc(uint L, int what, int data)
    {
        var m = M;
        uint g = L_G(L);
        uint gc = g + HL.global_State.gc;
        switch (what)
        {
            case 0:
                m.W8(gc + HL.HksGarbageCollector.stopped, 1);
                return 0;
            case 1:
                m.W8(gc + HL.HksGarbageCollector.stopped, 0);
                if (m.U32(gc + HL.HksGarbageCollector.finalizerState) == 0)
                    hks_createFinalizerState(gc);
                return 0;
            case 2:
                hksC_stepNonIncremental(gc, L, 0);   // 004c5d10
                return 0;
            case 3:
            {
                int total = m.I32(g + HL.global_State.totalbytes);
                return (int)((uint)((total >> 31) & 0x3ff) + (uint)total) >> 10;
            }
            case 4:
            {
                uint r = m.U32(g + HL.global_State.totalbytes) & 0x800003ff;
                if ((int)r < 0)
                    return (int)(((r - 1) | 0xfffffc00) + 1);
                return (int)r;
            }
            case 5:
                return hksC_stepIncremental(gc, L, data);   // 00562ca0
            case 6:
            {
                int old = m.I32(gc + HL.HksGarbageCollector.pause);
                m.W32(gc + HL.HksGarbageCollector.pause, data);
                return old;
            }
            case 7:
                return hksC_setStepMultiplier(gc, data);   // 00470fb0
            default:
                return -1;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 009642a0: hksDefaultPanic. Prints the unprotected error and a traceback through the log callback
    // (g+0x2fc), then INT3 (here: a loud trap, the process would have stopped).
    // ---------------------------------------------------------------------------
    static int hksDefaultPanic(uint L)
    {
        var m = M;
        uint g = L_G(L);
        uint msg = 0;
        uint top = L_top(L);
        if (top - 8 >= m.U32(L + HL.lua_State.@base) && top - 8 < top)
            msg = hks_tolstring(L, top - 8, out _);
        uint mainName = m.U32(m.U32(g + HL.global_State.mainthread2) + HL.lua_State.name);
        var name = mainName != 0 ? HksPrintfArg.CStr(mainName + HL.HksString.data) : HksPrintfArg.Str(""u8);
        hks_log(L, "Havok Script Panic - Main State: %s - State name: %s\n\n"u8, name, name);
        hks_log(L, "Unprotected error (%s)\n\n"u8, msg != 0 ? HksPrintfArg.CStr(msg) : HksPrintfArg.CStr(0));
        hks_log(L, "Full Traceback:\n\n"u8);
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc(HL.hks_Debug.Size);
            for (int level = 1; hks_lua_getstack(L, level, ar) != 0; ++level)
            {
                hksi_lua_getinfo(L, "Sln"u8, ar);
                uint arName = m.U32(ar + HL.hks_Debug.name);
                hks_log(L, "Function %s() %s Line %d\n"u8,
                        arName != 0 ? HksPrintfArg.CStr(arName) : HksPrintfArg.Str("?"u8),
                        HksPrintfArg.CStr(ar + HL.hks_Debug.short_src), m.I32(ar + HL.hks_Debug.currentline));
            }
        }
        finally
        {
            CStackRelease(mark);
        }
        throw new HksTrapException(T6_hksDefaultPanic, "Havok Script panic (unprotected error; retail executes INT3)");
    }
}
