using System.Buffers.Text;
using System.Globalization;
using T6.Content.Hks;
using T6.Content.Ui;

namespace T6.Content.LuiCod;

// ============================================================================
// The dvar system LUI_CoD and its bindings read (T6HksPortContract.md: plugin-internal, headless). A 1:1 C#
// transcription of the engine's dvar.obj (the BlackOps2 reconstruction's Engine/Modules/dvar.obj_372dc04c/source.cpp
// and the Dvar_* bodies of Engine/Modules/CIL_library__CIL_module_6a6a5bf2/source_part48.cpp / source_part49.cpp).
// Those are the dedicated server's compile of the same object (addresses in the banners are the server image's,
// "server XXXXXXXX"); t6mp links the same dvar.obj (t6mp 0042d410 Dvar_FindVar, 005afaf0 -> 008c8780
// Dvar_FindMalleableVar, 0058eac0 Dvar_DisplayableValue, 006d7850 Dvar_GetUnpackedColor: the LUI_CoD seams of the
// reference, lui_cod_seam_client.cpp / lui_cod_t0_seam_client.cpp, call exactly these bodies).
//
// Port decisions (behaviour-neutral, documented once here):
//   * dvar_t (0x60 bytes: name +0, description +4, hash +8, flags +0xc, type +0x10, modified +0x14, current +0x18,
//     latched +0x28, reset +0x38, domain +0x48, hashNext +0x58) is the class Dvar. Its retail address is only ever
//     stored and handed back (Dvar userdata of LUI_CoD_LuaCall_DvarIndex, VAL_DVAR expression operands); the port
//     gives each pool slot the address DvarPoolBase + index * 0x60 (Dvar.Address, Dvars.FromAddress). s_dvarPool's
//     t6mp address is not established (open item); nothing observable depends on it (tostring of a Dvar userdata
//     prints the userdata's own address, not the dvar pointer it holds).
//   * String values are byte arrays (Latin-1/UTF-8 bytes exactly as retail, no NUL). Retail interns them as script
//     strings (SL_GetStringOfSize) and frees them (FreeStringInternal, Dvar_ShouldFree*String); that is memory
//     management with no observable effect, the GC owns the bytes here.
//   * Sys_LockRead / Sys_LockWrite (the dvar critical section) guard multi-threaded access; one LUI host drives
//     its dvars from one thread, so the locks are the no-ops they are without contention.
//   * The "logfile" print of Dvar_SetVariant (logfile != 0) and Com_Printf / Com_PrintWarning go to Dvars.Print
//     (null = dropped, as a client with no console output).
//   * Dvar_CanSetConfigDvar: every caller is the main thread (threadId[0]), so a 0x20000 (config) dvar follows
//     s_canSetConfigDvars (initially false: common.obj 257).
// ============================================================================

/// <summary>dvarType_t (ghidra_types.h 18147).</summary>
internal enum DvarType
{
    Invalid = 0,
    Bool = 1,
    Float = 2,
    Float2 = 3,
    Float3 = 4,
    Float4 = 5,
    Int = 6,
    Enum = 7,
    String = 8,
    Color = 9,
    Int64 = 10,
    LinearColorRgb = 11,
    ColorXyz = 12,
}

/// <summary>DvarSetSource.</summary>
internal enum DvarSetSource
{
    Internal = 0,
    External = 1,
    Script = 2,
    Devgui = 3,
}

/// <summary>
/// DvarValue (16-byte union: enabled / integer / unsignedInt / integer64 / value / vector[4] / string / color[4]) as its
/// four dwords, plus the string bytes a STRING value points at (<see cref="Str"/>; the dwords of a string value are not
/// meaningful in the port).
/// </summary>
internal struct DvarValue
{
    public uint W0, W1, W2, W3;
    public byte[]? Str;

    public bool Enabled { readonly get => (byte)W0 != 0; set => W0 = (W0 & ~0xffu) | (value ? 1u : 0u); }
    public int Integer { readonly get => (int)W0; set => W0 = (uint)value; }
    public float Value { readonly get => BitConverter.UInt32BitsToSingle(W0); set => W0 = BitConverter.SingleToUInt32Bits(value); }
    public long Integer64
    {
        readonly get => (long)((ulong)W0 | (ulong)W1 << 32);
        set { W0 = (uint)value; W1 = (uint)((ulong)value >> 32); }
    }

    public readonly float Vector(int i) => BitConverter.UInt32BitsToSingle(i switch { 0 => W0, 1 => W1, 2 => W2, _ => W3 });

    public void SetVector(int i, float f)
    {
        uint bits = BitConverter.SingleToUInt32Bits(f);
        switch (i)
        {
            case 0: W0 = bits; break;
            case 1: W1 = bits; break;
            case 2: W2 = bits; break;
            default: W3 = bits; break;
        }
    }

    public readonly byte Color(int i) => (byte)(W0 >> (8 * i));

    public static DvarValue OfString(ReadOnlySpan<byte> s) => new() { Str = s.ToArray() };
}

/// <summary>
/// DvarLimits (16-byte union): enumeration {stringCount +0, strings +4}, integer {min +0, max +4}, integer64 {min,
/// max}, value {min +0, max +4}, vector {min, max}. Kept as its dwords plus the enumeration's strings.
/// </summary>
internal struct DvarLimits
{
    public uint W0, W1, W2, W3;
    public byte[][]? EnumStrings;

    public int StringCount { readonly get => (int)W0; set => W0 = (uint)value; }
    public int IntMin { readonly get => (int)W0; set => W0 = (uint)value; }
    public int IntMax { readonly get => (int)W1; set => W1 = (uint)value; }
    public float ValueMin { readonly get => BitConverter.UInt32BitsToSingle(W0); set => W0 = BitConverter.SingleToUInt32Bits(value); }
    public float ValueMax { readonly get => BitConverter.UInt32BitsToSingle(W1); set => W1 = BitConverter.SingleToUInt32Bits(value); }
    public long Int64Min
    {
        readonly get => (long)((ulong)W0 | (ulong)W1 << 32);
        set { W0 = (uint)value; W1 = (uint)((ulong)value >> 32); }
    }
    public long Int64Max
    {
        readonly get => (long)((ulong)W2 | (ulong)W3 << 32);
        set { W2 = (uint)value; W3 = (uint)((ulong)value >> 32); }
    }

    public static DvarLimits Int(int min, int max) => new() { IntMin = min, IntMax = max };
    public static DvarLimits Float(float min, float max) => new() { ValueMin = min, ValueMax = max };
    public static DvarLimits Int64(long min, long max) => new() { Int64Min = min, Int64Max = max };

    public static DvarLimits Enumeration(byte[][] strings) => new() { StringCount = strings.Length, EnumStrings = strings };
}

/// <summary>dvar_t (0x60 bytes in retail; see the file header).</summary>
internal sealed class Dvar
{
    public byte[] Name = [];
    public string? Description;
    public int Hash;
    public uint Flags;
    public DvarType Type;
    public bool Modified;
    public DvarValue Current;
    public DvarValue Latched;
    public DvarValue Reset;
    public DvarLimits Domain;
    public Dvar? HashNext;

    /// <summary>The dvar_t pointer this slot stands for (<see cref="Dvars.DvarPoolBase"/> + index * 0x60).</summary>
    public uint Address;

    public string NameText => System.Text.Encoding.Latin1.GetString(Name);
    public override string ToString() => $"{NameText} ({Type})";
}

/// <summary>
/// The dvar pool, hash table and API (dvar.obj). One instance per LUI host (retail: the process's globals); the
/// host makes it <see cref="Current"/> around every entry into LUI, so bindings reach it as <c>Dvars.Current</c>.
/// </summary>
internal sealed partial class Dvars
{
    /// <summary>dvar_t flags (the bits the transcribed bodies test).</summary>
    public const uint DVAR_ARCHIVE = 0x1;
    public const uint DVAR_LATCH = 0x20;
    public const uint DVAR_ROM = 0x40;
    public const uint DVAR_CHEAT = 0x80;
    public const uint DVAR_WRITEPROTECTED = 0x10;
    public const uint DVAR_EXTERNAL = 0x4000;
    public const uint DVAR_CONFIG = 0x20000;
    public const uint DVAR_CALLBACK = 0x40000;

    /// <summary>Placeholder address of s_dvarPool (see the file header; open item).</summary>
    public const uint DvarPoolBase = 0x02a00000;
    public const uint DvarSize = 0x60;
    const int DvarPoolCapacity = 0x1000;

    [ThreadStatic] static Dvars? current_;

    /// <summary>The dvars of the LUI host running on this thread.</summary>
    public static Dvars Current =>
        current_ ?? throw new InvalidOperationException("no dvar system is current on this thread (LuiCodHost.Enter)");

    public static Dvars? CurrentOrNull => current_;

    /// <summary>Monotonic counter incremented whenever any dvar is registered, reregistered, or has its current value changed.</summary>
    public long Version { get; private set; }

    /// <summary>Makes this the current dvar system until the scope is disposed.</summary>
    public Scope Enter()
    {
        var previous = current_;
        current_ = this;
        return new Scope(previous);
    }

    public readonly struct Scope(Dvars? previous) : IDisposable
    {
        public void Dispose() => current_ = previous;
    }

    readonly Dvar[] s_dvarPool = new Dvar[DvarPoolCapacity];
    readonly Dvar?[] s_dvarHashTable = new Dvar?[0x400];
    int g_dvarCount;

    /// <summary>g_dvar_modifiedFlags: the OR of the flags of every dvar changed since it was last cleared.</summary>
    public uint g_dvar_modifiedFlags;

    /// <summary>s_canSetConfigDvars (false at boot, common.obj 257).</summary>
    public bool s_canSetConfigDvars;

    /// <summary>dvar_cheats: "sv_cheats" (Dvar_Init).</summary>
    public Dvar? dvar_cheats;

    /// <summary>Console output of the dvar code (Com_Printf / Com_PrintWarning); null drops it.</summary>
    public Action<string>? Print;

    public Dvars()
    {
        Dvar_Init();
    }

    /// <summary>Number of registered dvars.</summary>
    public int Count => g_dvarCount;

    /// <summary>Every registered dvar, in registration order.</summary>
    public IEnumerable<Dvar> All => s_dvarPool.Take(g_dvarCount);

    /// <summary>The dvar whose dvar_t pointer is <paramref name="address"/> (a value this class handed out), or null.</summary>
    public Dvar? FromAddress(uint address)
    {
        if (address < DvarPoolBase || (address - DvarPoolBase) % DvarSize != 0)
            return null;
        uint index = (address - DvarPoolBase) / DvarSize;
        return index < (uint)g_dvarCount ? s_dvarPool[index] : null;
    }

    void Printf(string text) => Print?.Invoke(text);

    static string Text(ReadOnlySpan<byte> s) => System.Text.Encoding.Latin1.GetString(s);

    // ===========================================================================================================
    // Init
    // ===========================================================================================================

    // t6mp 0045d6f0 / server 00702730: Dvar_Init (s_isDvarSystemActive = true, no callbacks, then its early
    // registrations, sv_cheats -> dvar_cheats among them) is generated with the rest of the boot catalog
    // (DvarCatalog.g.cs); Dvar_AddCommands (the console commands) has no console here.

    // ===========================================================================================================
    // Registration
    // ===========================================================================================================

    // server 007018c0: _Dvar_RegisterBool.
    public Dvar Dvar_RegisterBool(ReadOnlySpan<byte> dvarName, bool value, uint flags, string? description)
    {
        var v = new DvarValue();
        v.Enabled = value;
        return Dvar_RegisterVariant(dvarName, DvarType.Bool, flags, v, default, description);
    }

    // server 00701930: _Dvar_RegisterInt.
    public Dvar Dvar_RegisterInt(ReadOnlySpan<byte> dvarName, int value, int min, int max, uint flags, string? description)
    {
        var v = new DvarValue { Integer = value };
        return Dvar_RegisterVariant(dvarName, DvarType.Int, flags, v, DvarLimits.Int(min, max), description);
    }

    // The FLOAT registration the engine inlines as Dvar_RegisterVariant(name, DVAR_TYPE_FLOAT, flags, {value},
    // {min, max}) (Com_InitDvars' lui_timescale, Dvar_Init's cg_fov_default).
    public Dvar Dvar_RegisterFloat(ReadOnlySpan<byte> dvarName, float value, float min, float max, uint flags, string? description)
    {
        var v = new DvarValue { Value = value };
        return Dvar_RegisterVariant(dvarName, DvarType.Float, flags, v, DvarLimits.Float(min, max), description);
    }

    // server 00701ab0: _Dvar_RegisterString.
    public Dvar Dvar_RegisterString(ReadOnlySpan<byte> dvarName, ReadOnlySpan<byte> value, uint flags, string? description) =>
        Dvar_RegisterVariant(dvarName, DvarType.String, flags, DvarValue.OfString(value), default, description);

    // server 00701b20: _Dvar_RegisterEnum (the domain counts the NULL-terminated list).
    public Dvar Dvar_RegisterEnum(ReadOnlySpan<byte> dvarName, byte[][] valueList, int defaultIndex, uint flags, string? description)
    {
        var v = new DvarValue { Integer = defaultIndex };
        return Dvar_RegisterVariant(dvarName, DvarType.Enum, flags, v, DvarLimits.Enumeration(valueList), description);
    }

    // server 00701a20: _Dvar_RegisterVec3.
    public Dvar Dvar_RegisterVec3(ReadOnlySpan<byte> dvarName, float x, float y, float z, float min, float max, uint flags,
                                  string? description)
    {
        var v = new DvarValue();
        v.SetVector(0, x);
        v.SetVector(1, y);
        v.SetVector(2, z);
        return Dvar_RegisterVariant(dvarName, DvarType.Float3, flags, v, DvarLimits.Float(min, max), description);
    }

    // server 00701b90: _Dvar_RegisterColor. Each channel clamped to [0, 1] and packed as
    // (byte)(int)(c * 255.0f + delta_min (0.001f) + 2^-30) (the ROUND of the reference with its two rounding
    // constants 00ea2ac8 and 3e10000000000000).
    public Dvar Dvar_RegisterColor(ReadOnlySpan<byte> dvarName, float r, float g, float b, float a, uint flags, string? description)
    {
        var v = new DvarValue();
        v.W0 = PackRegisterColorChannel(r) | PackRegisterColorChannel(g) << 8 | PackRegisterColorChannel(b) << 16 |
               PackRegisterColorChannel(a) << 24;
        return Dvar_RegisterVariant(dvarName, DvarType.Color, flags, v, default, description);
    }

    static uint PackRegisterColorChannel(float c)
    {
        if (c - 1.0f >= 0.0f)
            c = 1.0f;
        if (-c >= 0.0f)
            c = 0.0f;
        return (byte)(int)Math.Round((double)(c * 255.0f + 0.001f) + 9.313225746154785e-10, MidpointRounding.ToEven);
    }

    // server 00701800: Dvar_RegisterVariant.
    public Dvar Dvar_RegisterVariant(ReadOnlySpan<byte> dvarName, DvarType type, uint flags, DvarValue value, DvarLimits domain,
                                     string? description)
    {
        int dvarHash = T6UiAssets.ComHashString(dvarName);
        var dvar = Dvar_FindMalleableVar(dvarHash);
        if (dvar != null)
        {
            Dvar_Reregister(dvar, dvarName, type, flags, value, domain, description);
            return dvar;
        }
        return Dvar_RegisterNew(dvarName, type, flags, value, domain, description);
    }

    // server 007015a0: Dvar_RegisterNew. "Can't create dvar '%s': %i dvars already exist" past 0x1000.
    Dvar Dvar_RegisterNew(ReadOnlySpan<byte> dvarName, DvarType type, uint flags, DvarValue value, DvarLimits domain,
                          string? description)
    {
        int index = g_dvarCount;
        if (index > 0xfff)
            throw new InvalidOperationException($"Can't create dvar '{Text(dvarName)}': {0x1000} dvars already exist");
        var dvar = new Dvar { Address = DvarPoolBase + (uint)index * DvarSize };
        s_dvarPool[index] = dvar;
        g_dvarCount = index + 1;
        dvar.Type = type;
        dvar.Name = dvarName.ToArray();
        // current, latched and reset all take the value (the per-type copies of the reference copy 2 / 3 / 4 / all
        // dwords; the port copies the whole union, identical for the dwords the type uses).
        if (type == DvarType.String)
        {
            value = DvarValue.OfString(value.Str);
        }
        dvar.Current = value;
        dvar.Latched = value;
        dvar.Reset = value;
        dvar.Domain = domain;
        dvar.Modified = false;
        dvar.Flags = flags;
        dvar.Description = description;
        int hash = T6UiAssets.ComHashString(dvarName);
        dvar.Hash = hash;
        dvar.HashNext = s_dvarHashTable[hash & 0x3ff];
        s_dvarHashTable[hash & 0x3ff] = dvar;
        ++Version;
        return dvar;
    }

    // server 00701460: Dvar_Reregister.
    void Dvar_Reregister(Dvar dvar, ReadOnlySpan<byte> dvarName, DvarType type, uint flags, DvarValue resetValue, DvarLimits domain,
                         string? description)
    {
        if (((dvar.Flags ^ flags) & DVAR_EXTERNAL) != 0)
            Dvar_ReinterpretDvar(dvar, dvarName, type, flags, resetValue, domain);
        if ((dvar.Flags & DVAR_EXTERNAL) != 0 && dvar.Type != type)
            Dvar_MakeExplicitType(dvar, type, flags, resetValue, domain);
        dvar.Flags |= flags;
        ++Version;
        if (description != null)
            dvar.Description = description;
        if ((sbyte)(byte)dvar.Flags < 0 && dvar_cheats != null && !dvar_cheats.Current.Enabled)
        {
            Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.Internal);
            Dvar_SetLatchedValue(dvar, dvar.Reset);
        }
        if ((dvar.Flags & DVAR_LATCH) != 0)
            Dvar_SetVariant(dvar, dvar.Latched, DvarSetSource.Internal);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // server 007013d0: Dvar_ReinterpretDvar. An "External Dvar" (a name set before its owner registered it: a config
    // "set", Dvar_SetFromStringByName) registered for real: unregister it (back to a string), drop the external flag,
    // take the registering name and convert the text value to the registered type. The other way round (a registered
    // dvar re-registered as external) changes nothing. FreeStringInternal of the old name is memory management.
    // ---------------------------------------------------------------------------------------------------------------
    void Dvar_ReinterpretDvar(Dvar dvar, ReadOnlySpan<byte> dvarName, DvarType type, uint flags, DvarValue value, DvarLimits domain)
    {
        if ((dvar.Flags & DVAR_EXTERNAL) != 0 && (flags & DVAR_EXTERNAL) == 0)
        {
            Dvar_PerformUnregistration(dvar);
            dvar.Flags &= ~DVAR_EXTERNAL;
            dvar.Name = dvarName.ToArray();
            Dvar_MakeExplicitType(dvar, type, flags, value, domain);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // server 00700dd0: Dvar_PerformUnregistration. Marks the dvar external (its name becomes an interned copy: the
    // same bytes here) and, unless it already is one, turns it into a STRING dvar whose current and latched text is
    // Dvar_ValueToString(latched) and whose reset text is Dvar_ValueToString(reset).
    // ---------------------------------------------------------------------------------------------------------------
    static void Dvar_PerformUnregistration(Dvar dvar)
    {
        dvar.Flags |= DVAR_EXTERNAL;
        if (dvar.Type != DvarType.String)
        {
            var current = DvarValue.OfString(Dvar_ValueToString(dvar, dvar.Latched));
            var reset = DvarValue.OfString(Dvar_ValueToString(dvar, dvar.Reset));
            dvar.Current = current;
            dvar.Latched = current;
            dvar.Reset = reset;
            dvar.Type = DvarType.String;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // server 007011d0: Dvar_MakeExplicitType. The dvar takes the registered type and domain; its current value is its
    // text converted to that type (Dvar_StringToValue; a type outside BOOL..COLOR_XYZ reads 0) clamped to the domain
    // (Dvar_ClampValueToDomain), unless the registration is read-only (0x40) or a cheat (0x80) while sv_cheats is off,
    // which take the reset value. Reset = the registered reset value (Dvar_UpdateResetValue); current = latched = the
    // converted value (Dvar_UpdateValue); g_dvar_modifiedFlags |= flags. The string interning / freeing is memory
    // management.
    // ---------------------------------------------------------------------------------------------------------------
    void Dvar_MakeExplicitType(Dvar dvar, DvarType type, uint flags, DvarValue resetValue, DvarLimits domain)
    {
        byte[] text = dvar.Current.Str ?? [];
        dvar.Domain = domain;
        dvar.Type = type;
        DvarValue currentValue;
        if ((flags & DVAR_ROM) == 0 && ((sbyte)(byte)flags >= 0 || dvar_cheats == null || dvar_cheats.Current.Enabled))
        {
            DvarValue parsed = type is >= DvarType.Bool and <= DvarType.ColorXyz ? Dvar_StringToValue(type, text, domain) : new DvarValue();
            currentValue = Dvar_ClampValueToDomain(type, parsed, resetValue, domain);
        }
        else
        {
            currentValue = resetValue;
        }
        Dvar_UpdateResetValue(dvar, resetValue);
        Dvar_UpdateValue(dvar, currentValue);
        g_dvar_modifiedFlags |= flags;
    }

    // server 00700f10: Dvar_UpdateResetValue (the words the type uses; a STRING takes its own copy).
    static void Dvar_UpdateResetValue(Dvar dvar, DvarValue value) =>
        dvar.Reset = dvar.Type == DvarType.String ? DvarValue.OfString(value.Str) : CopyTypeWords(dvar.Type, value);

    // server 00701040: Dvar_UpdateValue (current and latched).
    static void Dvar_UpdateValue(Dvar dvar, DvarValue value)
    {
        if (dvar.Type == DvarType.String)
        {
            dvar.Current = DvarValue.OfString(value.Str);
            dvar.Latched = dvar.Current;
            return;
        }
        dvar.Current = CopyTypeWords(dvar.Type, value);
        dvar.Latched = CopyTypeWords(dvar.Type, value);
    }

    // The per-type copies of Dvar_UpdateResetValue / Dvar_UpdateValue: FLOAT_2 two dwords, FLOAT_3 / LINEAR_COLOR_RGB /
    // COLOR_XYZ three, every other type the whole union (the words not copied are the cleared slot's zeros).
    static DvarValue CopyTypeWords(DvarType type, DvarValue value)
    {
        var dest = new DvarValue();
        switch (type)
        {
            case DvarType.Float2:
                dest.W0 = value.W0;
                dest.W1 = value.W1;
                return dest;
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                dest.W0 = value.W0;
                dest.W1 = value.W1;
                dest.W2 = value.W2;
                return dest;
            default:
                return value;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // server 006ff900: Dvar_ClampValueToDomain. BOOL -> 0 / 1; FLOAT and each vector component -> [min, max]; INT ->
    // [min, max]; ENUM outside [0, count) -> the reset value; INT64 -> [min, max] (signed); other types unchanged.
    // ---------------------------------------------------------------------------------------------------------------
    static DvarValue Dvar_ClampValueToDomain(DvarType type, DvarValue value, DvarValue resetValue, DvarLimits domain)
    {
        switch (type)
        {
            case DvarType.Bool:
                value.W0 = (byte)value.W0 != 0 ? 1u : 0u;
                break;
            case DvarType.Float:
                value.SetVector(0, ClampComponent(value.Vector(0), domain));
                break;
            case DvarType.Float2:
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
            case DvarType.Float4:
            {
                int n = type == DvarType.Float2 ? 2 : type == DvarType.Float4 ? 4 : 3;
                for (int i = 0; i < n; ++i)
                    value.SetVector(i, ClampComponent(value.Vector(i), domain));
                break;
            }
            case DvarType.Int:
                if (value.Integer < domain.IntMin)
                    value.Integer = domain.IntMin;
                else if (value.Integer > domain.IntMax)
                    value.Integer = domain.IntMax;
                break;
            case DvarType.Enum:
                if (value.Integer < 0 || value.Integer >= domain.StringCount)
                    value.Integer = resetValue.Integer;
                break;
            case DvarType.Int64:
                if (value.Integer64 < domain.Int64Min)
                    value.Integer64 = domain.Int64Min;
                else if (value.Integer64 > domain.Int64Max)
                    value.Integer64 = domain.Int64Max;
                break;
        }
        return value;
    }

    // min <= v (else min), then v <= max (else max): the comiss pair of each component.
    static float ClampComponent(float v, in DvarLimits domain)
    {
        if (!(domain.ValueMin <= v))
            return domain.ValueMin;
        if (domain.ValueMax < v)
            return domain.ValueMax;
        return v;
    }

    // ===========================================================================================================
    // Lookup
    // ===========================================================================================================

    // server 00700a20: Dvar_FindMalleableVar (t6mp 005afaf0 -> 008c8780).
    public Dvar? Dvar_FindMalleableVar(int dvarHash)
    {
        for (var dvar = s_dvarHashTable[dvarHash & 0x3ff]; dvar != null; dvar = dvar.HashNext)
        {
            if (dvar.Hash == dvarHash)
                return dvar;
        }
        return null;
    }

    // t6mp 0069f890: Dvar_IsValidName: a non-NULL name whose every character is isalnum (the "C" locale; a byte above
    // 0x7f is a negative char there, not alphanumeric) or '_' (an empty name passes).
    internal static bool Dvar_IsValidName(ReadOnlySpan<byte> name)
    {
        foreach (byte c in name)
        {
            bool alnum = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            if (!alnum && c != '_')
                return false;
        }
        return true;
    }

    // server 00700a90: Dvar_FindVar (t6mp 0042d410). NULL / "" -> NULL.
    public Dvar? Dvar_FindVar(ReadOnlySpan<byte> dvarName)
    {
        if (Lui.Lui.IsNull(dvarName) || dvarName.IsEmpty)
            return null;
        var dvar = Dvar_FindMalleableVar(T6UiAssets.ComHashString(dvarName));
        if (dvar == null)
        {
            string missed = Text(dvarName);
            if (missedNames_.Add(missed))
                MissedNamesInOrder.Add(missed);
            if (StandaloneUnknownDvars)
                dvar = Dvar_RegisterNew(dvarName, DvarType.Invalid, 0, new DvarValue(), default, "standalone test record");
        }
        return dvar;
    }

    /// <summary>Diagnostics (not retail state): every name Dvar_FindVar was asked for that no registration had made,
    /// in first-miss order. Retail answers NULL for them as the port does; a check lists them.</summary>
    public readonly List<string> MissedNamesInOrder = [];
    readonly HashSet<string> missedNames_ = [];

    /// <summary>
    /// TEST DOUBLE, off by default (never product behaviour): the reference's headless LUI run
    /// (tools/lui/hks_selftest/lui_cod_seam_standalone.cpp, LUI_CoD_Seam_DvarFindVar) answers every unknown name with
    /// a type-0 record whose value reads as zero / "" (its get pushes nil). Retail registers the engine's whole boot
    /// dvar set instead; the port registers only the LUI set (Dvars.Registrations.cs) until the boot catalog exists, so
    /// a headless check enables this to reach past the Lua modules that read other engine dvars.
    /// </summary>
    public bool StandaloneUnknownDvars;

    /// <summary>Dvar_FindVar by a managed name (Latin-1).</summary>
    public Dvar? Dvar_FindVar(string dvarName)
    {
        if (dvarName.Length <= 256)
        {
            Span<byte> buf = stackalloc byte[256];
            int len = System.Text.Encoding.Latin1.GetBytes(dvarName, buf);
            return Dvar_FindVar(buf[..len]);
        }
        return Dvar_FindVar(System.Text.Encoding.Latin1.GetBytes(dvarName));
    }

    // t6mp 00401cd0 (named Dvar_GetStringOrEmpty in the reference's Ghidra project): dvar ? dvar->name : "".
    public static ReadOnlySpan<byte> Dvar_GetName(Dvar? dvar) => dvar == null ? ""u8 : dvar.Name;

    // ===========================================================================================================
    // Getters
    // ===========================================================================================================

    // server 00700ac0: Dvar_GetBool. NULL -> false; BOOL -> current.enabled; else atoi(current.string). Retail reads
    // the value dword as a char * for every non-BOOL type; only a STRING dvar holds one, so the other types are a
    // loud trap (retail: a read through an integer "pointer").
    public static bool Dvar_GetBool(Dvar? dvar)
    {
        if (dvar == null)
            return false;
        if (dvar.Type == DvarType.Bool)
            return dvar.Current.Enabled;
        return CRuntime.Atoi(CurrentStringOrTrap(dvar, 0x00700ac0)) != 0;
    }

    // server 00700af0: Dvar_GetInt. INT / ENUM -> integer; BOOL -> enabled; FLOAT -> (int)value (cvttss2si); else
    // atoi(current.string).
    public static int Dvar_GetInt(Dvar? dvar)
    {
        if (dvar == null)
            return 0;
        switch (dvar.Type)
        {
            case DvarType.Int:
            case DvarType.Enum:
                return dvar.Current.Integer;
            case DvarType.Bool:
                return dvar.Current.Enabled ? 1 : 0;
            case DvarType.Float:
                return Cvttss2si(dvar.Current.Value);
            default:
                return CRuntime.Atoi(CurrentStringOrTrap(dvar, 0x00700af0));
        }
    }

    // server 00700b30: Dvar_GetInt64.
    public static long Dvar_GetInt64(Dvar? dvar)
    {
        if (dvar == null)
            return 0;
        switch (dvar.Type)
        {
            case DvarType.Int:
            case DvarType.Enum:
                return dvar.Current.Integer;
            case DvarType.Bool:
                return dvar.Current.Enabled ? 1 : 0;
            case DvarType.Int64:
                return dvar.Current.Integer64;
            case DvarType.Float:
                return Cvttss2si(dvar.Current.Value);
            default:
                return CRuntime.Atoi64(CurrentStringOrTrap(dvar, 0x00700b30));
        }
    }

    // server 00700b80: Dvar_GetFloat (naked: NULL -> 0; FLOAT -> fld value; INT -> fild integer; else
    // atof(current.string)). The x87 result is returned as a float to every caller the port has.
    public static float Dvar_GetFloat(Dvar? dvar)
    {
        if (dvar == null)
            return 0.0f;
        if (dvar.Type == DvarType.Float)
            return dvar.Current.Value;
        if (dvar.Type == DvarType.Int)
            return dvar.Current.Integer;
        return (float)CRuntime.Atof(CurrentStringOrTrap(dvar, 0x00700b80));
    }

    // server 00700c10: Dvar_GetString. ENUM -> the enum string (stringCount != 0), else the current string; NULL -> "".
    // Retail returns the value dword as a char * for every non-ENUM type; non-STRING types are a loud trap.
    public static ReadOnlySpan<byte> Dvar_GetString(Dvar? dvar)
    {
        if (dvar != null)
        {
            if (dvar.Type != DvarType.Enum)
                return CurrentStringOrTrap(dvar, 0x00700c10);
            if (dvar.Domain.StringCount != 0)
                return dvar.Domain.EnumStrings![dvar.Current.Integer];
        }
        return ""u8;
    }

    // server 00700c40: Dvar_GetVariantString. NULL -> ""; else Dvar_ValueToString(current).
    public static byte[] Dvar_GetVariantString(Dvar? dvar) => dvar == null ? [] : Dvar_ValueToString(dvar, dvar.Current);

    // server 006ff8d0: Dvar_DisplayableValue (t6mp 0058eac0).
    public static byte[] Dvar_DisplayableValue(Dvar dvar) => Dvar_ValueToString(dvar, dvar.Current);

    // server 00700cf0: Dvar_GetDomainEnumStrings. NULL -> NULL.
    public static byte[][]? Dvar_GetDomainEnumStrings(Dvar? dvar) => dvar?.Domain.EnumStrings;

    // server 00700bb0 / 00700be0: Dvar_GetVec2 / Dvar_GetVec3 (NULL -> origin).
    public static (float X, float Y) Dvar_GetVec2(Dvar? dvar) =>
        dvar == null ? (0.0f, 0.0f) : (dvar.Current.Vector(0), dvar.Current.Vector(1));

    public static (float X, float Y, float Z) Dvar_GetVec3(Dvar? dvar) =>
        dvar == null ? (0.0f, 0.0f, 0.0f) : (dvar.Current.Vector(0), dvar.Current.Vector(1), dvar.Current.Vector(2));

    // server 00700c70: Dvar_GetUnpackedColor (t6mp 006d7850). COLOR -> the packed bytes, else
    // Dvar_StringToColor(current.string); each byte * (1 / 255.0f) (3b808081).
    public static void Dvar_GetUnpackedColor(Dvar dvar, Span<float> expandedColor)
    {
        uint packed;
        if (dvar.Type == DvarType.Color)
        {
            packed = dvar.Current.W0;
        }
        else
        {
            Span<byte> c = stackalloc byte[4];
            Dvar_StringToColor(c, CurrentStringOrTrap(dvar, 0x00700c70));
            packed = BitConverter.ToUInt32(c);
        }
        const float scale = 0.003921569f;   // 3b808081
        expandedColor[0] = (packed & 0xff) * scale;
        expandedColor[1] = (packed >> 8 & 0xff) * scale;
        expandedColor[2] = (packed >> 16 & 0xff) * scale;
        expandedColor[3] = (packed >> 24) * scale;
    }

    // (int)f as MSVC compiles it (cvttss2si): truncation toward zero, 0x80000000 for NaN / out of range.
    static int Cvttss2si(float f) => f >= -2147483648.0f && f < 2147483648.0f ? (int)f : int.MinValue;

    static ReadOnlySpan<byte> CurrentStringOrTrap(Dvar dvar, uint serverAddress)
    {
        if (dvar.Type == DvarType.String)
            return dvar.Current.Str ?? [];
        if (dvar.Type == DvarType.Invalid)
            return ""u8;   // a StandaloneUnknownDvars test record (zeroed, as the reference's standalone record)
        throw new HksTrapException(serverAddress,
            $"dvar {dvar.NameText} of type {dvar.Type} read as a string (retail dereferences the value dword)");
    }

    // server 007004b0: Dvar_HasLatchedValue.
    public static bool Dvar_HasLatchedValue(Dvar dvar) => !Dvar_ValuesEqual(dvar.Type, dvar.Current, dvar.Latched);

    /// <summary>Commits a latched dvar's pending value to current (as R_Init / vid_restart 00736210 does).</summary>
    public void Dvar_MakeLatchedValueCurrent(Dvar? dvar)
    {
        if (dvar != null && Dvar_HasLatchedValue(dvar))
            Dvar_SetVariant(dvar, dvar.Latched, DvarSetSource.Internal);
    }

    // ===========================================================================================================
    // Value conversions
    // ===========================================================================================================

    // server 006ff330: Dvar_ValueToString (va: retail printf formatting through hks_sprintf's MSVC semantics).
    public static byte[] Dvar_ValueToString(Dvar dvar, DvarValue value)
    {
        switch (dvar.Type)
        {
            case DvarType.Bool:
                return value.Enabled ? "1"u8.ToArray() : "0"u8.ToArray();
            case DvarType.Float:
                return Hks.Hks.hks_sprintf("%g"u8, [(double)value.Value]);
            case DvarType.Float2:
                return Hks.Hks.hks_sprintf("%g %g"u8, [(double)value.Vector(0), (double)value.Vector(1)]);
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                return Hks.Hks.hks_sprintf("%g %g %g"u8, [(double)value.Vector(0), (double)value.Vector(1), (double)value.Vector(2)]);
            case DvarType.Float4:
                return Hks.Hks.hks_sprintf("%g %g %g %g"u8,
                    [(double)value.Vector(0), (double)value.Vector(1), (double)value.Vector(2), (double)value.Vector(3)]);
            case DvarType.Int:
                return Hks.Hks.hks_sprintf("%i"u8, [value.Integer]);
            case DvarType.Enum:
                if (dvar.Domain.StringCount != 0)
                    return dvar.Domain.EnumStrings![value.Integer];
                return [];
            case DvarType.String:
                return value.Str ?? [];
            case DvarType.Color:
                const float scale = 0.003921569f;
                return Hks.Hks.hks_sprintf("%g %g %g %g"u8,
                    [(double)(value.Color(0) * scale), (double)(value.Color(1) * scale), (double)(value.Color(2) * scale),
                     (double)(value.Color(3) * scale)]);
            case DvarType.Int64:
                return Hks.Hks.hks_sprintf("%lli"u8, [value.Integer64]);
            default:
                return [];
        }
    }

    // server 006ff780: Dvar_StringToValue (dispatchIndex = type - DVAR_TYPE_BOOL).
    static DvarValue Dvar_StringToValue(DvarType type, ReadOnlySpan<byte> text, in DvarLimits limits)
    {
        var output = new DvarValue();
        switch (type)
        {
            case DvarType.Bool:
                output.Enabled = CRuntime.Atoi(text) != 0;
                return output;
            case DvarType.Float:
                output.Value = (float)CRuntime.Atof(text);
                return output;
            case DvarType.Float2:
            {
                Span<float> f = stackalloc float[2];
                CRuntime.ScanFloats(text, f, parenthesised: false);
                output.SetVector(0, f[0]);
                output.SetVector(1, f[1]);
                return output;
            }
            case DvarType.Float4:
            {
                Span<float> f = stackalloc float[4];
                CRuntime.ScanFloats(text, f, parenthesised: false);
                for (int i = 0; i < 4; ++i)
                    output.SetVector(i, f[i]);
                return output;
            }
            case DvarType.Int:
                output.Integer = CRuntime.Atoi(text);
                return output;
            case DvarType.String:
                return DvarValue.OfString(text);
            case DvarType.Enum:
                output.Integer = Dvar_StringToEnum(limits, text);
                return output;
            case DvarType.Color:
            {
                Span<byte> c = stackalloc byte[4];
                Dvar_StringToColor(c, text);
                output.W0 = BitConverter.ToUInt32(c);
                return output;
            }
            case DvarType.Int64:
                output.Integer64 = CRuntime.Atoi64(text);
                return output;
            default:
            {
                // FLOAT_3 / LINEAR_COLOR_RGB / COLOR_XYZ: "%g %g %g", or "( %g, %g, %g )" when the text starts with '('.
                Span<float> f = stackalloc float[3];
                CRuntime.ScanFloats(text, f, parenthesised: !text.IsEmpty && text[0] == (byte)'(');
                for (int i = 0; i < 3; ++i)
                    output.SetVector(i, f[i]);
                return output;
            }
        }
    }

    // server 006ff540: Dvar_StringToEnum. Case-insensitive exact name, then a decimal index in range, then a
    // case-insensitive prefix match of the whole text; -1337 when nothing matches.
    public static int Dvar_StringToEnum(in DvarLimits domain, ReadOnlySpan<byte> text)
    {
        int count = domain.StringCount;
        for (int i = 0; i < count; ++i)
        {
            if (CRuntime.StrnICmp(text, domain.EnumStrings![i], 0x7fffffff) == 0)
                return i;
        }
        int value = 0;
        if (!text.IsEmpty)
        {
            foreach (byte c in text)
            {
                if ((sbyte)c < '0' || (sbyte)c > '9')
                    return -0x539;
                value = unchecked((sbyte)c - 0x30 + value * 10);
            }
            if (value < 0)
                goto prefix;
        }
        if (value < count)
            return value;
        prefix:
        for (int i = 0; i < count; ++i)
        {
            if (CRuntime.StrnICmp(text, domain.EnumStrings![i], text.Length) == 0)
                return i;
        }
        return -0x539;
    }

    // server 006ff600: Dvar_StringToColor. sscanf "%g %g %g %g" (missing components 0), each clamped to [0, 1] and
    // packed as (byte)(int)ROUND(c * 255.0f + 2^-30).
    public static void Dvar_StringToColor(Span<byte> color, ReadOnlySpan<byte> text)
    {
        Span<float> f = stackalloc float[4];
        CRuntime.ScanFloats(text, f, parenthesised: false);
        for (int i = 0; i < 4; ++i)
        {
            float c = f[i];
            if (c - 1.0f >= 0.0f)
                c = 1.0f;
            if (-c >= 0.0f)
                c = 0.0f;
            color[i] = (byte)(int)Math.Round((double)(c * 255.0f) + 9.313225746154785e-10, MidpointRounding.ToEven);
        }
    }

    // server 00700210: Dvar_ValuesEqual.
    public static bool Dvar_ValuesEqual(DvarType type, in DvarValue val0, in DvarValue val1)
    {
        switch (type)
        {
            case DvarType.Bool:
                return val0.Enabled == val1.Enabled;
            case DvarType.Float:
                return val0.Value == val1.Value;
            case DvarType.Float2:
                return val0.Vector(0) == val1.Vector(0) && val0.Vector(1) == val1.Vector(1);
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                return val0.Vector(0) == val1.Vector(0) && val0.Vector(1) == val1.Vector(1) && val0.Vector(2) == val1.Vector(2);
            case DvarType.Float4:
                // Vec4Compare (server 006feda0): all four components equal.
                return val0.Vector(0) == val1.Vector(0) && val0.Vector(1) == val1.Vector(1) &&
                       val0.Vector(2) == val1.Vector(2) && val0.Vector(3) == val1.Vector(3);
            case DvarType.Int:
            case DvarType.Color:
            case DvarType.Enum:
                return val0.Integer == val1.Integer;
            case DvarType.String:
                return (val0.Str ?? []).AsSpan().SequenceEqual(val1.Str ?? []);
            case DvarType.Int64:
                return val0.W0 == val1.W0 && val0.W1 == val1.W1;
            default:
                return false;
        }
    }

    // server 006ffb60: Dvar_ValueInDomain.
    public static bool Dvar_ValueInDomain(DvarType type, in DvarValue value, in DvarLimits domain)
    {
        switch (type)
        {
            case DvarType.Bool:
            case DvarType.String:
            case DvarType.Color:
                return true;
            case DvarType.Float:
                return domain.ValueMin <= value.Value && value.Value <= domain.ValueMax;
            case DvarType.Float2:
                return ComponentsInDomain(value, domain, 2);
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                return ComponentsInDomain(value, domain, 3);
            case DvarType.Float4:
                return ComponentsInDomain(value, domain, 4);
            case DvarType.Int:
                return domain.IntMin <= value.Integer && value.Integer <= domain.IntMax;
            case DvarType.Enum:
                return !((value.Integer < 0 || domain.StringCount <= value.Integer) && value.Integer != 0);
            case DvarType.Int64:
                return domain.Int64Min <= value.Integer64 && value.Integer64 <= domain.Int64Max;
            default:
                return false;
        }
    }

    static bool ComponentsInDomain(in DvarValue value, in DvarLimits domain, int count)
    {
        for (int i = 0; i < count; ++i)
        {
            float f = value.Vector(i);
            if (!(domain.ValueMin <= f && f <= domain.ValueMax))
                return false;
        }
        return true;
    }

    // ===========================================================================================================
    // Setters
    // ===========================================================================================================

    // server 007031d0: Dvar_CanSetConfigDvar (see the file header: the caller is always the main thread).
    bool Dvar_CanSetConfigDvar(Dvar? dvar)
    {
        if (dvar == null)
            return false;
        if ((dvar.Flags & DVAR_CONFIG) != 0)
            return s_canSetConfigDvars;
        return true;
    }

    // server 00700500: Dvar_CanChangeValue.
    bool Dvar_CanChangeValue(Dvar? dvar, in DvarValue value, DvarSetSource source)
    {
        if (dvar == null)
            return false;
        if (Dvar_ValuesEqual(dvar.Type, value, dvar.Reset))
            return true;
        uint flags = dvar.Flags;
        string format;
        if ((flags & DVAR_ROM) != 0)
            format = "{0} is read only.\n";
        else if ((flags & DVAR_WRITEPROTECTED) != 0)
            format = "{0} is write protected.\n";
        else
        {
            if ((sbyte)(byte)flags >= 0)
                return true;
            if (dvar_cheats!.Current.Enabled)
                return true;
            if (source != DvarSetSource.External && source != DvarSetSource.Script)
                return true;
            format = "{0} is cheat protected.\n";
        }
        Printf(string.Format(CultureInfo.InvariantCulture, format, dvar.NameText));
        return false;
    }

    // server 00700380: Dvar_SetLatchedValue.
    static void Dvar_SetLatchedValue(Dvar dvar, in DvarValue value)
    {
        switch (dvar.Type)
        {
            case DvarType.Float2:
                dvar.Latched.W0 = value.W0;
                dvar.Latched.W1 = value.W1;
                return;
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                dvar.Latched.W0 = value.W0;
                dvar.Latched.W1 = value.W1;
                dvar.Latched.W2 = value.W2;
                return;
            case DvarType.String:
                dvar.Latched = DvarValue.OfString(value.Str);
                return;
            default:
                // FLOAT_4 and the scalar types copy the whole union.
                dvar.Latched = value;
                return;
        }
    }

    // server 007005f0: Dvar_SetVariant.
    public void Dvar_SetVariant(Dvar? dvar, DvarValue value, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0 || !Dvar_CanSetConfigDvar(dvar))
            return;
        if (!Dvar_ValueInDomain(dvar.Type, value, dvar.Domain))
        {
            Printf($"'{Text(Dvar_ValueToString(dvar, value))}' is not a valid value for dvar '{dvar.NameText}'\n");
            Printf($"  {Text(Dvar_DomainToString(dvar.Type, dvar.Domain))}\n");   // Dvar_PrintDomain 007001b0
            if (dvar.Type == DvarType.Enum)
                Dvar_SetVariant(dvar, dvar.Reset, source);
            return;
        }
        if (source == DvarSetSource.External || source == DvarSetSource.Script)
        {
            if (!Dvar_CanChangeValue(dvar, value, source))
                return;
            if ((dvar.Flags & DVAR_LATCH) != 0)
            {
                Dvar_SetLatchedValue(dvar, value);
                if (!Dvar_ValuesEqual(dvar.Type, dvar.Latched, dvar.Current))
                    Printf($"{dvar.NameText} will be changed upon restarting.\n");
                return;
            }
        }
        if (Dvar_ValuesEqual(dvar.Type, dvar.Current, value))
        {
            Dvar_SetLatchedValue(dvar, dvar.Current);
            return;
        }
        g_dvar_modifiedFlags |= dvar.Flags;
        switch (dvar.Type)
        {
            case DvarType.Float2:
                dvar.Current.W0 = value.W0;
                dvar.Current.W1 = value.W1;
                dvar.Latched.W0 = value.W0;
                dvar.Latched.W1 = value.W1;
                break;
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                dvar.Current.W0 = value.W0;
                dvar.Current.W1 = value.W1;
                dvar.Current.W2 = value.W2;
                dvar.Latched.W0 = value.W0;
                dvar.Latched.W1 = value.W1;
                dvar.Latched.W2 = value.W2;
                break;
            case DvarType.String:
                dvar.Current = DvarValue.OfString(value.Str);
                dvar.Latched = dvar.Current;
                break;
            default:
                dvar.Current = value;
                dvar.Latched = value;
                break;
        }
        dvar.Modified = true;
        ++Version;
        if ((dvar.Flags & DVAR_CALLBACK) != 0)
        {
            // findCallBackForDvar(dvar)->needsCallback = true: no subsystem of the port registers a modified callback
            // (Dvar_SetModifiedCallback 00703070), so no dvar carries the flag.
            throw new HksTrapException(0x00703070, $"dvar {dvar.NameText} has a modified callback (not transcribed)");
        }
    }

    // server 00702470: Dvar_SetFromStringFromSource. The text is copied into a 1024-byte buffer (truncated, NUL at
    // 0x3ff); an ENUM text that matches nothing prints the domain and falls back to the reset value.
    public void Dvar_SetFromStringFromSource(Dvar? dvar, ReadOnlySpan<byte> text, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        ReadOnlySpan<byte> copy = Lui.Lui.IsNull(text) ? ""u8 : text[..Math.Min(text.Length, 0x3ff)];
        DvarValue value = dvar.Type is >= DvarType.Bool and <= DvarType.ColorXyz
            ? Dvar_StringToValue(dvar.Type, copy, dvar.Domain)
            : new DvarValue();
        if (dvar.Type == DvarType.Enum && value.Integer == -0x539)
        {
            Printf($"'{Text(copy)}' is not a valid value for dvar '{dvar.NameText}'\n");
            Printf($"  {Text(Dvar_DomainToString(dvar.Type, dvar.Domain))}\n");
            value = dvar.Reset;
        }
        Dvar_SetVariant(dvar, value, source);
    }

    // server 007025e0: Dvar_SetFromStringByName (unknown name: register it as an "External Dvar" string, 0x4000).
    public void Dvar_SetFromStringByName(ReadOnlySpan<byte> dvarName, ReadOnlySpan<byte> text) =>
        Dvar_SetFromStringByNameFromSource(dvarName, text, DvarSetSource.Internal);

    // server 00702580: Dvar_SetFromStringByNameFromSource.
    public Dvar Dvar_SetFromStringByNameFromSource(ReadOnlySpan<byte> dvarName, ReadOnlySpan<byte> text, DvarSetSource source)
    {
        if (!Lui.Lui.IsNull(dvarName) && !dvarName.IsEmpty)
        {
            var dvar = Dvar_FindMalleableVar(T6UiAssets.ComHashString(dvarName));
            if (dvar != null)
            {
                Dvar_SetFromStringFromSource(dvar, text, source);
                return dvar;
            }
        }
        return Dvar_RegisterString(dvarName, Lui.Lui.IsNull(text) ? ""u8 : text, DVAR_EXTERNAL, "External Dvar");
    }

    // server 00702640: Dvar_SetCommand (the console "set" path: source EXTERNAL).
    public void Dvar_SetCommand(ReadOnlySpan<byte> dvarName, ReadOnlySpan<byte> text)
    {
        if (!Lui.Lui.IsNull(dvarName) && !dvarName.IsEmpty)
        {
            var dvar = Dvar_FindMalleableVar(T6UiAssets.ComHashString(dvarName));
            if (dvar != null)
            {
                Dvar_SetFromStringFromSource(dvar, text, DvarSetSource.External);
                return;
            }
        }
        Dvar_RegisterString(dvarName, text, DVAR_EXTERNAL, "External Dvar");
    }

    // server 00701e40: Dvar_SetBoolFromSource (non-BOOL dvars get "1" / "0").
    public void Dvar_SetBoolFromSource(Dvar? dvar, bool value, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue v;
        if (dvar.Type == DvarType.Bool)
        {
            v = new DvarValue();
            v.Enabled = value;
        }
        else
        {
            v = DvarValue.OfString(value ? "1"u8 : "0"u8);
            // Retail hands the string pointer to Dvar_SetVariant, which reads it as the dvar's own type; only a
            // STRING dvar interprets it as text.
            if (dvar.Type != DvarType.String)
                throw new HksTrapException(0x00701e40, $"Dvar_SetBoolFromSource on {dvar.Type} dvar {dvar.NameText}");
        }
        Dvar_SetVariant(dvar, v, source);
    }

    // server 00702410: Dvar_SetBool (source INTERNAL).
    public void Dvar_SetBool(Dvar? dvar, bool value) => Dvar_SetBoolFromSource(dvar, value, DvarSetSource.Internal);

    // server 00701ea0: Dvar_SetIntFromSource (non INT / ENUM dvars get "%i").
    public void Dvar_SetIntFromSource(Dvar? dvar, int value, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue v;
        if (dvar.Type is DvarType.Int or DvarType.Enum)
        {
            v = new DvarValue { Integer = value };
        }
        else
        {
            if (dvar.Type != DvarType.String)
                throw new HksTrapException(0x00701ea0, $"Dvar_SetIntFromSource on {dvar.Type} dvar {dvar.NameText}");
            v = DvarValue.OfString(Hks.Hks.hks_sprintf("%i"u8, [value]));
        }
        Dvar_SetVariant(dvar, v, source);
    }

    // server 00701fa0: Dvar_SetFloatFromSource (non-FLOAT dvars get "%g").
    public void Dvar_SetFloatFromSource(Dvar? dvar, float value, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue v;
        if (dvar.Type == DvarType.Float)
        {
            v = new DvarValue { Value = value };
        }
        else
        {
            if (dvar.Type != DvarType.String)
                throw new HksTrapException(0x00701fa0, $"Dvar_SetFloatFromSource on {dvar.Type} dvar {dvar.NameText}");
            v = DvarValue.OfString(Hks.Hks.hks_sprintf("%g"u8, [(double)value]));
        }
        Dvar_SetVariant(dvar, v, source);
    }

    // t6mp 004ecdf0 / 006b0c30 / 0058e340: Dvar_SetVec2FromSource / Dvar_SetVec3FromSource / Dvar_SetVec4FromSource.
    // A dvar of the vector's own type (FLOAT_2; FLOAT_3, LINEAR_COLOR_RGB or COLOR_XYZ_TO_RGB; FLOAT_4) takes the
    // components; any other type gets the text "%g %g" / "%g %g %g" / "%g %g %g %g" (00c0f2b0 ...) handed to
    // Dvar_SetVariant (008c9130) as its value, which only a STRING dvar reads as text.
    public void Dvar_SetVecFromSource(Dvar? dvar, ReadOnlySpan<float> v, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        bool own = v.Length switch
        {
            2 => dvar.Type == DvarType.Float2,
            3 => dvar.Type is DvarType.Float3 or DvarType.LinearColorRgb or DvarType.ColorXyz,
            _ => dvar.Type == DvarType.Float4,
        };
        DvarValue value = new();
        if (own)
        {
            for (int i = 0; i < v.Length; ++i)
                value.SetVector(i, v[i]);
        }
        else
        {
            uint address = v.Length switch { 2 => 0x004ecdf0u, 3 => 0x006b0c30u, _ => 0x0058e340u };
            if (dvar.Type != DvarType.String)
                throw new HksTrapException(address, $"Dvar_SetVec{v.Length}FromSource on {dvar.Type} dvar {dvar.NameText}");
            ReadOnlySpan<byte> format = v.Length switch { 2 => "%g %g"u8, 3 => "%g %g %g"u8, _ => "%g %g %g %g"u8 };
            HksPrintfArg[] args = new HksPrintfArg[v.Length];
            for (int i = 0; i < v.Length; ++i)
                args[i] = (double)v[i];
            value = DvarValue.OfString(Hks.Hks.hks_sprintf(format, args));
        }
        Dvar_SetVariant(dvar, value, source);
    }

    // t6mp 005227d0: Dvar_SetInt64FromSource: an INT64 dvar takes the value; any other type the text "%lli" (00c00d68).
    public void Dvar_SetInt64FromSource(Dvar? dvar, long value, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue v;
        if (dvar.Type == DvarType.Int64)
        {
            v = new DvarValue { Integer64 = value };
        }
        else
        {
            if (dvar.Type != DvarType.String)
                throw new HksTrapException(0x005227d0, $"Dvar_SetInt64FromSource on {dvar.Type} dvar {dvar.NameText}");
            v = DvarValue.OfString(Hks.Hks.hks_sprintf("%lli"u8, [value]));
        }
        Dvar_SetVariant(dvar, v, source);
    }

    // server 007021b0: Dvar_SetStringFromSource. A STRING dvar takes the text (1024-byte copy); any other type
    // takes Dvar_StringToEnum(domain, text) as its value.
    public void Dvar_SetStringFromSource(Dvar? dvar, ReadOnlySpan<byte> text)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue v;
        if (dvar.Type == DvarType.String)
            v = DvarValue.OfString(Lui.Lui.IsNull(text) ? ""u8 : text[..Math.Min(text.Length, 0x3ff)]);
        else
            v = new DvarValue { Integer = Dvar_StringToEnum(dvar.Domain, text) };
        Dvar_SetVariant(dvar, v, DvarSetSource.Internal);
    }

    // server 00703040: Dvar_SetStringIfChanged.
    public void Dvar_SetStringIfChanged(Dvar? dvar, ReadOnlySpan<byte> newString)
    {
        if (dvar == null || Lui.Lui.IsNull(newString))
            return;
        if (!(dvar.Current.Str ?? []).AsSpan().SequenceEqual(newString))
            Dvar_SetStringFromSource(dvar, newString);
    }

    // The reset of Dvar_ResetDvars (server 00702be0) for one dvar: Dvar_SetVariant(dvar, reset, INTERNAL) (the
    // Engine.ResetDvar binding's effect).
    public void Dvar_Reset(Dvar? dvar)
    {
        if (dvar != null)
            Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.Internal);
    }

    // server 00702be0: Dvar_ResetDvars(filter).
    public void Dvar_ResetDvars(uint filter)
    {
        for (int i = 0; i < g_dvarCount; ++i)
        {
            var dvar = s_dvarPool[i];
            if ((dvar.Flags & filter) != 0)
                Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.Internal);
        }
    }

    // server 006ffd80: Dvar_DomainToString_Internal (the text Dvar_PrintDomain prints).
    public static byte[] Dvar_DomainToString(DvarType type, in DvarLimits domain)
    {
        const float FltMax = 3.4028235e+38f;
        switch (type)
        {
            case DvarType.Bool:
                return "Domain is 0 or 1"u8.ToArray();
            case DvarType.Float:
                if (domain.ValueMin == -FltMax)
                {
                    if (domain.ValueMax == FltMax)
                        return "Domain is any number"u8.ToArray();
                    return Hks.Hks.hks_sprintf("Domain is any number %g or smaller"u8, [(double)domain.ValueMax]);
                }
                if (domain.ValueMax == FltMax)
                    return Hks.Hks.hks_sprintf("Domain is any number %g or bigger"u8, [(double)domain.ValueMin]);
                return Hks.Hks.hks_sprintf("Domain is any number from %g to %g"u8, [(double)domain.ValueMin, (double)domain.ValueMax]);
            case DvarType.Float2:
                return VectorDomainToString(2, domain);
            case DvarType.Float3:
            case DvarType.LinearColorRgb:
            case DvarType.ColorXyz:
                return VectorDomainToString(3, domain);
            case DvarType.Float4:
                return VectorDomainToString(4, domain);
            case DvarType.Int:
                if (domain.IntMin != int.MinValue)
                {
                    if (domain.IntMax == int.MaxValue)
                        return Hks.Hks.hks_sprintf("Domain is any integer %i or bigger"u8, [domain.IntMin]);
                    return Hks.Hks.hks_sprintf("Domain is any integer from %i to %i"u8, [domain.IntMin, domain.IntMax]);
                }
                if (domain.IntMax != int.MaxValue)
                    return Hks.Hks.hks_sprintf("Domain is any integer %i or smaller"u8, [domain.IntMax]);
                return "Domain is any integer"u8.ToArray();
            case DvarType.Enum:
            {
                var text = new List<byte>("Domain is one of the following:"u8.ToArray());
                for (int i = 0; i < domain.StringCount; ++i)
                    text.AddRange(Hks.Hks.hks_sprintf("\n  %2i: %s"u8, [i, HksPrintfArg.Str(domain.EnumStrings![i])]));
                if (text.Count > 0x3ff)
                    text.RemoveRange(0x3ff, text.Count - 0x3ff);
                return [.. text];
            }
            case DvarType.String:
                return "Domain is any text"u8.ToArray();
            case DvarType.Color:
                return "Domain is any 4-component color, in RGBA format"u8.ToArray();
            case DvarType.Int64:
                if (domain.Int64Min != long.MinValue)
                {
                    if (domain.Int64Max == long.MaxValue)
                        return Hks.Hks.hks_sprintf("Domain is any integer %lli or bigger"u8, [domain.Int64Min]);
                    return Hks.Hks.hks_sprintf("Domain is any integer from %lli to %lli"u8, [domain.Int64Min, domain.Int64Max]);
                }
                if (domain.Int64Max != long.MaxValue)
                    return Hks.Hks.hks_sprintf("Domain is any integer %lli or smaller"u8, [domain.Int64Max]);
                return "Domain is any integer"u8.ToArray();
            default:
                return [];
        }
    }

    // server 006ffcc0: Dvar_VectorDomainToString.
    static byte[] VectorDomainToString(int components, in DvarLimits domain)
    {
        const float FltMax = 3.4028235e+38f;
        if (domain.ValueMin == -FltMax)
        {
            if (domain.ValueMax != FltMax)
                return Hks.Hks.hks_sprintf("Domain is any %iD vector with components %g or smaller"u8,
                                           [components, (double)domain.ValueMax]);
            return Hks.Hks.hks_sprintf("Domain is any %iD vector"u8, [components]);
        }
        if (domain.ValueMax != FltMax)
            return Hks.Hks.hks_sprintf("Domain is any %iD vector with components from %g to %g"u8,
                                       [components, (double)domain.ValueMin, (double)domain.ValueMax]);
        return Hks.Hks.hks_sprintf("Domain is any %iD vector with components %g or bigger"u8,
                                   [components, (double)domain.ValueMin]);
    }
}

/// <summary>
/// The C runtime conversions the dvar code calls (MSVC CRT, "C" locale): atoi / _atoi64 (strtol semantics: leading
/// whitespace, sign, decimal digits, clamped on overflow), atof (strtod), sscanf("%g ...") and I_strnicmp.
/// </summary>
internal static class CRuntime
{
    static bool IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\v' or (byte)'\f' or (byte)'\r';

    /// <summary>atoi (MSVC: strtol(s, NULL, 10), LONG_MAX / LONG_MIN on overflow).</summary>
    public static int Atoi(ReadOnlySpan<byte> s) => (int)Math.Clamp(Atoi64Core(s, out _), int.MinValue, int.MaxValue);

    /// <summary>_atoi64.</summary>
    public static long Atoi64(ReadOnlySpan<byte> s) => Atoi64Core(s, out _);

    static long Atoi64Core(ReadOnlySpan<byte> s, out int consumed)
    {
        int i = 0;
        while (i < s.Length && IsSpace(s[i]))
            ++i;
        bool negative = false;
        if (i < s.Length && (s[i] == (byte)'+' || s[i] == (byte)'-'))
        {
            negative = s[i] == (byte)'-';
            ++i;
        }
        long value = 0;
        bool overflow = false;
        int start = i;
        while (i < s.Length && s[i] >= (byte)'0' && s[i] <= (byte)'9')
        {
            int d = s[i] - '0';
            if (!overflow)
            {
                if (value > (long.MaxValue - d) / 10)
                    overflow = true;
                else
                    value = value * 10 + d;
            }
            ++i;
        }
        consumed = i == start ? 0 : i;
        if (overflow)
            return negative ? long.MinValue : long.MaxValue;
        return negative ? -value : value;
    }

    /// <summary>atof (strtod in the "C" locale): the longest valid prefix, 0 when there is none.</summary>
    public static double Atof(ReadOnlySpan<byte> s) => Strtod(s, out _);

    /// <summary>strtod: returns the value and the number of bytes consumed (0 when no conversion).</summary>
    public static double Strtod(ReadOnlySpan<byte> s, out int consumed)
    {
        int i = 0;
        while (i < s.Length && IsSpace(s[i]))
            ++i;
        int start = i;
        int j = i;
        if (j < s.Length && (s[j] == (byte)'+' || s[j] == (byte)'-'))
            ++j;
        int mantissaStart = j;
        while (j < s.Length && s[j] >= (byte)'0' && s[j] <= (byte)'9')
            ++j;
        if (j < s.Length && s[j] == (byte)'.')
        {
            ++j;
            while (j < s.Length && s[j] >= (byte)'0' && s[j] <= (byte)'9')
                ++j;
        }
        int mantissaDigits = j - mantissaStart - (s[mantissaStart..j].IndexOf((byte)'.') >= 0 ? 1 : 0);
        if (mantissaDigits <= 0)
        {
            consumed = 0;
            return 0.0;
        }
        if (j < s.Length && (s[j] == (byte)'e' || s[j] == (byte)'E'))
        {
            int k = j + 1;
            if (k < s.Length && (s[k] == (byte)'+' || s[k] == (byte)'-'))
                ++k;
            int expDigits = k;
            while (k < s.Length && s[k] >= (byte)'0' && s[k] <= (byte)'9')
                ++k;
            if (k > expDigits)
                j = k;
        }
        consumed = j;
        return double.Parse(System.Text.Encoding.ASCII.GetString(s[start..j]), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// sscanf(text, "%g %g ...", ...) into <paramref name="values"/> (pre-zeroed components keep 0 once a conversion
    /// fails), or "( %g, %g, %g )" when <paramref name="parenthesised"/>.
    /// </summary>
    public static void ScanFloats(ReadOnlySpan<byte> text, Span<float> values, bool parenthesised)
    {
        values.Clear();
        int i = 0;
        if (parenthesised)
        {
            i = SkipSpaces(text, i);
            if (i >= text.Length || text[i] != (byte)'(')
                return;
            ++i;
        }
        for (int n = 0; n < values.Length; ++n)
        {
            if (n > 0)
            {
                // The format's whitespace (and "," in the parenthesised form) between conversions.
                i = SkipSpaces(text, i);
                if (parenthesised)
                {
                    if (i >= text.Length || text[i] != (byte)',')
                        return;
                    ++i;
                }
            }
            i = SkipSpaces(text, i);
            double d = Strtod(text[i..], out int used);
            if (used == 0)
                return;
            values[n] = (float)d;
            i += used;
        }
    }

    static int SkipSpaces(ReadOnlySpan<byte> s, int i)
    {
        while (i < s.Length && IsSpace(s[i]))
            ++i;
        return i;
    }

    /// <summary>I_strnicmp (q_shared: ASCII case folding, compares up to <paramref name="n"/> bytes or the NUL).</summary>
    public static int StrnICmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int n)
    {
        for (int i = 0; i < n; ++i)
        {
            int c1 = i < a.Length ? a[i] : 0;
            int c2 = i < b.Length ? b[i] : 0;
            if (c1 != c2)
            {
                if (c1 is >= 'a' and <= 'z')
                    c1 -= 0x20;
                if (c2 is >= 'a' and <= 'z')
                    c2 -= 0x20;
                if (c1 != c2)
                    return c1 < c2 ? -1 : 1;
            }
            if (c1 == 0)
                return 0;
        }
        return 0;
    }
}
