using System.Runtime.CompilerServices;
using System.Text;

namespace T6.Content.Hks;

// ============================================================================
// The package library and the RawFile loader chain: require (hks::package_require 00961440) -> hks::findloader
// (0095e440) over package.loaders -> hks::vm_loader (00967f30) -> getNextFile (00959d30) over package.path ->
// LUI_CoD_GetRawFile (00579380) -> hksL_loadfile_FastFile (005822c0) -> hks_RawFileReader (005d1440) +
// LUI_DebugFileReader (006443f0) -> hksi_lua_load (00688860). The C# transcription of the BlackOps2 reconstruction's
// hks_pc/hks_lib_package.cpp, corrected against the t6mp disassembly of every function above (the banners say where
// the reference differed). The lui_checksum_enabled CRC itself lives with the chunk loader (HksUndump.cs,
// LUI_AccumulateLuaChecksum_desc).
//
// The RawFile assets: retail's DB_FindXAssetHeader returns the zone's RawFile {const char *name; int len; const char
// *buffer;} and hks_RawFileReader receives that header as its `ud`. The port asks the host's IHksRawFileSource for the
// bytes and materialises the header, the name and the buffer once per VM in its address space (a CRT-heap region, as
// the zone memory retail keeps them in is not otherwise modelled); the header address is stable for the VM's life, as
// the zone asset's is.
// ============================================================================

internal static partial class Hks
{
    sealed class RawFileHost
    {
        public IHksRawFileSource? Source;
        public readonly Dictionary<string, uint> Headers = new(StringComparer.Ordinal);
    }

    static readonly ConditionalWeakTable<HksMemory, RawFileHost> s_rawFileHosts = new();

    /// <summary>Binds the RawFile seam of the VM whose address space is <paramref name="memory"/> (LUI_CoD does this
    /// before requiring any module). Null unbinds (every lookup then fails as with no zone loaded).</summary>
    public static void hks_bindRawFileSource(HksMemory memory, IHksRawFileSource? source)
    {
        var host = s_rawFileHosts.GetValue(memory, _ => new RawFileHost());
        host.Source = source;
        host.Headers.Clear();
    }

    static RawFileHost hks_rawFileHost() => s_rawFileHosts.GetValue(M, _ => new RawFileHost());

    // ---------------------------------------------------------------------------
    // t6mp 00579380: LUI_CoD_GetRawFile(name): lower-cases the name into a 1 KB buffer (CRT tolower of the
    // sign-extended byte: ASCII only) and returns DB_FindXAssetHeader(ASSET_TYPE_RAWFILE 0x29, buf, 0, 0): the RawFile
    // header address, or 0.
    // ---------------------------------------------------------------------------
    public static uint LUI_CoD_GetRawFile(ReadOnlySpan<byte> name)
    {
        if (name.Length >= 0x400)
            throw new HksTrapException(0x00579380, "LUI_CoD_GetRawFile: name overflows the 1 KB buffer (unchecked in retail)");
        var lower = new byte[name.Length];
        for (int i = 0; i < name.Length; ++i)
            lower[i] = (byte)HksCrt.tolower((sbyte)name[i]);
        string key = Encoding.Latin1.GetString(lower);
        var host = hks_rawFileHost();
        if (host.Headers.TryGetValue(key, out uint header))
            return header;
        byte[]? bytes = host.Source?.Find(key);
        if (bytes == null)
            return 0;
        // RawFile {name, len, buffer} + "name\0" + buffer (+ a NUL past the end, as zone RawFiles carry)
        var m = M;
        uint nameOff = 12;
        uint bufOff = (nameOff + (uint)lower.Length + 1 + 15) & ~15u;
        uint size = bufOff + (uint)bytes.Length + 1;
        header = m.SysAlloc(size, 0x10, $"RawFile {key}");
        m.Fill(header, 0, (int)size);
        m.Write(header + nameOff, lower);
        m.Write(header + bufOff, bytes);
        m.W32(header + 0, header + nameOff);
        m.W32(header + 4, (uint)bytes.Length);
        m.W32(header + 8, header + bufOff);
        host.Headers[key] = header;
        return header;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00961100: hks::getPathString(field) (L in ESI): package (read from L->gt) must be a table ("global 'package'
    // should be a table"); package[field] (a NULL field pushes a tag-0 slot) through lua_tolstring. RETAIL FIX: a
    // non-string is argerror(-1, "%s expected, got %s" "string", typename(top-1)), not the reference's
    // "'package.%s' must be a string". Pops both; returns the string's address.
    // ---------------------------------------------------------------------------
    static uint hks_getPathString(uint L, ReadOnlySpan<byte> field)
    {
        var m = M;
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "package"u8);
        HksObject k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, gt.t, gt.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
        uint o = L_top(L) - 8;
        if (o < L_base(L) || (m.U32(o) & 0xf) != HKS_TTABLE)
            hks_luaL_error(L, "global 'package' should be a table"u8);
        HksObject pkg = getobj(L_top(L) - 8);
        hks_pushlstring(L, field);
        k = getobj(L_top(L) - 8);
        r = hks_gettable(L, pkg.t, pkg.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
        o = L_top(L) - 8;
        uint s = o < L_base(L) ? 0 : hks_tolstring(L, o, out _);
        if (s == 0)
        {
            // off_104F29C[tag] of top-1 ("no value" = index -1 when top-1 < base; both closure tags print "function")
            byte[] tname = hks_typename_idx(L, -1);
            uint msg = hks_pushfstring(L, "%s expected, got %s"u8, HksPrintfArg.Str("string"u8), HksPrintfArg.Str(tname));
            hksi_luaL_argerror(L, -1, msg);
        }
        L_settop(L, L_top(L) - 16);
        return s;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00959d30: getNextFile(pos in EAX, path, out, name): skips separators (';' ' ' '\n' '\r' '\t'), copies the
    // template with the first '?' replaced by `name` into `out`, returns the offset after it (the terminating ';' or
    // NUL), or -1 once `pos` reaches the end of `path`. A template without '?' that ends at NUL gets `name` appended.
    // `out` is vm_loader's 256-byte stack buffer (unchecked in retail: an overflow traps here).
    // ---------------------------------------------------------------------------
    static int getNextFile(int pos, ReadOnlySpan<byte> path, byte[] @out, ReadOnlySpan<byte> name)
    {
        static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;
        int nlen = name.Length;
        int plen = path.Length;
        if ((uint)pos >= (uint)plen)
            return -1;
        int p = pos;
        while (At(path, p) is (byte)';' or (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
            p++;
        int q = p;
        byte c = At(path, q);
        while (c != 0 && c != '?')
        {
            if (c == ';')
            {
                path[p..q].CopyTo(@out);
                @out[q - p] = 0;
                return q;
            }
            c = At(path, ++q);
        }
        int seg = q - p;
        path[p..q].CopyTo(@out);
        name.CopyTo(@out.AsSpan(seg));
        int o = seg + nlen;
        @out[o] = 0;
        if (At(path, q) == 0)
            return q;
        int r = ++q;
        while (At(path, q) != 0 && At(path, q) != ';')
            q++;
        path[r..q].CopyTo(@out.AsSpan(o));
        @out[o + q - r] = 0;
        return q;
    }

    // t6mp 0x00c8e014: the empty-string literal LUI_DebugFileReader returns (its first four bytes are zero, read as a
    // zero debug-block size).
    const uint T6_hks_emptyDebugBlock = 0x00c8e014;
    static readonly byte[] hks_emptyDebugBlockBytes = [0, 0, 0, 0, 0, 0, 0x80, 0x3f];

    public const uint T6_hks_RawFileReader = 0x005d1440;
    public const uint T6_LUI_DebugFileReader = 0x006443f0;

    // ---------------------------------------------------------------------------
    // t6mp 005d1440: hks_RawFileReader(L, ud = the RawFile header, &size): the whole buffer on every call (no
    // consumption state), folded into the LUI checksum when lui_checksum_enabled; 0 for a NULL ud or an empty file.
    // ---------------------------------------------------------------------------
    static uint hks_RawFileReader(uint L, uint ud, out uint size)
    {
        var m = M;
        size = 0;
        if (ud == 0)
            return 0;
        uint len = m.U32(ud + 4);
        size = len;
        if (len == 0)
            return 0;
        uint buffer = m.U32(ud + 8);
        var source = hks_rawFileHost().Source;
        if (source != null && source.ChecksumEnabled)
            LUI_AccumulateLuaChecksum_desc(m.Bytes(buffer, (int)len));
        return buffer;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006443f0: LUI_DebugFileReader_desc(L, ud = {buf, name}, &size): size 4; with no debug file registered
    // (dword_3426560 == 0, sub_5D3F50, the normal client state) the empty literal at 00c8e014. The registered-file
    // branch (sub_68F820 / sub_6DAF30 over the LargeLocal buffer) is not reachable in the front end: a loud trap if a
    // host ever enables it.
    // ---------------------------------------------------------------------------
    static uint LUI_DebugFileReader_desc(uint L, uint ud, out uint size)
    {
        var m = M;
        size = 4;
        if (!m.IsMapped(T6_hks_emptyDebugBlock, 4))
        {
            m.Map(T6_hks_emptyDebugBlock, (uint)hks_emptyDebugBlockBytes.Length, "t6mp .rdata 00c8e014 (\"\" + next literal)");
            m.Write(T6_hks_emptyDebugBlock, hks_emptyDebugBlockBytes);
        }
        return T6_hks_emptyDebugBlock;
    }

    // DIAGNOSTIC (--trap-report): a Lua error from a stripped chunk names it by a number ("2889202665:24: ..."). This prints each loaded file with the
    // candidate hashes (Com_HashString of the name as loaded, without the extension, lower case; as unsigned) so the number can be matched.
    static string CensusChunkHashLine(ReadOnlySpan<byte> filename)
    {
        string name = System.Text.Encoding.Latin1.GetString(filename);
        string bare = name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        uint a = (uint)Ui.T6UiAssets.ComHashString(name), b = (uint)Ui.T6UiAssets.ComHashString(bare), c = (uint)Ui.T6UiAssets.ComHashString(name.ToLowerInvariant());
        return $"T6 Lua chunk {name}: hash {a} / bare {b} / lower {c}\n";
    }

    // ---------------------------------------------------------------------------
    // t6mp 005822c0: hksL_loadfile_FastFile(L, compilerSettings, filename): pushes "@<filename>" (its stack index
    // taken right after the push), finds the RawFile, loads it with hks_RawFileReader over the RawFile header and
    // LUI_DebugFileReader over {LargeLocal(0x20000) buffer, filename}, and removes the chunk name (the inline
    // lua_remove). A missing file pushes "cannot read %s: file does not exist" and returns HKS_ERRFILE (-5).
    // The LargeLocal scratch buffer is not modelled (the debug reader never reads it in the front end): its pointer
    // is stored as 0.
    // ---------------------------------------------------------------------------
    public static int hksL_loadfile_FastFile(uint L, uint compilerSettings, ReadOnlySpan<byte> filename)
    {
        var m = M;
        uint chunkname = hks_pushfstring(L, "@%s"u8, HksPrintfArg.Str(filename));
        int fnameindex = (int)(L_top(L) - L_base(L)) >> 3;
        uint asset = LUI_CoD_GetRawFile(filename);
        if (asset != 0 && T6.Content.LuiCod.LuiCodFunctions.CensusProxyTables)
            T6.Content.LuiCod.LuiCodSeam.Print(CensusChunkHashLine(filename));   // DIAGNOSTIC (--trap-report): maps a hashed chunk name in a Lua error to its file
        if (asset == 0)
        {
            hks_pushfstring(L, "cannot read %s: file does not exist"u8, HksPrintfArg.Str(filename));
            hks_loadfile_remove(L, fnameindex);
            return HKS_ERRFILE;
        }
        uint mark = CStackMark();
        int status;
        try
        {
            uint dbg = CStackAlloc(8);
            uint nameCopy = CStackAlloc((uint)filename.Length + 1);
            m.Write(nameCopy, filename);
            m.W32(dbg, 0u);                 // LargeLocal::GetBuf
            m.W32(dbg + 4, nameCopy);
            if (chunkname == 0)
                chunkname = hks_rdataQuestion();
            status = hksi_lua_load(L, compilerSettings, T6_hks_RawFileReader, asset, T6_LUI_DebugFileReader, dbg, chunkname);
        }
        finally
        {
            CStackRelease(mark);
        }
        hks_loadfile_remove(L, fnameindex);
        return status;
    }

    // The lua_remove(L, fnameindex) inlined twice in 005822c0: a positive index made negative (idx - gettop - 1), the
    // slots from there moved down one (REP MOVSD, reading the slot at top), top--.
    static void hks_loadfile_remove(uint L, int idx)
    {
        uint top = L_top(L);
        if (idx > 0)
            idx = idx - ((int)(top - L_base(L)) >> 3) - 1;
        if (idx < 0)
        {
            uint d = unchecked(top + (uint)(idx * 8));
            for (int k = 0; k < -idx; ++k)
                setobj(d + (uint)k * 8, getobj(d + (uint)k * 8 + 8));
        }
        L_settop(L, top - 8);
    }

    // "?" (00c1c694), the chunk name hksL_loadfile_FastFile substitutes for a NULL pushfstring result.
    static uint hks_rdataQuestion()
    {
        const uint address = 0x00c1c694;
        var m = M;
        if (!m.IsMapped(address, 2))
        {
            m.Map(address, 2, "t6mp .rdata 00c1c694 \"?\"");
            m.Write(address, "?\0"u8);
        }
        return address;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00967f30: hks::vm_loader, the "Lua loader" entry of package.loaders: the name ('.' -> '/', copied into a
    // 256-byte buffer), each package.path template until LUI_CoD_GetRawFile finds one (none: return 0 with nothing
    // pushed), then hksL_loadfile_FastFile with g->compilerSettings; a load error pops its message and returns 0.
    // ---------------------------------------------------------------------------
    static int hks_loader_Lua(uint L)
    {
        var m = M;
        uint name = hks_luaL_checklstring(L, 1, out _);
        uint path = hks_getPathString(L, "path"u8);
        var nameBytes = m.CString(name);
        if (nameBytes.Length + 1 > 256)
            throw new HksTrapException(0x00967f30, "vm_loader: module name overflows the 256-byte buffer (unchecked in retail)");
        var modname = new byte[256];
        nameBytes.CopyTo(modname);
        for (int i = 0; i < nameBytes.Length; ++i)
        {
            if (modname[i] == '.')
                modname[i] = (byte)'/';
        }
        var mod = modname.AsSpan(0, nameBytes.Length);
        var filename = new byte[256];
        var pathBytes = m.CString(path).ToArray();
        int pos = getNextFile(0, pathBytes, filename, mod);
        for (; ; )
        {
            if (pos == -1)
                return 0;
            if (LUI_CoD_GetRawFile(CStr(filename)) != 0)
                break;
            pos = getNextFile(pos, pathBytes, filename, mod);
        }
        if (hksL_loadfile_FastFile(L, L_G(L) + HL.global_State.compilerSettings, CStr(filename)) != 0)
        {
            L_settop(L, L_top(L) - 8);
            return 0;
        }
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00965fc0 (desc hks_loadlib_desc; L in ESI, the file name in EAX, the entry point name on the stack):
    // LoadLibraryA(filename), GetProcAddress(entry); found: a C closure over the native entry point (hksM_newobject 0x18
    // category 3, curenv, no upvalues), named, pushed, 1; otherwise 0. The port has no native Lua modules to load: the
    // retail game directory has no DLL named after a LUI module, so LoadLibraryA's failure is the modelled result.
    // ---------------------------------------------------------------------------
    static int hks_loadlib_desc(uint L, ReadOnlySpan<byte> filename, ReadOnlySpan<byte> entry)
    {
        _ = L;
        _ = filename;
        _ = entry;
        return 0;                                   // LoadLibraryA == NULL
    }

    // ---------------------------------------------------------------------------
    // t6mp 00966050 (desc hks_searchCModule_desc; L in ECX, the module name in EAX, (path name, cpath) on the stack):
    // the entry point "luaopen_" + the name after its first '-' ('.' -> '_', hkss_stringPrint into 0x100 bytes), then
    // each cpath template until hks_loadlib_desc succeeds. Returns 1 with the loader pushed, 0 with nothing pushed.
    // ---------------------------------------------------------------------------
    static int hks_searchCModule_desc(uint L, ReadOnlySpan<byte> name, ReadOnlySpan<byte> pathName, ReadOnlySpan<byte> cpath)
    {
        int dash = name.IndexOf((byte)'-');
        var suffix = dash >= 0 ? name[(dash + 1)..] : name;
        Span<byte> entry = stackalloc byte[0x100];
        int n = HksCrt._vsnprintf_s(entry, "%s%s"u8, [HksPrintfArg.Str("luaopen_"u8), HksPrintfArg.Str(suffix)]);
        _ = n;
        int len = entry.IndexOf((byte)0);
        for (int i = 0; i < len; ++i)
        {
            if (entry[i] == '.')
                entry[i] = (byte)'_';
        }
        var filename = new byte[256];
        int pos = getNextFile(0, cpath, filename, pathName);
        while (pos != -1)
        {
            if (hks_loadlib_desc(L, CStr(filename), entry[..len]) != 0)
                return 1;
            pos = getNextFile(pos, cpath, filename, pathName);
        }
        return 0;
    }

    // t6mp 00966120: hks::c_loader: name (checklstring), package.cpath, the name copied into 256 bytes with
    // '.' -> '/', then 00966050 over cpath.
    static int hks_loader_C(uint L)
    {
        var m = M;
        uint name = hks_luaL_checklstring(L, 1, out _);
        uint cpath = hks_getPathString(L, "cpath"u8);
        var nameBytes = m.CString(name).ToArray();
        if (nameBytes.Length + 1 > 256)
            throw new HksTrapException(0x00966120, "c_loader: module name overflows the 256-byte buffer (unchecked in retail)");
        var modname = (byte[])nameBytes.Clone();
        for (int i = 0; i < modname.Length; ++i)
        {
            if (modname[i] == '.')
                modname[i] = (byte)'/';
        }
        return hks_searchCModule_desc(L, nameBytes, modname, m.CString(cpath).ToArray());
    }

    // t6mp 00966200: hks::all_in_one_loader: the name up to its first '.' (strchr) copied into 256 bytes as the path
    // name, then 00966050 over cpath with the full name for the entry point.
    static int hks_loader_Croot(uint L)
    {
        var m = M;
        uint name = hks_luaL_checklstring(L, 1, out _);
        uint cpath = hks_getPathString(L, "cpath"u8);
        var nameBytes = m.CString(name).ToArray();
        int dot = Array.IndexOf(nameBytes, (byte)'.');
        int rootLen = dot >= 0 ? dot : nameBytes.Length;
        if (rootLen + 1 > 256)
            throw new HksTrapException(0x00966200, "all_in_one_loader: module name overflows the 256-byte buffer (unchecked in retail)");
        return hks_searchCModule_desc(L, nameBytes, nameBytes.AsSpan(0, rootLen), m.CString(cpath).ToArray());
    }

    static ReadOnlySpan<byte> CStr(byte[] buffer)
    {
        int n = Array.IndexOf(buffer, (byte)0);
        return buffer.AsSpan(0, n < 0 ? buffer.Length : n);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00961230: hks::preloader: package (from L->gt) and package.preload must be tables; preload[name]; nil pops
    // the three slots and returns 0; otherwise the value is moved down over preload and package by two inline
    // lua_remove(-2) shifts (each also copies the slot at top down), and must be a function ("preloader expects a
    // function").
    // ---------------------------------------------------------------------------
    static int hks_preloader(uint L)
    {
        var m = M;
        uint name = hks_luaL_checklstring(L, 1, out _);
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "package"u8);
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, gt.t, gt.v, k.t, k.v));
        uint o = L_top(L) - 8;
        if (o < L_base(L) || (m.U32(o) & 0xf) != HKS_TTABLE)
            hks_luaL_error(L, "global 'package' should be a table"u8);
        HksObject pkg = getobj(L_top(L) - 8);
        hks_pushlstring(L, "preload"u8);
        k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, pkg.t, pkg.v, k.t, k.v));
        o = L_top(L) - 8;
        if (o < L_base(L) || (m.U32(o) & 0xf) != HKS_TTABLE)
            hks_luaL_error(L, "'package.preload' must be a table"u8);
        HksObject pre = getobj(L_top(L) - 8);
        if (name == 0)
            L_push(L, HksObject.Nil);
        else
            hks_pushlstring(L, m.CString(name));
        k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, pre.t, pre.v, k.t, k.v));
        uint top = L_top(L);
        if (!(top - 8 < L_base(L)) && (m.U32(top - 8) & 0xf) == 0)
        {
            L_settop(L, top - 24);
            return 0;
        }
        for (int pass = 0; pass < 2; ++pass)
        {
            setobj(top - 16, getobj(top - 8));
            setobj(top - 8, getobj(top));
            top -= 8;
            L_settop(L, top);
        }
        o = top - 8;
        uint tag = m.U32(o) & 0xf;
        if (o < L_base(L) || (tag != HKS_TCFUNCTION && tag != HKS_TIFUNCTION))
            hksi_luaL_argerror(L, 1, "preloader expects a function"u8);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095e440: hks::findloader (L in ESI): luaL_findtable(GLOBALS, "package.loaders"); n = objlen(base[2]) when
    // base + 2 < top; pushes "" (interned, hash 0x6b6f7265); for i = 1..n calls loaders[i](name) with one result: a
    // function is stored at base[2] (top = base + 3, returns 1), a string/number is concatenated onto the message,
    // anything else popped. Returns 0 with the concatenated message on top.
    // ---------------------------------------------------------------------------
    static int hks_findloader(uint L)
    {
        var m = M;
        hks_luaL_findtable(L, HKS_GLOBALSINDEX, "package.loaders"u8, 0);
        int n = L_base(L) + 16 < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L) + 16)) : 0;
        uint e = hksS_intern(L, 0, ""u8, 0x6b6f7265u);
        L_push(L, HksObject.Of(HKS_TSTRING, e));
        for (int i = 1; i <= n; ++i)
        {
            L_push(L, hksH_getint(m.U32(L_base(L) + 16 + 4), (uint)i));
            L_push(L, getobj(L_base(L)));
            vm_call_internal(L, 1, 1, 0);
            uint r = L_top(L) - 8;
            uint @base = L_base(L);
            if (r >= @base)
            {
                uint tag = m.U32(r) & 0xf;
                if (tag == HKS_TCFUNCTION || tag == HKS_TIFUNCTION)
                {
                    setobj(@base + 16, getobj(r));
                    L_settop(L, r);
                    uint nt = @base + 24;
                    for (uint p = r; p < nt; p += 8)
                        m.W32(p, HKS_TNIL);
                    L_settop(L, nt);
                    return 1;
                }
                if (tag == HKS_TSTRING || tag == HKS_TNUMBER)
                {
                    hks_concat(L, 2);
                    continue;
                }
            }
            L_settop(L, L_top(L) - 8);
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00961440: hks::package_require(name): lower-cased copy in a 1 KB buffer (CRT tolower of the sign-extended
    // byte), settop(1), _LOADED[name] (registry read inline); a slot below base or non-nil returns it. Otherwise pop,
    // findloader ("unable to load module \"%s\":%s" with the message, NULL when none), _LOADED[name] = true, call the
    // loader with the name (one result); a result slot below base or non-nil is stored in _LOADED[name] and returned,
    // else _LOADED[name] is read back over the pushed key.
    // ---------------------------------------------------------------------------
    public static int hks_ll_require(uint L)
    {
        var m = M;
        uint name = hks_luaL_checklstring(L, 1, out _);
        var nameBytes = m.CString(name);
        if (nameBytes.Length + 1 > 0x400)
            throw new HksTrapException(0x00961440, "require: module name overflows the 1 KB buffer (unchecked in retail)");
        var lname = new byte[nameBytes.Length];
        for (int i = 0; i < nameBytes.Length; ++i)
            lname[i] = (byte)HksCrt.tolower((sbyte)nameBytes[i]);
        hks_settop(L, 1);
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        hks_pushlstring(L, "_LOADED"u8);
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, reg.t, reg.v, k.t, k.v));
        HksObject loaded = getobj(L_top(L) - 8);
        hks_pushlstring(L, lname);
        k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, loaded.t, loaded.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
        uint top1 = L_top(L) - 8;
        if (top1 < L_base(L) || (m.U32(top1) & 0xf) != 0)
            return 1;
        L_settop(L, L_top(L) - 8);
        if (hks_findloader(L) == 0)
        {
            uint msg = L_top(L) - 8 < L_base(L) ? 0 : hks_tolstring(L, L_top(L) - 8, out _);
            hks_luaL_error(L, "unable to load module \"%s\":%s"u8, HksPrintfArg.Str(lname), HksPrintfArg.CStr(msg));
            return 0;
        }
        L_push(L, HksObject.Bool(true));
        hks_setfield(L, 2, lname);                  // _LOADED[name] = true (recursion guard)
        hks_pushlstring(L, lname);
        vm_call_internal(L, 1, 1, 0);
        uint res = L_top(L) - 8;
        if (res < L_base(L) || (m.U32(res) & 0xf) != 0)
        {
            L_push(L, getobj(res));
            hks_setfield(L, 2, lname);              // _LOADED[name] = returned value
            return 1;
        }
        L_settop(L, L_top(L) - 8);
        HksObject lt = getobj(L_base(L) + 8);
        hks_pushlstring(L, lname);
        k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, lt.t, lt.v, k.t, k.v));
        return 1;
    }

    // ---- t6mp addresses ------------------------------------------------------------------------------------------
    public const uint T6_luaopen_package = 0x00405830;
    public const uint T6_hks_ll_require = 0x00961440;

    static readonly hks_luaL_Reg[] hks_require_funcs =             // 00c8c680
        [new("require"u8.ToArray(), T6_hks_ll_require), new("module"u8.ToArray(), 0x00964b70)];
    static readonly hks_luaL_Reg[] hks_package_funcs =             // 00c8c698
        [new("loadlib"u8.ToArray(), 0x009662e0), new("seeall"u8.ToArray(), 0x009663d0)];
    static readonly hks_luaL_Reg[] hks_loaders =                   // 00c8c6b0
    [
        new("preload"u8.ToArray(), 0x00961230), new("Lua loader"u8.ToArray(), 0x00967f30),
        new("C loader"u8.ToArray(), 0x00966120), new("All-in-one loader"u8.ToArray(), 0x00966200),
    ];

    static void hks_registerPackageLib()
    {
        HksNatives.Register(T6_hks_ll_require, hks_ll_require, "hks::package_require");
        HksNatives.Register(0x00961230, hks_preloader, "hks::preloader");
        HksNatives.Register(0x00967f30, hks_loader_Lua, "hks::vm_loader");
        HksNatives.Register(0x00966120, hks_loader_C, "hks::c_loader");
        HksNatives.Register(0x00966200, hks_loader_Croot, "hks::all_in_one_loader");
        hks_registerTrap(0x00964b70, "module");
        hks_registerTrap(0x009662e0, "package.loadlib");
        hks_registerTrap(0x009663d0, "package.seeall");
        HksReaders.Register(T6_hks_RawFileReader, hks_RawFileReader, "hks_RawFileReader");
        HksReaders.Register(T6_LUI_DebugFileReader, LUI_DebugFileReader_desc, "LUI_DebugFileReader_desc");
        HksNatives.Register(T6_luaopen_package, luaopen_package, "luaopen_package");
    }

    // ---------------------------------------------------------------------------
    // t6mp 00405830: luaopen_package: require/module into the globals, the package table, package.loaders (a
    // hksH_new(4, 0) array of the four loader closures, each an hksM_newobject(0x18, 3) C closure {fn, curenv,
    // nupvalues 0, flags 1} named by setdebugname, stored through the inline rawseti + barrier), package.loaded =
    // registry._LOADED, then preload / path / cpath set through hksH_set with key and value pushed on the stack.
    // ---------------------------------------------------------------------------
    public static int luaopen_package(uint L)
    {
        var m = M;
        L_push(L, getobj(L + HL.lua_State.gt));
        hksI_openlib(L, null, hks_require_funcs, 0, 1);
        L_settop(L, L_top(L) - 8);
        hksI_openlib(L, "package"u8.ToArray(), hks_package_funcs, 0, 1);
        uint loaders = hksH_new(L, 4, 0);
        L_push(L, HksObject.Of(HKS_TTABLE, loaders));
        for (int i = 0; i < hks_loaders.Length; ++i)
        {
            uint cl = hksF_newCclosure(L, hks_loaders[i].func, 0, 1, 0);
            L_push(L, HksObject.Of(HKS_TCFUNCTION, cl));
            hks_setdebugname(L, hks_loaders[i].name);
            uint t = m.U32(L_top(L) - 16 + 4);
            HksObject fn = getobj(L_top(L) - 8);
            if ((uint)i < m.U32(t + HL.HksTable.sizearray))
                setobj(m.U32(t + HL.HksTable.array) + (uint)i * 8, fn);
            else
                hksH_insert(t, L, HksObject.Number((float)(i + 1)), fn);
            if (GcPropagating(L))
                hksC_barrier(t, fn);
            L_settop(L, L_top(L) - 8);
        }
        hks_setfield(L, -2, "loaders"u8);
        hks_luaL_findtable(L, HKS_REGISTRYINDEX, "_LOADED"u8, 2);
        hks_setfield(L, -2, "loaded"u8);
        // preload = {} (key "preload" pushed, then the hksH_new(0, 1) table), path, cpath: key interned and pushed first,
        // then the value, then hksH_set on the package table (top - 3), then both popped.
        hks_package_setPushedKey(L, "preload"u8, 0x4f73d2f3u);
        L_push(L, HksObject.Of(HKS_TTABLE, hksH_new(L, 0, 1)));
        hks_package_setPushedPair(L);
        hks_package_setPushedKey(L, "path"u8, 0x3658f3c4u);
        L_push(L, HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "ui_mp/?.lua; ui/?.lua;"u8, 0xfb6cad1du)));
        hks_package_setPushedPair(L);
        hks_package_setPushedKey(L, "cpath"u8, 0xc7ffc163u);
        L_push(L, HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "?.dll;"u8, 0xbf8621e2u)));
        hks_package_setPushedPair(L);
        return 1;
    }

    static void hks_package_setPushedKey(uint L, ReadOnlySpan<byte> key, uint keyHash) =>
        L_push(L, HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, key, keyHash)));

    static void hks_package_setPushedPair(uint L)
    {
        uint top = L_top(L);
        hksH_set(M.U32(top - 24 + 4), L, getobj(top - 16), getobj(top - 8));
        L_settop(L, top - 16);
    }
}
