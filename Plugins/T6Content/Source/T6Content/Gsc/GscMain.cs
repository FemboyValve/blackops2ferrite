using System.Text;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_main: the script load session of an instance (Docs/T6GscVmContract.md lane C). Scr_BeginLoadScripts opens it
// (the linker's tables reset, the loadedscripts / scriptsPos / scriptsCount / builtinFunc / builtinMeth arrays, the
// program hunk, the animtree session), Scr_LoadScript loads one script by name through the zone database and links it
// (includes first), Scr_EndLoadScripts closes it; Scr_FreeScripts tears the instance's program down.
//
// Transcribed from t6mp: Scr_BeginLoadScripts 00630440 (Scr_BeginLoadAnimTrees inlined, the error state reset through
// 006a4a90), Scr_LoadScript 0043b2c0 (a jump to Scr_LoadScriptInternal), Scr_LoadScriptInternal 0046eec0,
// Scr_EndLoadScripts 00586220, Scr_FreeScripts 0064eb90. t6mp globals: gScrCompilePub 02c18540 (0x34 per instance:
// value_count +0, far_function_count +4, loadedscripts +8, scriptsPos +0xc, scriptsCount +0x10, builtinFunc +0x14,
// builtinMeth +0x18, in_ptr +0x1c, parseBuf +0x20, script_loading +0x24, allowedBreakpoint +0x25, developer_statement
// +0x28, opcodePos +0x2c, programLen +0x30), gScrParserPub 02db9f74 (0x10 per instance: scriptfilename +8, sourceBuf
// +0xc), gScrVarPub 02e1a500 (programHunkUser +0x40, programBuffer +0x44, endScriptBuffer +0x48), gScrVmGlob's error
// dialog text 02e23c40 (stride 0x2020), the program hunk buffers 02c18a70 (0x5000 per instance).
//
// The program hunk: Scr_BeginLoadScripts creates a hunk user over the instance's static 0x5000-byte buffer
// (Hunk_UserCreate through the scheme map, "Scr_BeginLoadScripts", type 7) and records its current position as
// programBuffer (Hunk_UserAlloc(0)); Scr_EndLoadAnimTrees records the position again as endScriptBuffer. T6 compiles no
// script into it, so the port keeps the hunk as the position it hands out: the absolute value is the buffer's t6mp
// address (retail's scheme header offset is not modelled), and endScriptBuffer - programBuffer, the only use retail makes
// of the two (the server's securityChecksum[2]), is exact.
// ============================================================================

/// <summary>scrCompilePub_t (t6mp 0x34).</summary>
internal sealed class scrCompilePub_t
{
    public int value_count;
    public int far_function_count;
    public uint loadedscripts;
    public uint scriptsPos;
    public uint scriptsCount;
    public uint builtinFunc;
    public uint builtinMeth;
    public bool script_loading;
    public bool allowedBreakpoint;
    public int developer_statement;
    public uint programLen;
}

/// <summary>scrParserPub_t (t6mp 0x10): the loader's part (the file name being linked, the source buffer).</summary>
internal sealed class scrParserPub_t
{
    public string? scriptfilename;
    public string? sourceBuf;
}

/// <summary>The program hunk user (HunkUser over the instance's 0x5000-byte buffer): the position it hands out.</summary>
internal sealed class GscHunkUser(uint buffer, uint size)
{
    public readonly uint buffer = buffer;
    public readonly uint size = size;
    public uint pos = buffer;
}

/// <summary>Lane C's load-session globals of a script instance.</summary>
internal sealed partial class GscInstance
{
    public readonly scrCompilePub_t gScrCompilePub = new();
    public readonly scrParserPub_t gScrParserPub = new();

    /// <summary>gScrVmGlob[inst].dialog_error_message (t6mp 02e23c40), cleared with the error state at load start.</summary>
    public string? dialog_error_message;
}

internal static class GscMain
{
    // ===== t6mp 004336a0: Scr_Init (server 0077ab40) =====
    // Reset the VM and published load-session handles. The linker, program hunk
    // and precached animation tables have separate shutdown owners.
    public static void Scr_Init(GscInstance inst)
    {
        GscVariable.Scr_InitClassMap(inst);
        GscVm.Scr_VM_Init(inst);
        inst.gScrVarPub.bInited = true;
        inst.gScrCompilePub.script_loading = false;
        inst.gScrAnimPub.animtree_loading = false;
        inst.gScrCompilePub.scriptsPos = 0;
        inst.gScrCompilePub.scriptsCount = 0;
        inst.gScrCompilePub.loadedscripts = 0;
        inst.gScrAnimPub.animtrees = 0;
        inst.gScrCompilePub.builtinMeth = 0;
        inst.gScrCompilePub.builtinFunc = 0;
    }

    /// <summary>The program hunk buffers (t6mp 02c18a70 + inst * 0x5000).</summary>
    const uint ProgramHunkBuffer = 0x02c18a70, ProgramHunkSize = 0x5000;

    // ===== t6mp 0048a6a0: Hunk_UserAlloc of the thread's hunk user (the program hunk while scripts load) =====
    // (size, alignment 1): the position, advanced by size.
    internal static uint Hunk_UserAlloc(GscInstance inst, uint size)
    {
        GscHunkUser hunk = inst.gScrVarPub.programHunkUser ?? throw new GscTrapException(0x0048a6a0, "Hunk_UserAlloc: no program hunk user");
        if (hunk.pos + size > hunk.buffer + hunk.size)
            throw new GscTrapException(0x0048a6a0, "Hunk_UserAlloc: the program hunk is full (the scheme's overflow path is not transcribed)");
        uint p = hunk.pos;
        hunk.pos += size;
        return p;
    }

    // ===== t6mp 00630440: Scr_BeginLoadScripts (server 0076f900) =====
    public static void Scr_BeginLoadScripts(GscInstance inst, int user)
    {
        inst.gScrCompilePub.script_loading = true;
        GscObjCompiler.Scr_ResetObjCompile(inst);
        inst.gScrCompilePub.loadedscripts = GscVariable.Scr_AllocArray(inst);
        inst.gScrCompilePub.scriptsPos = GscVariable.Scr_AllocArray(inst);
        inst.gScrCompilePub.scriptsCount = GscVariable.Scr_AllocArray(inst);
        inst.gScrCompilePub.builtinFunc = GscVariable.Scr_AllocArray(inst);
        inst.gScrCompilePub.builtinMeth = GscVariable.Scr_AllocArray(inst);
        inst.gScrVarPub.programHunkUser = new GscHunkUser(ProgramHunkBuffer + (uint)inst.inst * ProgramHunkSize, ProgramHunkSize);
        inst.gScrVarPub.programBuffer = Hunk_UserAlloc(inst, 0);
        inst.gScrCompilePub.programLen = 0;
        inst.gScrVarPub.endScriptBuffer = 0;
        inst.gScrVarPub.fieldBuffer = null;
        inst.gScrCompilePub.value_count = 0;
        // t6mp 006a4a90: error_message, error_index and the dialog error text cleared.
        inst.gScrVarPub.error_message = null;
        inst.gScrVarPub.error_index = 0;
        inst.dialog_error_message = null;
        // Scr_BeginLoadAnimTrees(inst, user), inlined (00630506..0063053e).
        inst.gScrAnimPub.animTreeNames = 0;
        GscAnimTree.Scr_BeginLoadAnimTrees(inst, user);
    }

    // ===== t6mp 0043b2c0: Scr_LoadScript (server: Scr_LoadScript -> Scr_LoadScriptInternal) =====
    public static uint Scr_LoadScript(GscInstance inst, string filename) => Scr_LoadScriptInternal(inst, Encoding.Latin1.GetBytes(filename));

    // ===== t6mp 0046eec0: Scr_LoadScriptInternal (server 0076fad0) =====
    // The canonical name + ".gsc|csc" looked up (DB_FindXAssetHeader(0x30, name, 1, -1)); no header: 0. The animtree
    // names, the parser's file name and source buffer are saved, the current tree and far_function_count cleared and
    // the file name set; an object with the magic whose canonical name (script string, type 7) is already in
    // loadedscripts returns 1 at once (retail leaves the saved state unrestored on that path); else the name is added
    // to loadedscripts and GscObjLink links it (1 when it returns >= 0). Last the saved state is restored.
    public static uint Scr_LoadScriptInternal(GscInstance inst, ReadOnlySpan<byte> filename)
    {
        GscScriptMemory m = inst.scriptMemory ?? throw new GscTrapException(0x0046eec0, "Scr_LoadScriptInternal: no zone address space");
        Span<byte> canonical = stackalloc byte[0x80];
        GscStringList.SL_CreateCanonicalFilename(canonical, filename, 0x80);
        string name = GscObjCompiler.ScriptAssetName(canonical[..GscStringList.CLen(canonical)], GscObjCompiler.ScriptExtension(inst));
        uint header = m.DB_FindXAssetHeader(name, true);
        if (header == 0)
            return 0;
        uint prime_obj = m.ScriptParseTreeBuffer(header);
        bool magic = GscObjCompiler.GscObjHasMagic(m, prime_obj);
        uint animTreeNames = inst.gScrAnimPub.animTreeNames;
        string? sourceBuf = inst.gScrParserPub.sourceBuf;
        string? scriptfilename = inst.gScrParserPub.scriptfilename;
        inst.gScrAnimPub.animTreeNames = 0;
        inst.gScrCompilePub.far_function_count = 0;
        inst.gScrParserPub.scriptfilename = name;
        uint result = 0;
        if (magic)
        {
            byte[] withNul = new byte[filename.Length + 1];
            filename.CopyTo(withNul);
            uint nameId = inst.sl.Scr_CreateCanonicalFilename(withNul);
            if (GscVariable.FindVariable(inst, inst.gScrCompilePub.loadedscripts, nameId) != 0)
            {
                inst.sl.SL_RemoveRefToString(nameId);
                return 1;
            }
            GscVariable.GetNewVariable(inst, inst.gScrCompilePub.loadedscripts, nameId);
            inst.sl.SL_RemoveRefToString(nameId);
            if (GscObjCompiler.GscObjLink(inst, prime_obj) >= 0)
                result = 1;
        }
        inst.gScrAnimPub.animTreeNames = animTreeNames;
        inst.gScrParserPub.scriptfilename = scriptfilename;
        inst.gScrParserPub.sourceBuf = sourceBuf;
        return result;
    }

    // ===== t6mp 00586220: Scr_EndLoadScripts (server 0076fcf0) =====
    // SL_ShutdownSystem(2), script_loading = false, then each of loadedscripts, scriptsPos, scriptsCount, builtinFunc,
    // builtinMeth cleared, released and zeroed.
    public static void Scr_EndLoadScripts(GscInstance inst)
    {
        inst.sl.SL_ShutdownSystem(2);
        scrCompilePub_t c = inst.gScrCompilePub;
        c.script_loading = false;
        GscVariable.ClearObject(inst, c.loadedscripts);
        GscVariable.RemoveRefToObject(inst, c.loadedscripts);
        c.loadedscripts = 0;
        GscVariable.ClearObject(inst, c.scriptsPos);
        GscVariable.RemoveRefToObject(inst, c.scriptsPos);
        c.scriptsPos = 0;
        GscVariable.ClearObject(inst, c.scriptsCount);
        GscVariable.RemoveRefToObject(inst, c.scriptsCount);
        c.scriptsCount = 0;
        GscVariable.ClearObject(inst, c.builtinFunc);
        GscVariable.RemoveRefToObject(inst, c.builtinFunc);
        c.builtinFunc = 0;
        GscVariable.ClearObject(inst, c.builtinMeth);
        GscVariable.RemoveRefToObject(inst, c.builtinMeth);
        c.builtinMeth = 0;
    }

    // ===== t6mp 0064eb90: Scr_FreeScripts (server 0076fef0) =====
    // An open load session or animtree session is closed; SL_ShutdownSystem(1) when asked; the program hunk destroyed;
    // xanim_num cleared, programBuffer / endScriptBuffer / checksum / programLen zeroed.
    public static void Scr_FreeScripts(GscInstance inst, bool shutdownStringSystem)
    {
        if (inst.gScrCompilePub.script_loading)
        {
            inst.gScrCompilePub.script_loading = false;
            Scr_EndLoadScripts(inst);
        }
        if (inst.gScrAnimPub.animtree_loading)
        {
            inst.gScrAnimPub.animtree_loading = false;
            GscAnimTree.Scr_EndLoadAnimTrees(inst);
        }
        if (shutdownStringSystem)
            inst.sl.SL_ShutdownSystem(1);
        inst.gScrVarPub.programHunkUser = null;
        inst.gScrAnimPub.xanim_num[0] = 0;
        inst.gScrAnimPub.xanim_num[1] = 0;
        inst.gScrVarPub.programBuffer = 0;
        inst.gScrVarPub.endScriptBuffer = 0;
        inst.gScrVarPub.checksum = 0;
        inst.gScrCompilePub.programLen = 0;
    }
}
