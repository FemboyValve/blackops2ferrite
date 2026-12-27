# T6 HavokScript + LUI C# port — shared contract for every agent

User decisions (2026-09-25): port the recovered HavokScript VM 1:1 to C# inside this plugin; emulate a 32-bit heap so
pointer-hashed table order, tostring addresses and GC order match retail; the loading screen is the retail LUI one only
(no interim native version). Reference implementation: the BlackOps2 reconstruction,
`E:\GitHub\BlackOps2\Game\Client\Executable\modules\{hks_pc,lui_pc,lui_cod_pc,cl_*}` (every function carries its t6mp
address banner; `hks_types.h` is the VM's layout source of truth, `lui.h`/`lui_cod.h` for LUI). Research:
`Docs/T6FrontEndScope.md`. Engine-side SDK design: `E:\the legacy game\docs\csharp_ui_sdk_design.md`.

## Rules
- Transcribe 1:1 from the reference C++ (and its t6mp evidence). Keep the retail function names (C++ names; `desc`
  names stay as they are) and put the t6mp address banner above each C# function, like `DbLoad.Part*.cs`. No guesses:
  if the reference is a trap/stub or unclear, keep it a loud trap (throw with the t6mp address) and report it.
- Location: VM in `Source/T6Content/Hks/` (namespace `T6.Content.Hks`); LUI core in `Source/T6Content/Lui/`
  (namespace `T6.Content.Lui`); LUI_CoD + bindings in `Source/T6Content/LuiCod/` (namespace `T6.Content.LuiCod`).
  Test commands in `Source/T6ContentTests/` (one new `*Command.cs` per area; the dispatcher `Program.cs` switch gets one
  line per command — coordinate by adding only your own line).
- Memory model: one emulated 32-bit address space per LUI VM, class `HksMemory` (Hks/HksMemory.cs): `uint` addresses,
  0 = null, little-endian accessors `U8/I8/U16/I16/U32/I32/F32/W8/W16/W32/WF32/Bytes/Copy`, bounds-checked. The VM heap is
  the transcribed `hks::dlmalloc` (hks_heap.cpp) over the retail 6 MB LUI_Main block; LUI pools/heaps (lui_heap.cpp,
  lui_pool.cpp, lui_cod_heap.cpp) live in the same address space. Block base addresses follow retail evidence where it
  exists (document the choice and its evidence in the file header).
- Layouts: never hand-compute offsets. `Tools/generate_hks_layout.py` compiles the reference headers (`hks_types.h`,
  `lui.h`, `lui_cod.h`, `lui_heap.h`, `lui_cod_heap.h`) with MSVC x86 and emits `Source/T6Content/Hks/HksLayout.g.cs`,
  static class `HL` with nested classes per struct: `HL.<Struct>.Size`, `HL.<Struct>.<member>` (same conventions as the
  loader's `Layout.g.cs`/class `L`). Zone asset structs (Material, Font_s, ...) keep using `L` from the loader.
- C functions: `public delegate int HksCFunction(uint L);`. A C-function value stored in VM memory is the function's
  **t6mp retail address** (e.g. `0x00970e20` for Engine.PlaySound). `HksNatives` maps address -> delegate
  (`HksNatives.Register(uint t6mpAddress, HksCFunction fn)`); calling an unregistered address is a loud trap. This keeps
  pointer-valued keys/identities retail-exact.
- API shape: the Lua 5.1-style C API the reference exposes (`hksi_lua_*`, `hksi_luaL_*`, `lua_*` wrappers) as static
  methods of `static partial class Hks` taking `uint L` (address of the lua_State in HksMemory) first, same names and
  argument order as the reference. Numbers are `float` (float32). Strings crossing the API are Latin1/UTF-8 byte
  sequences exactly as retail (no .NET normalization).
- Errors: setjmp/longjmp becomes `HksThrow` (an exception carrying the status: -100/-200/-300/-5/-4 per reference),
  caught only where the reference has its setjmp (pcall/cpcall/resume/protected parser). Error messages are the retail
  strings. Add a real log sink for LUI errors (retail's is empty) behind a flag.
- Engine seam: nothing in Hks/Lui/LuiCod references Ferrite directly; rendering goes through a `ILuiRenderSink`
  (LuiCod defines it: UI quads with material, stencil/scissor, projection/viewport commands) and input/time through
  plain methods, so the whole stack runs headless in T6ContentTests.
- Acceptance gates (from the reference `tools/lui/golden`): all 479 chunks undump to their exact length; `LUI.LUI` +
  `T6.CoDRoot` load; 259/324 modules without bindings, 324/324 with; load-set checksum `aab960f7`; frame 2 builds
  MainMenu with 49 elements and 14 DrawUIQuads (lui_bkg, menu_mp_title_screen, labels).
- Build: `E:\the legacy game\bin\x64\Release\FerriteCLI.exe build E:\the legacy game\projects\BlackOps2CSharp\BlackOps2CSharp.femproj
  --config Release` (0 warnings; retry on MSB3027 file locks; other agents build concurrently). Engine features must be
  generic SDK features (never BO2-specific). Commit your verified milestones yourself with `git commit -- <your paths>`
  and the line `Co-Authored-By: Claude Opus 5.5 (1M context) <noreply@anthropic.com>`; no stash, no --no-verify.

## Decisions after the foundation landed (e5e9bdbb, 39e2ea4d, 75a500e7)
- Memory context: retail has exactly one LUI VM per process, reached from `L` via `L->global`. The port keeps ONE
  `HksMemory` per VM and makes it ambient for natives: `HksVm.Current` ([ThreadStatic], set by the host around every
  entry into the VM — frame, event, require — and restored on exit). `HksCFunction(uint L)` reads memory through
  `HksVm.Current.Memory`; code that already has an `HksMemory` passes it explicitly (heap/allocator style).
- Status constants (HKS_OK, HKS_ERRRUN -100, HKS_ERRMEM -200, HKS_ERRERR -300, HKS_ERRFILE -5, HKS_ERRSECURE -4,
  HKS_THREADSTATUS_ERROR -500) live in HksThrow.cs's `static partial class Hks`; do not redefine them.
- LUI_Main base 0x2fa00000 (PMem buf assumed 0x10000000; retail buf is OS-chosen — open item: capture it from a live
  retail session to make pointer-hashed order of tables with > 256 hash nodes exact).
- `GarbageCollector::freeEmergencyMemoryReserve` (005cab10) belongs to the GC agent (needs hksM_countFree 00521070).
- LUI_alloc / LUI_NeedMoreMemory (0096e110 / 0096ef60) + g_luiMainMemory belong to the LuiCod agent (register through
  HksNatives.RegisterAlloc / RegisterGrowLimit).
- HL naming: anonymous union/struct members flattened; named nested aggregates `outer_inner`; C# keywords prefixed `@`.
