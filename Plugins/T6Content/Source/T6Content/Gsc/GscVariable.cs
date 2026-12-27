using System.Runtime.CompilerServices;
using T6.Content.Loader;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable (+ the variable functions of the CIL module): the script variable pools of one script instance
// (Docs/T6GscVmContract.md lane B). Retail keeps them index-based, and so does the port: an object is a 16-bit-valued
// id into objectVariableValue / objectVariableChildren, a child ("variable") an id into childVariableValue, found
// through childVariableBucket by (parentId, name). Iteration order (getarraykeys, foreach) is the sibling list.
//
// Layouts: the retail client t6mp, NOT the dedicated server the reference headers describe. The reference
// (BlackOps2 Engine/Include/ghidra_types.h: ChildVariableValue 0x10 with 16-bit ids, 0x10000 children, 0x8000 u16
// buckets, 0x6000 / 0x4000 objects) is the dedicated server's compile; t6mp's init code allocates bigger pools with
// 32-bit child ids (t6mp Scr_InitVariables 00515480, the PMem_AllocNamed sizes, and every access in the functions
// below), identical for both instances:
//   objectVariableValue    0x8000 x 8     (0x40000 bytes)  ObjectVariableValue: u (f.prev / refCount u16 at +0,
//                                                           f.next / size / entnum / self u16 at +2), w at +4
//   objectVariableChildren 0x8000 x 8     (0x40000)        firstChild u32, lastChild u32
//   childVariableBucket    0x20000 x 4    (0x80000)        u32 child id, hash (parentId * 0x65 + name) & 0x1ffff
//   childVariableValue     0x40000 x 0x1c (0x700000)       u (VariableUnion; f.prev u32 when free) +0, f.next u32 +4,
//                                                           next (bucket chain) +8, type u8 +0xc, name_lo u8 +0xd,
//                                                           k +0x10 (name_hi u16, parentId u16 = match), nextSibling
//                                                           +0x14, prevSibling +0x18
//   saveIdMap / saveIdMapRev 0x8000 x u16 (0x10000 each)
// t6mp globals: gScrVarGlob 02e1a100 (stride 0x200: objectVariableValue +0, objectVariableChildren +0x80,
// childVariableBucket +0x100, childVariableValue +0x180), gScrVarPub 02e1a500 (stride 0x54, the reference layout),
// lastAllocations 02e1a5a8 (u32 per instance), lastAllocation 02e1a5b0 (u16 per instance), gScrClassMap 00d6ff60
// (scr_classStruct_t stride 0x10: id u32 +0, entArrayId u32 +4), var_typename 00d6fe38.
// Names: < 0x10000 a script string, 0x10000 + id (id < 0x8000) an object, 0x800000 + i (24 bits) an array index
// (t6mp tests `name < 0x18000` where the server tests 0x16000 / 0x14000).
//
// Functions carry `t6mp <address>: Name (server <address>)` banners; where t6mp inlines or splits a function
// differently from the server the banner says so. `t6mp ?` = not matched yet: the body then follows the reference with
// the t6mp layout. Calls into other lanes that do not exist yet (the VM's error / stack functions, lane D) go through
// the GscInstance hooks below, which trap loudly while unregistered (the pattern GscMemoryTree / GscStringList use).
// ============================================================================

/// <summary>The variable types (the retail enum; var_typename indexes it).</summary>
internal static class VarType
{
    public const int VAR_UNDEFINED = 0, VAR_BEGIN_REF = 1, VAR_POINTER = 1, VAR_STRING = 2, VAR_ISTRING = 3,
        VAR_VECTOR = 4, VAR_END_REF = 5, VAR_HASH = 5, VAR_FLOAT = 6, VAR_INTEGER = 7, VAR_CODEPOS = 8,
        VAR_PRECODEPOS = 9, VAR_FUNCTION = 10, VAR_STACK = 11, VAR_ANIMATION = 12, VAR_DEVELOPER_CODEPOS = 13,
        VAR_THREAD = 14, VAR_NOTIFY_THREAD = 15, VAR_TIME_THREAD = 16, VAR_CHILD_THREAD = 17, VAR_OBJECT = 18,
        VAR_DEAD_ENTITY = 19, VAR_ENTITY = 20, VAR_ARRAY = 21, VAR_DEAD_THREAD = 22, VAR_COUNT = 23, VAR_FREE = 23,
        VAR_THREAD_LIST = 24, VAR_ENT_LIST = 25, VAR_TOTAL_COUNT = 26;

    /// <summary>ObjectVariableValue.w.typeAndData bits: VAR_MASK the type, VAR_STAT_HAS_CHILDREN... (0x80: the object
    /// has children), the classnum / notify name above bit 8.</summary>
    public const uint VAR_MASK = 0x7f, VAR_NAME_HIGH_MASK = 0x80;

    /// <summary>var_typename (t6mp 00d6fe38, server 00bbf100): the strings type errors print.</summary>
    public static readonly string[] var_typename =
    [
        "undefined", "object", "string", "localized string", "vector", "hash", "float", "int", "codepos",
        "precodepos", "function", "stack", "animation", "developer codepos", "thread", "thread", "thread", "thread",
        "struct", "removed entity", "entity", "array", "removed thread", "<free>", "thread list", "ent list",
    ];
}

/// <summary>VariableValue (8 bytes: type +0, u +4). u is the VariableUnion as its 32 bits: intValue / uintValue /
/// floatValue bits / stringValue / pointerValue (object id) / codePosValue and vectorValue and stackValue (port
/// addresses, GscVariable "Vectors") / entityOffset.</summary>
internal struct VariableValue
{
    public int type;
    public uint u;

    public VariableValue(int type, uint u)
    {
        this.type = type;
        this.u = u;
    }

    public int intValue { readonly get => (int)u; set => u = (uint)value; }
    public float floatValue { readonly get => BitConverter.UInt32BitsToSingle(u); set => u = BitConverter.SingleToUInt32Bits(value); }
}

/// <summary>ObjectVariableValue (8 bytes). u: f.prev (u.o.refCount) and f.next (u.o.u: size / entnum / nextEntId / self),
/// w: typeAndData / classnum / notifyName / waitTime / parentLocalId.</summary>
internal struct ObjectVariableValue
{
    public ushort u_f_prev;
    public ushort u_f_next;
    public uint w;
}

/// <summary>ObjectVariableChildren (t6mp: 8 bytes, u32 ids).</summary>
internal struct ObjectVariableChildren
{
    public uint firstChild;
    public uint lastChild;
}

/// <summary>ChildVariableValue (t6mp: 0x1c bytes, u32 ids; see the file header).</summary>
internal struct ChildVariableValue
{
    /// <summary>+0: u.u (the VariableUnion) of a used child; u.f.prev of a free one.</summary>
    public uint u;
    /// <summary>+4: u.f.next of a free child.</summary>
    public uint u_f_next;
    /// <summary>+8: the next child of the same bucket.</summary>
    public uint next;
    public byte type;
    public byte name_lo;
    /// <summary>+0x10: k.match = parentId &lt;&lt; 16 | name_hi (k.keys.name_hi the low word, k.keys.parentId the high).</summary>
    public uint k_match;
    public uint nextSibling;
    public uint prevSibling;

    public readonly uint k_keys_name_hi => k_match & 0xffff;
    public readonly uint k_keys_parentId => k_match >> 16;
    /// <summary>The 24-bit name: name_hi &lt;&lt; 8 | name_lo.</summary>
    public readonly uint name => (k_match & 0xffff) << 8 | name_lo;
}

/// <summary>scrVarGlob_t: the pools (allocated by Scr_InitVariables).</summary>
internal sealed class scrVarGlob_t
{
    public ObjectVariableValue[] objectVariableValue = [];
    public ObjectVariableChildren[] objectVariableChildren = [];
    public uint[] childVariableBucket = [];
    public ChildVariableValue[] childVariableValue = [];
}

/// <summary>scrVarPub_t (0x54, t6mp gScrVarPub 02e1a500 + inst * 0x54).</summary>
internal sealed class scrVarPub_t
{
    /// <summary>+0x00: the entity field names of the keys file (Scr_AddFieldsForFile): for each field its name, NUL, the
    /// canonical string (u16) and the type byte; an empty name ends it.</summary>
    public byte[]? fieldBuffer;
    public bool developer;
    public bool developer_script;
    public bool evaluate;
    /// <summary>+0x08: the pending error text (retail points it at a 0x400 buffer, t6mp 02e27c70).</summary>
    public string? error_message;
    public int error_index;
    public uint time;
    public uint timeArrayId;
    public uint pauseArrayId;
    public uint levelId;
    public uint gameId;
    public uint animId;
    public uint freeEntList;
    public uint tempVariable;
    public bool bInited;
    public ushort savecount;
    public uint checksum;
    public uint entId;
    public uint entFieldName;
    /// <summary>+0x40: programHunkUser, the hunk the loader allocates the program from (lane C's GscHunkUser).</summary>
    public GscHunkUser? programHunkUser;
    /// <summary>+0x44 / +0x48: programBuffer, endScriptBuffer (the loader's, lane C).</summary>
    public uint programBuffer;
    public uint endScriptBuffer;
    public ushort[] saveIdMap = [];
    public ushort[] saveIdMapRev = [];
}

/// <summary>scr_classStruct_t (t6mp 0x10: id u32, entArrayId u32, charId, name).</summary>
internal struct scr_classStruct_t
{
    public uint id;
    public uint entArrayId;
    public byte charId;
    public string? name;
}

/// <summary>One script instance's globals (Docs/T6GscVmContract.md "Instances"). Lane B's part: the variable pools and
/// gScrVarPub, the class map, and the hooks into the lanes that are not written yet.</summary>
internal sealed partial class GscInstance
{
    /// <summary>scriptInstance_t of this instance (0 server, 1 client).</summary>
    public readonly ScriptInstance inst;

    /// <summary>The script strings and their memory tree, shared by both instances (gScrStringGlob, gScrMemTreeGlob).</summary>
    public readonly GscStringList sl;

    public readonly scrVarGlob_t gScrVarGlob = new();
    public readonly scrVarPub_t gScrVarPub = new();

    /// <summary>lastAllocation[inst] (t6mp 02e1a5b0, u16): where AllocVariable looks first.</summary>
    public ushort lastAllocation;
    /// <summary>lastAllocations[inst] (t6mp 02e1a5a8, u32): where AllocChildVariable looks first.</summary>
    public uint lastAllocations;

    /// <summary>gScrClassMap[inst]: the entity classes (6 on each instance; Scr_InitClassMap).</summary>
    public readonly scr_classStruct_t[] gScrClassMap = new scr_classStruct_t[GscVariable.CLASS_NUM_COUNT];

    /// <summary>The zone memory code positions and constant vectors point into (XAssetDatabase.Memory), set by the
    /// script loader. A constant-vector read while it is unset is a loud trap.</summary>
    public XMemory? zoneMemory;

    public GscInstance(ScriptInstance inst, GscStringList sl)
    {
        this.inst = inst;
        this.sl = sl;
    }

    // ---- hooks into the other lanes (registered by the VM / loader; unregistered = loud trap with the t6mp address) ----

    /// <summary>Scr_Error (t6mp 005bf5e0, server 00783e20): (inst, error, force_terminal).</summary>
    public Action<GscInstance, string?, bool>? Scr_ErrorHook;
    /// <summary>Scr_ParamError (t6mp 00645aa0, server 00783e50): (inst, paramIndex, error).</summary>
    public Action<GscInstance, uint, string>? Scr_ParamErrorHook;
    /// <summary>The terminal script error (t6mp 006cfd90): (inst, error) — the message, Scr_DumpScriptThreads,
    /// terminal_error, Scr_ErrorInternal.</summary>
    public Action<GscInstance, string>? Scr_TerminalErrorHook;
    /// <summary>Scr_AddValue (t6mp ?, server 00783b50).</summary>
    public Action<GscInstance, VariableValue>? Scr_AddValueHook;
    /// <summary>Scr_AddInt (t6mp ?, server 00783650).</summary>
    public Action<GscInstance, int>? Scr_AddIntHook;
    /// <summary>Scr_AddConstString (t6mp ?, server 00783960).</summary>
    public Action<GscInstance, uint>? Scr_AddConstStringHook;
    /// <summary>Scr_MakeArray (t6mp ?, server 00783c10).</summary>
    public Action<GscInstance>? Scr_MakeArrayHook;
    /// <summary>Scr_AddArray (t6mp ?, server 00783c90).</summary>
    public Action<GscInstance>? Scr_AddArrayHook;
    /// <summary>Scr_AddArrayStringIndexed (t6mp ?, server 00783d30).</summary>
    public Action<GscInstance, uint>? Scr_AddArrayStringIndexedHook;
    /// <summary>Scr_CancelNotifyList (t6mp ?, server 00781a60).</summary>
    public Action<GscInstance, uint>? Scr_CancelNotifyListHook;
    /// <summary>VM_CancelNotify (t6mp ?, server 007801c0): (inst, notifyListOwnerId, startLocalId).</summary>
    public Action<GscInstance, uint, uint>? VM_CancelNotifyHook;
    /// <summary>GetEntityFieldValue (t6mp 0067a590, server 00783f70): (inst, classnum, entnum, clientNum, offset).</summary>
    public Func<GscInstance, uint, uint, uint, int, VariableValue>? GetEntityFieldValueHook;
    /// <summary>SetEntityFieldValue (t6mp 005a8b70, server 00783eb0): (inst, classnum, entnum, clientNum, offset, value) -&gt;
    /// handled.</summary>
    public Func<GscInstance, uint, uint, uint, int, VariableValue, bool>? SetEntityFieldValueHook;
    /// <summary>The animation name of a VAR_ANIMATION value (t6mp 004d1120 / 00501b50: XAnimGetAnimName over
    /// gScrAnimPub.xanim_lookup), lane C.</summary>
    public Func<GscInstance, uint, byte[]>? XAnimGetAnimNameHook;
    /// <summary>XAnimGetAnimDebugName of a VAR_ANIMATION value (t6mp ?, server Scr_CastDebugString), lane C.</summary>
    public Func<GscInstance, uint, byte[]>? XAnimGetAnimDebugNameHook;
    /// <summary>Scr_PrintPrevCodePos (t6mp 005543b0, server 00772d10): (inst, channel, codePos, index), lane C.</summary>
    public Action<GscInstance, int, uint, int>? Scr_PrintPrevCodePosHook;
    /// <summary>Com_Printf of this instance's console channel (the host's print sink).</summary>
    public Action<int, string>? Com_PrintfHook;
    /// <summary>The thread stacks' saved values (lane D, VariableStackBuffer): (inst, stackValue) -&gt; the local id and
    /// the (type, u) of each saved value, bottom first. Scr_DumpScriptThreads / Scr_GetThreadUsage read them.</summary>
    public Func<GscInstance, uint, (uint pos, uint localId, (byte type, uint u)[] values)>? ReadStackBufferHook;
}

internal static partial class GscVariable
{
    /// <summary>VARIABLELIST_PARENT_SIZE (t6mp: 0x8000 objects on both instances).</summary>
    public const uint VARIABLELIST_PARENT_SIZE = 0x8000;
    /// <summary>VARIABLELIST_CHILD_SIZE (t6mp: 0x40000 children).</summary>
    public const uint VARIABLELIST_CHILD_SIZE = 0x40000;
    /// <summary>The bucket count (t6mp: 0x20000, mask 0x1ffff).</summary>
    public const uint VARIABLELIST_CHILD_BUCKETS = 0x20000;
    public const uint CHILD_BUCKET_MASK = 0x1ffff;
    /// <summary>The first name above the object names: 0x10000 + VARIABLELIST_PARENT_SIZE.</summary>
    public const uint OBJECT_NAME_END = 0x18000;
    /// <summary>Array index names: 0x800000 + i, 24 bits.</summary>
    public const uint ARRAY_INDEX_BASE = 0x800000;
    public const int CLASS_NUM_COUNT = 6;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Bucket(uint parentId, uint name) => (parentId * 0x65 + name) & CHILD_BUCKET_MASK;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Match(uint parentId, uint name) => parentId << 16 | name >> 8;

    // The name -> value decode every function that releases or reports a name inlines (t6mp FreeChildValuePart1
    // 008f2ee6.., Scr_GetArrayValue 008f3450): < 0x10000 a string, < 0x18000 an object, else an array index.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static VariableValue NameValue(uint name)
    {
        if (name < 0x10000)
            return new VariableValue(VarType.VAR_STRING, name & 0xffff);
        if (name < OBJECT_NAME_END)
            return new VariableValue(VarType.VAR_POINTER, name - 0x10000);
        return new VariableValue(VarType.VAR_INTEGER, name - ARRAY_INDEX_BASE);
    }

    // ---- the hooks: a call into a lane that has not registered its function is a loud trap ----

    static void Scr_Error(GscInstance inst, string? error, bool force_terminal) =>
        (inst.Scr_ErrorHook ?? throw new GscTrapException(0x005bf5e0, "Scr_Error: the VM is not registered"))(
            inst, error, force_terminal);

    static void Scr_ParamError(GscInstance inst, uint paramIndex, string error) =>
        (inst.Scr_ParamErrorHook ?? throw new GscTrapException(0x00645aa0, "Scr_ParamError: the VM is not registered"))(
            inst, paramIndex, error);

    static void Scr_TerminalError(GscInstance inst, string error) =>
        (inst.Scr_TerminalErrorHook ?? throw new GscTrapException(0x006cfd90,
            "the terminal script error: the VM is not registered"))(inst, error);

    static string va(string format, params object?[] args) => GscFormat.va(format, args);
}

/// <summary>va() for the retail format strings this lane uses (%s %d %u %x %i %g with no flags / widths).</summary>
internal static class GscFormat
{
    public static string va(string format, params object?[] args)
    {
        var sb = new System.Text.StringBuilder(format.Length + 32);
        int a = 0;
        for (int i = 0; i < format.Length; ++i)
        {
            char c = format[i];
            if (c != '%' || i + 1 >= format.Length)
            {
                sb.Append(c);
                continue;
            }
            char f = format[++i];
            switch (f)
            {
                case '%':
                    sb.Append('%');
                    break;
                case 's':
                    sb.Append(args[a++] switch
                    {
                        null => "(null)",
                        byte[] bytes => System.Text.Encoding.Latin1.GetString(bytes),
                        var o => o.ToString(),
                    });
                    break;
                case 'd':
                case 'i':
                    sb.Append(Convert.ToInt32(args[a++]).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case 'u':
                    sb.Append(unchecked((uint)Convert.ToInt64(args[a++])).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case 'x':
                    sb.Append(unchecked((uint)Convert.ToInt64(args[a++])).ToString("x", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case 'g':
                case 'G':
                case 'e':
                case 'E':
                case 'f':
                    // The CRT's floating formats on a double (the plain conversion: no flags / width / precision).
                    sb.Append(System.Text.Encoding.Latin1.GetString(Hks.Hks.hks_sprintf(
                        System.Text.Encoding.Latin1.GetBytes("%" + f), [Convert.ToDouble(args[a++])])));
                    break;
                default:
                    throw new GscTrapException(0x00539660, $"va: format '%{f}' is not transcribed");
            }
        }
        return sb.ToString();
    }
}
