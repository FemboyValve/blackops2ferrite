using System.Collections.Concurrent;

namespace T6.Content.Hks;

/// <summary>
/// A HavokScript C function (hks_CFunction, <c>int (*)(lua_State *L)</c>): <paramref name="L"/> is the address of
/// the calling lua_State in its VM's <see cref="HksMemory"/>; the result is the number of values returned.
/// </summary>
public delegate int HksCFunction(uint L);

/// <summary>
/// The C-function registry (T6HksPortContract.md, "C functions"). A C-function value stored in VM memory
/// (HksCClosure.fn, hks_luaL_Reg.func, the hpairs sentinel, ...) is the function's t6mp retail address, e.g.
/// 0x00970e20 for Engine.PlaySound or 0x00968300 for LUI_LuaCall_Print, so pointer-valued keys, identities and
/// <c>tostring</c> output stay retail-exact. This registry maps each address to its C# body; calling an address with
/// no body is a loud trap (<see cref="HksTrapException"/>). The registry is process-wide: an address names one
/// retail function whichever VM calls it.
/// </summary>
internal static class HksNatives
{
    sealed record Entry(HksCFunction Function, string Name);

    static readonly ConcurrentDictionary<uint, Entry> functions_ = new();

    /// <summary>Registers <paramref name="fn"/> as the body of the t6mp function at <paramref name="t6mpAddress"/>.
    /// Registering the same delegate again is a no-op; a different body for a registered address throws.</summary>
    public static void Register(uint t6mpAddress, HksCFunction fn, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (t6mpAddress == 0)
            throw new ArgumentException("a C function address cannot be null", nameof(t6mpAddress));
        var entry = new Entry(fn, name ?? fn.Method.Name);
        var existing = functions_.GetOrAdd(t6mpAddress, entry);
        if (!ReferenceEquals(existing, entry) && existing.Function != fn)
            throw new InvalidOperationException(
                $"t6mp {t6mpAddress:x8} is already registered as {existing.Name}; cannot register {entry.Name}");
    }

    /// <summary>True when <paramref name="t6mpAddress"/> has a body.</summary>
    public static bool IsRegistered(uint t6mpAddress) => functions_.ContainsKey(t6mpAddress);

    /// <summary>The body of <paramref name="t6mpAddress"/>, or a loud trap when there is none.</summary>
    public static HksCFunction Get(uint t6mpAddress) =>
        functions_.TryGetValue(t6mpAddress, out var entry)
            ? entry.Function
            : throw new HksTrapException(t6mpAddress, "call of a C function with no registered body");

    /// <summary>The registered name of <paramref name="t6mpAddress"/> (diagnostics), or null.</summary>
    public static string? NameOf(uint t6mpAddress) =>
        functions_.TryGetValue(t6mpAddress, out var entry) ? entry.Name : null;

    /// <summary>Calls the C function at <paramref name="t6mpAddress"/> with the state <paramref name="L"/>.</summary>
    public static int Call(uint t6mpAddress, uint L) => Get(t6mpAddress)(L);

    /// <summary>Number of registered bodies.</summary>
    public static int Count => functions_.Count;

    // -----------------------------------------------------------------------------------------------------------
    // The other function-pointer types the VM stores in its memory, same address rule, separate registries (one
    // t6mp address can be two things: 00968300 is both LUI_LuaCall_Print and the fixed heap's no-grow callback,
    // identical-COMDAT-folded bodies). They receive the address space explicitly because they have no lua_State.
    // -----------------------------------------------------------------------------------------------------------

    static readonly ConcurrentDictionary<uint, (HksAllocFunction Function, string Name)> allocs_ = new();
    static readonly ConcurrentDictionary<uint, (HksGrowLimitFunction Function, string Name)> growLimits_ = new();
    static readonly ConcurrentDictionary<uint, (HksHighWaterFunction Function, string Name)> highWaters_ = new();

    /// <summary>Registers an hks_Alloc body (hks_defaultAllocator 00436f90, hks_fixedheapallocator 0058c620,
    /// LUI_alloc 0096e110).</summary>
    public static void RegisterAlloc(uint t6mpAddress, HksAllocFunction fn, string? name = null) =>
        RegisterTyped(allocs_, t6mpAddress, fn, name ?? fn.Method.Name);

    /// <summary>Registers a fixed-heap grow-limit callback (HksFixedHeapSettings +0xc).</summary>
    public static void RegisterGrowLimit(uint t6mpAddress, HksGrowLimitFunction fn, string? name = null) =>
        RegisterTyped(growLimits_, t6mpAddress, fn, name ?? fn.Method.Name);

    /// <summary>Registers a fixed-heap high-water callback (HksFixedHeapSettings +0x14).</summary>
    public static void RegisterHighWater(uint t6mpAddress, HksHighWaterFunction fn, string? name = null) =>
        RegisterTyped(highWaters_, t6mpAddress, fn, name ?? fn.Method.Name);

    public static HksAllocFunction GetAlloc(uint t6mpAddress) =>
        allocs_.TryGetValue(t6mpAddress, out var e) ? e.Function
            : throw new HksTrapException(t6mpAddress, "call of an hks_Alloc with no registered body");

    public static HksGrowLimitFunction GetGrowLimit(uint t6mpAddress) =>
        growLimits_.TryGetValue(t6mpAddress, out var e) ? e.Function
            : throw new HksTrapException(t6mpAddress, "call of a grow-limit callback with no registered body");

    public static HksHighWaterFunction GetHighWater(uint t6mpAddress) =>
        highWaters_.TryGetValue(t6mpAddress, out var e) ? e.Function
            : throw new HksTrapException(t6mpAddress, "call of a high-water callback with no registered body");

    static void RegisterTyped<T>(ConcurrentDictionary<uint, (T Function, string Name)> registry, uint address, T fn,
                                 string name) where T : Delegate
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (address == 0)
            throw new ArgumentException("a function address cannot be null", nameof(address));
        var existing = registry.GetOrAdd(address, (fn, name));
        if (existing.Function != fn)
            throw new InvalidOperationException(
                $"t6mp {address:x8} is already registered as {existing.Name}; cannot register {name}");
    }
}

/// <summary>hks_Alloc, <c>void *(*)(void *ud, void *ptr, size_t osize, size_t nsize)</c>, in the address space
/// <paramref name="mem"/>.</summary>
internal delegate uint HksAllocFunction(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize);

/// <summary>HksFixedHeapSettings.growLimit, <c>hks_u32 (*)(void *heap, hks_u32 request)</c>.</summary>
internal delegate uint HksGrowLimitFunction(HksMemory mem, uint heap, uint request);

/// <summary>HksFixedHeapSettings.highWater, <c>void (*)(void *heap, hks_u32 used, hks_u32 reserved)</c>.</summary>
internal delegate void HksHighWaterFunction(HksMemory mem, uint heap, uint used, uint reserved);
