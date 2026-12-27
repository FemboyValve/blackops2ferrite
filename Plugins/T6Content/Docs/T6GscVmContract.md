# T6 GSC script VM C# port — shared contract for every agent (milestone G1)

Scope and plan: `Docs/T6GameplayScope.md` (G1 in §5). This contract is to the GSC VM what `T6HksPortContract.md` is to
HavokScript: every lane agent reads it first. User decisions (2026-09-26): port the retail GSC VM 1:1 to C# inside this
plugin; the VM keeps retail's **index-based pools**, with code positions as addresses in the loader's zone address space
(no emulated VM heap) — verified below; `maps/mp/gametypes/_globallogic.gsc` comes from the NOT RETAIL stand-in until
retail bytes exist (§Stand-in).

## Evidence
- Reference: `E:\GitHub\BlackOps2` (server `CoDMPServer_s_PC.exe`, every function with its server address banner):
  `Engine/Modules/cscr_{memorytree,stringlist,variable,main,obj_compiler,vm,animtree,readwrite,parser}.obj_*`, and the VM
  functions inside `Engine/Modules/CIL_library__CIL_module_6a6a5bf2/source_part*.cpp` (e.g. `VM_Execute` 0077bb50 in
  part134 lines 17-2816 and 007821c0 after it, `FindVariableIndexInternal2` 00775980 part52,
  `GetNewVariableIndexInternal3` 00775c30 part61, `AllocVariable`, `AllocChildVariable`, `SL_AddUserInternal`,
  `SL_FreeString`, `MT_AddMemoryNode` / `MT_RemoveMemoryNode`, `Scr_FindArrayIndex`, `VM_Notify`, `VM_Resume`,
  `VM_TerminateStack`, `Scr_InitChildVariables` ...: `grep "^// =====" source_part*.cpp`). Types: PDB-exact
  `Engine/Include/ghidra_types.h` (`scrVarGlob_t` 101839, `scrVarPub_t` 101851, `scrVmPub_t` 101897, `scrVmGlob_t`
  101887, `scrStringGlob_t` 101830, `scrMemTreeGlob_t` 101792, `ChildVariableValue` 32883, `ObjectVariableValue` 50740,
  `VariableStackBuffer` 57695, `function_stack_t` 94876, `GSC_OBJ` 39921 ...). `scr_const` strings:
  `Game/Shared/Modules/scr_const.obj_*` (`GScr_LoadConsts` 00636d40).
- Retail client `C:\Users\USER\Downloads\t6mp.exe` (decrypted; capstone, `Tools/dvar_catalog/t6mp_image.py`): the VM is
  the same code; t6mp addresses are found per function by matching (already known: `GscObjResolve` 004c4bd0, script
  arm 00570760, `Scr_GetFunction` 00659130, `Scr_GetMethod` 0056b290, `CScr_GetFunction` 005dd610, `CScr_GetMethod`
  00604cf0). The reference's decompiled bodies carry known Ghidra defects (phantom float returns, x87 precision, fake
  stack structs — `BO2:docs/STATUS.md`, `GHIDRA_STACK_STRUCT_FAKES_*`, `DVAR_GET_FLOAT_X87_*`): where a body looks
  wrong, read the retail instructions (t6mp or the server exe) and follow them, never the decompile.

## Memory model (decision 2) and why scripts cannot observe it
The VM's state is index-based in retail, so the port keeps the same indices and drops raw pointers:
- **Variables**: `gScrVarGlob[inst]` holds four parallel arrays indexed by ids — `objectVariableValue[id]`,
  `objectVariableChildren[id]` (`firstChild` / `lastChild`), `childVariableBucket[]` and `childVariableValue[id]`
  (`next` bucket chain, `nextSibling` / `prevSibling`, `k.match`, `name_lo`, `type`). **t6mp's layout** (init 00515480;
  lane B, `GscVariable*.cs`, verified by `gsc-vars`): 0x8000 objects on both instances; 0x40000 children of 0x1c bytes
  with 32-bit ids; 0x20000 buckets, index `(parentId * 0x65 + name) & 0x1ffff`; `match = parentId << 16 | name >> 8`.
  The dedicated server's reference header (`ChildVariableValue` 0x10, 16-bit ids, `& 0x7fff`, `FindVariable` 00775a00)
  is a different build: do not use its layout. Although children have 32-bit ids, t6mp can only use 65535 of them:
  `Scr_InitChildVariables` builds the free-list links from 16-bit counters (confirmed by lane B's oracle).
  `FindVariableIndexInternal2` moves a hit to the bucket head. Names are script
  string ids (< 0x10000), object ids (0x10000 + id) or array indices (0x800000 + i) (`GetNewVariableIndexInternal3`).
  Array / object iteration (`getarraykeys`, `getfirstarraykey`, `foreach`) walks the sibling list: insertion order,
  independent of any address.
- **Strings**: script strings are memory-tree indices (`SL_*`, `MT_*`); the string table hashes string contents
  (`scrStringGlob_t.hashTable`). Ids depend only on the order of allocations and frees, which the port reproduces by
  porting `MT_AllocIndex` / `MT_FreeIndex` 1:1 over an index-addressed node array.
- **Values that print**: `Scr_CastDebugString` 00776f40 prints objects / functions / code positions as their type
  name (`var_typename`), never as a number; `Scr_GetFileAndOffset` 00772770 reports a code position as script file +
  offset. Function values compare by identity only.
- **Code positions** are retail `uchar*` into the loaded GSC objects, which live in zone memory. The port has the same
  thing already: the loader's 32-bit zone address space (`XAssetDatabase.Memory`, `XMemory`). A code position is the
  `uint` zone address of the byte (the `ScriptParseTree.buffer` of its object + offset); the linker patches imports in
  place in that memory (as retail does: opcode, param count, 4-aligned pointer at `(site + 5) & ~3`,
  `GscObjResolve` 004c4c40..004c4e84). A builtin pointer written into bytecode is its **t6mp handler address**
  (`GscBuiltinDef.ActionFunc`), the HKS `HksNatives` pattern: the interpreter maps address -> C# delegate, and an
  unregistered address is a loud trap naming it.
- **Everything else the VM allocates from the memory tree** (`VariableStackBuffer`: t6mp header with `buf` at +0x10, then the saved stack; vectors via
  `Scr_AllocVector`, `RefString`) lives in the port's MT byte array at `mt_buffer + index * node size`, i.e. an index,
  so sizes, fragmentation and "out of memory" behave as retail. The **address window** every lane uses for a
  memory-tree pointer value: `GscVariable.MT_BUFFER_ADDRESS` (0x00100000) + node * 0x18 (+ 4 for a vector's floats,
  the refcount sitting at + 0); vectors (lane B) and `VariableStackBuffer`s (lane D) use the same window.
Conclusion: no script-observable behaviour depends on a heap address; the model is exact. A lane that finds a
counter-example (a hash or ordering over a pointer value) stops and reports it here before working around it.

## Rules
- Transcribe 1:1 from the reference C++ checked against retail instructions; keep retail names; put the address banner
  above every C# function: `// ===== t6mp XXXXXXXX: Name (server YYYYYYYY) =====` (the server address alone until the
  t6mp one is matched, marked `t6mp ?`). No guesses: an untranscribed path is a loud trap (throw
  `GscTrap` with the address), never a no-op. Retail error texts verbatim (`Scr_Error` / `CompileError` /
  `RuntimeError` messages, "**** Unresolved external : " ...).
- Location: `Source/T6Content/Gsc/` (namespace `T6.Content.Gsc`), one file per retail object or cohesive group:
  `GscMemoryTree.cs` (cscr_memorytree), `GscStringList.cs` (cscr_stringlist + `scr_const`), `GscVariable*.cs`
  (cscr_variable + the CIL variable functions), `GscMain.cs` / `GscLink.cs` (cscr_main + cscr_obj_compiler),
  `GscVm*.cs` (cscr_vm + `VM_Execute`), `GscAnimTree.cs`. Tests: `Source/T6ContentTests/Gsc*Command.cs`, one dispatcher
  line in `Program.cs` each (stage only your own line). Nothing in `Gsc/` references Ferrite; the game (the project
  module `T6.Game`) supplies builtins and entities through seams.
- Instances: retail keeps every global per script instance (`gScrVarGlob[inst]`, `gScrVmPub[inst]` ...: 0 server,
  1 client). The port has one `GscInstance` object per instance holding that instance's globals (fields named as the
  retail struct members); functions take the instance first, as retail takes `scriptInstance_t inst`. A global that
  is not per instance in retail (e.g. `gScrMemTreePub`, the string table) is one shared object, as retail.
- Layouts: struct sizes / member offsets that matter (t6mp's, e.g. `ChildVariableValue` 0x1c, `VariableStackBuffer` `buf` at +0x10,
  pool sizes from `Scr_InitVariables` / `PMem_AllocNamed` sizes) come from `ghidra_types.h` and the init code, cited
  in the file header; never guessed. Pool arrays are C# arrays of structs with the retail field names.
- Numbers: GSC floats are float32; follow the retail instruction sequence where x87 extended precision leaks into a
  result (known: `vectoyaw` / `vectopitch`, `BO2:docs/STATUS.md`), transcribed with a comment.
- Builtins: see "Builtin interface" below (the registry, the delegate shapes, the parameter API, who owns what).
- Engine seam `IGscHost` (declared by lane D in its `GscVm*.cs`; members are added only through the contract owner).
  The members, each named after the retail call it answers:
  - `bool com_sv_running` — the `com_sv_running` dvar (the linker's and the VM's server-running tests). G2 note: retail
    `SV_SpawnServer` sets it before `G_InitGame` loads the server scripts, so it reads true for every server script load;
    the G2 server keeps that order.
  - `bool Demo_IsPlaying()` — demo playback (the port never plays demos: G2 returns false until demos are ported).
  - `void Com_PrintMessage(int channel, string text, int type)` — the print sink (retail prints to the console
    channels; the host logs).
  - `int levelTime` — `level.time` (t6mp 02367318), the time the VM and `gettime` read.
  - `string XAnimGetAnimName(uint anims, int index)` — the XAnim precache (lane B's `XAnimGetAnimNameHook`): answered
    by the animation lane (G6) when XAnim is transcribed; until then the host traps with the t6mp address.
  - the entity id / field / asset / dvar members listed above as lanes need them.
  Not host members: `Scr_ExecThread` (t6mp 004a55a0) and `Scr_FreeThread` (005dd4c0) are lane D functions; lane C's
  `Scr_ExecThreadHook` / `Scr_FreeThreadHook` on `GscInstance` become direct calls when lane D lands, and the hooks
  are deleted in that change (lane D's commit, or a follow-up by lane C the same day).
- Script objects come from the loaded zones through the plugin's `XAssetDatabase`
  (`DB_FindXAssetHeader(ASSET_TYPE_SCRIPTPARSETREE, name)` as `Scr_LoadScriptInternal` 0076fad0 does); the stand-in is
  the only other source (§Stand-in).
- Build / commit: `E:\the legacy game\bin\x64\Release\FerriteCLI.exe build E:\the legacy game\projects\BlackOps2CSharp\BlackOps2CSharp.femproj
  --config Release` at BelowNormal priority, at most 4 parallel compilers, one build at a time, 0 warnings. Commit your
  own paths with `git commit -- <paths>` (only your hunks of shared files) and
  `Co-Authored-By: Claude Opus 5.5 (1M context) <noreply@anthropic.com>`; no stash, no --no-verify.

## Builtin interface (lanes D and E)
- Registry: `Gsc/GscNatives.cs` (contract owner). `GscNatives.Register(uint t6mpAddress, GscBuiltinFunction fn)` /
  `Register(uint, GscBuiltinMethod fn)`; `GscNatives.Function(address)` / `Method(address)` return the transcription or
  throw the loud trap naming the address and its table names. Delegates: `void GscBuiltinFunction(GscInstance inst)`,
  `void GscBuiltinMethod(GscInstance inst, scr_entref_t entref)`; `scr_entref_t(entnum, classnum, client)`. The key is
  the t6mp handler address the linker writes into the bytecode (`GscBuiltinDef.ActionFunc`); shared handlers (00909e90
  the empty stub behind rpc / logstring / bbprint / the file builtins, 0083dbc0 "return false" behind the platform
  tests) register once. The interpreter's builtin opcodes (lane D) call `GscNatives.Function(address)(inst)`.
- Parameter API (lane D, `cscr_vm`; retail names, the instance first, t6mp layout: gScrVmPub[inst] 02e1a5d0 stride
  0x42a8, top +0x10, inparamcount +0x18, outparamcount +0x1c, VariableValue = type +0, u +4): `Scr_GetNumParam`,
  `Scr_GetInt` (t6mp 004e5920), `Scr_GetFloat` (00581e50) **returns `double`**: retail returns on the x87 stack
  (`fld` of a float parameter, `fild` of an int one, both exact), and callers either round it with `fstp dword`
  (`(float)` in C#) or keep computing in extended precision (e.g. `sin` of an int parameter); a `float` return would
  round ints above 2^24 before the caller sees them, `Scr_GetVector` (006be970, into a `Span<float>`), `Scr_GetString` / `Scr_GetConstString` /
  `Scr_GetConstLowercaseString` / `Scr_GetConstIString` / `Scr_GetIString` (script-string values and their bytes via
  lane A), `Scr_GetType`, `Scr_GetTypeName`, `Scr_GetPointerType`, `Scr_GetEntityRef`, `Scr_GetObject`, `Scr_GetFunc`,
  `Scr_GetAnim`; `Scr_AddInt` (00523b50), `Scr_AddFloat` (006025a0), `Scr_AddVector` (0052c450), `Scr_AddString`,
  `Scr_AddConstString`, `Scr_AddIString`, `Scr_AddUndefined`, `Scr_AddBool`, `Scr_AddObject`, `Scr_AddEntity`,
  `Scr_MakeArray`, `Scr_AddArray`, `Scr_AddArrayStringIndexed`; `Scr_ClearOutParams` (00403360), `Scr_Error(inst,
  msg, force_terminal)` (005bf5e0), `Scr_ParamError(inst, paramIndex, msg)` (00645aa0), `Scr_ObjectError`. Lane E writes its builtins against exactly these names; a missing one
  is asked of lane D through the contract owner, never re-implemented beside it.
- Lane E (contract owner) owns `Gsc/GscBuiltinsCommon*.cs`: the handlers of `common_functions` / `functions` that
  need only the parameter API, lane A and lane B (math, vectors, angles, strings, type tests, arrays, random, time,
  dvars). Entity / player / game builtins belong to the game lanes (G2 / G4).
- Lane E status (2026-09-27): math, vectors, angles (combineangles / rotatepoint), strings, type tests, arrays,
  random (`GscRandom`: the game's holdrand 00d51934, which G2's `G_InitGame` must seed through `G_srand`), gettime,
  istring, difftrack / difftrackangle, the shared constant stubs, the dvar builtins (setdvar / setdvarint /
  makedvarserverinfo; the istring value arm waits for Scr_ConstructMessageString 00475cb0, g_scr_main), the session /
  game-mode queries and get/setgametypesetting, and the tablelookup family are ported. IGscHost gained
  sSessionModeState (02562ac4), sGameModeState (02560890), GametypeSettings, StringTable_GetAsset (00519f20) and
  BG_GetCoreAsset (s_coreAssets 029fbe28): G2's host answers them from its engine state. Left to other lanes:
  arraysort (00841990, sorts entities: G2). Lane E added
  to lane B's file the array primitives it lacked (`Scr_AddFirstArrayKey` 00417cf0, `Scr_AddLastArrayKey` 00510df0,
  `ArrayRemoveIndex` 00467d00) and keeps t6mp 005894a0 (a parameter's VariableValue; name not recovered) as
  `GscBuiltinsCommon.GetParamValue` until lane D takes it into `GscVm.Api.cs`.
- Oracle: `Tools/gsc_builtins_oracle.py` runs t6mp's own handlers on a hand-built script stack (1974 cases; the string tables come from `gsc-builtins --dump-tables`; `--list`
  prints every result; array parameters are built by t6mp's own pushes and the array's state after the call is
  printed; each case's values are released as the C# test releases them) with the Windows FPU defaults (x87 control
  word 0x27f, MXCSR 0x1f80). The x87 transcendentals (fsin / fcos / fptan / fpatan) come from unicorn's host libm,
  so those cases are compared within one ulp. Open item: the FPU precision the retail game runs with after its D3D
  device exists (24-bit unless FPU_PRESERVE), which changes every x87 result; measure it on a live retail process.

## Ownership decisions (contract owner, 2026-09-26)
- `Scr_PrintPrevCodePos`: t6mp has no standalone copy; its work is split over the code-position helpers 004dfa80,
  0059f720, 00626a40 and 005c1a80 on 00456c30 / 0060fda0. They belong to **lane D** (the VM's error and dump paths);
  lane B's `Scr_PrintPrevCodePosHook` is replaced by direct calls to them when lane D lands.
- `programHunkUser`: a member of retail `scrVarPub_t` (t6mp gScrVarPub 02e1a500 +0x40), so it belongs to **lane B's**
  `scrVarPub_t`; lane C's temporary field on its `GscInstance` partial moves there (lane B adds the member, lane C
  switches, one commit each, the tree compiling after each).
- `Scr_GetGenericField` / `Scr_SetGenericField` (cscr_main, field-type-driven reads and writes of engine structs):
  **lane D**, since they are built on the parameter API; G2's entity / client field tables call them.
- Hooks lane D registers when it lands (lane B's, on `GscInstance`): `Scr_Error`, `Scr_ParamError`, the terminal
  error, `Scr_AddValue`, `Scr_AddInt`, `Scr_AddConstString`, `Scr_MakeArray`, `Scr_AddArray`,
  `Scr_AddArrayStringIndexed`, `Scr_CancelNotifyList`, `VM_CancelNotify`, `GetEntityFieldValue` /
  `SetEntityFieldValue`, the stack-buffer reader. Lane B's `Scr_PrintPrevCodePosHook` is lane D's too (above); lane B's
  anim-name lookups go to the host member `XAnimGetAnimName`; `zoneMemory` (the zone address space lane B reads code
  bytes through) is set by lane C's loader when it creates the instance's `GscScriptMemory` — lane C has finished, so
  the contract owner made that follow-up: setting `scriptMemory` sets `zoneMemory`. `programHunkUser` now lives in
  `scrVarPub_t` (ec76d929, 545a38e0).
- Temporary hooks on `GscInstance` are allowed only for a function another lane owns and has not landed; each names
  the t6mp address it traps with, and the owning lane removes it when it lands.

## Lanes (dependency order) and acceptance
| lane | retail objects | depends on | acceptance (headless, `T6ContentTests`) |
|---|---|---|---|
| A strings | `cscr_memorytree` (MT_*), `cscr_stringlist` (SL_*), `scr_const` (`GScr_LoadConsts`) | — | MT alloc / free index sequences equal to a scripted retail trace; SL ids for the `scr_const` set in retail order; refcount + free reuse |
| B variables | `cscr_variable` + CIL `AllocVariable`, `AllocChildVariable`, `FindVariableIndexInternal2`, `GetNewVariableIndexInternal2/3`, `Scr_FindArrayIndex`, `RemoveArrayVariable`, `ClearObjectInternal`, `FreeChildValue*` ... | A | bucket / id sequences for scripted object, array and entity-field workloads; `getarraykeys` order; free-list reuse; `Scr_EvalEquality` / casts |
| C loader + linker | `cscr_main` (`Scr_BeginLoadScripts`, `Scr_LoadScriptInternal`, `Scr_EndLoadScripts`), `cscr_obj_compiler` (`GscObjLink`, `GscObjResolve` incl. the script arm 00570760, `Scr_GetFunctionHandle`, `Scr_AutoExecFunctions`), `cscr_animtree` | A, G0 | every MP object loaded with mp_raid (+ stand-in) links; the `gsc` command's pinned messages come out of the real linker; patched bytecode bytes equal to a retail memory capture where available |
| D interpreter | `VM_Execute` (123 opcode cases), `cscr_vm` (Scr_Add* / Scr_Get* API, `Scr_ExecThread`, `Scr_ExecEntThreadNum`, `VM_Notify`, `VM_Resume`, `Scr_RunCurrentThreads` / `Scr_IncTime`, `VM_TerminateStack`, waittill / endon / wait / waittillframeend), `Scr_Error` paths | A, B, C | opcode coverage over all 235 server objects; scripted threads (wait / notify / endon ordering) against expected traces; `common_scripts/utility` helpers run headless |
| E common builtins | the math / string / array / dvar-free builtins of `common_functions` / `functions` the VM tests need | D | each against retail semantics (float32) |

Lanes A -> B -> C -> D are the critical path; C's object parsing and E can start in parallel once A exists.

## Verification technique: t6mp as the oracle (use it in every lane)
t6mp's GSC code differs from the reference's dedicated build in places (lane A found MT_GetSize / MT_AllocIndex with
inline error arms, SL_GetStringOfSize with an extra MT type argument, GScr_LoadConsts with 728 members against the
server's 720), so **t6mp is the primary source**; the reference is the guide. Tools:
- `Tools/t6mp_xref.py str|calls|callers|dis`: find a reference function's t6mp twin by its strings, callees and
  callers, and read it.
- `Tools/gsc_strings_oracle.py` (pattern for the other lanes): map the t6mp image in unicorn, stub only
  `Sys_Enter/LeaveCriticalSection` (00453100 / 00524a70) and out-of-scope tail calls, run t6mp's own functions over a
  fixed LCG workload and print sha1s of the retail globals; the lane's `T6ContentTests` command runs the same workload
  through the port and pins the oracle's values. Lane A matches byte for byte (`gsc-strings`).

## Status
- Lane A **landed** (f2ce3fcc; leftovers matched in the commit that adds this line): `GscMemoryTree.cs`,
  `GscStringList.cs`, `GscConsts.cs` / `GscConsts.g.cs` (`Tools/generate_gsc_consts.py`), `GscQShared.cs` (I_strnicmp
  006977b0, I_stricmp 005b9a00, I_stristr 005f7b20, I_strncpyz 0049b6a0), `GscCommon.cs` (traps, Com_Error, critical
  sections, `ScriptInstance`). Every string function now carries its t6mp address and runs in the oracle's third
  workload (`T6ContentTests gsc-strings`: all steps and hashes equal). Inlined everywhere in t6mp (no standalone copy):
  SL_GetStringLen, SL_ConvertToString, SL_AddRefToString, SL_RemoveRefToString (the `lock xadd -1` + 00536580).
  API notes for the other lanes:
  - t6mp signatures differ from the server build: `SL_GetString(str, user, type)` 005e8b20 (and `SL_GetString_(str,
    user)` 004dc3a0 = type 6), `SL_GetLowercaseString(str, user, type)` 00500d00 / `(str, user)` 006587c0,
    `SL_ConvertToLowercase(value, user, type)` 005ff490, `SL_TransferSystem(from, to)` 004aff00; the formatters fix
    their MT type (`SL_GetStringForInt/Float/Vector`: 0xf, `Scr_CreateCanonicalFilename`: 7,
    `Scr_SetStringFromCharString` / `Scr_SetStringLiveUpdateSafe`: 6).
  - `SL_TransferRefToUser(value, user)` (t6mp 00440840) is now in `GscStringList`; lane C's private copy in
    `GscLink.cs` can switch to it.
  - The oracle models only what the SL code reaches: Sys_Enter/LeaveCriticalSection, the CRT's per-thread data and
    heap imports, and `sprintf` for "%g" / "(%g, %g, %g)" (the bare image's CRT float conversion is uninitialised:
    R6002), whose digits come from the transcribed VS2010 CRT (Hks/HksLibCrt.cs).
- Lane B **landed** (511b585c): script variables (cscr_variable + the CIL variable functions) in t6mp's layouts,
  `GscInstance`.
- Lane C **landed** (febf8151): `GscLink.cs`, `GscMain.cs`, `GscAnimTree.cs`, `GscScriptMemory.cs`,
  `GscLinkData.g.cs` — the loader and linker (cscr_main, cscr_obj_compiler, the link-time animtree half);
  `T6ContentTests gsc-link` passes and the linked bytes equal t6mp's own linker's on 276 objects. Temporary hooks until
  lane D: `Scr_ExecThreadHook` / `Scr_FreeThreadHook`, `LinkReportHook`.
- Lane D (interpreter): in progress. Lane E (common builtins): the contract owner; `GscNatives.cs` and the builtin
  oracle landed, the builtins land with lane D's parameter API.

## Script assets
The VM still reads scripts from the install's zones. The `T6Content.Script` Ferrite assets (editor inspection and packaging
only) are not a VM source; see `Docs/T6ScriptAssets.md` in the project.

## Stand-in (decision 1)
- `maps/mp/gametypes/_globallogic.gsc` is in no on-disk fastfile (`T6GameplayScope.md` §1.4). The VM's script lookup
  consults, **only on a DB miss for that exact name**, the NOT RETAIL stand-in at
  `<project>/main/standin/maps/mp/gametypes/_globallogic.gsc` (gitignored; built by
  `Tools/build_globallogic_standin.py`: plutoniummod/t6-scripts 2d844032 MP/Core decompilation compiled by gsc-tool
  1.4.10 with `-d`, then named; sha256 5e8e3a5c805de123b4720c04b8aeb47bbc37b8f6412b6255930355c809c61c47). It is
  mapped into its own zone-address region so code positions stay uniform. Serving it prints once:
  `NOT RETAIL: maps/mp/gametypes/_globallogic.gsc served from the stand-in (sha256 ...)`.
- Swapping in retail bytes: load the zone that carries the retail object (the lookup then never misses), or replace the
  file (the hash no longer matches and the message says which hash was served).
