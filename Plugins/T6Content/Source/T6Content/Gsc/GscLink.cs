using System.Text;
using static T6.Content.Gsc.GscSys;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_obj_compiler: the linker of the precompiled GSC objects (Docs/T6GscVmContract.md lane C). A script object is a
// GSC_OBJ lying in the zone address space (GscScriptMemory); linking it writes, in place, every pointer its fixup table
// names, the script string / canonical string ids of its string table, the animtree indices and animation chains of
// its #using_animtree records, and resolves every import: a builtin (the t6mp handler address, GscBuiltins) or a script
// export (the export's code position), with the call opcode and parameter count in front of the pointer.
//
// Transcribed from t6mp, which differs from the reference's dedicated build (server addresses) in places noted per
// function: GscObjLink 006e77f0, _GscObjLink 00618fb0 (a 4th argument that skips the animtrees), GscObjResolve
// 004c4bd0 (no Com_PrintError of the link errors), Scr_ResolveScriptFunction 00570760, ReportObjLinkError 006ce860
// (inst first, the error buffer's size last), LoadScriptGDB 0052e5b0, Scr_GetGSCObj 0045a6a0 (4 arguments),
// Scr_GetFunctionHandle 00617550 (no warning prints), Scr_ResetObjCompile 0053c7f0, SL_GetCanonicalString 006e9b30,
// Scr_FindObjFileInfo 00463a20, Scr_AutoExecFunctions 00525eb0, I_strncat 005bbeb0.
// t6mp globals: gEmptyObj 02da2f80, gCanonicalStringTableCount 02da2fc0, gObjFileInfo 02da2fe8 (objFileInfo_t 0x28,
// 500 per instance: 0x4e20 bytes), gCanonicalStringTable 02dacc28, gObjFileInfoCount 02db9f18, gConstStrList 00d6d3f0
// (GscLinkData.g.cs).
//
// Pointers the retail tables hold as char* are held here as what they point at: an address in the zone space for
// everything inside a GSC object (code positions, fixups), and the string itself for the canonical string table (whose
// entries point at bytecode, gConstStrList or a script string; only its order and contents are observable).
// ============================================================================

/// <summary>debugFileInfo_t (0x20): filename, startAddr, endAddr (zone addresses), lineStartAddr / lineStartAddrCount
/// (the GDB's line table), source / sourceLen (scriptsrc.clump), gdb.</summary>
internal struct debugFileInfo_t
{
    public uint filename;
    public uint startAddr;
    public uint endAddr;
    public uint[]? lineStartAddr;
    public int lineStartAddrCount;
    public byte[]? source;
    public int sourceLen;
    public byte[]? gdb;
}

/// <summary>objFileInfo_t (0x28): the linked object (activeVersion / baselineVersion, zone addresses) and its debug
/// info.</summary>
internal struct objFileInfo_t
{
    public uint activeVersion;
    public uint baselineVersion;
    public debugFileInfo_t debugInfo;
}

/// <summary>gCanonicalStringTable / gCanonicalStringTableCount: the canonical strings (variable and field names), one
/// table for both script instances; Scr_ResetObjCompile of the server instance reseeds it.</summary>
internal sealed class GscCanonicalStrings
{
    public readonly string?[] gCanonicalStringTable = new string?[GscLinkData.CanonicalStringTableLimit];
    public uint gCanonicalStringTableCount;
}

/// <summary>Lane C's part of a script instance's globals.</summary>
internal sealed partial class GscInstance
{
    /// <summary>The zone address space the loader reads and patches (shared by both instances). Setting it also sets
    /// lane B's <see cref="zoneMemory"/> (the same bytes, through which the variables read code-segment constants), so
    /// the two never disagree (the contract's lane C follow-up).</summary>
    public GscScriptMemory? scriptMemory
    {
        get => scriptMemory_;
        set
        {
            scriptMemory_ = value;
            zoneMemory = value?.Memory;
        }
    }

    GscScriptMemory? scriptMemory_;

    /// <summary>The canonical string table (shared by both instances).</summary>
    public GscCanonicalStrings? canonicalStrings;

    /// <summary>gObjFileInfo[inst] (500 entries) / gObjFileInfoCount[inst].</summary>
    public readonly objFileInfo_t[] gObjFileInfo = new objFileInfo_t[GscObjCompiler.MAX_OBJ_FILE_INFO];
    public uint gObjFileInfoCount;

    /// <summary>A diagnostic observer (not retail): GscObjResolve's error buffer of one object at the end of its link,
    /// with the error count, whether or not the link errors are fatal. Retail discards the buffer of a link without a
    /// fatal error (the "Too many parameters" reports).</summary>
    public Action<GscInstance, uint, int, string>? LinkReportHook;
}

internal static partial class GscObjCompiler
{
    /// <summary>gObjFileInfo's per-instance capacity (t6mp 0x4e20 bytes / 0x28).</summary>
    public const int MAX_OBJ_FILE_INFO = 500;

    /// <summary>The error buffer GscObjResolve accumulates (char[0x100]).</summary>
    const int LINK_ERROR_BUFFER_SIZE = 0x100;

    /// <summary>ASSET_TYPE_SCRIPTPARSETREE's extension per instance ("gsc" / "csc", t6mp 00be2d10 / 00c0be90).</summary>
    internal static string ScriptExtension(GscInstance inst) => inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT ? "csc" : "gsc";

    static GscScriptMemory Mem(GscInstance inst) =>
        inst.scriptMemory ?? throw new GscTrapException(0x006e77f0, "the GSC loader has no zone address space (GscInstance.scriptMemory)");

    static GscCanonicalStrings Canonical(GscInstance inst) =>
        inst.canonicalStrings ?? throw new GscTrapException(0x006e9b30, "the GSC loader has no canonical string table");

    // ---- GSC_OBJ field reads at a zone address ----
    static uint ObjU32(GscScriptMemory m, uint obj, int field) => m.U32(obj + (uint)field);
    static ushort ObjU16(GscScriptMemory m, uint obj, int field) => m.U16(obj + (uint)field);
    static byte ObjU8(GscScriptMemory m, uint obj, int field) => m.U8(obj + (uint)field);

    /// <summary>strcmp over two NUL-terminated byte strings (the inlined two-bytes-a-step loop): 0 when equal.</summary>
    static int StrCmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceCompareTo(b) switch { < 0 => -1, > 0 => 1, _ => 0 };

    /// <summary>I_stricmp (t6mp 005b9a00): ASCII case-insensitive compare.</summary>
    static bool IStrEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
        {
            int x = a[i], y = b[i];
            if ((uint)(x - 'A') < 26u)
                x += 0x20;
            if ((uint)(y - 'A') < 26u)
                y += 0x20;
            if (x != y)
                return false;
        }
        return true;
    }

    static byte[] Bytes(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>Com_sprintf(dest, 0x80, "%s.%s", name, ext) as the script lookups format the asset name.</summary>
    internal static string ScriptAssetName(ReadOnlySpan<byte> name, string ext)
    {
        string text = Encoding.Latin1.GetString(name) + "." + ext;
        if (text.Length >= 0x80)
            Trap(0x0041aa60, $"Com_sprintf: the script name '{text}' overflows its 0x80-byte buffer (the truncation path is not transcribed)");
        return text;
    }

    // ===== t6mp 00444250: the GSC_OBJ magic check (inlined in the server's GscObjLink / Scr_LoadScriptInternal) =====
    // The 8 bytes against s__GSC__ (t6mp 00be1970), a dword at a time.
    internal static bool GscObjHasMagic(GscScriptMemory m, uint obj) => m.Memory.Span(obj, 8).SequenceEqual(GscObj.Magic);

    // ===== t6mp 005bbeb0: I_strncat =====
    // dest already at or past size - 1 characters: Com_Error(ERR_FATAL, "\x15I_strncat: already overflowed"); else src is
    // appended up to size - 1 characters in all and dest[size - 1] = 0.
    static void I_strncat(StringBuilder dest, int size, string src)
    {
        if (dest.Length >= size)
            Com_Error(ERR_FATAL, "\x15I_strncat: already overflowed");
        int room = size - dest.Length;
        int copy = Math.Min(src.Length, room - 1);
        dest.Append(src, 0, copy);
    }

    // ===== t6mp 006e77f0: GscObjLink (server 00772290) =====
    // A bad magic returns -1 (t6mp prints nothing; the server's "Invalid gscobj file header for '%s'\n" is not in
    // t6mp). An object already linked (some gObjFileInfo[inst][i].activeVersion) returns 1. Else each include is loaded
    // first (Scr_LoadScriptInternal), then the object takes the next gObjFileInfo slot and _GscObjLink(.., 0) links it.
    public static int GscObjLink(GscInstance inst, uint prime_obj)
    {
        GscScriptMemory m = Mem(inst);
        if (!GscObjHasMagic(m, prime_obj))
            return -1;
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            if (inst.gObjFileInfo[i].activeVersion == prime_obj)
                return 1;
        }
        uint includes = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.include_offset);
        for (uint i = 0; i < ObjU8(m, prime_obj, GSC_OBJ.include_count); ++i)
            GscMain.Scr_LoadScriptInternal(inst, m.CString(prime_obj + m.U32(includes + i * 4)));
        uint n = inst.gObjFileInfoCount;
        if (n >= MAX_OBJ_FILE_INFO)
            Trap(0x006e7894, $"gObjFileInfo[{(int)inst.inst}] is full ({MAX_OBJ_FILE_INFO} objects): retail writes past the array");
        inst.gObjFileInfo[n].activeVersion = prime_obj;
        inst.gObjFileInfo[n].baselineVersion = prime_obj;
        inst.gObjFileInfoCount = n + 1;
        return _GscObjLink(inst, prime_obj, ref inst.gObjFileInfo[n], false);
    }

    // ===== t6mp 00618fb0: _GscObjLink (server 00771fd0) =====
    // The debug info (written twice, as retail), the pointer fixups (*(obj + address) = obj + offset), the string table
    // (type 0: a script string, SL_GetString(str, 0, 0xe) handed to user 1 (SL_TransferRefToUser); type 1: a canonical
    // string, SL_GetCanonicalString(str, true); else Com_Error "Unexpected string type in stringtable\n"; the u16 id
    // written at each of the entry's sites), then, unless skipAnimtrees (t6mp's 4th argument; GscObjLink passes 0),
    // the #using_animtree records: Scr_UsingTree(name, 0), the tree index at each tree site, each animation emitted
    // (Scr_EmitAnimation) under its script string; last GscObjResolve.
    // Records: fixup { u32 offset, u32 address }; string { u16 string, u8 num_address, u8 type, u32 address[] };
    // animtree { u16 name, u16 num_tree_address, u16 num_address, u16, u32 tree_address[], { u32 name, u32 address }[] }.
    static int _GscObjLink(GscInstance inst, uint prime_obj, ref objFileInfo_t objFileInfo, bool skipAnimtrees)
    {
        GscScriptMemory m = Mem(inst);
        for (int pass = 0; pass < 2; ++pass)
        {
            objFileInfo.debugInfo.filename = prime_obj + ObjU16(m, prime_obj, GSC_OBJ.name);
            objFileInfo.debugInfo.startAddr = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.cseg_offset);
            objFileInfo.debugInfo.endAddr = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.cseg_offset) + ObjU32(m, prime_obj, GSC_OBJ.cseg_size);
            objFileInfo.debugInfo.lineStartAddr = null;
            objFileInfo.debugInfo.lineStartAddrCount = 0;
            objFileInfo.debugInfo.source = null;
            objFileInfo.debugInfo.sourceLen = 0;
            objFileInfo.debugInfo.gdb = null;
        }

        uint fixup = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.fixup_offset);
        for (uint i = 0; i < ObjU16(m, prime_obj, GSC_OBJ.fixup_count); ++i, fixup += 8)
            m.W32(prime_obj + m.U32(fixup + 4), prime_obj + m.U32(fixup));

        uint entry = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.stringtablefixup_offset);
        for (uint i = 0; i < ObjU16(m, prime_obj, GSC_OBJ.stringtablefixup_count); ++i)
        {
            uint str = prime_obj + m.U16(entry);
            uint value = 0;
            switch (m.U8(entry + 3))
            {
                case 0:
                    value = (ushort)inst.sl.SL_GetString(m.CStringWithNul(str), 0, 0xe);
                    inst.sl.SL_TransferRefToUser(value, 1);
                    break;
                case 1:
                    value = (ushort)SL_GetCanonicalString(inst, m.CStringText(str), true);
                    break;
                default:
                    Com_Error(ERR_FATAL, "Unexpected string type in stringtable\n");
                    break;
            }
            uint site = entry + 4;
            for (uint k = 0; k < m.U8(entry + 2); ++k, site += 4)
                m.W16(prime_obj + m.U32(site), (ushort)value);
            entry = site;
        }

        if (!skipAnimtrees)
        {
            uint tree = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.animtree_offset);
            for (uint i = 0; i < ObjU8(m, prime_obj, GSC_OBJ.animtree_count); ++i)
            {
                GscAnimTree.Scr_UsingTree(inst, m.CString(prime_obj + m.U16(tree)), 0);
                uint animTreeIndex = inst.gScrAnimPub.animTreeIndex;
                uint p = tree + 8;
                for (uint k = 0; k < m.U16(tree + 2); ++k, p += 4)
                    m.W32(prime_obj + m.U32(p), animTreeIndex);
                for (uint k = 0; k < m.U16(tree + 4); ++k, p += 8)
                {
                    uint animName = inst.sl.SL_GetString(m.CStringWithNul(prime_obj + m.U32(p)), 0, 0xe);
                    GscAnimTree.Scr_EmitAnimation(inst, prime_obj + m.U32(p + 4), animName, 0);
                    inst.sl.SL_RemoveRefToString(animName);
                }
                tree = p;
            }
        }
        return GscObjResolve(inst, prime_obj, ref objFileInfo);
    }

    // ===== t6mp 004c4bd0: GscObjResolve (server 00771ab0) =====
    // Each import by flags & 0xf: 1 function reference / 2 call (builtin arm when the namespace is empty: Scr_GetFunction
    // on instance 0, CScr_GetFunction on any other; a miss goes to the script arm with opcode '.'), 3 thread (script arm,
    // '2'), 4 method call (empty namespace: Scr_GetMethod / CScr_GetMethod, a miss or a namespace -> script arm '0'),
    // 5 method thread (script arm '4'); any other value is an unresolved external. A builtin hit: a developer builtin
    // (type 1) outside a devblock (flags & 0x10 clear) is refused ("**** Dev only calls must be wrapped in a devblock
    // /#...#/ : ", reported, fatal); more parameters than max_args appends "**** Too many parameters: ..." (counted, not
    // fatal, the link goes on); fewer than min_args is an "**** Unresolved external : " (reported, fatal); else every
    // site gets the handler: a call writes ')' / '*' and the parameter count at the site and the handler at
    // (site + 5) & ~3, a reference only the handler at (site + 4) & ~3. The script arm's failure is an unresolved
    // external. t6mp only appends the messages to the 0x100-byte buffer (I_strncat; the server also Com_PrintError's
    // each); after the last import any fatal error raises Com_Error(ERR_FATAL, "**** %d script error(s):\n%s").
    static int GscObjResolve(GscInstance inst, uint prime_obj, ref objFileInfo_t objFileInfo)
    {
        GscScriptMemory m = Mem(inst);
        bool fatal = false;
        int errorCount = 0;
        var errorString = new StringBuilder(LINK_ERROR_BUFFER_SIZE);
        uint import = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.imports_offset);
        ushort importsCount = ObjU16(m, prime_obj, GSC_OBJ.imports_count);
        for (uint n = 0; n < importsCount; ++n)
        {
            byte flags = m.U8(import + GSC_OBJ.import_flags);
            byte paramCount = m.U8(import + GSC_OBJ.import_param_count);
            bool isFunctionReference = false;
            bool resolved = true;
            bool report = false;
            string? reportText = null;
            string name = m.CStringText(prime_obj + m.U16(import + GSC_OBJ.import_name));
            bool emptyNamespace = m.U8(prime_obj + m.U16(import + GSC_OBJ.import_name_space)) == 0;
            switch (flags & 0xf)
            {
                case 1:
                case 2:
                {
                    isFunctionReference = (flags & 0xf) == 1;
                    uint func = 0;
                    int type = 0, minArgs = 0, maxArgs = 0;
                    if (emptyNamespace)
                    {
                        func = inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER
                            ? GscBuiltins.Scr_GetFunction(inst, ref name, ref type, ref minArgs, ref maxArgs)
                            : GscBuiltins.CScr_GetFunction(inst, ref name, ref type, ref minArgs, ref maxArgs);
                    }
                    if (func == 0)
                    {
                        resolved = Scr_ResolveScriptFunction(inst, prime_obj, import, (byte)'.', isFunctionReference);
                        break;
                    }
                    resolved = ResolveBuiltin(m, prime_obj, import, name, paramCount, flags, func, type, minArgs, maxArgs,
                        isFunctionReference ? (byte)0 : (byte)')', errorString, ref errorCount, ref report, ref reportText);
                    break;
                }
                case 3:
                    resolved = Scr_ResolveScriptFunction(inst, prime_obj, import, (byte)'2', false);
                    break;
                case 4:
                {
                    uint func = 0;
                    int type = 0, minArgs = 0, maxArgs = 0;
                    if (emptyNamespace)
                    {
                        func = inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER
                            ? GscBuiltins.Scr_GetMethod(inst, ref name, ref type, ref minArgs, ref maxArgs)
                            : GscBuiltins.CScr_GetMethod(ref name, ref type, ref minArgs, ref maxArgs);
                    }
                    if (func == 0)
                    {
                        resolved = Scr_ResolveScriptFunction(inst, prime_obj, import, (byte)'0', false);
                        break;
                    }
                    resolved = ResolveBuiltin(m, prime_obj, import, name, paramCount, flags, func, type, minArgs, maxArgs,
                        (byte)'*', errorString, ref errorCount, ref report, ref reportText);
                    break;
                }
                case 5:
                    resolved = Scr_ResolveScriptFunction(inst, prime_obj, import, (byte)'4', false);
                    break;
                default:
                    resolved = false;
                    break;
            }
            if (report)
            {
                // The developer refusal (004c4cb5 / 004c4e01): the message, the report, counted and fatal.
                I_strncat(errorString, LINK_ERROR_BUFFER_SIZE, reportText!);
                ReportObjLinkError(inst, prime_obj, ref objFileInfo, import, errorString, LINK_ERROR_BUFFER_SIZE);
                ++errorCount;
                fatal = true;
            }
            else if (!resolved)
            {
                // 004c4ea8: "**** Unresolved external : ", the report, counted and fatal.
                I_strncat(errorString, LINK_ERROR_BUFFER_SIZE, "**** Unresolved external : ");
                ReportObjLinkError(inst, prime_obj, ref objFileInfo, import, errorString, LINK_ERROR_BUFFER_SIZE);
                ++errorCount;
                fatal = true;
            }
            import += GSC_OBJ.IMPORT_SIZE + 4u * m.U16(import + GSC_OBJ.import_num_address);
        }
        inst.LinkReportHook?.Invoke(inst, prime_obj, errorCount, errorString.ToString());
        if (fatal)
            Com_Error(ERR_FATAL, GscFormat.va("**** %d script error(s):\n%s", errorCount, errorString.ToString()));
        return 0;
    }

    // The builtin hit of GscObjResolve (004c4ca8..004c4d79 for functions, 004c4df4..004c4e84 for methods). Returns false
    // for the min_args failure (the caller's unresolved external); sets report for the developer refusal.
    static bool ResolveBuiltin(GscScriptMemory m, uint prime_obj, uint import, string name, byte paramCount, byte flags,
        uint func, int type, int minArgs, int maxArgs, byte opcode, StringBuilder errorString, ref int errorCount,
        ref bool report, ref string? reportText)
    {
        if (type == 1 && (flags & 0x10) == 0)
        {
            report = true;
            reportText = "**** Dev only calls must be wrapped in a devblock /#...#/ : ";
            return true;
        }
        if (paramCount > maxArgs)
        {
            I_strncat(errorString, LINK_ERROR_BUFFER_SIZE, GscFormat.va("**** Too many parameters: \"%s\" with %d parameters in \"%s\"\n",
                name, paramCount, m.CStringText(prime_obj + ObjU16(m, prime_obj, GSC_OBJ.name))));
            ++errorCount;
        }
        if (paramCount < minArgs)
            return false;
        uint site = import + GSC_OBJ.IMPORT_SIZE;
        for (uint k = 0; k < m.U16(import + GSC_OBJ.import_num_address); ++k, site += 4)
        {
            uint address = m.U32(site);
            uint slot;
            if (opcode == 0)
            {
                slot = address + 4;
            }
            else
            {
                m.W8(prime_obj + address, opcode);
                m.W8(prime_obj + address + 1, paramCount);
                slot = address + 5;
            }
            m.W32(prime_obj + (slot & ~3u), func);
        }
        return true;
    }

    // ===== t6mp 00570760: Scr_ResolveScriptFunction (server 00771070) =====
    // The script arm. A namespaced import ("<ns>.gsc|csc"): the importing object itself when that is its name, else
    // Scr_GetGSCObj(inst, ns, 1, 1); its exports in order, skipping (for a call) those taking fewer parameters than the
    // import passes, the first with the name matches unless it is private (export flags & 0x10) and the object is
    // another. A bare import: the object's own exports (private ones too), then each include's
    // (DB_FindXAssetHeader(0x30, "<include>.gsc|csc", 1, -1); an empty include name is gEmptyObj), skipping private
    // exports. A match writes every site (the opcode and parameter count at the site and the export's code position at
    // (site + 5) & ~3; a reference only the position at (site + 4) & ~3) and marks the export used (flags |= 1).
    static bool Scr_ResolveScriptFunction(GscInstance inst, uint prime_obj, uint import, byte opcode, bool isFunctionReference)
    {
        GscScriptMemory m = Mem(inst);
        ReadOnlySpan<byte> name = m.CString(prime_obj + m.U16(import + GSC_OBJ.import_name));
        ReadOnlySpan<byte> nameSpace = m.CString(prime_obj + m.U16(import + GSC_OBJ.import_name_space));
        byte paramCount = m.U8(import + GSC_OBJ.import_param_count);
        if (nameSpace.Length != 0)
        {
            string asset = ScriptAssetName(nameSpace, ScriptExtension(inst));
            bool sameObject = StrCmp(m.CString(prime_obj + ObjU16(m, prime_obj, GSC_OBJ.name)), Bytes(asset)) == 0;
            uint target = sameObject ? prime_obj : Scr_GetGSCObj(inst, nameSpace, true, true);
            return MatchExport(m, prime_obj, import, target, name, paramCount, opcode, isFunctionReference, allowPrivate: sameObject);
        }
        if (MatchExport(m, prime_obj, import, prime_obj, name, paramCount, opcode, isFunctionReference, allowPrivate: true))
            return true;
        uint includes = prime_obj + ObjU32(m, prime_obj, GSC_OBJ.include_offset);
        for (uint i = 0; i < ObjU8(m, prime_obj, GSC_OBJ.include_count); ++i)
        {
            uint include = prime_obj + m.U32(includes + i * 4);
            uint target;
            if (include == 0 || m.U8(include) == 0)
            {
                target = m.gEmptyObj;
            }
            else
            {
                uint header = m.DB_FindXAssetHeader(ScriptAssetName(m.CString(include), ScriptExtension(inst)), true);
                target = m.ScriptParseTreeBuffer(header);
            }
            if (MatchExport(m, prime_obj, import, target, name, paramCount, opcode, isFunctionReference, allowPrivate: false))
                return true;
        }
        return false;
    }

    // One export walk of Scr_ResolveScriptFunction (00570850 / 00570980 / 00570b10).
    static bool MatchExport(GscScriptMemory m, uint prime_obj, uint import, uint target, ReadOnlySpan<byte> name,
        byte paramCount, byte opcode, bool isFunctionReference, bool allowPrivate)
    {
        uint exports = target + ObjU32(m, target, GSC_OBJ.exports_offset);
        ushort count = ObjU16(m, target, GSC_OBJ.exports_count);
        for (uint i = 0; i < count; ++i)
        {
            uint export = exports + i * GSC_OBJ.EXPORT_SIZE;
            if (!isFunctionReference && m.U8(export + GSC_OBJ.export_param_count) < paramCount)
                continue;
            if (StrCmp(m.CString(target + m.U16(export + GSC_OBJ.export_name)), name) != 0)
                continue;
            if (!allowPrivate && (m.U8(export + GSC_OBJ.export_flags) & 0x10) != 0)
                continue;
            uint position = target + m.U32(export + GSC_OBJ.export_address);
            uint site = import + GSC_OBJ.IMPORT_SIZE;
            for (uint k = 0; k < m.U16(import + GSC_OBJ.import_num_address); ++k, site += 4)
            {
                uint address = m.U32(site);
                uint slot;
                if (isFunctionReference)
                {
                    slot = address + 4;
                }
                else
                {
                    m.W8(prime_obj + address, opcode);
                    m.W8(prime_obj + address + 1, paramCount);
                    slot = address + 5;
                }
                m.W32(prime_obj + (slot & ~3u), position);
            }
            m.W8(export + GSC_OBJ.export_flags, (byte)(m.U8(export + GSC_OBJ.export_flags) | 1));
            return true;
        }
        return false;
    }

    // ===== t6mp 006ce860: ReportObjLinkError (server 00771920) =====
    // LoadScriptGDB for the object, then per site the line (the GDB's line table: the last line starting at or before
    // the site; -1 before the first, the table's count when past the last or without a table) + 1, "%d" joined by ",",
    // and appends " \"%s\" with %d parameters in \"%s\" at %s %s ****\n" (import name, parameter count, object name,
    // "line" / "lines", the list) to the error buffer (I_strncat, size); the GDB is released.
    static void ReportObjLinkError(GscInstance inst, uint prime_obj, ref objFileInfo_t fileInfo, uint import,
        StringBuilder errorString, int size)
    {
        GscScriptMemory m = Mem(inst);
        LoadScriptGDB(inst, ref fileInfo);
        var lines = new StringBuilder();
        ushort numAddress = m.U16(import + GSC_OBJ.import_num_address);
        uint site = import + GSC_OBJ.IMPORT_SIZE;
        for (int i = 0; i < numAddress; ++i, site += 4)
        {
            int count = fileInfo.debugInfo.lineStartAddrCount;
            int line = count;
            uint pos = prime_obj + m.U32(site);
            for (int k = 0; k < count; ++k)
            {
                if (pos < fileInfo.debugInfo.lineStartAddr![k])
                {
                    line = k > 0 ? k - 1 : -1;
                    break;
                }
            }
            lines.Append((line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (i + 1 < numAddress)
                lines.Append(',');
        }
        string text = GscFormat.va(" \"%s\" with %d parameters in \"%s\" at %s %s ****\n",
            m.CStringText(prime_obj + m.U16(import + GSC_OBJ.import_name)), m.U8(import + GSC_OBJ.import_param_count),
            m.CStringText(prime_obj + ObjU16(m, prime_obj, GSC_OBJ.name)), numAddress > 1 ? "lines" : "line", lines.ToString());
        I_strncat(errorString, size, text);
        fileInfo.debugInfo.gdb = null;
    }

    // ===== t6mp 0052e5b0: LoadScriptGDB (server 00771730, the one-object variant) =====
    // Opens <install>/zone_source/english/scriptgdb.clump (FS_BuildOSPath(Sys_DefaultInstallPath(), "zone_source/english",
    // "scriptgdb.clump"), Stream_ClumpOpenFile); a retail install has no such file, and the function returns without
    // touching the object's debug info. Reading a clump (Stream_ClumpSeekToFile, the GSC_OBJGDB check and line table
    // rebase) is not transcribed: a present file is a loud trap.
    static void LoadScriptGDB(GscInstance inst, ref objFileInfo_t fileInfo)
    {
        _ = fileInfo;
        string path = Path.Combine(Mem(inst).InstallRoot, "zone_source", "english", "scriptgdb.clump");
        if (File.Exists(path))
            Trap(0x0052e5ed, $"LoadScriptGDB: reading {path} (Stream_ClumpSeekToFile, GSC_OBJGDB) is not transcribed");
    }

    // ===== t6mp 0045a6a0: Scr_GetGSCObj (server 00771000; t6mp adds appendExtension and allowCreateDefault) =====
    // An empty name is gEmptyObj. appendExtension: "<name>.gsc|csc"; else the name must end in ".gsc" or ".csc"
    // (I_stricmp of its extension, t6mp 0068ff80) or the answer is 0, and is canonicalised (0049b6a0) first. Then the
    // buffer of DB_FindXAssetHeader(0x30, name, allowCreateDefault, -1).
    public static uint Scr_GetGSCObj(GscInstance inst, ReadOnlySpan<byte> name, bool appendExtension, bool allowCreateDefault)
    {
        GscScriptMemory m = Mem(inst);
        if (name.Length == 0)
            return m.gEmptyObj;
        if (!appendExtension)
            Trap(0x0045a6f9, "Scr_GetGSCObj without appendExtension (the extension check and 0049b6a0) is not transcribed");
        uint header = m.DB_FindXAssetHeader(ScriptAssetName(name, ScriptExtension(inst)), allowCreateDefault);
        return m.ScriptParseTreeBuffer(header);
    }

    // ===== t6mp 00617550: Scr_GetFunctionHandle (server 00772380) =====
    // The object "<filename>.gsc|csc" (DB_FindXAssetHeader(0x30, name, allowCreateDefault, -1); an empty filename is
    // gEmptyObj), *checksum = 0; no object -> 0. With the magic, its exports in order, the first whose name is equal
    // ignoring case (I_stricmp) is marked used (flags |= 1), *checksum = its checksum, and its code position returned.
    // A bad magic or no match returns the stub function's code position (gServerScriptStubFunction on instance 0,
    // gClientScriptStubFunction otherwise). t6mp prints nothing (the server's "Unable to find function" warnings are
    // not in t6mp).
    /// <summary>DIAGNOSTIC: a function handle that resolved to the instance's stub function (t6mp prints nothing).</summary>
    public static Action<GscInstance, string, string>? FunctionHandleMiss;

    public static uint Scr_GetFunctionHandle(GscInstance inst, string filename, string name, out uint checksum, bool allowCreateDefault)
    {
        GscScriptMemory m = Mem(inst);
        uint obj;
        if (filename.Length == 0)
            obj = m.gEmptyObj;
        else
            obj = m.ScriptParseTreeBuffer(m.DB_FindXAssetHeader(ScriptAssetName(Bytes(filename), ScriptExtension(inst)), allowCreateDefault));
        checksum = 0;
        if (obj == 0)
            return 0;
        if (GscObjHasMagic(m, obj))
        {
            uint exports = obj + ObjU32(m, obj, GSC_OBJ.exports_offset);
            byte[] wanted = Bytes(name);
            for (uint i = 0; i < ObjU16(m, obj, GSC_OBJ.exports_count); ++i)
            {
                uint export = exports + i * GSC_OBJ.EXPORT_SIZE;
                if (!IStrEqual(m.CString(obj + m.U16(export + GSC_OBJ.export_name)), wanted))
                    continue;
                m.W8(export + GSC_OBJ.export_flags, (byte)(m.U8(export + GSC_OBJ.export_flags) | 1));
                checksum = m.U32(export + GSC_OBJ.export_checksum);
                return obj + m.U32(export + GSC_OBJ.export_address);
            }
        }
        FunctionHandleMiss?.Invoke(inst, filename, name);
        return inst.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT ? m.gServerScriptStubFunction : m.gClientScriptStubFunction;
    }

    // ===== t6mp 0053c7f0: Scr_ResetObjCompile (server 00770ea0) =====
    // gObjFileInfoCount[inst] = 0, gObjFileInfo[inst] cleared, gEmptyObj cleared to the bare magic. The server instance
    // reseeds the canonical string table from gConstStrList (count 1, each string not yet present appended; past the
    // limit "Exceeded canonical string table limits\n", fatal). Last the stub function of the instance gets its
    // builtin handler (t6mp writes the address into the stub's handler slot).
    public static void Scr_ResetObjCompile(GscInstance inst)
    {
        GscScriptMemory m = Mem(inst);
        inst.gObjFileInfoCount = 0;
        Array.Clear(inst.gObjFileInfo);
        m.Memory.Span(m.gEmptyObj, GSC_OBJ.Size).Clear();
        GscObj.Magic.CopyTo(m.Memory.Span(m.gEmptyObj, 8));
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER)
        {
            GscCanonicalStrings c = Canonical(inst);
            c.gCanonicalStringTableCount = 1;
            foreach (string s in GscLinkData.gConstStrList)
            {
                bool present = false;
                for (uint k = 1; k < c.gCanonicalStringTableCount; k = (k + 1) & 0xffff)
                {
                    if (string.CompareOrdinal(s, c.gCanonicalStringTable[k]) == 0)
                    {
                        present = true;
                        break;
                    }
                }
                if (present)
                    continue;
                if (c.gCanonicalStringTableCount >= GscLinkData.CanonicalStringTableLimit)
                    CanonicalTableOverflow(inst);
                c.gCanonicalStringTable[c.gCanonicalStringTableCount] = s;
                ++c.gCanonicalStringTableCount;
            }
            m.W32(m.gServerStubFunction + GscLinkData.StubHandlerOffset, GscLinkData.Scr_ServerStubFunctionUseError);
            return;
        }
        m.W32(m.gClientStubFunction + GscLinkData.StubHandlerOffset, GscLinkData.Scr_ClientStubFunctionUseError);
    }

    // t6mp 0053c8b9 / 006e9b99: Com_Error(ERR_FATAL, "Exceeded canonical string table limits\n"). The server build lists
    // the table first ("Canonical string list:\n", "str %5u %s\n" per entry); t6mp does not.
    static void CanonicalTableOverflow(GscInstance inst)
    {
        _ = inst;
        Com_Error(ERR_FATAL, "Exceeded canonical string table limits\n");
    }

    // ===== t6mp 006e9b30: SL_GetCanonicalString (server 00771e80) =====
    // The index of the string in the canonical table (1 ..); else, below the limit (past it: fatal), a new entry: the
    // string itself when isInBytecode (_GscObjLink: the string in the object), else the script string
    // SL_GetString(str, 0, 0xe) handed to user 1 (the table keeps its characters).
    public static uint SL_GetCanonicalString(GscInstance inst, string str, bool isInBytecode)
    {
        GscCanonicalStrings c = Canonical(inst);
        for (uint k = 1; k < c.gCanonicalStringTableCount; k = (k + 1) & 0xffff)
        {
            if (string.CompareOrdinal(str, c.gCanonicalStringTable[k]) == 0)
                return k;
        }
        if (c.gCanonicalStringTableCount >= GscLinkData.CanonicalStringTableLimit)
            CanonicalTableOverflow(inst);
        if (!isInBytecode)
        {
            byte[] bytes = new byte[str.Length + 1];
            Encoding.Latin1.GetBytes(str, bytes);
            uint value = inst.sl.SL_GetString(bytes, 0, 0xe);
            inst.sl.SL_TransferRefToUser(value, 1);
            str = Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(value));
        }
        c.gCanonicalStringTable[c.gCanonicalStringTableCount] = str;
        return c.gCanonicalStringTableCount++;
    }

    // ===== t6mp 00463a20: Scr_FindObjFileInfo (server 00772500) =====
    // The linked object whose code segment [cseg_offset, cseg_offset + cseg_size) holds the position; -1 for none.
    public static int Scr_FindObjFileInfo(GscInstance inst, uint pos)
    {
        GscScriptMemory m = Mem(inst);
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            uint obj = inst.gObjFileInfo[i].activeVersion;
            uint cseg = ObjU32(m, obj, GSC_OBJ.cseg_offset);
            if (pos >= obj + cseg && pos < obj + cseg + ObjU32(m, obj, GSC_OBJ.cseg_size))
                return (int)i;
        }
        return -1;
    }

    // ===== t6mp 0054d2f0: the line of a code position (inlined in the server's Scr_GetFileAndLineNum 00772640) =====
    // No object: -1. The last line of the GDB's table starting at or before the position (-1 before the first); the
    // table's count past the last line, and so 0 without a table (a retail install ships no scriptgdb.clump).
    static int Scr_GetLineNum(ref objFileInfo_t fileInfo, bool found, uint pos)
    {
        if (!found)
            return -1;
        int count = fileInfo.debugInfo.lineStartAddrCount;
        for (int i = 0; i < count; ++i)
        {
            if (pos < fileInfo.debugInfo.lineStartAddr![i])
                return i > 0 ? i - 1 : -1;
        }
        return count;
    }

    // ===== t6mp 00456c30: Scr_GetFileAndLineNum (server 00772640) =====
    // Defaults "<ERROR>", -1, "\n"; for the object holding the position: its file name, the line (0054d2f0) and, when
    // asked, the source line: the object's source is loaded first when absent (LoadScriptSource), then the text after
    // the line-th NUL. The scr_dynamic_source_loading release that follows (t6mp 0324d6e0 -> free the source) only
    // matters for a loaded source, which LoadScriptSource never produces here.
    public static void Scr_GetFileAndLineNum(GscInstance inst, uint pos, out string filename, out int lineNum, out string sourceLine)
    {
        GscScriptMemory m = Mem(inst);
        filename = "<ERROR>";
        lineNum = -1;
        sourceLine = "\n";
        int index = Scr_FindObjFileInfo(inst, pos);
        if (index < 0)
            return;
        ref objFileInfo_t fileInfo = ref inst.gObjFileInfo[index];
        filename = m.CStringText(fileInfo.debugInfo.filename);
        lineNum = Scr_GetLineNum(ref fileInfo, true, pos);
        if (fileInfo.debugInfo.source == null)
            LoadScriptSource(inst, ref fileInfo.debugInfo);
        int line = 0;
        for (int i = 0; i < fileInfo.debugInfo.sourceLen; ++i)
        {
            if (lineNum <= line)
            {
                int end = Array.IndexOf(fileInfo.debugInfo.source!, (byte)0, i);
                sourceLine = Encoding.Latin1.GetString(fileInfo.debugInfo.source!, i, (end < 0 ? fileInfo.debugInfo.sourceLen : end) - i);
                break;
            }
            if (fileInfo.debugInfo.source![i] == 0)
                ++line;
        }
    }

    // ===== t6mp 00465130: LoadScriptSource (server 00772570) =====
    // Opens <install>/zone_source/english/scriptsrc.clump (the server build reads zone\dedicated\scriptsrc.clump); a
    // retail install has none and the debug info stays without source. Reading a clump is not transcribed: a present
    // file is a loud trap.
    static void LoadScriptSource(GscInstance inst, ref debugFileInfo_t debugInfo)
    {
        _ = debugInfo;
        string path = Path.Combine(Mem(inst).InstallRoot, "zone_source", "english", "scriptsrc.clump");
        if (File.Exists(path))
            Trap(0x00465169, $"LoadScriptSource: reading {path} (Stream_ClumpReadFile) is not transcribed");
    }

    // ===== t6mp ?: Scr_GetFileAndOffset (server 00772770) =====
    // For the object holding the position: its name, the offset of the position from the object, its source_crc and the
    // version byte (magic[7]); nothing is written when no object holds it.
    public static void Scr_GetFileAndOffset(GscInstance inst, uint pos, ref string? filename, ref int offset, ref uint crc,
        ref uint version)
    {
        GscScriptMemory m = Mem(inst);
        int index = Scr_FindObjFileInfo(inst, pos);
        if (index < 0)
            return;
        uint obj = inst.gObjFileInfo[index].activeVersion;
        filename = m.CStringText(obj + ObjU16(m, obj, GSC_OBJ.name));
        offset = (int)(pos - obj);
        crc = ObjU32(m, obj, GSC_OBJ.source_crc);
        version = m.U8(obj + 7);
    }

    // ===== t6mp 00525eb0: Scr_AutoExecFunctions (server 00770d00) =====
    // Every export of every linked object (in link order) with flags & 2 (autoexec) runs as a thread:
    // Scr_FreeThread(inst, Scr_ExecThread(inst, position, 0)) (t6mp 004a55a0 / 005dd4c0; the server inlines
    // VM_Execute). The thread functions are the interpreter's (lane D), reached through the instance's hooks.
    public static void Scr_AutoExecFunctions(GscInstance inst)
    {
        GscScriptMemory m = Mem(inst);
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            uint obj = inst.gObjFileInfo[i].activeVersion;
            uint exports = obj + ObjU32(m, obj, GSC_OBJ.exports_offset);
            for (uint k = 0; k < ObjU16(m, obj, GSC_OBJ.exports_count); ++k)
            {
                uint export = exports + k * GSC_OBJ.EXPORT_SIZE;
                if ((m.U8(export + GSC_OBJ.export_flags) & 2) == 0)
                    continue;
                var exec = inst.Scr_ExecThreadHook ?? throw new GscTrapException(0x004a55a0, "Scr_ExecThread: the VM is not registered");
                var free = inst.Scr_FreeThreadHook ?? throw new GscTrapException(0x005dd4c0, "Scr_FreeThread: the VM is not registered");
                ushort thread = exec(inst, obj + m.U32(export + GSC_OBJ.export_address), 0);
                free(inst, thread);
            }
        }
    }
}

internal sealed partial class GscInstance
{
    /// <summary>Scr_ExecThread (t6mp 004a55a0): (inst, handle, paramcount) -&gt; the thread id (lane D).</summary>
    public Func<GscInstance, uint, uint, ushort>? Scr_ExecThreadHook;

    /// <summary>Scr_FreeThread (t6mp 005dd4c0): (inst, handle) (lane D).</summary>
    public Action<GscInstance, ushort>? Scr_FreeThreadHook;
}
