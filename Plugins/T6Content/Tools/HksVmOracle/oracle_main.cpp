// ============================================================================
// HksSelfTest: headless acceptance run of the transcribed HavokScript VM
// (Game/Client/Executable/modules/hks_pc) against the retail LUI bytecode extracted by
// tools/lui (python -m tools.lui.lui_accept fills tools/lui/out/lua).
//
// It creates the state exactly the way LUI::LUI_Init (t6mp 005501e0) does
// (settings overrides, openlibs, GC stop, the 15 LUI globals), but with
// RECORDING STUBS for those globals, then `require`s the modules named on the
// command line through the same pushlstring("require") / pcall(1,0,0) path
// LUI_RequireModule_desc (004406d0) uses. Exit code 0 when every require
// succeeded.
//
//   hks_selftest.exe [--lua-dir DIR] [--verbose] [--exercise] [module ...]
//   default modules: LUI.LUI  T6.CoDRoot
//   --exercise: see hks_run_exercise (unit S6-SPEC)
// ============================================================================
#include "hks_types.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dbghelp.h>
#pragma comment(lib, "dbghelp.lib")

// Crash reporting: the faulting address and a symbolised stack, so a VM
// fault in the retail bytecode names the transcribed function.
static LONG WINAPI hks_test_crash(EXCEPTION_POINTERS *ep)
{
    CONTEXT ctx = *ep->ContextRecord;
    STACKFRAME64 frame;
    int i;
    HANDLE proc = GetCurrentProcess();
    SymInitialize(proc, NULL, TRUE);
    fprintf(stderr, "CRASH: exception %08x at %08x\n", (unsigned)ep->ExceptionRecord->ExceptionCode, (unsigned)ep->ContextRecord->Eip);
    memset(&frame, 0, sizeof(frame));
    frame.AddrPC.Offset = ctx.Eip;
    frame.AddrPC.Mode = AddrModeFlat;
    frame.AddrFrame.Offset = ctx.Ebp;
    frame.AddrFrame.Mode = AddrModeFlat;
    frame.AddrStack.Offset = ctx.Esp;
    frame.AddrStack.Mode = AddrModeFlat;
    for (i = 0; i < 40; ++i) {
        char buf[sizeof(SYMBOL_INFO) + 256];
        SYMBOL_INFO *sym = (SYMBOL_INFO *)buf;
        DWORD64 disp = 0;
        IMAGEHLP_LINE64 line;
        DWORD ldisp = 0;
        if (!StackWalk64(IMAGE_FILE_MACHINE_I386, proc, GetCurrentThread(), &frame, &ctx, NULL,
                         SymFunctionTableAccess64, SymGetModuleBase64, NULL) || frame.AddrPC.Offset == 0) {
            break;
        }
        sym->SizeOfStruct = sizeof(SYMBOL_INFO);
        sym->MaxNameLen = 255;
        line.SizeOfStruct = sizeof(line);
        if (SymFromAddr(proc, frame.AddrPC.Offset, &disp, sym)) {
            if (SymGetLineFromAddr64(proc, frame.AddrPC.Offset, &ldisp, &line)) {
                fprintf(stderr, "  #%d %s+0x%x  (%s:%u)\n", i, sym->Name, (unsigned)disp, line.FileName, (unsigned)line.LineNumber);
            } else {
                fprintf(stderr, "  #%d %s+0x%x\n", i, sym->Name, (unsigned)disp);
            }
        } else {
            fprintf(stderr, "  #%d %08x\n", i, (unsigned)frame.AddrPC.Offset);
        }
    }
    fflush(stderr);
    return EXCEPTION_EXECUTE_HANDLER;
}

extern "C" void HKS_Standalone_SetLuaDir(const char *dir);
extern int g_hksSeamChecksumEnabled;

static int s_verbose = 0;
static int s_stubCalls = 0;

// One recording stub per LUI_Init global. Retail's bodies are S7 (unit
// S7-INIT); here each call is counted and logged and returns no values,
// which is what LUI_LuaCall_Print (00968300) does for print/DebugPrint.
#define HKS_STUB(name)                                                     \
    static int stub_##name(lua_State *L)                                    \
    {                                                                       \
        s_stubCalls++;                                                      \
        if (s_verbose) {                                                    \
            int n = hks_gettop(L);                                          \
            int i;                                                          \
            printf("[stub] %s(", #name);                                    \
            for (i = 1; i <= n; ++i) {                                      \
                HksObject *o = hks_index2adr(L, i);                         \
                hks_u32 tag = o->t & 0xf;                                   \
                if (tag == HKS_TSTRING) printf("%s\"%s\"", i > 1 ? ", " : "", o->v.str->data); \
                else if (tag == HKS_TNUMBER) printf("%s%g", i > 1 ? ", " : "", (double)o->v.number); \
                else printf("%s<%s>", i > 1 ? ", " : "", hks_typenames[tag]); \
            }                                                               \
            printf(")\n");                                                  \
        }                                                                   \
        return 0;                                                           \
    }

HKS_STUB(ConstructLUIElement)
HKS_STUB(DebugPrint)
static int stub_print(lua_State *L)
{
    int n = hks_gettop(L);
    int i;
    s_stubCalls++;
    printf("print(");
    for (i = 1; i <= n; ++i) {
        HksObject *o = hks_index2adr(L, i);
        hks_u32 tag = o->t & 0xf;
        if (i > 1) printf(", ");
        if (tag == HKS_TSTRING) printf("\"%.*s\"", (int)HKS_STR_LEN(o->v.str), o->v.str->data);
        else if (tag == HKS_TNUMBER) printf("n:%08x", o->v.raw);
        else if (tag == HKS_TBOOLEAN) printf("%s", o->v.boolean ? "true" : "false");
        else if (tag == HKS_TNIL) printf("nil");
        else printf("<%s>", hks_typenames[tag]);
    }
    printf(")\n");
    fflush(stdout);
    return 0;
}
HKS_STUB(Rotate)
HKS_STUB(Zoom)
HKS_STUB(UndoLastTransformation)
HKS_STUB(RegisterMaterial)
HKS_STUB(RegisterFont)
HKS_STUB(RegisterOpenedMenu)
HKS_STUB(UnregisterOpenedMenu)
HKS_STUB(ProjectRootCoordinate)
HKS_STUB(GetTextDimensions)
HKS_STUB(DrawRectangle)
HKS_STUB(DrawText)
HKS_STUB(UseStencil)

// --cod (unit S8-REG): the VM half of LUI_CoD_Init (006bbf80) after LUI_Init:
// createtable + setfield(globals, "Engine"), LUI_CoD_RegisterFunctions
// (005f0710: Engine, UIExpression, Dvar, DDL), then luaL_newmetatable
// "UIQuadCache" with __gc (0096e2f0, S7-RENDER; a recording stub here).
// Engine services come from lui_cod_seam_standalone.cpp.
#include "E:/GitHub/BlackOps2/Game/Client/Executable/modules/lui_cod_pc/lui_cod.h"
extern int g_luiCodSeamVerbose;
static int s_cod = 0;
HKS_STUB(QuadCache_GC)

static void hks_test_cod_init(lua_State *L)
{
    LUI_luaVM = L;
    hks_createtable(LUI_luaVM, 0, 0);
    hks_setfield(LUI_luaVM, HKS_GLOBALSINDEX, "Engine");
    LUI_CoD_RegisterFunctions();
    hks_luaL_newmetatable(LUI_luaVM, "UIQuadCache");
    hks_pushlstring(LUI_luaVM, "__gc", 4);
    hks_pushcclosure(LUI_luaVM, stub_QuadCache_GC, 0, "LUI_CoD_LuaCall_QuadCache_GC", 0);
    hks_settable(L, L->top - 3, L->top - 2, L->top - 1);
    L->top -= 2;
    L->top -= 1;
}

// --cod probe: call through the registered tables from C and check what comes
// back: a trapped Engine body names its t6mp address, Engine.Exec runs,
// Dvar.<name> yields a DvarMetatable userdata (00982200) cached in Dvar, and
// its get method reaches the get trap.
static int hks_test_cod_expect_error(lua_State *L, int nargs, const char *what, const char *expect)
{
    HksObject *func = L->top - nargs - 1;   // the stack is reset to here afterwards
    int status = hksi_lua_pcall(L, nargs, 0, 0);
    const char *msg = status != 0 && L->top - 1 >= L->base ? hks_tolstring(L, L->top - 1, 0) : 0;
    const char *nl = msg != 0 ? strchr(msg, '\n') : 0;
    int ok = status != 0 && msg != 0 && strstr(msg, expect) != 0;
    printf("cod probe %s: %s (%.*s)\n", what, ok ? "ok" : "FAILED", msg ? (nl ? (int)(nl - msg) : (int)strlen(msg)) : 8,
           msg ? msg : "no error");
    L->top = func;
    return ok;
}

static int hks_test_cod_probe(lua_State *L)
{
    int ok = 1;
    int status;
    hks_getfield(L, HKS_GLOBALSINDEX, "Engine");
    hks_getfield(L, -1, "GetNumTextLines");
    ok &= hks_test_cod_expect_error(L, 0, "Engine.GetNumTextLines", "Engine.GetNumTextLines is not transcribed yet (t6mp 0096f1a0)");
    hks_getfield(L, -1, "Exec");
    hks_pushnumber(L, 0.0f);
    hks_pushstring(L, "probe");
    {
        HksObject *func = L->top - 3;
        status = hksi_lua_pcall(L, 2, 0, 0);
        printf("cod probe Engine.Exec: %s\n", status == 0 ? "ok" : "FAILED");
        ok &= status == 0;
        L->top = func;
    }
    hks_getfield(L, -1, "GetHardwareProfileValueAsString");
    hks_pushstring(L, "__selftest_hardware_profile");
    {
        HksObject *func = L->top - 2;
        status = hksi_lua_pcall(L, 1, 1, 0);
        const char *value = status == 0 ? hks_tolstring(L, L->top - 1, 0) : 0;
        int got = value != 0 && strcmp(value, "1280x720") == 0;
        printf("cod probe Engine.GetHardwareProfileValueAsString: %s\n", got ? "ok" : "FAILED");
        ok &= got;
        L->top = func;
    }
    hks_getfield(L, -1, "SetHardwareProfileValue");
    hks_pushstring(L, "__selftest_hardware_profile");
    hks_pushstring(L, "fullscreen");
    {
        HksObject *func = L->top - 3;
        status = hksi_lua_pcall(L, 2, 0, 0);
        printf("cod probe Engine.SetHardwareProfileValue: %s\n", status == 0 ? "ok" : "FAILED");
        ok &= status == 0;
        L->top = func;
    }
    hks_getfield(L, -1, "GetHardwareProfileValueAsString");
    hks_pushstring(L, "__selftest_hardware_profile");
    {
        HksObject *func = L->top - 2;
        status = hksi_lua_pcall(L, 1, 1, 0);
        const char *value = status == 0 ? hks_tolstring(L, L->top - 1, 0) : 0;
        int got = value != 0 && strcmp(value, "fullscreen") == 0;
        printf("cod probe Engine hardware-profile round trip: %s\n", got ? "ok" : "FAILED");
        ok &= got;
        L->top = func;
    }
    L->top--;   // Engine
    hks_getfield(L, HKS_GLOBALSINDEX, "Dvar");
    hks_getfield(L, -1, "loc_language");
    printf("cod probe Dvar.loc_language: %s\n", (L->top[-1].t & 0xf) == HKS_TUSERDATA ? "ok (userdata)" : "FAILED");
    ok &= (L->top[-1].t & 0xf) == HKS_TUSERDATA;
    hks_getfield(L, -1, "get");
    hks_pushvalue(L, -2);
    {
        // S8-T0: DvarMetatable.get (00982130) is transcribed; loc_language is
        // an int dvar registered with default 0 (t6mp SEH_InitLanguage 006fa821),
        // so get() returns the number 0.
        HksObject *func = L->top - 2;
        status = hksi_lua_pcall(L, 1, 1, 0);
        int got = status == 0 && (L->top[-1].t & 0xf) == HKS_TNUMBER && L->top[-1].v.number == 0.0f;
        printf("cod probe Dvar.loc_language:get(): %s\n", got ? "ok (0)" : "FAILED");
        ok &= got;
        L->top = func;
    }
    L->top -= 2;   // userdata, Dvar
    hks_getfield(L, HKS_GLOBALSINDEX, "Dvar");
    hks_getfield(L, -1, "__selftest_enum");
    hks_getfield(L, -1, "getDomainEnumStrings");
    hks_pushvalue(L, -2);
    {
        HksObject *func = L->top - 2;
        HksObject key;
        HksObject first;
        HksObject second;
        status = hksi_lua_pcall(L, 1, 1, 0);
        int got = status == 0 && (L->top[-1].t & 0xf) == HKS_TTABLE;
        key.t = HKS_TNUMBER;
        key.v.number = 1.0f;
        if (got) {
            hks_rawget(L, &L->top[-1], &key, &first);
            key.v.number = 2.0f;
            hks_rawget(L, &L->top[-1], &key, &second);
            const char *firstString = hks_tolstring(L, &first, 0);
            const char *secondString = hks_tolstring(L, &second, 0);
            got = firstString != 0 && secondString != 0 && strcmp(firstString, "windowed") == 0 && strcmp(secondString, "fullscreen") == 0;
        }
        printf("cod probe Dvar enum domain: %s\n", got ? "ok" : "FAILED");
        ok &= got;
        L->top = func;
    }
    L->top -= 2;   // userdata, Dvar
    {
        HksObject r;
        hks_getfield(L, HKS_GLOBALSINDEX, "Dvar");
        hks_pushstring(L, "loc_language");
        hks_rawget(L, &L->top[-2], &L->top[-1], &r);
        L->top -= 2;
        printf("cod probe Dvar cache: %s\n", (r.t & 0xf) == HKS_TUSERDATA ? "ok" : "FAILED");
        ok &= (r.t & 0xf) == HKS_TUSERDATA;
    }
    return ok;
}

// --cod check: the number of entries LUI_CoD_RegisterFunctions put in the
// Engine and UIExpression globals (retail: 608 and 444) and whether Dvar and
// ddlpairs exist.
static int hks_test_count_global_table(lua_State *L, const char *name)
{
    HksObject r;
    HksObject key, val;
    int n = 0;
    hks_pushstring(L, name);
    r = hks_gettable(L, L->gt.t, L->gt.v.raw, L->top[-1].t, L->top[-1].v.raw);
    L->top--;
    if ((r.t & 0xf) != HKS_TTABLE) {
        return -1;
    }
    key.t = HKS_TNIL;
    key.v.raw = 0;
    while (hksH_next(r.v.tbl, &key, &val)) {
        n++;
    }
    return n;
}

static int hks_test_panic(lua_State *L)
{
    const char *msg = L->top - 1 >= L->base ? hks_tolstring(L, L->top - 1, 0) : 0;
    fprintf(stderr, "PANIC: %s\n", msg ? msg : "(no message)");
    exit(2);
    return 0;
}

// LUI_Init's registration sequence: pushcclosure(fn, 0, "(LUI_LuaCall_X)", 0) + setfield(globals, "X").
static void hks_test_register(lua_State *L, const char *name, hks_CFunction fn, const char *debugName)
{
    hks_pushcclosure(L, fn, 0, debugName, 0);
    hks_setfield(L, HKS_GLOBALSINDEX, name);
}

// --gc-restart (unit S6-GC): restart the collector after the LUI_Init stubs
// (lua_gc(RESTART)) and run a full collection (lua_gc(COLLECT), 004c5d10)
// after every require, so the increments also run from checkStep during loads.
static int s_gcRestart = 0;
static int s_gcCollects = 0;
static int s_gcStepMul = 0;   // --gc-stepmul=N:lua_gc(SETSTEPMUL, N) after the restart, and STEP instead of COLLECT

// LUI_RequireModule_desc (004406d0).
static int hks_test_require_body(lua_State *L, const char *module);
static int hks_test_require(lua_State *L, const char *module)
{
    int r = hks_test_require_body(L, module);
    if (s_gcRestart) {   // S6-GC
        if (s_gcStepMul != 0) {
            hks_lua_gc(L, 5, 0);
        } else {
            hks_lua_gc(L, 2, 0);
        }
        s_gcCollects++;
    }
    return r;
}

static int hks_test_require_body(lua_State *L, const char *module)
{
    HksObject r;
    int status;
    hks_pushlstring(L, "require", 7);
    r = hks_gettable(L, L->gt.t, L->gt.v.raw, L->top[-1].t, L->top[-1].v.raw);
    L->top--;
    *L->top = r;
    L->top++;
    hks_pushstring(L, module);
    status = hksi_lua_pcall(L, 1, 0, 0);
    if (status != 0) {
        const char *msg = L->top - 1 >= L->base ? hks_tolstring(L, L->top - 1, 0) : 0;
        printf("FAIL require \"%s\": status %d: %s\n", module, status, msg ? msg : "(no message)");
        L->top--;
        return 0;
    }
    printf("OK   require \"%s\"\n", module);
    return 1;
}

static int hks_count_loaded(lua_State *L)
{
    HksObject r;
    HksObject key, val;
    int n = 0;
    hks_pushlstring(L, "_LOADED", 7);
    r = hks_gettable(L, L->l_G->registry.t, L->l_G->registry.v.raw, L->top[-1].t, L->top[-1].v.raw);
    L->top--;
    key.t = HKS_TNIL;
    key.v.raw = 0;
    while (hksH_next(r.v.tbl, &key, &val)) {
        n++;
    }
    return n;
}

// ---------------------------------------------------------------------------
// --exercise (unit S6-SPEC): drive execute<0> (00b69000) through the paths a
// plain `require` never reaches. After the default modules, require the ten
// largest modules of tools/lui/golden/modules.txt (by bytes; require names as
// the corpus spells them), then collect every function stored under the
// global `LUI` (sub-tables to depth 4, string keys, own fields only, sorted by
// dotted path) and pcall each one as fn(self, arg) with two fresh empty tables.
// Script errors are expected (the self is a stub and Engine/UIExpression do
// not exist yet) and only counted; the check fails on a VM fault (crash
// handler), a panic, a status that is not one of retail's, or a call that does
// not leave the stack exactly where it was.
// ---------------------------------------------------------------------------
static const char *const s_exerciseModules[10] = {
    "T6.Menus.CODTv",                         // ui_mp/t6/menus/codtv.lua 111865
    "T6.CoDBase",                             // ui/t6/codbase.lua 76441
    "T6.Menus.Barracks",                      // ui_mp/t6/menus/barracks.lua 68398
    "T6.Menus.EmblemEditor",                  // ui_mp/t6/menus/emblemeditor.lua 62838
    "T6.Menus.AfterActionReportMenu",         // ui_mp/t6/menus/afteractionreportmenu.lua 55247
    "T6.LobbyPanes",                          // ui/t6/lobbypanes.lua 51956
    "T6.Menus.EliteRegistrationEmailPopup",   // ui_mp/t6/menus/eliteregistrationemailpopup.lua 47839
    "T6.Menus.LiveStream",                    // ui_mp/t6/menus/livestream.lua 47701
    "T6.MainLobby",                           // ui/t6/mainlobby.lua 40357
    "T6.CoDMenu",                             // ui/t6/codmenu.lua 38231
};

static int s_exercise = 0;

struct HksExTable { HksTable *t; char *prefix; int depth; };

static int hks_ex_cmp(const void *a, const void *b)
{
    return strcmp(*(char *const *)a, *(char *const *)b);
}

static char *hks_ex_join(const char *prefix, const HksString *key)
{
    size_t n = strlen(prefix) + HKS_STR_LEN(key) + 2;
    char *s = (char *)malloc(n);
    snprintf(s, n, "%s.%s", prefix, key->data);
    return s;
}

static void hks_ex_push(lua_State *L, const HksObject *o)
{
    if (L->stack_last < L->top + 1) {
        hksD_growstack(L, 1);
    }
    *L->top = *o;
    L->top++;
}

// Resolve "LUI.a.b" onto the stack top (nil when a link is not a table).
static void hks_ex_resolve(lua_State *L, const char *path)
{
    char seg[256];
    const char *p = path;
    int first = 1;
    while (*p) {
        size_t n = strcspn(p, ".");
        if (n >= sizeof(seg)) n = sizeof(seg) - 1;
        memcpy(seg, p, n);
        seg[n] = 0;
        p += n;
        if (*p == '.') p++;
        if (L->stack_last < L->top + 2) {
            hksD_growstack(L, 2);
        }
        if (first) {
            hks_getfield(L, HKS_GLOBALSINDEX, seg);
            first = 0;
        } else if ((L->top[-1].t & 0xf) == HKS_TTABLE) {
            hks_getfield(L, -1, seg);
            hks_remove(L, -2);
        } else {
            L->top[-1].t = HKS_TNIL;
            return;
        }
    }
}

static int hks_run_exercise(lua_State *L)
{
    HksExTable *work = 0;
    int nwork = 0, capwork = 0, iwork = 0;
    char **fns = 0;
    int nfns = 0, capfns = 0;
    HksTable **seen = 0;
    int nseen = 0, capseen = 0;
    HksObject lui;
    int i, calls = 0, ok = 0, errRun = 0, errMem = 0, errErr = 0, errOther = 0, imbalance = 0, missing = 0;
    int loadedOk = 0;
    int errSlot = 0;

    for (i = 0; i < 10; ++i) {
        if (hks_test_require(L, s_exerciseModules[i])) {
            loadedOk++;
        }
    }

    hks_getfield(L, HKS_GLOBALSINDEX, "LUI");
    lui = L->top[-1];
    L->top--;
    if ((lui.t & 0xf) != HKS_TTABLE) {
        printf("EXERCISE: global LUI is not a table\n");
        return 0;
    }
    capwork = 64;
    work = (HksExTable *)malloc(sizeof(HksExTable) * capwork);
    work[nwork].t = lui.v.tbl;
    work[nwork].prefix = _strdup("LUI");
    work[nwork].depth = 0;
    nwork++;
    while (iwork < nwork) {
        HksExTable w = work[iwork++];
        HksObject key, val;
        int s, dup = 0;
        for (s = 0; s < nseen; ++s) {
            if (seen[s] == w.t) dup = 1;
        }
        if (dup) {
            free(w.prefix);
            continue;
        }
        if (nseen == capseen) {
            capseen = capseen ? capseen * 2 : 64;
            seen = (HksTable **)realloc(seen, sizeof(HksTable *) * capseen);
        }
        seen[nseen++] = w.t;
        key.t = HKS_TNIL;
        key.v.raw = 0;
        while (hksH_next(w.t, &key, &val)) {
            hks_u32 vt = val.t & 0xf;
            if ((key.t & 0xf) != HKS_TSTRING) {
                continue;
            }
            if (vt == HKS_TIFUNCTION || vt == HKS_TCFUNCTION) {
                if (nfns == capfns) {
                    capfns = capfns ? capfns * 2 : 256;
                    fns = (char **)realloc(fns, sizeof(char *) * capfns);
                }
                fns[nfns++] = hks_ex_join(w.prefix, key.v.str);
            } else if (vt == HKS_TTABLE && w.depth < 4) {
                if (nwork == capwork) {
                    capwork *= 2;
                    work = (HksExTable *)realloc(work, sizeof(HksExTable) * capwork);
                }
                work[nwork].t = val.v.tbl;
                work[nwork].prefix = hks_ex_join(w.prefix, key.v.str);
                work[nwork].depth = w.depth + 1;
                nwork++;
            }
        }
        free(w.prefix);
    }
    qsort(fns, (size_t)nfns, sizeof(char *), hks_ex_cmp);

    for (i = 0; i < nfns; ++i) {
        int before = hks_gettop(L);
        int status;
        HksObject fn;
        hks_ex_resolve(L, fns[i]);
        fn = L->top[-1];
        L->top--;
        if ((fn.t & 0xf) != HKS_TIFUNCTION && (fn.t & 0xf) != HKS_TCFUNCTION) {
            missing++;                        // an earlier call replaced the field
            continue;
        }
        hks_ex_push(L, &fn);
        if (L->stack_last < L->top + 2) {
            hksD_growstack(L, 2);
        }
        hks_createtable(L, 0, 0);             // stub self
        hks_createtable(L, 0, 0);             // stub event / first argument
        calls++;
        status = hksi_lua_pcall(L, 2, 0, 0);
        if (status == 0) {
            ok++;
            if (s_verbose) printf("[exercise] ok   %s\n", fns[i]);
        } else {
            const char *msg = L->top - 1 >= L->base ? hks_tolstring(L, L->top - 1, 0) : 0;
            if (status == HKS_ERRRUN) errRun++;
            else if (status == HKS_ERRMEM) errMem++;
            else if (status == HKS_ERRERR) errErr++;
            else errOther++;
            if (s_verbose || (status != HKS_ERRRUN)) {
                printf("[exercise] %d %s: %s\n", status, fns[i], msg ? msg : "(no message)");
            }
            // Retail hksi_lua_pcall (006d70b0, 006d71b6: `lea ecx, [stack +
            // (top - nargs)*8 - 8]`) leaves exactly the error object, in the
            // function's slot. Counted, not failed: the restore lives in
            // hks_do.cpp (hksD_restoreAfterError), outside this unit.
            if (hks_gettop(L) != before + 1) {
                errSlot++;
            }
            hks_settop(L, before);
        }
        if (hks_gettop(L) != before) {
            imbalance++;
            printf("[exercise] STACK %s: top %d -> %d\n", fns[i], before, hks_gettop(L));
            hks_settop(L, before);
        }
    }
    printf("exercise: %d/10 large modules loaded, %d LUI functions, %d called, %d ok, %d runtime errors, "
           "%d memory errors, %d error-handler errors, %d other statuses, %d replaced, %d stack imbalances\n",
           loadedOk, nfns, calls, ok, errRun, errMem, errErr, errOther, missing, imbalance);
    if (errSlot != 0) {
        printf("exercise WARNING: %d error returns did not leave exactly one value at the function slot "
               "(retail 006d70b0 does; hks_do.cpp hksD_restoreAfterError puts it one slot higher)\n", errSlot);
    }
    for (i = 0; i < nfns; ++i) {
        free(fns[i]);
    }
    free(fns);
    free(work);
    free(seen);
    return nfns > 0 && errOther == 0 && imbalance == 0;
}

// ---------------------------------------------------------------------------
// S6-HEAP. --fixed-heap: LUI_CoD_Init (006bbf80) calls
// LUI_Init(LUI_alloc 0096e110, LUI::LUI_NeedMoreMemory 0096ef60, 0) and
// LUI_Init (005501e0, disassembly 0055031e..00550372) then does
//   HksFixedHeapSettings fh;             // ctor 0049c9c0
//   fh.size = 0x600000; fh.alloc = param_1; fh.allocUd = 0;
//   if (param_2) fh.growLimit = param_2;
//   if (param_3) { fh.highWater = param_3; fh.highWaterPercent = 0x4b; }
//   settings.allocUd = hks_fixedheapcreate(&fh);   // 005aff20
//   settings.alloc = hks_fixedheapallocator;       // 0058c620
// The engine's PMem "LUI_Main" block (LUI_CoD_InitMemory 004ebb10) is a
// malloc here; --fixed-heap-extra also provides the "LUIExtra" block
// (LUI_CoD_AllocExtraFrontendMemory 006fa8b0) so the heap may grow once.
// ---------------------------------------------------------------------------
#include "E:/GitHub/BlackOps2/Game/Client/Executable/modules/lui_cod_pc/lui_cod_heap.h"

static int s_fixedHeap = 0;
static void *s_fixedHeapPtr = 0;

static void hks_test_fixed_heap(HksStateSettings *settings)
{
    HksFixedHeapSettings fh;
    g_luiMainMemory = malloc(0x600000);
    if (s_fixedHeap == 2) {
        g_luiExtraMemory = malloc(0x600000);
    }
    HksFixedHeapSettings_ctor(&fh);
    fh.size = 0x600000;
    fh.alloc = LUI_alloc;
    fh.allocUd = 0;
    fh.growLimit = LUI_NeedMoreMemory;
    s_fixedHeapPtr = hks_fixedheapcreate(&fh);
    settings->allocUd = s_fixedHeapPtr;
    settings->alloc = hks_fixedheapallocator;
}

// --heap-stress: exercise the transcribed hks::dlmalloc paths the LUI corpus
// never reaches in 6 MB (sys_alloc growth, add_segment, tree bins, realloc in
// place / into top / by copy, release_unused_segments) on a small heap whose
// user allocator is the default one and whose grow limit grants 64 KB at a
// time. Every live block carries a byte pattern that is checked before it is
// freed or reallocated; at the end everything is freed and bytesInUse must be
// back at the 0x1f0 the state header accounts for.
static hks_u32 hks_stress_grow(void *heap, hks_u32 request)
{
    (void)heap;
    return request < 0x10000 ? 0x10000 : request;
}

static int hks_heap_stress(void)
{
    enum { N = 2048 };
    static void *blk[N];
    static hks_u32 len[N];
    HksFixedHeapSettings fh;
    void *heap;
    unsigned seed = 12345;
    int it, i, bad = 0;
    HksFixedHeapSettings_ctor(&fh);
    fh.size = 0x20000;
    fh.growLimit = hks_stress_grow;
    heap = hks_fixedheapcreate(&fh);
    for (it = 0; it < 400000 && !bad; ++it) {
        hks_u32 k, n, j;
        seed = seed * 1103515245u + 12345u;
        k = (seed >> 8) % N;
        seed = seed * 1103515245u + 12345u;
        n = (seed >> 16) & 0x3ff;
        if ((seed & 0xf) == 0) n *= 64;           // some large (tree-bin / multi-segment) requests
        if (n == 0) n = 1;
        if (blk[k] != 0) {
            for (j = 0; j < len[k]; ++j) {
                if (((unsigned char *)blk[k])[j] != (unsigned char)(k + j)) { bad = 1; break; }
            }
        }
        if (bad) break;
        if (blk[k] != 0 && (seed & 0x100)) {
            hks_fixedheapallocator(heap, blk[k], len[k], 0);
            blk[k] = 0;
            len[k] = 0;
        } else {
            void *p = hks_fixedheapallocator(heap, blk[k], len[k], n);
            if (p == 0) continue;
            for (j = (blk[k] != 0 && len[k] < n) ? len[k] : 0; j < n; ++j) ((unsigned char *)p)[j] = (unsigned char)(k + j);
            if (blk[k] != 0 && len[k] >= n) {
                for (j = 0; j < n; ++j) ((unsigned char *)p)[j] = (unsigned char)(k + j);
            }
            blk[k] = p;
            len[k] = n;
        }
    }
    for (i = 0; i < N; ++i) {
        if (blk[i] != 0) {
            hks_fixedheapallocator(heap, blk[i], len[i], 0);
            blk[i] = 0;
        }
    }
    printf("heap stress: %s after %d ops, bytes in use %u, bytes reserved %u\n", bad ? "CORRUPTION" : "ok", it,
           hks_fixedheap_bytesInUse(heap), hks_fixedheap_bytesReserved(heap));
    bad |= hks_fixedheap_bytesInUse(heap) != 0x1f0;
    printf("%s\n", bad ? "HEAP STRESS FAILED" : "HEAP STRESS PASSED");
    return !bad;
}

int main(int argc, char **argv)
{
    HksStateSettings settings;
    lua_State *L;
    int i;
    int failures = 0;
    int ran = 0;
    SetUnhandledExceptionFilter(hks_test_crash);
    for (i = 1; i < argc; ++i) {
        if (strcmp(argv[i], "--lua-dir") == 0 && i + 1 < argc) {
            HKS_Standalone_SetLuaDir(argv[++i]);
        } else if (strcmp(argv[i], "--verbose") == 0) {
            s_verbose = 1;
        } else if (strcmp(argv[i], "--checksum") == 0) {
            g_hksSeamChecksumEnabled = 1;
        } else if (strcmp(argv[i], "--exercise") == 0) {
            s_exercise = 1;                   // S6-SPEC
        } else if (strcmp(argv[i], "--fixed-heap") == 0) {
            s_fixedHeap = 1;                  // S6-HEAP
        } else if (strcmp(argv[i], "--fixed-heap-extra") == 0) {
            s_fixedHeap = 2;                  // S6-HEAP
        } else if (strcmp(argv[i], "--heap-stress") == 0) {
            return hks_heap_stress() ? 0 : 1; // S6-HEAP
        } else if (strcmp(argv[i], "--cod") == 0) {
            s_cod = 1;                        // S8-REG
        } else if (strcmp(argv[i], "--gc-restart") == 0) {
            s_gcRestart = 1;                  // S6-GC
        } else if (strncmp(argv[i], "--gc-stepmul=", 13) == 0) {
            s_gcRestart = 1;                  // S6-GC: small budgets make every increment yield and resume
            s_gcStepMul = atoi(argv[i] + 13);
        }
    }

    // LUI::LUI_Init 005501e0: HksStateSettings() then the overrides.
    HksStateSettings_ctor(&settings);
    settings.gcPause = 100;
    settings.gcStepMul = 1000;
    settings.gcEmergencySize = 0x8000;
    settings.registrySizeArray = 0x20;
    settings.registrySizeHash = 0x2700;
    settings.globalsSizeHash = 0x200;
    settings.stringTableSize = 0x8000;
    // S6-HEAP: settings.outOfMemory = LUI_EmergencyGCFailure (0049e650) needs the
    // engine (Com_Error), so it stays 0 here. --fixed-heap builds the heap the
    // way LUI_Init does it; without the flag the default allocator stands in.
    if (s_fixedHeap) {
        hks_test_fixed_heap(&settings);
    }
    L = hksi_lua_newstate(&settings);
    hks_lua_atpanic(L, hks_test_panic);
    hks_luaL_openlibs(L);
    if (getenv("HKS_DUMP_STRT")) { unsigned i; printf("after openlibs: %u strings, %u bytes\n", L->l_G->strt.nuse, L->l_G->totalbytes); for (i = 0; i <= L->l_G->strt.mask; ++i) { HksString *x = L->l_G->strt.hash[i]; if (x && (size_t)x > 1) printf("S %.*s\n", (int)HKS_STR_LEN(x), x->data); } }
    hks_lua_gc(L, 0, 0);
    // FUN_0096ab20 (two tables + two strings into the registry, LUI's ref
    // handle DAT_03271490) is S7.
    hks_test_register(L, "ConstructLUIElement", stub_ConstructLUIElement, "(LUI_LuaCall_ConstructLUIElement)");
    hks_test_register(L, "DebugPrint", stub_DebugPrint, "(LUI_LuaCall_Print)");
    hks_test_register(L, "print", stub_print, "(LUI_LuaCall_Print)");
    hks_test_register(L, "Rotate", stub_Rotate, "(LUI_LuaCall_Rotate)");
    hks_test_register(L, "Zoom", stub_Zoom, "(LUI_LuaCall_Zoom)");
    hks_test_register(L, "UndoLastTransformation", stub_UndoLastTransformation, "(LUI_LuaCall_UndoLastTransformation)");
    hks_test_register(L, "RegisterMaterial", stub_RegisterMaterial, "(LUI_LuaCall_RegisterMaterial)");
    hks_test_register(L, "RegisterFont", stub_RegisterFont, "(LUI_LuaCall_RegisterFont)");
    hks_test_register(L, "RegisterOpenedMenu", stub_RegisterOpenedMenu, "(LUI_LuaCall_RegisterOpenedMenu)");
    hks_test_register(L, "UnregisterOpenedMenu", stub_UnregisterOpenedMenu, "(LUI_LuaCall_UnregisterOpenedMenu)");
    hks_test_register(L, "ProjectRootCoordinate", stub_ProjectRootCoordinate, "(LUI_LuaCall_ProjectRootCoordinate)");
    hks_test_register(L, "GetTextDimensions", stub_GetTextDimensions, "(LUI_LuaCall_GetTextDimensions)");
    hks_test_register(L, "DrawRectangle", stub_DrawRectangle, "(LUI_LuaCall_DrawRectangle)");
    hks_test_register(L, "DrawText", stub_DrawText, "(LUI_LuaCall_DrawText)");
    hks_test_register(L, "UseStencil", stub_UseStencil, "(LUI_LuaCall_UseStencil)");
    if (s_cod) {         // S8-REG
        g_luiCodSeamVerbose = s_verbose;
        hks_test_cod_init(L);
        {
            int ne = hks_test_count_global_table(L, "Engine");
            int nu = hks_test_count_global_table(L, "UIExpression");
            int nd = hks_test_count_global_table(L, "Dvar");
            printf("cod: Engine %d functions, UIExpression %d, Dvar table %s, ddlpairs %s\n", ne, nu,
                   nd >= 0 ? "yes" : "no", hks_test_count_global_table(L, "ddlpairs") == -1 ? "function" : "?");
            if (ne != 608 || nu != 444 || nd < 0) {
                failures++;
            }
            if (!hks_test_cod_probe(L)) {
                failures++;
            }
        }
    }
    if (s_gcRestart) {   // S6-GC
        hks_lua_gc(L, 1, 0);
        if (s_gcStepMul != 0) {
            hks_lua_gc(L, 7, s_gcStepMul);
        }
    }

    for (i = 1; i < argc; ++i) {
        if (argv[i][0] == '-') {
            if (strcmp(argv[i], "--lua-dir") == 0) {
                i++;
            }
            continue;
        }
        ran++;
        if (!hks_test_require(L, argv[i])) {
            failures++;
        }
    }
    if (ran == 0) {
        if (!hks_test_require(L, "LUI.LUI")) failures++;
        if (!hks_test_require(L, "T6.CoDRoot")) failures++;
    }
    if (s_exercise && !hks_run_exercise(L)) {   // S6-SPEC
        failures++;
    }
    printf("loaded modules: %d, stub calls: %d, string table: %u strings, total bytes: %u\n",
           hks_count_loaded(L), s_stubCalls, L->l_G->strt.nuse, L->l_G->totalbytes);
    if (s_fixedHeap) {                                              // S6-HEAP
        printf("fixed heap: bytes in use %u, bytes reserved %u (limit 0x600000)\n",
               hks_fixedheap_bytesInUse(s_fixedHeapPtr), hks_fixedheap_bytesReserved(s_fixedHeapPtr));
        if (hks_fixedheap_bytesInUse(s_fixedHeapPtr) >= 0x600000u) {
            failures++;
        }
    }
    if (s_gcRestart) {   // S6-GC
        printf("gc: %d full collections, state %d, threshold %u, peak bytes %u\n", s_gcCollects,
               L->l_G->gc.state, L->l_G->gc.threshold, L->l_G->peakbytes);
    }
    printf("%s\n", failures == 0 ? "SELFTEST PASSED" : "SELFTEST FAILED");
    return failures == 0 ? 0 : 1;
}
